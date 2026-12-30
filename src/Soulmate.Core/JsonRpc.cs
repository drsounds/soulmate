using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Soulmate.Core;

public sealed class JsonRpcException(string message, int code = 0) : Exception(message)
{
    public int Code { get; } = code;
}

/// <summary>Reads and writes messages with a Content-Length header, as language servers use.</summary>
public static class MessageFraming
{
    private const int MaximumLength = 256 << 20;

    public static async Task<JsonNode?> ReadAsync(Stream stream, CancellationToken cancellation)
    {
        while (true)
        {
            int length = -1;
            while (true)
            {
                string? line = await ReadLineAsync(stream, cancellation);
                if (line is null)
                    return null;
                if (line.Length == 0)
                {
                    if (length >= 0)
                        break;
                    continue;
                }
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    length = int.Parse(line["Content-Length:".Length..].Trim());
            }
            if (length > MaximumLength)
                throw new InvalidDataException("The message is too long.");
            byte[] body = new byte[length];
            await stream.ReadExactlyAsync(body, cancellation);
            if (JsonNode.Parse(body, null, new JsonDocumentOptions { MaxDepth = 256 }) is { } message)
                return message;
        }
    }

    public static async Task WriteAsync(Stream stream, JsonNode message, CancellationToken cancellation)
    {
        byte[] body = Encoding.UTF8.GetBytes(message.ToJsonString());
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"), cancellation);
        await stream.WriteAsync(body, cancellation);
        await stream.FlushAsync(cancellation);
    }

    private static async Task<string?> ReadLineAsync(Stream stream, CancellationToken cancellation)
    {
        StringBuilder line = new();
        byte[] one = new byte[1];
        while (await stream.ReadAsync(one, cancellation) == 1)
        {
            if (one[0] == '\n')
                return line.ToString().TrimEnd('\r');
            line.Append((char)one[0]);
        }
        return null;
    }
}

/// <summary>JSON-RPC 2.0 in both directions over a pair of streams.</summary>
public sealed class JsonRpcConnection : IDisposable
{
    private readonly Stream input;
    private readonly Stream output;
    private readonly CancellationTokenSource stop = new();
    private readonly SemaphoreSlim writing = new(1, 1);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonNode?>> pending = new();
    private readonly Func<string, JsonNode?, Task<JsonNode?>> handler;
    private int lastId;
    private volatile bool closed;

    /// <param name="input">The stream to read, which is buffered here.</param>
    /// <param name="output">The stream to write.</param>
    /// <param name="handler">Answers requests, and gets notifications.</param>
    public JsonRpcConnection(Stream input, Stream output, Func<string, JsonNode?, Task<JsonNode?>> handler)
    {
        this.input = new BufferedStream(input, 1 << 16);
        this.output = output;
        this.handler = handler;
    }

    public event Action<Exception?>? Closed;

    public void Start() => _ = Task.Run(ReadLoopAsync);

    public async Task<JsonNode?> RequestAsync(string method, JsonNode? parameters, CancellationToken cancellation = default)
    {
        if (closed)
            throw new JsonRpcException("The connection is closed.");
        int id = Interlocked.Increment(ref lastId);
        TaskCompletionSource<JsonNode?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id] = completion;
        await using CancellationTokenRegistration registration = cancellation.Register(() =>
        {
            if (pending.TryRemove(id, out _))
            {
                completion.TrySetCanceled(cancellation);
                Notify("$/cancelRequest", new JsonObject { ["id"] = id });
            }
        });
        await SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters });
        // The connection may have closed between the check and the entry in the list.
        if (closed && pending.TryRemove(id, out _))
            completion.TrySetException(new JsonRpcException("The connection is closed."));
        return await completion.Task;
    }

    public void Notify(string method, JsonNode? parameters) =>
        _ = SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = parameters });

    public void Dispose()
    {
        Close(null);
        stop.Cancel();
    }

    private Task previousWrite = Task.CompletedTask;

    /// <summary>Writes in the order of the calls, which a semaphore alone does not promise.</summary>
    private Task SendAsync(JsonObject message)
    {
        lock (writing)
            return previousWrite = Write(previousWrite);

        async Task Write(Task previous)
        {
            await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ForceYielding);
            if (closed)
                return;
            try
            {
                await MessageFraming.WriteAsync(output, message, stop.Token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException or OperationCanceledException)
            {
                Close(exception);
            }
        }
    }

    private async Task ReadLoopAsync()
    {
        Exception? failure = null;
        try
        {
            while (await MessageFraming.ReadAsync(input, stop.Token) is { } message)
                Receive(message);
        }
        catch (Exception exception)
        {
            failure = exception;
        }
        Close(failure);
    }

    private void Receive(JsonNode message)
    {
        if (message.GetString("method") is { } method)
        {
            JsonNode? id = message["id"]?.DeepClone();
            JsonNode? parameters = message["params"]?.DeepClone();
            // The handler decides the order: it is called in the order of the messages, up to its first await.
            Task<JsonNode?> work;
            try
            {
                work = handler(method, parameters);
            }
            catch (Exception exception)
            {
                work = Task.FromException<JsonNode?>(exception);
            }
            if (id is not null)
                _ = AnswerAsync(id, work);
            else
                _ = work.ContinueWith(task => _ = task.Exception, TaskContinuationOptions.OnlyOnFaulted);
        }
        else if (message["id"].AsInt() is { } answered && pending.TryRemove(answered, out var completion))
        {
            if (message["error"] is { } error)
                completion.TrySetException(new JsonRpcException(error.GetString("message") ?? "Unknown error", error.Get("code").AsInt() ?? 0));
            else
                completion.TrySetResult(message["result"]?.DeepClone());
        }
    }

    private async Task AnswerAsync(JsonNode id, Task<JsonNode?> work)
    {
        JsonObject answer = new() { ["jsonrpc"] = "2.0", ["id"] = id };
        try
        {
            JsonNode? result = await work;
            answer["result"] = result?.Parent is null ? result : result.DeepClone();
        }
        catch (Exception exception)
        {
            answer["error"] = new JsonObject
            {
                ["code"] = exception is JsonRpcException { Code: not 0 } known ? known.Code : -32603, ["message"] = exception.Message
            };
        }
        await SendAsync(answer);
    }

    private void Close(Exception? failure)
    {
        lock (pending)
        {
            if (closed)
                return;
            closed = true;
        }
        foreach (int id in pending.Keys)
        {
            if (pending.TryRemove(id, out var completion))
                completion.TrySetException(new JsonRpcException("The connection is closed."));
        }
        Closed?.Invoke(failure);
    }
}

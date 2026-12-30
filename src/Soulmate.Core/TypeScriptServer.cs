using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace Soulmate.Core;

/// <summary>
/// A client of tsserver, which VS Code uses for TypeScript and JavaScript. It has a protocol of its own: requests are lines of JSON.
/// </summary>
public sealed class TypeScriptServer : ILanguageClient, IDisposable
{
    private static readonly HashSet<string> Ids = ["typescript", "typescriptreact", "javascript", "javascriptreact"];
    private readonly Process process;
    private readonly Action<string> log;
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonNode?>> pending = new();
    private readonly ConcurrentDictionary<string, string> texts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock writing = new();
    private int sequence;
    private volatile bool closed;

    public TypeScriptServer(string denoPath, string serverPath, string? directory, Action<string> log)
    {
        this.log = log;
        process = ChildProcess.Start(denoPath, ["run", "--allow-all", "--no-config", "--no-lock", "--unstable-detect-cjs", serverPath,
            "--disableAutomaticTypingAcquisition", "--suppressDiagnosticEvents=false"], directory, null, log);
        Send("configure", new JsonObject
        {
            ["hostInfo"] = "vscode",
            ["preferences"] = new JsonObject { ["includeCompletionsWithInsertText"] = true, ["includeCompletionsForModuleExports"] = false }
        });
        _ = Task.Run(ReadLoopAsync);
    }

    public string Name => "TypeScript";
    public event Action? Exited;
    public event Action<string, string, IReadOnlyList<Problem>>? ProblemsChanged;

    public bool Handles(string languageId) => Ids.Contains(languageId);
    public LanguageFeatures GetFeatures(string languageId, string path) => closed ? LanguageFeatures.None : (LanguageFeatures)127;

    public void Open(string path, string languageId, string text)
    {
        texts[path] = text;
        Send("open", new JsonObject
        {
            ["file"] = Normalize(path), ["fileContent"] = text,
            ["scriptKindName"] = languageId switch { "typescript" => "TS", "typescriptreact" => "TSX", "javascriptreact" => "JSX", _ => "JS" }
        });
        AskForProblems();
    }

    public void Change(string path, string text)
    {
        if (!texts.TryGetValue(path, out string? old) || old == text)
            return;
        TextPosition end = EndOf(old);
        texts[path] = text;
        Send("change", new JsonObject
        {
            ["file"] = Normalize(path), ["line"] = 1, ["offset"] = 1, ["endLine"] = end.Line + 1, ["endOffset"] = end.Character + 1,
            ["insertString"] = text
        });
        AskForProblems();
    }

    public void Save(string path) { }

    public void Close(string path)
    {
        if (texts.TryRemove(path, out _))
            Send("close", new JsonObject { ["file"] = Normalize(path) });
    }

    public async Task<IReadOnlyList<CompletionEntry>> CompleteAsync(string path, TextPosition position, char? trigger, CancellationToken cancellation)
    {
        JsonObject arguments = At(path, position);
        if (trigger is '.' or '"' or '\'' or '`' or '/' or '@' or '<' or '#')
            arguments["triggerCharacter"] = trigger.ToString();
        JsonNode? body = await RequestAsync("completionInfo", arguments, cancellation);
        List<CompletionEntry> result = [];
        foreach (JsonNode entry in body.Get("entries").Items())
        {
            string name = entry.GetString("name") ?? "";
            result.Add(new CompletionEntry(name, entry.GetString("insertText") ?? name, entry["isSnippet"].AsBool() == true,
                entry.GetString("kind"), KindOf(entry.GetString("kind")), entry.GetString("sortText") + name, name)
            {
                Range = entry["replacementSpan"] is { } span ? ReadSpan(span) : null
            });
        }
        return result;
    }

    public async Task<string?> HoverAsync(string path, TextPosition position, CancellationToken cancellation)
    {
        JsonNode? body = await RequestAsync("quickinfo", At(path, position), cancellation);
        string documentation = body.GetString("documentation")
            ?? string.Concat(body.Get("documentation").Items().Select(part => part.GetString("text")));
        return body.GetString("displayString") is { Length: > 0 } text ? (text + "\n\n" + documentation).Trim() : null;
    }

    public async Task<IReadOnlyList<CodeLocation>> DefinitionAsync(string path, TextPosition position, CancellationToken cancellation) =>
        ReadLocations(await RequestAsync("definition", At(path, position), cancellation));

    public async Task<IReadOnlyList<CodeLocation>> ReferencesAsync(string path, TextPosition position, CancellationToken cancellation) =>
        ReadLocations((await RequestAsync("references", At(path, position), cancellation)).Get("refs"));

    public async Task<IReadOnlyList<TextEdit>> FormatAsync(string path, int tabSize, bool insertSpaces, CancellationToken cancellation)
    {
        TextPosition end = EndOf(texts.GetValueOrDefault(path, ""));
        JsonObject arguments = At(path, default);
        arguments["endLine"] = end.Line + 1;
        arguments["endOffset"] = end.Character + 1;
        // The "format" command ignores options. They have to be set for the file.
        Send("configure", new JsonObject
        {
            ["file"] = Normalize(path),
            ["formatOptions"] = new JsonObject
            {
                ["tabSize"] = tabSize, ["indentSize"] = tabSize, ["convertTabsToSpaces"] = insertSpaces, ["insertSpaceAfterCommaDelimiter"] = true,
                ["insertSpaceBeforeAndAfterBinaryOperators"] = true, ["insertSpaceAfterKeywordsInControlFlowStatements"] = true,
                ["insertSpaceAfterSemicolonInForStatements"] = true, ["insertSpaceAfterFunctionKeywordForAnonymousFunctions"] = true,
                ["insertSpaceAfterOpeningAndBeforeClosingNonemptyBraces"] = true
            }
        });
        return [.. (await RequestAsync("format", arguments, cancellation)).Items()
            .Select(edit => new TextEdit(ReadSpan(edit), edit.GetString("newText") ?? ""))];
    }

    public async Task<IReadOnlyDictionary<string, IReadOnlyList<TextEdit>>> RenameAsync(string path, TextPosition position, string newName, CancellationToken cancellation)
    {
        JsonNode? body = await RequestAsync("rename", At(path, position), cancellation);
        if (body.Get("info").Get("canRename").AsBool() == false)
            throw new JsonRpcException(body.Get("info").GetString("localizedErrorMessage") ?? "This cannot be renamed.");
        Dictionary<string, IReadOnlyList<TextEdit>> result = new(StringComparer.OrdinalIgnoreCase);
        foreach (JsonNode file in body.Get("locs").Items())
            result[Native(file.GetString("file")!)] = [.. file["locs"].Items().Select(span =>
                new TextEdit(ReadSpan(span), span.GetString("prefixText") + newName + span.GetString("suffixText")))];
        return result;
    }

    public async Task<IReadOnlyList<CodeSymbol>> SymbolsAsync(string path, CancellationToken cancellation)
    {
        List<CodeSymbol> result = [];
        Add((await RequestAsync("navtree", new JsonObject { ["file"] = Normalize(path) }, cancellation)).Get("childItems"), 0);
        return result;

        void Add(JsonNode? items, int depth)
        {
            foreach (JsonNode item in items.Items())
            {
                if ((item["nameSpan"] ?? item["spans"].Items().FirstOrDefault()) is { } span)
                    result.Add(new CodeSymbol(item.GetString("text") ?? "", item.GetString("kind") ?? "", SymbolKindOf(item.GetString("kind")), ReadSpan(span), depth));
                Add(item["childItems"], depth + 1);
            }
        }
    }

    public void Dispose()
    {
        closed = true;
        ChildProcess.Stop(process);
        FailPending();
    }

    private void AskForProblems()
    {
        if (texts.IsEmpty)
            return;
        // Only the open files, 300 ms after the last change.
        Send("geterr", new JsonObject
        {
            ["delay"] = 300, ["files"] = new JsonArray(texts.Keys.Select(path => (JsonNode)Normalize(path)).ToArray())
        });
    }

    private int Send(string command, JsonObject arguments, TaskCompletionSource<JsonNode?>? completion = null)
    {
        lock (writing)
        {
            int id = ++sequence;
            if (completion is not null)
                pending[id] = completion;
            if (closed)
            {
                completion?.TrySetException(new JsonRpcException("The TypeScript server has ended."));
                return id;
            }
            try
            {
                Stream stream = process.StandardInput.BaseStream;
                stream.Write(Encoding.UTF8.GetBytes(new JsonObject
                {
                    ["seq"] = id, ["type"] = "request", ["command"] = command, ["arguments"] = arguments
                }.ToJsonString() + "\n"));
                stream.Flush();
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException or InvalidOperationException)
            {
                completion?.TrySetException(exception);
            }
            return id;
        }
    }

    private async Task<JsonNode?> RequestAsync(string command, JsonObject arguments, CancellationToken cancellation)
    {
        TaskCompletionSource<JsonNode?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int id = Send(command, arguments, completion);
        try
        {
            return await completion.Task.WaitAsync(cancellation);
        }
        finally
        {
            pending.TryRemove(id, out _);
        }
    }

    private readonly Dictionary<string, Dictionary<string, IReadOnlyList<Problem>>> problems = new(StringComparer.OrdinalIgnoreCase);

    private async Task ReadLoopAsync()
    {
        try
        {
            BufferedStream stream = new(process.StandardOutput.BaseStream, 1 << 16);
            while (await MessageFraming.ReadAsync(stream, CancellationToken.None) is { } message)
            {
                if (message.GetString("type") == "response" && message["request_seq"].AsInt() is { } id && pending.TryRemove(id, out var completion))
                {
                    if (message["success"].AsBool() == false && message.GetString("message") is { } error && !error.StartsWith("No content"))
                        completion.TrySetException(new JsonRpcException(error));
                    else
                        completion.TrySetResult(message["body"]?.DeepClone());
                }
                else if (message.GetString("event") is "semanticDiag" or "syntaxDiag" or "suggestionDiag")
                    ReceiveProblems(message.GetString("event")!, message["body"]);
            }
        }
        catch (Exception exception)
        {
            if (!closed)
                log(exception.Message);
        }
        if (!closed)
        {
            closed = true;
            log("The TypeScript server has ended.");
            Exited?.Invoke();
        }
        FailPending();
    }

    private void ReceiveProblems(string kind, JsonNode? body)
    {
        string path = Native(body.GetString("file") ?? "");
        if (!texts.ContainsKey(path))
            return;
        if (!problems.TryGetValue(path, out var kinds))
            problems[path] = kinds = [];
        // Suggestions are only shown as hints, such as unused variables.
        kinds[kind] = [.. body.Get("diagnostics").Items().Select(item => new Problem(ReadSpan(item), item.GetString("category") switch
        {
            "error" => ProblemSeverity.Error, "warning" => ProblemSeverity.Warning, _ => ProblemSeverity.Hint
        }, item.GetString("text") ?? "", "ts", item["code"].AsInt()?.ToString()))];
        ProblemsChanged?.Invoke(Name, path, [.. kinds.Values.SelectMany(list => list)]);
    }

    private void FailPending()
    {
        foreach (int id in pending.Keys)
        {
            if (pending.TryRemove(id, out var completion))
                completion.TrySetException(new JsonRpcException("The TypeScript server has ended."));
        }
    }

    private static string Normalize(string path) => path.Replace('\\', '/');
    private static string Native(string path) => path.Replace('/', Path.DirectorySeparatorChar);

    private static JsonObject At(string path, TextPosition position) =>
        new() { ["file"] = Normalize(path), ["line"] = position.Line + 1, ["offset"] = position.Character + 1 };

    private static TextRange ReadSpan(JsonNode? span) => new(ReadPosition(span.Get("start")), ReadPosition(span.Get("end")));
    private static TextPosition ReadPosition(JsonNode? node) => new((node.Get("line").AsInt() ?? 1) - 1, (node.Get("offset").AsInt() ?? 1) - 1);

    private static IReadOnlyList<CodeLocation> ReadLocations(JsonNode? items) =>
        [.. items.Items().Select(item => new CodeLocation(Native(item.GetString("file") ?? ""), ReadSpan(item)))];

    /// <summary>The end of a text. TypeScript also ends lines at the Unicode separators.</summary>
    private static TextPosition EndOf(string text)
    {
        int line = 0, start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] is '\n' or '\u2028' or '\u2029' || text[i] == '\r' && (i + 1 == text.Length || text[i + 1] != '\n'))
                (line, start) = (line + 1, i + 1);
        }
        return new TextPosition(line, text.Length - start);
    }

    private static int KindOf(string? kind) => kind switch
    {
        "method" or "construct" => 2, "function" or "local function" => 3, "property" or "getter" or "setter" => 10, "class" => 7,
        "interface" or "type" => 8, "module" or "external module name" => 9, "enum" => 13, "keyword" => 14, "const" => 21,
        "var" or "let" or "local var" or "parameter" => 6, _ => 1
    };

    private static int SymbolKindOf(string? kind) => kind switch
    {
        "module" => 2, "class" => 5, "method" => 6, "property" or "getter" or "setter" => 7, "constructor" => 9, "enum" => 10,
        "interface" or "type" => 11, "function" => 12, "const" => 14, _ => 13
    };
}

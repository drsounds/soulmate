using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Soulmate.Core;

/// <summary>How to start a language server that talks the language server protocol on its standard input and output.</summary>
public sealed record LanguageServerInfo(string Name, string Command, IReadOnlyList<string> Arguments, IReadOnlySet<string> Languages,
    JsonNode? InitializationOptions = null, IReadOnlyDictionary<string, string>? Environment = null);

public static class ChildProcess
{
    public static Process Start(string command, IEnumerable<string> arguments, string? directory, IReadOnlyDictionary<string, string>? environment,
        Action<string> onError)
    {
        ProcessStartInfo info = new(command)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            CreateNoWindow = true, StandardErrorEncoding = System.Text.Encoding.UTF8,
            WorkingDirectory = directory is not null && Directory.Exists(directory) ? directory : AppContext.BaseDirectory
        };
        foreach (string argument in arguments)
            info.ArgumentList.Add(argument);
        foreach ((string name, string value) in environment ?? new Dictionary<string, string>())
            info.Environment[name] = value;
        Process process = Process.Start(info) ?? throw new InvalidOperationException($"{command} could not be started.");
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
                onError(e.Data);
        };
        process.BeginErrorReadLine();
        return process;
    }

    public static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(true);
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // It has just ended.
        }
        process.Dispose();
    }
}

/// <summary>A client of one language server.</summary>
public sealed class LanguageServer : ILanguageClient, IDisposable
{
    private readonly LanguageServerInfo info;
    private readonly Process process;
    private readonly JsonRpcConnection connection;
    private readonly Func<string?, JsonNode?> getSettings;
    private readonly Dictionary<string, int> versions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Task ready;
    private JsonNode? capabilities;

    /// <param name="info">The server.</param>
    /// <param name="folders">The folders of the workspace.</param>
    /// <param name="getSettings">Gets a section of the settings.</param>
    /// <param name="log">Gets what the server reports.</param>
    public LanguageServer(LanguageServerInfo info, IReadOnlyList<WorkspaceFolder> folders, Func<string?, JsonNode?> getSettings, Action<string> log)
    {
        this.info = info;
        this.getSettings = getSettings;
        process = ChildProcess.Start(info.Command, info.Arguments, folders.FirstOrDefault()?.Path, info.Environment, log);
        connection = new JsonRpcConnection(process.StandardOutput.BaseStream, process.StandardInput.BaseStream, (method, parameters) =>
        {
            switch (method)
            {
                case "textDocument/publishDiagnostics":
                    if (Lsp.ToPath(parameters.GetString("uri")) is { } path)
                        ProblemsChanged?.Invoke(info.Name, path, Lsp.ReadProblems(parameters.Get("diagnostics")));
                    break;
                case "workspace/configuration":
                    return Task.FromResult<JsonNode?>(new JsonArray(parameters.Get("items").Items()
                        .Select(item => getSettings(item.GetString("section"))).ToArray()));
                case "workspace/workspaceFolders":
                    return Task.FromResult<JsonNode?>(FolderList(folders));
                case "window/logMessage" or "window/showMessage":
                    log(parameters.GetString("message") ?? "");
                    break;
                case "workspace/diagnostic/refresh":
                    string[] known;
                    lock (waiting)
                        known = [.. versions.Keys];
                    foreach (string document in known)
                        PullProblems(document, 0);
                    break;
                case "vscode/content":
                    throw new JsonRpcException("The schema is not available.");
            }
            return Task.FromResult<JsonNode?>(null);
        });
        connection.Closed += exception =>
        {
            log(exception is null ? "The server has ended." : $"The server has ended: {exception.Message}");
            Exited?.Invoke();
        };
        connection.Start();
        ready = InitializeAsync(folders);
        ready.ContinueWith(task => log($"The server did not start: {task.Exception!.InnerException!.Message}"), TaskContinuationOptions.OnlyOnFaulted);
    }

    public string Name => info.Name;
    /// <summary>Completes when the server is ready.</summary>
    public Task Ready => ready;
    public event Action? Exited;
    public event Action<string, string, IReadOnlyList<Problem>>? ProblemsChanged;

    public bool Handles(string languageId) => info.Languages.Contains(languageId);

    public LanguageFeatures GetFeatures(string languageId, string path)
    {
        // Until the server has answered, assume everything: the requests wait for it.
        if (!ready.IsCompletedSuccessfully)
            return ready.IsCompleted ? LanguageFeatures.None : (LanguageFeatures)127;
        LanguageFeatures result = LanguageFeatures.None;
        void Add(string name, LanguageFeatures feature)
        {
            if (capabilities.Get(name) is { } value && value.AsBool() != false)
                result |= feature;
        }
        Add("completionProvider", LanguageFeatures.Completion);
        Add("hoverProvider", LanguageFeatures.Hover);
        Add("definitionProvider", LanguageFeatures.Definition);
        Add("referencesProvider", LanguageFeatures.References);
        Add("documentFormattingProvider", LanguageFeatures.Formatting);
        Add("renameProvider", LanguageFeatures.Rename);
        Add("documentSymbolProvider", LanguageFeatures.Symbols);
        return result;
    }

    public void Notify(string method, JsonNode parameters) => WhenReady(() => connection.Notify(method, parameters));

    public void UpdateSettings() => WhenReady(() =>
        connection.Notify("workspace/didChangeConfiguration", new JsonObject { ["settings"] = getSettings(null) }));

    public void Open(string path, string languageId, string text) => WhenReady(() =>
    {
        versions[path] = 1;
        connection.Notify("textDocument/didOpen", new JsonObject
        {
            ["textDocument"] = new JsonObject { ["uri"] = Lsp.ToUri(path), ["languageId"] = languageId, ["version"] = 1, ["text"] = text }
        });
        PullProblems(path, 0);
    });

    public void Change(string path, string text) => WhenReady(() =>
    {
        if (!versions.ContainsKey(path))
            return;
        connection.Notify("textDocument/didChange", new JsonObject
        {
            ["textDocument"] = new JsonObject { ["uri"] = Lsp.ToUri(path), ["version"] = ++versions[path] },
            ["contentChanges"] = new JsonArray(new JsonObject { ["text"] = text })
        });
        PullProblems(path, 300);
    });

    public void Save(string path) => WhenReady(() => connection.Notify("textDocument/didSave", new JsonObject
    {
        ["textDocument"] = new JsonObject { ["uri"] = Lsp.ToUri(path) }
    }));

    public void Close(string path) => WhenReady(() =>
    {
        if (versions.Remove(path))
            connection.Notify("textDocument/didClose", new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = Lsp.ToUri(path) } });
    });

    public async Task<IReadOnlyList<CompletionEntry>> CompleteAsync(string path, TextPosition position, char? trigger, CancellationToken cancellation)
    {
        JsonObject parameters = Lsp.At(path, position);
        bool isTrigger = trigger is { } character && ready.IsCompletedSuccessfully
            && capabilities.Get("completionProvider").Get("triggerCharacters").Strings().Contains(character.ToString());
        parameters["context"] = isTrigger
            ? new JsonObject { ["triggerKind"] = 2, ["triggerCharacter"] = trigger.ToString() } : new JsonObject { ["triggerKind"] = 1 };
        return Lsp.ReadCompletions(await RequestAsync("textDocument/completion", parameters, cancellation));
    }

    public async Task<string?> HoverAsync(string path, TextPosition position, CancellationToken cancellation) =>
        Lsp.ReadHover(await RequestAsync("textDocument/hover", Lsp.At(path, position), cancellation));

    public async Task<IReadOnlyList<CodeLocation>> DefinitionAsync(string path, TextPosition position, CancellationToken cancellation) =>
        Lsp.ReadLocations(await RequestAsync("textDocument/definition", Lsp.At(path, position), cancellation));

    public async Task<IReadOnlyList<CodeLocation>> ReferencesAsync(string path, TextPosition position, CancellationToken cancellation)
    {
        JsonObject parameters = Lsp.At(path, position);
        parameters["context"] = new JsonObject { ["includeDeclaration"] = true };
        return Lsp.ReadLocations(await RequestAsync("textDocument/references", parameters, cancellation));
    }

    public async Task<IReadOnlyList<TextEdit>> FormatAsync(string path, int tabSize, bool insertSpaces, CancellationToken cancellation) =>
        Lsp.ReadEdits(await RequestAsync("textDocument/formatting", new JsonObject
        {
            ["textDocument"] = new JsonObject { ["uri"] = Lsp.ToUri(path) },
            ["options"] = new JsonObject { ["tabSize"] = tabSize, ["insertSpaces"] = insertSpaces }
        }, cancellation));

    public async Task<IReadOnlyDictionary<string, IReadOnlyList<TextEdit>>> RenameAsync(string path, TextPosition position, string newName, CancellationToken cancellation)
    {
        JsonObject parameters = Lsp.At(path, position);
        parameters["newName"] = newName;
        return Lsp.ReadWorkspaceEdit(await RequestAsync("textDocument/rename", parameters, cancellation));
    }

    public async Task<IReadOnlyList<CodeSymbol>> SymbolsAsync(string path, CancellationToken cancellation) =>
        Lsp.ReadSymbols(await RequestAsync("textDocument/documentSymbol",
            new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = Lsp.ToUri(path) } }, cancellation));

    public void Dispose()
    {
        connection.Notify("exit", null);
        connection.Dispose();
        ChildProcess.Stop(process);
    }

    private async Task<JsonNode?> RequestAsync(string method, JsonNode parameters, CancellationToken cancellation)
    {
        await ready.WaitAsync(cancellation);
        return await connection.RequestAsync(method, parameters, cancellation);
    }

    /// <summary>Asks for the problems of a document. Newer servers do not send them by themselves.</summary>
    private async void PullProblems(string path, int delay)
    {
        if (capabilities.Get("diagnosticProvider") is not JsonObject)
            return;
        try
        {
            int version;
            lock (waiting)
                version = versions.GetValueOrDefault(path);
            await Task.Delay(delay).ConfigureAwait(false);
            lock (waiting)
            {
                // A later change asks again.
                if (version == 0 || versions.GetValueOrDefault(path) != version)
                    return;
            }
            JsonNode? report = await connection.RequestAsync("textDocument/diagnostic",
                new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = Lsp.ToUri(path) } }).ConfigureAwait(false);
            lock (waiting)
            {
                if (versions.GetValueOrDefault(path) != version)
                    return;
            }
            if (report.GetString("kind") != "unchanged")
                ProblemsChanged?.Invoke(info.Name, path, Lsp.ReadProblems(report.Get("items")));
        }
        catch (JsonRpcException)
        {
            // The server has ended, or the document has changed meanwhile.
        }
    }

    private readonly List<Action> waiting = [];
    private bool started;

    private void WhenReady(Action action)
    {
        lock (waiting)
        {
            if (!started)
            {
                waiting.Add(action);
                return;
            }
            action();
        }
    }

    private async Task InitializeAsync(IReadOnlyList<WorkspaceFolder> folders)
    {
        JsonNode? result = await connection.RequestAsync("initialize", new JsonObject
        {
            ["processId"] = Environment.ProcessId,
            ["clientInfo"] = new JsonObject { ["name"] = "Soulmate" },
            ["rootUri"] = folders.Count > 0 ? Lsp.ToUri(folders[0].Path) : null,
            ["workspaceFolders"] = FolderList(folders),
            ["initializationOptions"] = info.InitializationOptions?.DeepClone(),
            ["capabilities"] = Jsonc.Parse("""
                {
                    "workspace": { "configuration": true, "workspaceFolders": true, "applyEdit": false,
                        "didChangeConfiguration": { "dynamicRegistration": false } },
                    "textDocument": {
                        "synchronization": { "didSave": true },
                        "completion": { "completionItem": { "snippetSupport": true, "documentationFormat": ["plaintext"] }, "contextSupport": true },
                        "hover": { "contentFormat": ["plaintext", "markdown"] },
                        "definition": { "linkSupport": true },
                        "documentSymbol": { "hierarchicalDocumentSymbolSupport": true },
                        "publishDiagnostics": {}, "diagnostic": {}, "formatting": {}, "rename": {}, "references": {}
                    }
                }
                """)
        });
        capabilities = result.Get("capabilities");
        connection.Notify("initialized", new JsonObject());
        connection.Notify("workspace/didChangeConfiguration", new JsonObject { ["settings"] = getSettings(null) });
        lock (waiting)
        {
            started = true;
            foreach (Action action in waiting)
                action();
            waiting.Clear();
        }
    }

    private static JsonArray FolderList(IReadOnlyList<WorkspaceFolder> folders) => new(folders
        .Select(folder => (JsonNode)new JsonObject { ["uri"] = Lsp.ToUri(folder.Path), ["name"] = folder.Name }).ToArray());
}

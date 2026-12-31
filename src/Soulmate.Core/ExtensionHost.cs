using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Soulmate.Core;

public sealed class ExtensionHostOptions
{
    public required string DenoPath { get; init; }
    /// <summary>The path of host.mjs.</summary>
    public required string ScriptPath { get; init; }
    public required string StorageDirectory { get; init; }
    public required Workspace Workspace { get; init; }
    public required SettingsService Settings { get; init; }
    public required IReadOnlyList<ExtensionInfo> Extensions { get; init; }
    /// <summary>What Deno lets the extensions do, such as --allow-read.</summary>
    public IReadOnlyList<string> Permissions { get; init; } = ["--allow-all"];
    public bool IsDark { get; init; }
}

/// <summary>Runs extensions in Deno. What they know about languages is available like that of a language server.</summary>
public sealed class ExtensionHost : ILanguageClient, IDisposable
{
    private sealed record Provider(string Kind, JsonArray Selector, string Triggers);

    private readonly ExtensionHostOptions options;
    private readonly Process process;
    private readonly JsonRpcConnection connection;
    private readonly ConcurrentDictionary<int, Provider> providers = new();
    private readonly ConcurrentDictionary<string, byte> commands = new(StringComparer.Ordinal);
    private readonly HashSet<string> open = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<string, JsonNode?, Task<JsonNode?>> application;

    /// <param name="options">The workspace and the extensions.</param>
    /// <param name="application">Answers what extensions ask of the application, such as showMessage.</param>
    public ExtensionHost(ExtensionHostOptions options, Func<string, JsonNode?, Task<JsonNode?>> application)
    {
        this.options = options;
        this.application = application;
        string directory = Path.GetDirectoryName(options.ScriptPath)!;
        List<string> arguments = ["run", .. options.Permissions, "--no-prompt", "--no-lock", "--no-config", "--node-modules-dir=manual", "--unstable-detect-cjs", "--unstable-sloppy-imports",
            $"--import-map={Path.Combine(directory, "import_map.json")}", options.ScriptPath];
        process = ChildProcess.Start(options.DenoPath, arguments, options.Workspace.Folders.FirstOrDefault()?.Path,
            new Dictionary<string, string> { ["DENO_NO_UPDATE_CHECK"] = "1", ["NO_COLOR"] = "1" }, line => Log?.Invoke("error", line));
        connection = new JsonRpcConnection(process.StandardOutput.BaseStream, process.StandardInput.BaseStream, HandleAsync);
        connection.Closed += exception => Exited?.Invoke(exception);
    }

    public string Name => "Extensions";
    public int ProcessId => process.Id;
    /// <summary>The commands that running extensions have registered.</summary>
    public IEnumerable<string> Commands => commands.Keys;

    public event Action<string, string>? Log;
    public event Action<Exception?>? Exited;
    public event Action<string, string, IReadOnlyList<Problem>>? ProblemsChanged;
    public event Action<int, string>? TreeViewRegistered;
    public event Action<int>? TreeViewUnregistered;
    public event Action<int>? TreeViewChanged;

    public async Task StartAsync()
    {
        connection.Start();
        Workspace workspace = options.Workspace;
        string identity = workspace.FilePath ?? workspace.Folders.FirstOrDefault()?.Path ?? "empty";
        JsonArray extensions = [];
        JsonObject defaults = new();
        foreach (ExtensionInfo extension in options.Extensions)
        {
            extensions.Add(new JsonObject
            {
                ["id"] = extension.Id, ["path"] = extension.Directory, ["main"] = extension.Main, ["manifest"] = extension.Manifest.DeepClone()
            });
        }
        foreach ((string name, JsonNode? value) in ConfigurationDefaults(options.Extensions))
            defaults[name] = value?.DeepClone();
        await connection.RequestAsync("initialize", new JsonObject
        {
            ["folders"] = Folders(workspace), ["workspaceName"] = workspace.Name, ["workspaceFile"] = workspace.FilePath,
            ["workspaceKey"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity.ToLowerInvariant())))[..16],
            ["settings"] = options.Settings.GetAll(), ["defaults"] = defaults, ["storage"] = options.StorageDirectory,
            ["appRoot"] = AppContext.BaseDirectory, ["dark"] = options.IsDark, ["extensions"] = extensions
        });
    }

    /// <summary>The default values in contributes.configuration.</summary>
    public static JsonObject ConfigurationDefaults(IEnumerable<ExtensionInfo> extensions)
    {
        JsonObject result = new();
        foreach (ExtensionInfo extension in extensions)
        {
            JsonNode? configuration = extension.Contributes.Get("configuration");
            foreach (JsonNode section in configuration is JsonArray array ? array.OfType<JsonNode>() : configuration is null ? [] : [configuration])
            {
                if (section["properties"] is not JsonObject properties)
                    continue;
                foreach ((string name, JsonNode? property) in properties)
                {
                    if (property is JsonObject schema)
                        result[name] = schema.ContainsKey("default") ? schema["default"]?.DeepClone() : (schema["type"].AsString() switch
                        {
                            "boolean" => false, "string" => "", "array" => new JsonArray(), "object" => new JsonObject(), "number" or "integer" => 0,
                            _ => null
                        });
                }
            }
            if (extension.Contributes.Get("configurationDefaults") is JsonObject defaults)
            {
                foreach ((string name, JsonNode? value) in defaults)
                    result[name] = value?.DeepClone();
            }
        }
        return result;
    }

    /// <summary>Starts the extensions that wait for an event, such as onStartupFinished.</summary>
    public Task ActivateAsync(string activationEvent) => connection.RequestAsync("activate", new JsonObject { ["event"] = activationEvent });

    public Task ActivateExtensionsAsync(IEnumerable<string> ids) => connection.RequestAsync("workspaceContains",
        new JsonObject { ["ids"] = new JsonArray(ids.Select(id => (JsonNode)id).ToArray()) });

    /// <summary>Runs a command, and starts the extension that contributes it if necessary.</summary>
    public Task<JsonNode?> ExecuteCommandAsync(string id, JsonArray? arguments = null) =>
        connection.RequestAsync("executeCommand", new JsonObject { ["id"] = id, ["args"] = arguments?.DeepClone() ?? new JsonArray() });

    public async Task<JsonArray> GetTreeChildrenAsync(int id, string? element = null)
    {
        return await connection.RequestAsync("treeChildren", new JsonObject { ["id"] = id, ["element"] = element }) as JsonArray ?? [];
    }

    public void SetTreeViewVisibility(int id, bool visible) =>
        connection.Notify("treeViewVisibility", new JsonObject { ["id"] = id, ["visible"] = visible });

    public void SetTreeViewSelection(int id, string? element) =>
        connection.Notify("treeViewSelection", new JsonObject { ["id"] = id, ["handle"] = element });

    public void SetActiveEditor(string? uri, TextPosition anchor, TextPosition caret, int tabSize, bool insertSpaces) =>
        connection.Notify("activeEditor", new JsonObject
        {
            ["uri"] = uri,
            ["selections"] = new JsonArray(new JsonObject { ["anchor"] = Lsp.Position(anchor), ["active"] = Lsp.Position(caret) }),
            ["options"] = new JsonObject { ["tabSize"] = tabSize, ["insertSpaces"] = insertSpaces }
        });

    public void UpdateSettings() => connection.Notify("settings", new JsonObject { ["settings"] = options.Settings.GetAll() });
    public void UpdateTheme(bool dark) => connection.Notify("theme", new JsonObject { ["dark"] = dark });
    public void UpdateFolders() => connection.Notify("folders", new JsonObject { ["folders"] = Folders(options.Workspace) });

    /// <param name="path">The file.</param>
    /// <param name="type">created, changed, or deleted.</param>
    public void NotifyFile(string path, string type) =>
        connection.Notify("file", new JsonObject { ["uri"] = Lsp.ToUri(path), ["type"] = type });

    public bool Handles(string languageId) => true;

    public LanguageFeatures GetFeatures(string languageId, string path)
    {
        LanguageFeatures result = LanguageFeatures.None;
        foreach (Provider provider in providers.Values)
        {
            if (!provider.Selector.OfType<JsonNode>().Any(selector => Matches(selector, languageId, path)))
                continue;
            result |= provider.Kind switch
            {
                "completion" => LanguageFeatures.Completion, "hover" => LanguageFeatures.Hover, "definition" => LanguageFeatures.Definition,
                "references" => LanguageFeatures.References, "formatting" => LanguageFeatures.Formatting, "rename" => LanguageFeatures.Rename,
                "symbols" => LanguageFeatures.Symbols, _ => LanguageFeatures.None
            };
        }
        return result;
    }

    public bool IsTrigger(char character) => providers.Values.Any(provider => provider.Triggers.Contains(character));

    public void Open(string path, string languageId, string text)
    {
        if (open.Add(path))
            connection.Notify("open", new JsonObject { ["uri"] = ToUri(path), ["languageId"] = languageId, ["text"] = text });
    }

    public void Change(string path, string text)
    {
        if (open.Contains(path))
            connection.Notify("change", new JsonObject { ["uri"] = ToUri(path), ["text"] = text });
    }

    public void Save(string path) => connection.Notify("saved", new JsonObject { ["uri"] = ToUri(path) });

    public void Close(string path)
    {
        if (open.Remove(path))
            connection.Notify("close", new JsonObject { ["uri"] = ToUri(path) });
    }

    public async Task<IReadOnlyList<CompletionEntry>> CompleteAsync(string path, TextPosition position, char? trigger, CancellationToken cancellation) =>
        Lsp.ReadCompletions(await ProvideAsync("completion", path, position, cancellation, ("trigger", trigger?.ToString())));

    public async Task<string?> HoverAsync(string path, TextPosition position, CancellationToken cancellation) =>
        Lsp.ReadHover(await ProvideAsync("hover", path, position, cancellation));

    public async Task<IReadOnlyList<CodeLocation>> DefinitionAsync(string path, TextPosition position, CancellationToken cancellation) =>
        Lsp.ReadLocations(await ProvideAsync("definition", path, position, cancellation));

    public async Task<IReadOnlyList<CodeLocation>> ReferencesAsync(string path, TextPosition position, CancellationToken cancellation) =>
        Lsp.ReadLocations(await ProvideAsync("references", path, position, cancellation));

    public async Task<IReadOnlyList<TextEdit>> FormatAsync(string path, int tabSize, bool insertSpaces, CancellationToken cancellation) =>
        Lsp.ReadEdits(await ProvideAsync("formatting", path, null, cancellation,
            ("options", new JsonObject { ["tabSize"] = tabSize, ["insertSpaces"] = insertSpaces })));

    public async Task<IReadOnlyDictionary<string, IReadOnlyList<TextEdit>>> RenameAsync(string path, TextPosition position, string newName, CancellationToken cancellation) =>
        Lsp.ReadWorkspaceEdit(await ProvideAsync("rename", path, position, cancellation, ("newName", newName)));

    public async Task<IReadOnlyList<CodeSymbol>> SymbolsAsync(string path, CancellationToken cancellation) =>
        Lsp.ReadSymbols(await ProvideAsync("symbols", path, null, cancellation));

    /// <summary>Lets the extensions end properly, but not for long.</summary>
    public async Task StopAsync()
    {
        try
        {
            await connection.RequestAsync("deactivate", null).WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception exception) when (exception is TimeoutException or JsonRpcException)
        {
            // It is stopped anyway.
        }
        Dispose();
    }

    public void Dispose()
    {
        connection.Dispose();
        ChildProcess.Stop(process);
    }

    /// <summary>New documents have no file. Their address is that of VS Code: untitled:Untitled-1.</summary>
    public static string ToUri(string path) => Path.IsPathRooted(path) ? Lsp.ToUri(path) : "untitled:" + Uri.EscapeDataString(path);
    public static string FromUri(string uri) => Lsp.ToPath(uri)
        ?? (uri.StartsWith("untitled:", StringComparison.Ordinal) ? Uri.UnescapeDataString(uri["untitled:".Length..]) : uri);

    private Task<JsonNode?> ProvideAsync(string kind, string path, TextPosition? position, CancellationToken cancellation,
        params (string Name, JsonNode? Value)[] more)
    {
        JsonObject parameters = new() { ["kind"] = kind, ["uri"] = ToUri(path), ["position"] = position is { } at ? Lsp.Position(at) : null };
        foreach ((string name, JsonNode? value) in more)
            parameters[name] = value;
        return connection.RequestAsync("provide", parameters, cancellation);
    }

    private async Task<JsonNode?> HandleAsync(string method, JsonNode? parameters)
    {
        switch (method)
        {
            case "log":
                Log?.Invoke(parameters.GetString("level") ?? "info", parameters.GetString("message") ?? "");
                return null;
            case "activationFailed":
                Log?.Invoke("error", $"{parameters.GetString("id")} could not be started: {parameters.GetString("message")}");
                return null;
            case "activated":
                Log?.Invoke("info", $"{parameters.GetString("id")} started in {parameters.Get("milliseconds").AsInt()} ms.");
                return null;
            case "registerCommand":
                commands[parameters.GetString("id")!] = 0;
                return null;
            case "unregisterCommand":
                commands.TryRemove(parameters.GetString("id")!, out _);
                return null;
            case "registerProvider":
                providers[parameters.Get("id").AsInt() ?? 0] = new Provider(parameters.GetString("kind")!,
                    (JsonArray)parameters.Get("selector")!.DeepClone(), string.Concat(parameters.Get("triggers").Strings()));
                return null;
            case "unregisterProvider":
                providers.TryRemove(parameters.Get("id").AsInt() ?? 0, out _);
                return null;
            case "registerTreeView":
                TreeViewRegistered?.Invoke(parameters.Get("id").AsInt() ?? 0, parameters.GetString("viewId")!);
                return null;
            case "unregisterTreeView":
                TreeViewUnregistered?.Invoke(parameters.Get("id").AsInt() ?? 0);
                return null;
            case "refreshTreeView":
                TreeViewChanged?.Invoke(parameters.Get("id").AsInt() ?? 0);
                return null;
            case "diagnostics":
                ProblemsChanged?.Invoke("ext:" + parameters.GetString("owner"), FromUri(parameters.GetString("uri")!),
                    Lsp.ReadProblems(parameters.Get("items")));
                return null;
            default:
                return await application(method, parameters);
        }
    }

    private static bool Matches(JsonNode selector, string languageId, string path)
    {
        string? language = selector.GetString("language"), scheme = selector.GetString("scheme"), pattern = selector.GetString("pattern");
        return (language is null or "*" || language == languageId)
            && (scheme is null or "*" || scheme == (Path.IsPathRooted(path) ? "file" : "untitled"))
            && (pattern is null || Glob.IsMatch(pattern, path) || Glob.IsFileMatch(pattern, path));
    }

    private static JsonArray Folders(Workspace workspace) => new(workspace.Folders
        .Select(folder => (JsonNode)new JsonObject { ["path"] = folder.Path, ["name"] = folder.Name }).ToArray());
}

using System.Text.Json.Nodes;
using DrSounds.WFC;
using Soulmate.Core;

namespace Soulmate;

public sealed record ProblemEntry(string Path, string Owner, Problem Problem);

/// <summary>
/// The state of the application without its windows: the workspace, the settings, the theme, and everything that knows languages.
/// Its events are raised on the thread of the user interface.
/// </summary>
public sealed class Ide : IDisposable
{
    private readonly SynchronizationContext context;
    private readonly List<ILanguageClient> clients = [];
    private readonly Dictionary<string, int> failures = [];
    private readonly HashSet<string> starting = [];
    private int generation;
    private readonly Dictionary<(string Owner, string Path), IReadOnlyList<Problem>> problems = [];
    private readonly List<EditorDocument> documents = [];
    private readonly string? builtInExtensions;
    private Func<string, JsonNode?, Task<JsonNode?>> extensionRequests = (_, _) => Task.FromResult<JsonNode?>(null);
    private bool disposed;

    public Ide(AppPaths paths)
    {
        context = SynchronizationContext.Current ?? throw new InvalidOperationException("The model needs the thread of the user interface.");
        Paths = paths;
        Settings = new SettingsService(paths.SettingsFile);
        Settings.Error += message => Write("Soulmate", message);
        Store = new ExtensionStore(paths.Extensions);
        Store.Error += message => Write("Extensions", message);
        Settings.Load(Workspace);
        builtInExtensions = AppPaths.FindBuiltInExtensions(Settings.GetString("soulmate.vscodium.path"));
        LoadExtensions();
        LoadTheme();
    }

    public AppPaths Paths { get; }
    public SettingsService Settings { get; }
    public ExtensionStore Store { get; }
    public LanguageRegistry Languages { get; } = new();
    public Workspace Workspace { get; private set; } = Workspace.Empty();
    public ColorTheme Theme { get; private set; } = null!;
    public ThemeInfo? ThemeInfo { get; private set; }
    public SyntaxHighlighter Highlighter { get; private set; } = null!;
    public ExtensionHost? Extensions { get; private set; }
    public IReadOnlyList<EditorDocument> Documents => documents;
    /// <summary>Whether the user has chosen a color theme, and not the look of Office.</summary>
    public bool HasColorTheme => Settings.GetString("workbench.colorTheme").Length > 0 && ThemeInfo is not null;

    public event Action? WorkspaceChanged;
    public event Action? SettingsChanged;
    public event Action? ThemeChanged;
    public event Action? ExtensionsChanged;
    public event Action<ExtensionHost>? ExtensionHostStarting;
    public event Action? ProblemsChanged;
    /// <summary>Another editor is active, or none.</summary>
    public event Action? ActiveChanged;
    /// <summary>The text of a document has changed.</summary>
    public event Action? DocumentChanged;
    /// <summary>A language server or the extensions have started.</summary>
    public event Action? ClientsChanged;
    /// <summary>A text for a channel of the Output pane. Null clears the channel.</summary>
    public event Action<string, string?>? Output;

    public void Write(string channel, string? text) => Post(() => Output?.Invoke(channel, text is null ? null : text.EndsWith('\n') ? text : text + "\n"));

    /// <summary>Writes a text that is not a whole line.</summary>
    public void WritePart(string channel, string text) => Post(() => Output?.Invoke(channel, text));

    public void Post(Action action) => context.Post(_ =>
    {
        if (!disposed)
            action();
    }, null);

    // --- Workspace -------------------------------------------------------------------------------

    public async Task OpenAsync(Workspace workspace)
    {
        Workspace = workspace;
        failures.Clear();
        problems.Clear();
        ApplySettings();
        WorkspaceChanged?.Invoke();
        ProblemsChanged?.Invoke();
        await RestartServicesAsync();
    }

    /// <summary>Reads all settings again after a file has changed.</summary>
    public void ApplySettings()
    {
        Settings.Load(Workspace);
        if (themeLoaded != ThemeKey())
            LoadTheme();
        foreach (LanguageServer server in clients.OfType<LanguageServer>())
            server.UpdateSettings();
        Extensions?.UpdateSettings();
        SettingsChanged?.Invoke();
    }

    /// <summary>Tells the services about folders that were added or removed.</summary>
    public async Task FoldersChangedAsync()
    {
        Settings.Load(Workspace);
        WorkspaceChanged?.Invoke();
        await RestartServicesAsync();
    }

    // --- Themes and extensions -------------------------------------------------------------------

    private string themeLoaded = "";
    private string ThemeKey() => Settings.GetString("workbench.colorTheme") + Settings.Get("workbench.colorCustomizations")?.ToJsonString()
        + Settings.Get("editor.tokenColorCustomizations")?.ToJsonString();

    private void LoadExtensions()
    {
        Store.Scan(builtInExtensions, Settings.GetBool("soulmate.useVSCodiumExtensions") ? [AppPaths.VSCodiumUserExtensions] : []);
        Languages.Load(Store.Extensions);
        Settings.ClearExtensionDefaults();
        Settings.AddDefaults(ExtensionHost.ConfigurationDefaults(Store.Extensions));
        if (builtInExtensions is null)
            Write("Soulmate", "The grammars, themes, and language servers of VSCodium were not found. Run build/get-vscodium.ps1, or set soulmate.vscodium.path.");
    }

    private void LoadTheme()
    {
        string wanted = Settings.GetString("workbench.colorTheme");
        ThemeInfo? Find(string name) => Languages.Themes.FirstOrDefault(theme => theme.Id == name || theme.Label == name);
        ThemeInfo = wanted.Length > 0 ? Find(wanted) : null;
        if (wanted.Length > 0 && ThemeInfo is null)
            Write("Soulmate", $"The color theme \"{wanted}\" is not installed.");
        ThemeInfo? used = ThemeInfo ?? Find("Default Light+") ?? Find("Light+") ?? Find("Default Light Modern") ?? Languages.Themes.FirstOrDefault(theme => !theme.IsDark);
        try
        {
            Theme = used is null ? new ColorTheme() : ColorTheme.Load(used, Settings.Get("workbench.colorCustomizations"), Settings.Get("editor.tokenColorCustomizations"));
            Highlighter = new SyntaxHighlighter(Languages, Theme);
        }
        catch (Exception exception)
        {
            // Themes come from strangers, and can be broken in any way.
            Write("Soulmate", $"The color theme could not be read: {exception.Message}");
            Theme = new ColorTheme();
            Highlighter = new SyntaxHighlighter(Languages, Theme);
        }
        themeLoaded = ThemeKey();
        Extensions?.UpdateTheme(Theme.IsDark);
        ThemeChanged?.Invoke();
    }

    public async Task ReloadExtensionsAsync()
    {
        LoadExtensions();
        Settings.Load(Workspace);
        // A theme can come from the extension that was just installed or removed.
        LoadTheme();
        SettingsChanged?.Invoke();
        ExtensionsChanged?.Invoke();
        await RestartServicesAsync();
    }

    public void SetExtensionRequestHandler(Func<string, JsonNode?, Task<JsonNode?>> handler) => extensionRequests = handler;

    /// <summary>Starts Deno again with the extensions of the user, and forgets the language servers, which start when they are needed.</summary>
    public async Task RestartServicesAsync()
    {
        ILanguageClient[] old = [.. clients];
        ExtensionHost? oldHost = Extensions;
        clients.Clear();
        starting.Clear();
        int current = ++generation;
        Extensions = null;
        foreach (ILanguageClient client in old.Where(client => client != oldHost))
            (client as IDisposable)?.Dispose();
        problems.Clear();
        ProblemsChanged?.Invoke();
        if (oldHost is not null)
            await oldHost.StopAsync();
        if (disposed || current != generation)
            return;
        foreach (EditorDocument document in documents)
            StartServers(document.Language.Id);
        await StartExtensionsAsync();
    }

    private async Task StartExtensionsAsync()
    {
        ExtensionInfo[] extensions = [.. Store.Extensions.Where(extension => !extension.DataOnly && extension.Main is not null)];
        if (extensions.Length == 0 || !Settings.GetBool("soulmate.extensionHost.enabled"))
            return;
        if (AppPaths.FindDeno(Settings.GetString("soulmate.deno.path")) is not { } deno)
        {
            Write("Extensions", "Extensions need Deno, which was not found. Set soulmate.deno.path, or install it from https://deno.com.");
            return;
        }
        ExtensionHost host;
        try
        {
            ExtensionHostOptions options = new()
            {
                DenoPath = deno, ScriptPath = Path.Combine(AppContext.BaseDirectory, "ExtensionHost", "host.mjs"), StorageDirectory = Paths.UserData,
                Workspace = Workspace, Settings = Settings, Extensions = extensions, IsDark = Theme.IsDark,
                Permissions = [.. Settings.Get("soulmate.extensionHost.permissions").Strings()]
            };
            int current = generation;
            host = await Task.Run(() => new ExtensionHost(options, RunOnUiThread));
            if (disposed || current != generation)
            {
                await host.StopAsync();
                return;
            }
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Write("Extensions", $"Deno could not be started: {exception.Message}");
            return;
        }
        host.Log += (level, message) => Write("Extensions", $"[{level}] {message}");
        host.ProblemsChanged += (owner, path, list) => Post(() => SetProblems(host, owner, path, list));
        host.Exited += _ => Post(() =>
        {
            if (Extensions != host)
                return;
            Extensions = null;
            clients.Remove(host);
            Write("Extensions", "The extension host has ended. Choose Extensions: Restart Extension Host to start it again.");
        });
        Extensions = host;
        ExtensionHostStarting?.Invoke(host);
        clients.Add(host);
        try
        {
            await host.StartAsync();
            foreach (EditorDocument document in documents)
                host.Open(document.Key, document.Language.Id, document.CurrentText);
            Active?.NotifySelection();
            string[] contained = await Task.Run(() => FindWorkspaceContains(extensions));
            if (contained.Length > 0)
                await host.ActivateExtensionsAsync(contained);
            await host.ActivateAsync("onStartupFinished");
            ClientsChanged?.Invoke();
        }
        catch (JsonRpcException exception)
        {
            Write("Extensions", exception.Message);
        }
    }

    private string[] FindWorkspaceContains(ExtensionInfo[] extensions)
    {
        (string Id, string Pattern)[] patterns = [.. extensions.SelectMany(extension => extension.ActivationEvents
            .Where(item => item.StartsWith("workspaceContains:")).Select(item => (extension.Id, item["workspaceContains:".Length..])))];
        if (patterns.Length == 0)
            return [];
        HashSet<string> found = [];
        foreach (string path in FileIndex.Enumerate(Workspace, Settings).Take(20000))
        {
            string relative = Path.GetRelativePath(Workspace.GetFolder(path)?.Path ?? path, path);
            foreach ((string id, string pattern) in patterns)
            {
                if (!found.Contains(id) && Glob.IsMatch(pattern, relative))
                    found.Add(id);
            }
        }
        return [.. found];
    }

    private Task<JsonNode?> RunOnUiThread(string method, JsonNode? parameters)
    {
        TaskCompletionSource<JsonNode?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        context.Post(async _ =>
        {
            try
            {
                if (disposed)
                    throw new JsonRpcException("The application is closing.");
                completion.SetResult(await extensionRequests(method, parameters));
            }
            catch (Exception exception)
            {
                completion.SetException(exception);
            }
        }, null);
        return completion.Task;
    }

    // --- Documents and languages -----------------------------------------------------------------

    /// <summary>The view that has the documents of extensions as window.activeTextEditor.</summary>
    public EditorView? Active
    {
        get;
        set
        {
            field = value;
            ActiveChanged?.Invoke();
        }
    }

    public void Add(EditorDocument document)
    {
        documents.Add(document);
        Announce(document);
    }

    /// <summary>Tells the clients about a document that is new, or that has another name or language now.</summary>
    public void Announce(EditorDocument document)
    {
        StartServers(document.Language.Id);
        foreach (ILanguageClient client in ClientsFor(document))
            client.Open(document.Key, document.Language.Id, document.CurrentText);
        DocumentChanged?.Invoke();
    }

    public void Remove(EditorDocument document, string? oldKey = null, string? oldLanguage = null)
    {
        string key = oldKey ?? document.Key;
        foreach (ILanguageClient client in clients)
        {
            if (client is Core.ExtensionHost || client.Handles(oldLanguage ?? document.Language.Id) && Path.IsPathRooted(key))
                client.Close(key);
        }
        if (oldKey is null)
            documents.Remove(document);
        // Servers only know the problems of open files, and those of tasks stay.
        foreach (var entry in problems.Keys.Where(entry => Workspace.PathEquals(entry.Path, key) && !entry.Owner.StartsWith("task:") && !entry.Owner.StartsWith("ext:")).ToArray())
            problems.Remove(entry);
        ProblemsChanged?.Invoke();
    }

    public void Changed(EditorDocument document)
    {
        string text = document.CurrentText;
        foreach (ILanguageClient client in ClientsFor(document))
            client.Change(document.Key, text);
        DocumentChanged?.Invoke();
    }

    public void Saved(EditorDocument document)
    {
        foreach (ILanguageClient client in ClientsFor(document))
            client.Save(document.Key);
    }

    /// <summary>The clients that have a feature for a document. Extensions come first, because the user has chosen them.</summary>
    public IReadOnlyList<ILanguageClient> ClientsFor(EditorDocument document, LanguageFeatures feature = LanguageFeatures.None) =>
        [.. clients.Where(client => client is Core.ExtensionHost || client.Handles(document.Language.Id) && Path.IsPathRooted(document.Key))
            .Where(client => feature == LanguageFeatures.None || client.GetFeatures(document.Language.Id, document.Key).HasFlag(feature))
            .OrderBy(client => client is not Core.ExtensionHost)];

    /// <summary>Asks one client after the other until one has an answer. Errors are only logged.</summary>
    public async Task<T?> AskAsync<T>(EditorDocument document, LanguageFeatures feature, Func<ILanguageClient, Task<T>> ask, Func<T, bool> hasAnswer)
    {
        foreach (ILanguageClient client in ClientsFor(document, feature))
        {
            try
            {
                T answer = await ask(client);
                if (answer is not null && hasAnswer(answer))
                    return answer;
            }
            catch (JsonRpcException exception)
            {
                Write("Languages", $"{client.Name}: {exception.Message}");
            }
        }
        return default;
    }

    private void StartServers(string languageId)
    {
        string? deno = AppPaths.FindDeno(Settings.GetString("soulmate.deno.path"));
        List<(string Name, Func<ILanguageClient> Create)> candidates = [];
        foreach (LanguageServerInfo info in LanguageServers.ReadConfigured(Settings.Get("soulmate.languageServers")))
        {
            if (info.Languages.Contains(languageId))
                candidates.Add((info.Name, () => new LanguageServer(info, Workspace.Folders, section => Settings.GetSection(section), text => Write("Languages", $"{info.Name}: {text}"))));
        }
        // A server that the user has configured replaces the built-in one.
        if (candidates.Count == 0 && deno is not null && builtInExtensions is not null)
        {
            foreach (LanguageServerInfo info in LanguageServers.FindBuiltIn(builtInExtensions, deno).Where(info => info.Languages.Contains(languageId)))
                candidates.Add((info.Name, () => new LanguageServer(info, Workspace.Folders, section => Settings.GetSection(section), text => Write("Languages", $"{info.Name}: {text}"))));
            if (languageId is "typescript" or "typescriptreact" or "javascript" or "javascriptreact" && LanguageServers.FindTypeScript(builtInExtensions) is { } script)
                candidates.Add(("TypeScript", () => new TypeScriptServer(deno, script, Workspace.Folders.FirstOrDefault()?.Path, text => Write("Languages", $"TypeScript: {text}"))));
        }
        foreach ((string name, Func<ILanguageClient> create) in candidates)
        {
            // A server that ends again and again is left alone.
            if (failures.GetValueOrDefault(name) >= 3 || !starting.Add(name))
                continue;
            // Windows checks a program before its first start, which can take seconds.
            int current = generation;
            _ = Task.Run(() =>
            {
                try
                {
                    Start(name, create(), current);
                }
                catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    Post(() => failures[name] = 3);
                    Write("Languages", $"{name} could not be started: {exception.Message}");
                }
            });
        }
    }

    private void Start(string name, ILanguageClient client, int startedIn)
    {
        // The documents may have changed, or the services may have started again, while the program was starting.
        context.Post(_ =>
        {
            if (disposed || startedIn != generation)
            {
                (client as IDisposable)?.Dispose();
                return;
            }
            clients.Add(client);
            foreach (EditorDocument document in documents.Where(document => client.Handles(document.Language.Id) && Path.IsPathRooted(document.Key)))
                client.Open(document.Key, document.Language.Id, document.CurrentText);
            ClientsChanged?.Invoke();
        }, null);
        client.ProblemsChanged += (owner, path, list) => Post(() => SetProblems(client, owner, path, list));
        void Ended() => Post(() =>
        {
            if (!clients.Remove(client))
                return;
            (client as IDisposable)?.Dispose();
            starting.Remove(name);
            failures[name] = failures.GetValueOrDefault(name) + 1;
            foreach (EditorDocument document in documents.Where(document => client.Handles(document.Language.Id)).ToArray())
                Announce(document);
        });
        if (client is LanguageServer server)
            server.Exited += Ended;
        else if (client is TypeScriptServer typeScript)
            typeScript.Exited += Ended;
    }

    // --- Problems --------------------------------------------------------------------------------

    public IEnumerable<ProblemEntry> Problems => problems.SelectMany(entry => entry.Value.Select(problem => new ProblemEntry(entry.Key.Path, entry.Key.Owner, problem)));

    public IEnumerable<Problem> GetProblems(string path) =>
        problems.Where(entry => Workspace.PathEquals(entry.Key.Path, path)).SelectMany(entry => entry.Value);

    private void SetProblems(ILanguageClient client, string owner, string path, IReadOnlyList<Problem> list)
    {
        if (clients.Contains(client))
            SetProblems(owner, path, list);
    }

    public void SetProblems(string owner, string path, IReadOnlyList<Problem> list)
    {
        if (list.Count > 0)
            problems[(owner, path)] = list;
        else if (!problems.Remove((owner, path)))
            return;
        ProblemsChanged?.Invoke();
    }

    public void ClearProblems(string owner)
    {
        foreach (var entry in problems.Keys.Where(entry => entry.Owner == owner).ToArray())
            problems.Remove(entry);
        ProblemsChanged?.Invoke();
    }

    public void Dispose()
    {
        disposed = true;
        foreach (ILanguageClient client in clients)
            (client as IDisposable)?.Dispose();
        clients.Clear();
        Extensions = null;
    }
}

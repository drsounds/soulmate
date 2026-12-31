using System.Text.Json;
using System.Text.Json.Nodes;

namespace Soulmate.Core;

public enum SettingsTarget { User, Workspace, Folder }

/// <summary>
/// The settings of VS Code, from the weakest to the strongest: defaults, extensions, the user, the workspace file, and
/// .vscode/settings.json of the folder. Sections such as "[python]" override the others for a language.
/// </summary>
public sealed class SettingsService(string userFile)
{
    /// <summary>
    /// Settings that start programs or loosen the sandbox. As with workspace trust in VS Code, a folder that somebody else made
    /// must not be able to set them.
    /// </summary>
    private static readonly HashSet<string> UserOnly = new(StringComparer.Ordinal)
    {
        "soulmate.languageServers", "soulmate.extensionHost.permissions", "soulmate.deno.path", "soulmate.registry",
        "soulmate.nuget.source", "update.mode",
        "soulmate.vscodium.path"
    };

    private static readonly JsonObject Defaults = Jsonc.ParseObject("""
        {
            "editor.fontFamily": "Consolas, 'Courier New', monospace",
            "editor.fontSize": 14,
            "editor.tabSize": 4,
            "editor.insertSpaces": true,
            "editor.detectIndentation": true,
            "editor.wordWrap": "off",
            "editor.lineNumbers": "on",
            "editor.renderWhitespace": "selection",
            "editor.renderLineHighlight": "line",
            "editor.rulers": [],
            "editor.folding": true,
            "editor.guides.indentation": true,
            "editor.autoClosingBrackets": "languageDefined",
            "editor.autoIndent": "full",
            "editor.formatOnSave": false,
            "editor.quickSuggestions": true,
            "editor.hover.enabled": true,
            "files.eol": "auto",
            "files.encoding": "utf8",
            "files.insertFinalNewline": false,
            "files.trimTrailingWhitespace": false,
            "files.autoSave": "off",
            "files.associations": {},
            "files.exclude": { "**/.git": true, "**/.svn": true, "**/.hg": true, "**/.DS_Store": true, "**/Thumbs.db": true },
            "search.exclude": { "**/node_modules": true, "**/bower_components": true, "**/*.code-search": true },
            "workbench.colorTheme": "",
            "workbench.sideBar.location": "left",
            "workbench.colorCustomizations": {},
            "editor.tokenColorCustomizations": {},
            "soulmate.officeTheme": "Office 2003 Blue",
            "soulmate.themedFrame": true,
            "soulmate.tintToolbars": true,
            "soulmate.themedDialogs": false,
            "update.mode": "default",
            "soulmate.registry": "https://open-vsx.org",
            "soulmate.nuget.source": "https://api.nuget.org/v3/index.json",
            "soulmate.useVSCodiumExtensions": true,
            "soulmate.extensionHost.enabled": true,
            "soulmate.extensionHost.permissions": ["--allow-all"],
            "soulmate.languageServers": {}
        }
        """);

    /// <summary>A copy of the default values of the application.</summary>
    public static JsonObject DefaultValues => (JsonObject)Defaults.DeepClone();

    /// <summary>Whether only the user can set this, and not a folder or a workspace.</summary>
    public static bool IsUserOnly(string name) => UserOnly.Contains(name);

    private readonly List<JsonObject> extensionDefaults = [];
    private readonly Dictionary<string, JsonObject> folders = new(StringComparer.OrdinalIgnoreCase);
    private JsonObject user = new();
    private Workspace workspace = Workspace.Empty();

    public string UserFile => userFile;
    public event EventHandler? Changed;
    public event Action<string>? Error;

    /// <summary>Adds the default values that an extension contributes.</summary>
    public void AddDefaults(JsonObject defaults) => extensionDefaults.Add(defaults);

    public void ClearExtensionDefaults() => extensionDefaults.Clear();

    public void Load(Workspace value)
    {
        workspace = value;
        user = Jsonc.TryReadObject(userFile, message => Error?.Invoke(message)) ?? new JsonObject();
        folders.Clear();
        foreach (WorkspaceFolder folder in value.Folders)
        {
            if (Jsonc.TryReadObject(Path.Combine(folder.VSCodeDirectory, "settings.json"), message => Error?.Invoke(message)) is { } settings)
                folders[folder.Path] = settings;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Gets a setting for a file and its language. Objects are merged, as in VS Code.</summary>
    public JsonNode? Get(string name, string? filePath = null, string? languageId = null)
    {
        JsonNode? result = null;
        foreach (JsonObject layer in Layers(name, filePath))
            Apply(Find(layer, name));
        if (languageId is not null)
        {
            foreach (JsonObject layer in Layers(name, filePath))
            {
                foreach ((string key, JsonNode? section) in layer)
                {
                    if (key.StartsWith('[') && key.Contains($"[{languageId}]", StringComparison.Ordinal) && section is JsonObject o)
                        Apply(Find(o, name));
                }
            }
        }
        return result;

        void Apply(JsonNode? value)
        {
            if (value is null)
                return;
            if (value is JsonObject strong && result is JsonObject weak)
            {
                JsonObject merged = (JsonObject)weak.DeepClone();
                foreach ((string key, JsonNode? item) in strong)
                    merged[key] = item?.DeepClone();
                result = merged;
            }
            else
                result = value;
        }
    }

    public bool GetBool(string name, string? filePath = null, string? languageId = null) =>
        Get(name, filePath, languageId) is { } node && (node.AsBool() ?? node.AsString() is "on" or "always" or "true" || node is JsonObject);

    public int GetInt(string name, int fallback, string? filePath = null, string? languageId = null) =>
        Get(name, filePath, languageId).AsInt() ?? fallback;

    public string GetString(string name, string? filePath = null, string? languageId = null) =>
        Get(name, filePath, languageId).AsString() ?? "";

    /// <summary>All settings in one object with the dotted names, for the extension host and language servers.</summary>
    public JsonObject GetAll(string? filePath = null)
    {
        JsonObject result = new();
        HashSet<string> names = Layers(null, filePath).SelectMany(layer => layer).Select(entry => entry.Key).ToHashSet();
        foreach (string name in names)
            result[name] = Get(name, filePath)?.DeepClone();
        return result;
    }

    /// <summary>Gets "a.b" and everything below it as nested objects, as language servers ask for it.</summary>
    public JsonNode? GetSection(string? section, string? filePath = null)
    {
        JsonObject root = new();
        foreach ((string name, JsonNode? value) in GetAll(filePath))
        {
            if (name.StartsWith('['))
                continue;
            string[] parts = name.Split('.');
            JsonObject parent = root;
            foreach (string part in parts[..^1])
            {
                if (parent[part] is not JsonObject child)
                    parent[part] = child = new JsonObject();
                parent = child;
            }
            if (parent[parts[^1]] is JsonObject existing && value is JsonObject more)
            {
                foreach ((string key, JsonNode? item) in more)
                    existing[key] = item?.DeepClone();
            }
            else
                parent[parts[^1]] = value?.DeepClone();
        }
        JsonNode? result = root;
        foreach (string part in (section ?? "").Split('.', StringSplitOptions.RemoveEmptyEntries))
            result = result.Get(part);
        return result?.DeepClone();
    }

    public void Set(string name, JsonNode? value, SettingsTarget target = SettingsTarget.User)
    {
        if (target != SettingsTarget.User && UserOnly.Contains(name))
            target = SettingsTarget.User;
        if (target == SettingsTarget.Workspace && workspace.FilePath is { } file)
        {
            JsonObject settings = (JsonObject)workspace.Settings.DeepClone();
            if (value is null)
                settings.Remove(name);
            else
                settings[name] = value.DeepClone();
            Jsonc.UpdateFile(file, "settings", settings);
            workspace.Reload();
        }
        else if (target != SettingsTarget.User && workspace.Folders.Count > 0)
            Jsonc.UpdateFile(Path.Combine(workspace.Folders[0].VSCodeDirectory, "settings.json"), name, value, value is null);
        else
            Jsonc.UpdateFile(userFile, name, value, value is null);
        Load(workspace);
    }

    private IEnumerable<JsonObject> Layers(string? name, string? filePath)
    {
        yield return Defaults;
        foreach (JsonObject defaults in extensionDefaults)
            yield return defaults;
        yield return user;
        if (name is not null && UserOnly.Contains(name))
            yield break;
        yield return Trusted(workspace.Settings, name);
        // Without a file, the settings of a single folder are those of the workspace.
        WorkspaceFolder? folder = workspace.GetFolder(filePath) ?? (workspace.Folders.Count == 1 ? workspace.Folders[0] : null);
        if (folder is not null && folders.TryGetValue(folder.Path, out JsonObject? settings))
            yield return Trusted(settings, name);
    }

    private static JsonObject Trusted(JsonObject settings, string? name)
    {
        // With a name, the caller has checked it already.
        if (name is not null || !settings.Any(entry => UserOnly.Contains(entry.Key)))
            return settings;
        JsonObject copy = (JsonObject)settings.DeepClone();
        foreach (string key in UserOnly)
            copy.Remove(key);
        return copy;
    }

    private static JsonNode? Find(JsonObject layer, string name) =>
        layer.TryGetPropertyValue(name, out JsonNode? value) ? value : null;
}

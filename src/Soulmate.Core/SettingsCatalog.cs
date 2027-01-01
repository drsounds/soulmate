using System.Text.Json;
using System.Text.Json.Nodes;

namespace Soulmate.Core;

/// <summary>What a settings dialog knows about one value. The type is "boolean", "number", "string", "array", or "object".</summary>
public sealed record SettingDescription(string Name, string Category, string Type, string Description, JsonNode? Default, IReadOnlyList<string> Choices)
{
    /// <summary>Describes a value by its kind, when nothing else is known about it.</summary>
    public static SettingDescription FromValue(string name, string category, JsonNode? value) => new(name, category, value?.GetValueKind() switch
    {
        JsonValueKind.True or JsonValueKind.False => "boolean",
        JsonValueKind.Number => "number",
        JsonValueKind.Array => "array",
        JsonValueKind.Object => "object",
        _ => "string"
    }, "", value, []);
}

/// <summary>The settings of the application and those that extensions contribute.</summary>
public static class SettingsCatalog
{
    private static readonly Dictionary<string, string[]> Choices = new()
    {
        ["editor.wordWrap"] = ["off", "on"],
        ["editor.lineNumbers"] = ["on", "off", "relative"],
        ["editor.renderWhitespace"] = ["none", "selection", "all"],
        ["files.autoSave"] = ["off", "afterDelay", "onFocusChange", "onWindowChange"],
        ["update.mode"] = ["default", "manual", "none"],
        ["workbench.sideBar.location"] = ["left", "right"]
    };

    public static IReadOnlyList<SettingDescription> Build(IEnumerable<ExtensionInfo> extensions)
    {
        Dictionary<string, SettingDescription> result = new(StringComparer.Ordinal);
        foreach ((string name, JsonNode? value) in SettingsService.DefaultValues)
        {
            int dot = name.IndexOf('.');
            result[name] = SettingDescription.FromValue(name, dot < 0 ? "Other" : name[..dot], value?.DeepClone()) with
            {
                Choices = Choices.GetValueOrDefault(name) ?? []
            };
        }
        foreach (ExtensionInfo extension in extensions)
        {
            JsonNode? configuration = extension.Contributes.Get("configuration");
            foreach (JsonNode section in configuration is JsonArray array ? array.OfType<JsonNode>() : configuration is null ? [] : [configuration])
            {
                if (section.Get("properties") is not JsonObject properties)
                    continue;
                foreach ((string name, JsonNode? schema) in properties)
                {
                    string? type = schema.Get("type").Strings().FirstOrDefault(type => type != "null");
                    result.TryAdd(name, new SettingDescription(name, section.GetString("title") ?? extension.DisplayName,
                        type == "integer" ? "number" : type ?? "object",
                        schema.GetString("description") ?? schema.GetString("markdownDescription") ?? "",
                        schema.Get("default")?.DeepClone(), [.. schema.Get("enum").Strings()]));
                }
            }
        }
        return [.. result.Values];
    }
}

/// <summary>A .json file of settings or of .vscode/, which keeps its comments when properties are changed.</summary>
public sealed class JsonSettingsFile
{
    private readonly JsonObject values;
    private readonly Dictionary<string, JsonNode?> changes = new(StringComparer.Ordinal);

    /// <summary>Throws a <see cref="JsonException"/> if the file is not valid, so that it is not overwritten.</summary>
    public JsonSettingsFile(string path)
    {
        Path = path;
        string text = File.Exists(path) ? File.ReadAllText(path) : "";
        JsonNode? root = Jsonc.Parse(text);
        values = string.IsNullOrWhiteSpace(text.TrimStart('\uFEFF')) ? new JsonObject()
            : root as JsonObject ?? throw new JsonException($"{path} does not contain a JSON object.");
    }

    public string Path { get; }
    public bool IsModified => changes.Count > 0;
    public IEnumerable<string> Names => values.Select(entry => entry.Key).Union(changes.Keys).Where(Contains);

    public bool Contains(string name) => changes.TryGetValue(name, out JsonNode? value) ? value is not null : values.ContainsKey(name);

    public JsonNode? Get(string name) => changes.TryGetValue(name, out JsonNode? value) ? value : values[name];

    /// <summary>Sets a property, or removes it with null.</summary>
    public void Set(string name, JsonNode? value)
    {
        if (values.ContainsKey(name) ? value is not null && JsonNode.DeepEquals(values[name], value) : value is null)
            changes.Remove(name);
        else
            changes[name] = value?.DeepClone();
    }

    /// <summary>Writes the changed properties.</summary>
    public void Save()
    {
        if (!IsModified)
            return;
        string text = File.Exists(Path) ? File.ReadAllText(Path) : "";
        foreach ((string name, JsonNode? value) in changes)
            text = Jsonc.SetProperty(text, name, value, value is null);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
        File.WriteAllText(Path, text);
        foreach ((string name, JsonNode? value) in changes)
        {
            if (value is null)
                values.Remove(name);
            else
                values[name] = value.DeepClone();
        }
        changes.Clear();
    }
}

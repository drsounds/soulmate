using System.Drawing;
using System.Text.Json.Nodes;

namespace Soulmate.Core;

/// <summary>A color theme that the user can edit.</summary>
public sealed class ColorScheme
{
    public required string Name { get; set; }
    public bool IsDark { get; set; }
    /// <summary>Colors such as "editor.background", as "#RRGGBB" or "#RRGGBBAA".</summary>
    public Dictionary<string, string> Colors { get; } = new(StringComparer.Ordinal);
    /// <summary>The rules for syntax, in the format of TextMate.</summary>
    public JsonArray TokenColors { get; init; } = [];

    /// <summary>Reads a theme with all that it includes.</summary>
    public static ColorScheme From(ThemeInfo info)
    {
        ColorTheme theme = ColorTheme.Load(info);
        ColorScheme result = new() { Name = info.Label, IsDark = info.IsDark, TokenColors = (JsonArray)theme.TokenColors.DeepClone() };
        foreach ((string key, Color color) in theme.Colors)
            result.Colors[key] = ToHex(color);
        return result;
    }

    public static string ToHex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}" + (color.A == 255 ? "" : $"{color.A:X2}");
}

/// <summary>The color themes of the user, each of which is a small extension that VS Code can read too.</summary>
public static class ColorSchemes
{
    public const string Publisher = "soulmate-user";

    public static bool IsUserScheme(ExtensionInfo extension) => extension.Publisher == Publisher;

    /// <summary>Writes a theme into the folder of the extensions, and replaces one with the same name.</summary>
    public static void Save(string extensionsDirectory, ColorScheme scheme)
    {
        string name = scheme.Name.Trim();
        string slug = string.Concat(name.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-')).Trim('-');
        if (slug.Length == 0)
            throw new ArgumentException("The name must contain a letter or a digit.");
        string directory = Path.Combine(extensionsDirectory, $"{Publisher}.{slug}-1.0.0");
        if (Directory.Exists(directory))
        {
            ExtensionInfo? existing = ExtensionInfo.TryLoad(directory);
            if (existing is null || !IsUserScheme(existing))
                throw new IOException($"The folder {directory} already exists and is not a user color scheme.");
            if (existing.DisplayName != name)
                throw new ArgumentException($"The name is too similar to that of \"{existing.DisplayName}\".");
        }

        JsonObject colors = new();
        foreach ((string key, string value) in scheme.Colors)
        {
            if (ColorTheme.ParseColor(value) is null)
                throw new ArgumentException($"{key}: \"{value}\" is not a color such as #1E1E1E.");
            colors[key] = value;
        }
        Directory.CreateDirectory(Path.Combine(directory, "themes"));
        JsonObject theme = new()
        {
            ["name"] = name, ["type"] = scheme.IsDark ? "dark" : "light", ["colors"] = colors, ["tokenColors"] = scheme.TokenColors.DeepClone()
        };
        File.WriteAllText(Path.Combine(directory, "themes", "color-theme.json"), theme.ToJsonString(Jsonc.WriteOptions));
        JsonObject manifest = new()
        {
            ["name"] = slug, ["publisher"] = Publisher, ["version"] = "1.0.0", ["displayName"] = name,
            ["description"] = "A color theme of the user.", ["engines"] = new JsonObject { ["vscode"] = "^1.0.0" },
            ["contributes"] = new JsonObject
            {
                ["themes"] = new JsonArray(new JsonObject
                {
                    ["label"] = name, ["uiTheme"] = scheme.IsDark ? "vs-dark" : "vs", ["path"] = "./themes/color-theme.json"
                })
            }
        };
        File.WriteAllText(Path.Combine(directory, "package.json"), manifest.ToJsonString(Jsonc.WriteOptions));
    }

    /// <summary>Installs a theme from a .json or .tmTheme file, and returns it.</summary>
    public static ColorScheme Import(string extensionsDirectory, string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        if (name.EndsWith("-color-theme", StringComparison.OrdinalIgnoreCase))
            name = name[..^"-color-theme".Length];
        JsonObject json = Path.GetExtension(path).Equals(".tmTheme", StringComparison.OrdinalIgnoreCase) ? new() : Jsonc.ReadObject(path);
        ColorScheme scheme = ColorScheme.From(new ThemeInfo(json.GetString("name") ?? name, name, "vs", path));
        if (scheme.Colors.Count == 0 && scheme.TokenColors.Count == 0)
            throw new InvalidDataException("The file is not a color theme.");
        scheme.IsDark = json.GetString("type") is { } type ? type is "dark" or "hc"
            : ColorTheme.ParseColor(scheme.Colors.GetValueOrDefault("editor.background")) is { } back && back.GetBrightness() < 0.5f;
        Save(extensionsDirectory, scheme);
        return scheme;
    }
}

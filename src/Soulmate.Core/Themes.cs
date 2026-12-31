using System.Drawing;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using TextMateSharp.Internal.Themes.Reader;
using TextMateSharp.Themes;

namespace Soulmate.Core;

/// <summary>A color theme that an extension contributes.</summary>
public sealed record ThemeInfo(string Label, string Id, string UiTheme, string Path)
{
    public bool IsDark => UiTheme is "vs-dark" or "hc-black";
}

/// <summary>A color theme of VS Code, with the themes that it includes.</summary>
public sealed class ColorTheme
{
    private readonly Dictionary<string, Color> colors = new(StringComparer.Ordinal);

    public string Name { get; private init; } = "";
    public bool IsDark { get; private init; }
    /// <summary>The rules for syntax, in the format of TextMate.</summary>
    public JsonArray TokenColors { get; private init; } = [];
    public IReadOnlyDictionary<string, Color> Colors => colors;

    public static ColorTheme Load(ThemeInfo info, JsonNode? colorCustomizations = null, JsonNode? tokenCustomizations = null)
    {
        JsonObject customizedColors = new();
        JsonArray tokens = [];
        ColorTheme theme = new() { Name = info.Label, IsDark = info.IsDark, TokenColors = tokens };
        Read(info.Path, theme, 0);
        // "[Theme name]" sections only apply to that theme.
        Customize(colorCustomizations, (key, value) => customizedColors[key] = value.DeepClone());
        foreach ((string key, JsonNode? value) in customizedColors)
        {
            if (ParseColor(value.AsString()) is { } color)
                theme.colors[key] = color;
        }
        Customize(tokenCustomizations, (key, value) =>
        {
            string? scope = key switch
            {
                "comments" => "comment", "strings" => "string", "keywords" => "keyword", "numbers" => "constant.numeric",
                "types" => "entity.name.type", "functions" => "entity.name.function", "variables" => "variable", _ => null
            };
            if (key == "textMateRules")
            {
                foreach (JsonNode rule in value.Items())
                    tokens.Add(rule.DeepClone());
            }
            else if (scope is not null)
                tokens.Add(new JsonObject
                {
                    ["scope"] = scope,
                    ["settings"] = value is JsonObject ? value.DeepClone() : new JsonObject { ["foreground"] = value.AsString() }
                });
        });
        return theme;

        void Customize(JsonNode? customizations, Action<string, JsonNode> apply)
        {
            if (customizations is not JsonObject all)
                return;
            foreach ((string key, JsonNode? value) in all)
            {
                if (value is not null && !key.StartsWith('['))
                    apply(key, value);
            }
            foreach ((string key, JsonNode? value) in all)
            {
                if (key.StartsWith('[') && (key.Contains($"[{info.Label}]") || key.Contains($"[{info.Id}]")) && value is JsonObject own)
                {
                    foreach ((string name, JsonNode? item) in own)
                    {
                        if (item is not null)
                            apply(name, item);
                    }
                }
            }
        }
    }

    public Color? Get(params ReadOnlySpan<string> names)
    {
        foreach (string name in names)
        {
            if (colors.TryGetValue(name, out Color color))
                return color;
        }
        return null;
    }

    public Color Background => Opaque(Get("editor.background") ?? (IsDark ? Color.FromArgb(0x1E, 0x1E, 0x1E) : Color.White));
    public Color Foreground => Opaque(Get("editor.foreground", "foreground") ?? (IsDark ? Color.FromArgb(0xD4, 0xD4, 0xD4) : Color.Black));

    /// <summary>The color that tints the bars and borders of the window.</summary>
    public Color? Tint => Opaque(Get("titleBar.activeBackground", "activityBar.background", "statusBar.background", "sideBar.background", "editor.background"));

    /// <summary>The color of selected items and buttons.</summary>
    public Color? Accent => Get("button.background", "focusBorder", "activityBarBadge.background", "list.activeSelectionBackground") is { } color
        ? Opaque(color) : Tint;

    /// <summary>Blends a color with the background of the editor, because native controls have no transparency.</summary>
    public Color Opaque(Color color)
    {
        if (color.A == 255)
            return color;
        Color back = colors.TryGetValue("editor.background", out Color editor) && editor.A == 255 ? editor
            : IsDark ? Color.FromArgb(0x1E, 0x1E, 0x1E) : Color.White;
        int Mix(int front, int behind) => (front * color.A + behind * (255 - color.A)) / 255;
        return Color.FromArgb(Mix(color.R, back.R), Mix(color.G, back.G), Mix(color.B, back.B));
    }

    private Color? Opaque(Color? color) => color is { } value ? Opaque(value) : null;

    /// <summary>The theme for the tokenizer.</summary>
    public IRawTheme ToRawTheme()
    {
        JsonArray settings = [];
        foreach (JsonNode? rule in TokenColors)
        {
            // TextMateSharp needs a settings object in every rule.
            if (rule is JsonObject o && o["settings"] is JsonObject)
                settings.Add(o.DeepClone());
        }
        JsonObject raw = new() { ["name"] = Name, ["tokenColors"] = settings, ["colors"] = new JsonObject() };
        using StreamReader reader = new(new MemoryStream(Encoding.UTF8.GetBytes(raw.ToJsonString())));
        return ThemeReader.ReadThemeSync(reader);
    }

    public static Color? ParseColor(string? text)
    {
        if (text is null || !text.StartsWith('#'))
            return null;
        string hex = text[1..];
        if (hex.Length is 3 or 4)
            hex = string.Concat(hex.Select(c => $"{c}{c}"));
        if (hex.Length is not (6 or 8) || !uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint value))
            return null;
        // CSS has the alpha at the end.
        return hex.Length == 6 ? Color.FromArgb(unchecked((int)(0xFF000000 | value)))
            : Color.FromArgb((int)(value & 0xFF), (int)(value >> 24), (int)(value >> 16 & 0xFF), (int)(value >> 8 & 0xFF));
    }

    private static void Read(string path, ColorTheme theme, int depth)
    {
        if (depth > 8)
            throw new InvalidDataException("The theme includes itself.");
        if (Path.GetExtension(path).Equals(".tmTheme", StringComparison.OrdinalIgnoreCase))
        {
            ReadTmTheme(path, theme);
            return;
        }
        JsonObject json = Jsonc.ReadObject(path);
        string directory = Path.GetDirectoryName(path)!;
        if (json.GetString("include") is { } include)
            Read(Path.GetFullPath(include, directory), theme, depth + 1);
        if (json["colors"] is JsonObject themeColors)
        {
            foreach ((string key, JsonNode? value) in themeColors)
            {
                if (ParseColor(value.AsString()) is { } color)
                    theme.colors[key] = color;
                else if (value is null || value.AsString() == "default")
                    theme.colors.Remove(key);
            }
        }
        if (json["tokenColors"].AsString() is { } file)
            Read(Path.GetFullPath(file, directory), theme, depth + 1);
        foreach (JsonNode rule in json["tokenColors"].Items().Concat(json["settings"].Items()))
            theme.TokenColors.Add(rule.DeepClone());
    }

    private static void ReadTmTheme(string path, ColorTheme theme)
    {
        if (Plist.Read(path) is not JsonObject json)
            return;
        foreach (JsonNode rule in json["settings"].Items())
        {
            if (rule.Get("scope") is null && rule.Get("settings") is { } general)
            {
                if (ParseColor(general.GetString("background")) is { } background)
                    theme.colors.TryAdd("editor.background", background);
                if (ParseColor(general.GetString("foreground")) is { } foreground)
                    theme.colors.TryAdd("editor.foreground", foreground);
            }
            theme.TokenColors.Add(rule.DeepClone());
        }
    }
}

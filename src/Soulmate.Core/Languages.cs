using System.Drawing;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TextMateSharp.Grammars;
using TextMateSharp.Internal.Grammars.Reader;
using TextMateSharp.Internal.Types;
using TextMateSharp.Registry;
using TextMateSharp.Themes;

namespace Soulmate.Core;

public sealed class LanguageInfo(string id)
{
    public string Id { get; } = id;
    public string Name { get; set; } = id;
    public HashSet<string> Extensions { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> FileNames { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> FilePatterns { get; } = [];
    public string? FirstLine { get; set; }
    public string? ConfigurationPath { get; set; }
    public string? ScopeName { get; set; }

    private JsonObject? configuration;
    public JsonObject Configuration => configuration ??=
        ConfigurationPath is null ? new JsonObject() : Jsonc.TryReadObject(ConfigurationPath) ?? new JsonObject();

    public string? LineComment => Configuration["comments"].Get("lineComment") is { } comment
        ? comment.AsString() ?? comment.GetString("comment") : null;

    public (string Start, string End)? BlockComment => Configuration["comments"].Get("blockComment").Strings().ToArray() is [var start, var end]
        ? (start, end) : null;

    /// <summary>Pairs such as brackets and quotes that are closed while typing.</summary>
    public IEnumerable<(string Open, string Close)> AutoClosingPairs
    {
        get
        {
            JsonNode? pairs = Configuration["autoClosingPairs"] ?? Configuration["brackets"];
            foreach (JsonNode pair in pairs.Items())
            {
                if (pair is JsonArray array && array.Strings().ToArray() is [var open, var close])
                    yield return (open, close);
                else if (pair.GetString("open") is { } start && pair.GetString("close") is { } end)
                    yield return (start, end);
            }
        }
    }
}

public sealed record SnippetInfo(string Name, string Prefix, string Body, string Description);

/// <summary>The languages, grammars, themes, and snippets of all extensions.</summary>
public sealed class LanguageRegistry : IRegistryOptions
{
    private readonly Dictionary<string, LanguageInfo> languages = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (ExtensionInfo Extension, string Path)> grammars = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> injections = new(StringComparer.Ordinal);
    private readonly List<(string Language, string Path)> snippets = [];
    private readonly List<ThemeInfo> themes = [];
    private readonly Dictionary<string, IReadOnlyList<SnippetInfo>> snippetCache = new(StringComparer.OrdinalIgnoreCase);
    private IRawTheme? theme;

    public IReadOnlyCollection<LanguageInfo> Languages => languages.Values;
    public IReadOnlyList<ThemeInfo> Themes => themes;

    public void Load(IEnumerable<ExtensionInfo> extensions)
    {
        languages.Clear();
        grammars.Clear();
        injections.Clear();
        snippets.Clear();
        themes.Clear();
        snippetCache.Clear();
        GetOrAdd("plaintext").Name = "Plain Text";
        GetOrAdd("plaintext").Extensions.Add(".txt");
        foreach (ExtensionInfo extension in extensions)
        {
            JsonNode? contributes = extension.Contributes;
            foreach (JsonNode item in contributes.Get("languages").Items())
            {
                if (item.GetString("id") is not { } id)
                    continue;
                LanguageInfo language = GetOrAdd(id);
                if (item["aliases"].Strings().FirstOrDefault() is { Length: > 0 } alias && language.Name == id)
                    language.Name = alias;
                language.Extensions.UnionWith(item["extensions"].Strings());
                language.FileNames.UnionWith(item["filenames"].Strings());
                language.FilePatterns.AddRange(item["filenamePatterns"].Strings());
                language.FirstLine ??= item.GetString("firstLine");
                language.ConfigurationPath = extension.Resolve(item.GetString("configuration")) ?? language.ConfigurationPath;
            }
            foreach (JsonNode item in contributes.Get("grammars").Items())
            {
                if (item.GetString("scopeName") is not { } scope || extension.Resolve(item.GetString("path")) is not { } path)
                    continue;
                grammars[scope] = (extension, path);
                if (item.GetString("language") is { } id)
                    GetOrAdd(id).ScopeName = scope;
                foreach (string target in item["injectTo"].Strings())
                {
                    if (!injections.TryGetValue(target, out List<string>? list))
                        injections[target] = list = [];
                    list.Add(scope);
                }
            }
            foreach (JsonNode item in contributes.Get("snippets").Items())
            {
                if (extension.Resolve(item.GetString("path")) is { } path)
                    snippets.Add((item.GetString("language") ?? "", path));
            }
            foreach (JsonNode item in contributes.Get("themes").Items())
            {
                if (extension.Resolve(item.GetString("path")) is { } path && File.Exists(path))
                    themes.Add(new ThemeInfo(item.GetString("label") ?? Path.GetFileNameWithoutExtension(path),
                        item.GetString("id") ?? item.GetString("label") ?? "", item.GetString("uiTheme") ?? "vs-dark", path));
            }
        }
    }

    public LanguageInfo Get(string id) => languages.GetValueOrDefault(id) ?? languages["plaintext"];

    /// <summary>Finds the language of a file by files.associations, its name, its extension, and its first line, in this order.</summary>
    public LanguageInfo Detect(string? path, string firstLine = "", JsonNode? associations = null)
    {
        if (path is not null)
        {
            string name = Path.GetFileName(path);
            if (associations is JsonObject patterns)
            {
                foreach ((string pattern, JsonNode? id) in patterns.OrderByDescending(entry => entry.Key.Length))
                {
                    if (id.AsString() is { } language && languages.ContainsKey(language) && Glob.IsFileMatch(pattern, path))
                        return Get(language);
                }
            }
            if (languages.Values.FirstOrDefault(language => language.FileNames.Contains(name)) is { } byName)
                return byName;
            if (languages.Values.FirstOrDefault(language => language.FilePatterns.Any(pattern => Glob.IsFileMatch(pattern, path))) is { } byPattern)
                return byPattern;
            // The longest extension wins, such as .code-workspace or .d.ts.
            for (int dot = name.IndexOf('.'); dot >= 0; dot = name.IndexOf('.', dot + 1))
            {
                string extension = name[dot..];
                if (languages.Values.Where(language => language.Extensions.Contains(extension))
                    .OrderBy(language => language.ScopeName is null).FirstOrDefault() is { } byExtension)
                    return byExtension;
            }
        }
        if (firstLine.Length > 0)
        {
            foreach (LanguageInfo language in languages.Values)
            {
                try
                {
                    if (language.FirstLine is { } pattern && Regex.IsMatch(firstLine, pattern, RegexOptions.None, TimeSpan.FromMilliseconds(50)))
                        return language;
                }
                catch (Exception exception) when (exception is ArgumentException or RegexMatchTimeoutException)
                {
                    // The pattern is for JavaScript.
                }
            }
        }
        return languages["plaintext"];
    }

    public IEnumerable<SnippetInfo> GetSnippets(string languageId, IEnumerable<string> extraFiles)
    {
        foreach ((string language, string path) in snippets)
        {
            if (language.Length == 0 || language.Split(',').Contains(languageId))
            {
                foreach (SnippetInfo snippet in ReadSnippets(path, languageId))
                    yield return snippet;
            }
        }
        foreach (string path in extraFiles)
        {
            foreach (SnippetInfo snippet in ReadSnippets(path, languageId))
                yield return snippet;
        }
    }

    public void ForgetSnippets() => snippetCache.Clear();

    private IReadOnlyList<SnippetInfo> ReadSnippets(string path, string languageId)
    {
        string key = languageId + "|" + path;
        if (snippetCache.TryGetValue(key, out IReadOnlyList<SnippetInfo>? cached))
            return cached;
        List<SnippetInfo> result = [];
        foreach ((string name, JsonNode? item) in Jsonc.TryReadObject(path) ?? new JsonObject())
        {
            if (item is not JsonObject || item.GetString("scope") is { Length: > 0 } scope && !scope.Split(',', StringSplitOptions.TrimEntries).Contains(languageId))
                continue;
            string body = string.Join('\n', item["body"].Strings());
            foreach (string prefix in item["prefix"].Strings())
                result.Add(new SnippetInfo(name, prefix, body, string.Join(" ", item["description"].Strings())));
        }
        return snippetCache[key] = result;
    }

    private LanguageInfo GetOrAdd(string id)
    {
        if (!languages.TryGetValue(id, out LanguageInfo? language))
            languages[id] = language = new LanguageInfo(id);
        return language;
    }

    internal void SetDefaultTheme(IRawTheme value) => theme = value;

    IRawTheme IRegistryOptions.GetTheme(string scopeName) => null!;
    IRawTheme IRegistryOptions.GetDefaultTheme() => theme!;
    ICollection<string> IRegistryOptions.GetInjections(string scopeName) => injections.GetValueOrDefault(scopeName)!;

    IRawGrammar IRegistryOptions.GetGrammar(string scopeName)
    {
        if (!grammars.TryGetValue(scopeName, out var grammar) || !File.Exists(grammar.Path))
            return null!;
        // Older extensions have grammars in XML.
        JsonNode? content = IsXml(grammar.Path) ? Plist.Read(grammar.Path) : Jsonc.Parse(File.ReadAllText(grammar.Path));
        Repair(content);
        using StreamReader reader = new(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(content!.ToJsonString())));
        return GrammarReader.ReadGrammarSync(reader);
    }

    /// <summary>
    /// TextMateSharp is stricter than VS Code. Some grammars, such as those of XML and YAML, have texts between the captures, and
    /// others have rules without an end, which then last as long as the rule around them.
    /// </summary>
    private static void Repair(JsonNode? node)
    {
        if (node is JsonArray array)
        {
            foreach (JsonNode? item in array)
                Repair(item);
        }
        else if (node is JsonObject o)
        {
            if (o["begin"] is not null && o["end"] is null && o["while"] is null)
                o["end"] = "\uFFFF";
            foreach ((string name, JsonNode? value) in o)
            {
                if (value is JsonObject rules && name is "repository" or "captures" or "beginCaptures" or "endCaptures" or "whileCaptures")
                {
                    foreach (string note in rules.Where(rule => rule.Value is not JsonObject).Select(rule => rule.Key).ToArray())
                        rules.Remove(note);
                }
                Repair(value);
            }
        }
    }

    private static bool IsXml(string path)
    {
        using StreamReader reader = new(path);
        return reader.ReadLine()?.TrimStart().StartsWith('<') == true;
    }
}

public readonly record struct TokenStyle(Color Foreground, bool Bold, bool Italic, bool Underline);

public readonly record struct StyledToken(int Length, TokenStyle Style);

/// <summary>Colors lines of text with a grammar and the theme, as VS Code does.</summary>
public sealed class SyntaxHighlighter
{
    private int retries = 20;
    private readonly Registry registry;
    private readonly Theme theme;
    private readonly ColorTheme colors;
    private readonly Dictionary<string, TokenStyle> styles = new(StringComparer.Ordinal);

    public SyntaxHighlighter(LanguageRegistry languages, ColorTheme colorTheme)
    {
        colors = colorTheme;
        languages.SetDefaultTheme(colorTheme.ToRawTheme());
        registry = new Registry(languages);
        theme = registry.GetTheme();
        Default = new TokenStyle(colorTheme.Foreground, false, false, false);
    }

    public TokenStyle Default { get; }

    public IGrammar? GetGrammar(LanguageInfo language) => language.ScopeName is { } scope ? registry.LoadGrammar(scope) : null;

    // TextMateSharp knows it, but its interface of the result does not tell it.
    private static bool StoppedEarly(ITokenizeLineResult result) => result.GetType().GetProperty("StoppedEarly")?.GetValue(result) is true;

    /// <summary>The longest time for one line.</summary>
    public TimeSpan LineLimit { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Colors one line, and returns the state at its end, which the next line needs.</summary>
    public IStateStack? TokenizeLine(IGrammar grammar, string line, IStateStack? state, List<StyledToken> result)
    {
        if (line.Length > 20000)
        {
            // As in VS Code, extremely long lines have no colors.
            result.Add(new StyledToken(line.Length, Default));
            return state;
        }
        ITokenizeLineResult tokens = grammar.TokenizeLine(new LineText(line), state!, LineLimit);
        // The first lines also wait for the expressions of the grammar to be compiled, which takes long on a busy computer.
        if (StoppedEarly(tokens) && retries > 0)
        {
            retries--;
            tokens = grammar.TokenizeLine(new LineText(line), state!, TimeSpan.FromSeconds(5));
        }
        int end = 0;
        foreach (IToken token in tokens.Tokens)
        {
            int stop = Math.Min(token.EndIndex, line.Length);
            if (stop <= end)
                continue;
            result.Add(new StyledToken(stop - end, GetStyle(token.Scopes)));
            end = stop;
        }
        if (end < line.Length)
            result.Add(new StyledToken(line.Length - end, Default));
        // The state in the middle of a line would color the next lines wrongly.
        return StoppedEarly(tokens) ? state : tokens.RuleStack;
    }

    private TokenStyle GetStyle(List<string> scopes)
    {
        string key = string.Join(' ', scopes);
        if (styles.TryGetValue(key, out TokenStyle style))
            return style;
        int foreground = 0;
        FontStyle font = FontStyle.NotSet;
        // From the innermost scope to the outermost: the first one with a color or a font style decides.
        foreach (ThemeTrieElementRule rule in theme.Match(scopes))
        {
            if (foreground == 0 && rule.foreground > 0)
                foreground = rule.foreground;
            if (font == FontStyle.NotSet && rule.fontStyle != FontStyle.NotSet)
                font = rule.fontStyle;
        }
        Color color = foreground > 0 && ColorTheme.ParseColor(theme.GetColor(foreground)) is { } found ? colors.Opaque(found) : Default.Foreground;
        bool Has(FontStyle flag) => font != FontStyle.NotSet && (font & flag) != 0;
        return styles[key] = new TokenStyle(color, Has(FontStyle.Bold), Has(FontStyle.Italic), Has(FontStyle.Underline));
    }
}

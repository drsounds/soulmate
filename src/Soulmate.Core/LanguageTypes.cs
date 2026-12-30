using System.Text.Json.Nodes;

namespace Soulmate.Core;

/// <summary>A position in a text, from zero, in UTF-16 units, as in the language server protocol.</summary>
public readonly record struct TextPosition(int Line, int Character) : IComparable<TextPosition>
{
    public int CompareTo(TextPosition other) => Line != other.Line ? Line.CompareTo(other.Line) : Character.CompareTo(other.Character);
}

public readonly record struct TextRange(TextPosition Start, TextPosition End);
public sealed record TextEdit(TextRange Range, string NewText);
public sealed record CodeLocation(string Path, TextRange Range);
public enum ProblemSeverity { Error = 1, Warning = 2, Information = 3, Hint = 4 }
public sealed record Problem(TextRange Range, ProblemSeverity Severity, string Message, string? Source = null, string? Code = null);
public sealed record CompletionEntry(string Label, string InsertText, bool IsSnippet, string? Detail, int Kind, string SortText, string FilterText)
{
    /// <summary>The text that the entry replaces, if that is not simply the word before the caret.</summary>
    public TextRange? Range { get; init; }
}
public sealed record CodeSymbol(string Name, string Detail, int Kind, TextRange Range, int Depth);

[Flags]
public enum LanguageFeatures
{
    None = 0, Completion = 1, Hover = 2, Definition = 4, References = 8, Formatting = 16, Rename = 32, Symbols = 64
}

/// <summary>Something that knows a language: a language server, or an extension.</summary>
public interface ILanguageClient
{
    string Name { get; }
    bool Handles(string languageId);
    LanguageFeatures GetFeatures(string languageId, string path);
    void Open(string path, string languageId, string text);
    void Change(string path, string text);
    void Save(string path);
    void Close(string path);
    Task<IReadOnlyList<CompletionEntry>> CompleteAsync(string path, TextPosition position, char? trigger, CancellationToken cancellation);
    Task<string?> HoverAsync(string path, TextPosition position, CancellationToken cancellation);
    Task<IReadOnlyList<CodeLocation>> DefinitionAsync(string path, TextPosition position, CancellationToken cancellation);
    Task<IReadOnlyList<CodeLocation>> ReferencesAsync(string path, TextPosition position, CancellationToken cancellation);
    Task<IReadOnlyList<TextEdit>> FormatAsync(string path, int tabSize, bool insertSpaces, CancellationToken cancellation);
    Task<IReadOnlyDictionary<string, IReadOnlyList<TextEdit>>> RenameAsync(string path, TextPosition position, string newName, CancellationToken cancellation);
    Task<IReadOnlyList<CodeSymbol>> SymbolsAsync(string path, CancellationToken cancellation);
    /// <summary>The problems of a file, which replace the earlier ones of the same owner. The first argument is the owner.</summary>
    event Action<string, string, IReadOnlyList<Problem>>? ProblemsChanged;
}

/// <summary>Reads and writes the types of the language server protocol.</summary>
public static class Lsp
{
    public static string ToUri(string path)
    {
        // VS Code encodes the colon of the drive and writes it in lower case. Servers compare the text, so it must be the same.
        string normalized = path.Replace('\\', '/');
        bool isShare = normalized.StartsWith("//");
        string escaped = string.Join('/', normalized.TrimStart('/').Split('/').Select(Uri.EscapeDataString));
        if (escaped.Length > 4 && char.IsAsciiLetter(escaped[0]) && escaped[1..4] == "%3A")
            escaped = char.ToLowerInvariant(escaped[0]) + escaped[1..];
        return (isShare ? "file://" : "file:///") + escaped;
    }

    public static string? ToPath(string? uri)
    {
        if (uri is null || !uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            return null;
        string text = uri["file://".Length..];
        int query = text.IndexOfAny(['?', '#']);
        if (query >= 0)
            text = text[..query];
        text = Uri.UnescapeDataString(text);
        if (!text.StartsWith('/'))
            return @"\\" + text.Replace('/', '\\');
        if (text.Length > 2 && text[2] == ':')
            return char.ToUpperInvariant(text[1]) + text[2..].Replace('/', '\\');
        return text;
    }

    public static JsonObject Position(TextPosition position) => new() { ["line"] = position.Line, ["character"] = position.Character };

    public static JsonObject At(string path, TextPosition position) => new()
    {
        ["textDocument"] = new JsonObject { ["uri"] = ToUri(path) }, ["position"] = Position(position)
    };

    public static TextPosition ReadPosition(JsonNode? node) => new(node.Get("line").AsInt() ?? 0, node.Get("character").AsInt() ?? 0);

    public static TextRange ReadRange(JsonNode? node) => new(ReadPosition(node.Get("start")), ReadPosition(node.Get("end")));

    public static IReadOnlyList<TextEdit> ReadEdits(JsonNode? node) =>
        [.. node.Items().Where(edit => edit["range"] is not null).Select(edit => new TextEdit(ReadRange(edit["range"]), edit.GetString("newText") ?? ""))];

    public static IReadOnlyList<Problem> ReadProblems(JsonNode? node) => [.. node.Items().Select(item => new Problem(
        ReadRange(item["range"]), (ProblemSeverity)Math.Clamp(item["severity"].AsInt() ?? 1, 1, 4), item.GetString("message") ?? "",
        item.GetString("source"), item["code"] is { } code ? code.AsString() ?? code.AsInt()?.ToString() : null))];

    public static IReadOnlyList<CodeLocation> ReadLocations(JsonNode? node)
    {
        IEnumerable<JsonNode> items = node is JsonObject ? [node] : node.Items();
        List<CodeLocation> result = [];
        foreach (JsonNode item in items)
        {
            if (ToPath(item.GetString("uri") ?? item.GetString("targetUri")) is { } path)
                result.Add(new CodeLocation(path, ReadRange(item["range"] ?? item["targetSelectionRange"] ?? item["targetRange"])));
        }
        return result;
    }

    public static IReadOnlyDictionary<string, IReadOnlyList<TextEdit>> ReadWorkspaceEdit(JsonNode? node)
    {
        Dictionary<string, IReadOnlyList<TextEdit>> result = new(StringComparer.OrdinalIgnoreCase);
        void Add(string? uri, JsonNode? edits)
        {
            if (ToPath(uri) is { } path)
                result[path] = result.TryGetValue(path, out var before) ? [.. before, .. ReadEdits(edits)] : ReadEdits(edits);
        }
        if (node.Get("changes") is JsonObject changes)
        {
            foreach ((string uri, JsonNode? edits) in changes)
                Add(uri, edits);
        }
        foreach (JsonNode change in node.Get("documentChanges").Items())
            Add(change["textDocument"].GetString("uri"), change["edits"]);
        return result;
    }

    /// <summary>The text of a hover: a string, marked text, or an array of them. Code fences are removed.</summary>
    public static string? ReadHover(JsonNode? node)
    {
        if (node is null)
            return null;
        static string Text(JsonNode? content) => content switch
        {
            JsonArray array => string.Join("\n\n", array.Select(Text).Where(text => text.Length > 0)),
            JsonObject o => o.GetString("value") ?? "",
            _ => content.AsString() ?? ""
        };
        IEnumerable<string> lines = Text(node.Get("contents") ?? node).Replace("\r", "").Split('\n')
            .Where(line => !line.TrimStart().StartsWith("```"));
        string result = string.Join('\n', lines).Trim();
        while (result.Contains("\n\n\n"))
            result = result.Replace("\n\n\n", "\n\n");
        return result.Length > 0 ? result : null;
    }

    public static IReadOnlyList<CompletionEntry> ReadCompletions(JsonNode? node)
    {
        List<CompletionEntry> result = [];
        foreach (JsonNode item in (node.Get("items") ?? node).Items())
        {
            if ((item.GetString("label") ?? item["label"].GetString("label")) is not { } label)
                continue;
            JsonNode? edit = item["textEdit"];
            string insert = edit.GetString("newText") ?? item.GetString("insertText") ?? label;
            result.Add(new CompletionEntry(label, insert, item["insertTextFormat"].AsInt() == 2, item.GetString("detail"),
                item["kind"].AsInt() ?? 1, item.GetString("sortText") ?? label, item.GetString("filterText") ?? label)
            {
                Range = edit is null ? null : ReadRange(edit.Get("range") ?? edit.Get("insert"))
            });
        }
        return result;
    }

    public static IReadOnlyList<CodeSymbol> ReadSymbols(JsonNode? node)
    {
        List<CodeSymbol> result = [];
        Add(node, 0);
        return result;

        void Add(JsonNode? symbols, int depth)
        {
            foreach (JsonNode item in symbols.Items())
            {
                result.Add(new CodeSymbol(item.GetString("name") ?? "", item.GetString("detail") ?? item.GetString("containerName") ?? "",
                    item["kind"].AsInt() ?? 13, ReadRange(item["selectionRange"] ?? item["range"] ?? item["location"].Get("range")), depth));
                Add(item["children"], depth + 1);
            }
        }
    }

    /// <summary>Applies edits to a text. They are all for the original text, as in the protocol.</summary>
    public static string Apply(string text, IEnumerable<TextEdit> edits)
    {
        List<int> lines = [0];
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n' || text[i] == '\r' && (i + 1 == text.Length || text[i + 1] != '\n'))
                lines.Add(i + 1);
        }
        int Offset(TextPosition position)
        {
            if (position.Line >= lines.Count)
                return text.Length;
            int end = position.Line + 1 < lines.Count ? lines[position.Line + 1] : text.Length;
            return Math.Clamp(lines[position.Line] + position.Character, 0, end);
        }
        // Several insertions at one place keep their order, so later ones are applied first.
        foreach ((TextEdit edit, _) in edits.Select((edit, index) => (edit, index))
            .OrderByDescending(entry => entry.edit.Range.Start).ThenByDescending(entry => entry.index))
        {
            int start = Offset(edit.Range.Start), end = Math.Max(start, Offset(edit.Range.End));
            text = string.Concat(text.AsSpan(0, start), edit.NewText, text.AsSpan(end));
        }
        return text;
    }
}

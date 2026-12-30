using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Soulmate.Core;

/// <summary>Reads and edits JSON with comments and trailing commas, as VS Code writes it.</summary>
public static class Jsonc
{
    private static readonly JsonDocumentOptions ReadOptions = new()
    {
        AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = 256
    };

    public static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true, IndentCharacter = '\t', IndentSize = 1, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static JsonNode? Parse(string text)
    {
        text = text.TrimStart('\uFEFF');
        return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text, null, ReadOptions);
    }

    public static JsonObject ParseObject(string text) => Parse(text) as JsonObject ?? new JsonObject();

    public static JsonObject ReadObject(string path) => ParseObject(File.ReadAllText(path));

    /// <summary>Reads a file, or returns null and the reason if it is missing or not valid.</summary>
    public static JsonObject? TryReadObject(string path, Action<string>? onError = null)
    {
        try
        {
            return File.Exists(path) ? ReadObject(path) : null;
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            onError?.Invoke($"{path}: {exception.Message}");
            return null;
        }
    }

    /// <summary>
    /// Sets or removes one property of the outermost object and leaves the rest of the text, including comments, as it is.
    /// </summary>
    public static string SetProperty(string text, string name, JsonNode? value, bool remove = false)
    {
        text = text.TrimStart('\uFEFF');
        if (string.IsNullOrWhiteSpace(text))
            text = "{\n}\n";
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        Utf8JsonReader reader = new(bytes, new JsonReaderOptions
        {
            AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = 256
        });
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException("The file does not contain a JSON object.");

        int objectStart = (int)reader.TokenStartIndex, lastEnd = -1, objectEnd = -1;
        int foundName = -1, foundStart = -1, foundEnd = -1, previousEnd = -1;
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                objectEnd = (int)reader.TokenStartIndex;
                break;
            }
            int nameStart = (int)reader.TokenStartIndex;
            bool match = reader.ValueTextEquals(name);
            reader.Read();
            int valueStart = (int)reader.TokenStartIndex;
            reader.Skip();
            if (match)
                (foundName, foundStart, foundEnd, previousEnd) = (nameStart, valueStart, (int)reader.BytesConsumed, lastEnd);
            lastEnd = (int)reader.BytesConsumed;
        }

        string Slice(int start, int end) => Encoding.UTF8.GetString(bytes, start, end - start);
        string newLine = text.Contains("\r\n") ? "\r\n" : "\n";
        string indent = DetectIndent(text);
        string Format(JsonNode? node)
        {
            JsonSerializerOptions options = new(WriteOptions)
            {
                IndentCharacter = indent[0], IndentSize = indent.Length, NewLine = newLine
            };
            return (node?.ToJsonString(options) ?? "null").Replace(newLine, newLine + indent);
        }

        if (remove)
        {
            if (foundName < 0)
                return text;
            // Take the comma before the property, or the one after it if it is the first.
            if (previousEnd >= 0)
                return Slice(0, previousEnd) + Slice(foundEnd, bytes.Length);
            int after = foundEnd;
            while (after < bytes.Length && char.IsWhiteSpace((char)bytes[after]))
                after++;
            return Slice(0, foundName) + Slice(after < bytes.Length && bytes[after] == ',' ? after + 1 : foundEnd, bytes.Length).TrimStart();
        }
        if (foundStart >= 0)
            return Slice(0, foundStart) + Format(value) + Slice(foundEnd, bytes.Length);
        string property = $"{newLine}{indent}{JsonSerializer.Serialize(name, WriteOptions)}: {Format(value)}";
        if (lastEnd < 0)
        {
            string rest = Slice(objectStart + 1, bytes.Length);
            return Slice(0, objectStart + 1) + property + (rest.TrimStart(' ', '\t').StartsWith('\r') || rest.TrimStart(' ', '\t').StartsWith('\n') ? "" : newLine) + rest;
        }
        // A trailing comma can stay behind the new property.
        return Slice(0, lastEnd) + "," + property + Slice(lastEnd, bytes.Length);
    }

    /// <summary>Changes one property of a file, and creates the file if needed.</summary>
    public static void UpdateFile(string path, string name, JsonNode? value, bool remove = false)
    {
        string text = File.Exists(path) ? File.ReadAllText(path) : "";
        string updated = SetProperty(text, name, value, remove);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, updated);
    }

    public static string? GetString(this JsonNode? node, string name) =>
        node is JsonObject o && o.TryGetPropertyValue(name, out JsonNode? value) ? value.AsString() : null;

    public static string? AsString(this JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    public static bool? AsBool(this JsonNode? node) => node?.GetValueKind() switch
    {
        JsonValueKind.True => true, JsonValueKind.False => false, _ => null
    };

    public static double? AsNumber(this JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.Number && double.TryParse(value.ToJsonString(),
            System.Globalization.CultureInfo.InvariantCulture, out double number) ? number : null;

    public static int? AsInt(this JsonNode? node) => AsNumber(node) is { } number ? (int)number : null;

    public static JsonNode? Get(this JsonNode? node, string name) =>
        node is JsonObject o && o.TryGetPropertyValue(name, out JsonNode? value) ? value : null;

    public static IEnumerable<JsonNode> Items(this JsonNode? node) =>
        node is JsonArray array ? array.OfType<JsonNode>() : [];

    /// <summary>A string, or an array of strings.</summary>
    public static IEnumerable<string> Strings(this JsonNode? node) =>
        node.AsString() is { } single ? [single] : node.Items().Select(AsString).OfType<string>();

    private static string DetectIndent(string text)
    {
        foreach (string line in text.Split('\n'))
        {
            string trimmed = line.TrimStart(' ', '\t');
            if (trimmed.StartsWith('"') && trimmed.Length < line.Length)
            {
                string indent = line[..^trimmed.Length];
                return indent.Distinct().Count() == 1 ? indent : "\t";
            }
        }
        return "\t";
    }
}

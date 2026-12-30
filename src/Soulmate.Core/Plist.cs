using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;

namespace Soulmate.Core;

/// <summary>Reads the XML property lists of older TextMate themes and grammars.</summary>
public static class Plist
{
    public static JsonNode? Read(string path)
    {
        XmlReaderSettings settings = new() { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
        using XmlReader reader = XmlReader.Create(path, settings);
        return XDocument.Load(reader).Root?.Elements().FirstOrDefault() is { } root ? Convert(root) : null;
    }

    private static JsonNode? Convert(XElement element)
    {
        switch (element.Name.LocalName)
        {
            case "dict":
                JsonObject result = new();
                string? key = null;
                foreach (XElement child in element.Elements())
                {
                    if (child.Name.LocalName == "key")
                        key = child.Value;
                    else if (key is not null)
                        result[key] = Convert(child);
                }
                return result;
            case "array":
                return new JsonArray(element.Elements().Select(Convert).ToArray());
            case "integer": return int.TryParse(element.Value, out int number) ? number : 0;
            case "true": return true;
            case "false": return false;
            default: return element.Value;
        }
    }
}

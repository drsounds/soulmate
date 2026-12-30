using System.Text.Json.Nodes;

namespace Soulmate.Core;

/// <summary>Finds language servers: those of VSCodium, and those in the setting soulmate.languageServers.</summary>
public static class LanguageServers
{
    public static IReadOnlyList<LanguageServerInfo> FindBuiltIn(string extensions, string denoPath)
    {
        List<LanguageServerInfo> result = [];
        void Add(string name, string script, JsonObject options, params string[] languages)
        {
            string path = Path.Combine(extensions, script.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(path))
                result.Add(new LanguageServerInfo(name, denoPath, ["run", "--allow-all", "--no-config", "--no-lock", "--node-modules-dir=manual", path, "--stdio"],
                    languages.ToHashSet(), options, new Dictionary<string, string> { ["DENO_NO_UPDATE_CHECK"] = "1" }));
        }
        Add("JSON", "json-language-features/server/dist/node/jsonServerMain.js", new JsonObject
        {
            ["provideFormatter"] = true, ["handledSchemaProtocols"] = new JsonArray("file", "http", "https")
        }, "json", "jsonc", "snippets");
        Add("CSS", "css-language-features/server/dist/node/cssServerMain.js", new JsonObject { ["provideFormatter"] = true }, "css", "scss", "less");
        Add("HTML", "html-language-features/server/dist/node/htmlServerMain.js", new JsonObject
        {
            ["provideFormatter"] = true, ["embeddedLanguages"] = new JsonObject { ["css"] = true, ["javascript"] = true }
        }, "html");
        return result;
    }

    public static string? FindTypeScript(string extensions)
    {
        string library = Path.Combine(extensions, "node_modules", "typescript", "lib");
        return new[] { "tsserver.js", "_tsserver.js" }.Select(name => Path.Combine(library, name)).FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// Reads the setting soulmate.languageServers, such as
    /// <c>{ "rust": { "command": "rust-analyzer", "args": [], "languages": ["rust"] } }</c>.
    /// </summary>
    public static IEnumerable<LanguageServerInfo> ReadConfigured(JsonNode? setting)
    {
        foreach ((string name, JsonNode? item) in setting as JsonObject ?? new JsonObject())
        {
            if (item.GetString("command") is { Length: > 0 } command)
                yield return new LanguageServerInfo(name, command, [.. item.Get("args").Strings()],
                    item.Get("languages") is { } languages ? languages.Strings().ToHashSet() : new HashSet<string> { name }, item.Get("initializationOptions"));
        }
    }
}

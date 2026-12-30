using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Soulmate.Core;

/// <summary>An extension on disk: its package.json, with the texts of package.nls.json filled in.</summary>
public sealed partial class ExtensionInfo
{
    public required string Directory { get; init; }
    public required JsonObject Manifest { get; init; }
    /// <summary>Whether it comes with the application. The code of such extensions is not run.</summary>
    public bool IsBuiltIn { get; init; }
    /// <summary>Whether only its themes, grammars, and other data are used, and not its code.</summary>
    public bool DataOnly { get; init; }

    public string Name => Manifest.GetString("name") ?? "";
    public string Publisher => Manifest.GetString("publisher") ?? "undefined";
    public string Id => $"{Publisher}.{Name}".ToLowerInvariant();
    public string Version => Manifest.GetString("version") ?? "0.0.0";
    public string DisplayName => Manifest.GetString("displayName") is { Length: > 0 } name ? name : Name;
    public string Description => Manifest.GetString("description") ?? "";
    /// <summary>The code for Node.js. Extensions with only "browser" run too, because Deno has the same web APIs.</summary>
    public string? Main => Manifest.GetString("main") ?? Manifest.GetString("browser");
    public JsonNode? Contributes => Manifest["contributes"];
    public IEnumerable<string> ActivationEvents => Manifest["activationEvents"].Strings();

    public static ExtensionInfo? TryLoad(string directory, bool builtIn = false, bool dataOnly = false, Action<string>? onError = null)
    {
        if (Jsonc.TryReadObject(Path.Combine(directory, "package.json"), onError) is not { } manifest || manifest.GetString("name") is null)
            return null;
        if (Jsonc.TryReadObject(Path.Combine(directory, "package.nls.json"), onError) is { } texts)
            Localize(manifest, texts);
        return new ExtensionInfo { Directory = directory, Manifest = manifest, IsBuiltIn = builtIn, DataOnly = dataOnly || builtIn };
    }

    /// <summary>Gets a path in the extension, or null if it leads out of it.</summary>
    public string? Resolve(string? relative)
    {
        if (relative is null)
            return null;
        string path = Path.GetFullPath(Path.Combine(Directory, relative.TrimStart('/', '\\')));
        return Workspace.IsInside(Directory, path) ? path : null;
    }

    private static void Localize(JsonNode node, JsonObject texts)
    {
        if (node is JsonObject o)
        {
            foreach ((string key, JsonNode? value) in o.ToArray())
            {
                if (value.AsString() is { } text)
                {
                    if (Translate(text, texts) is { } translated)
                        o[key] = translated;
                }
                else if (value is not null)
                    Localize(value, texts);
            }
        }
        else if (node is JsonArray array)
        {
            for (int i = 0; i < array.Count; i++)
            {
                if (array[i].AsString() is { } text)
                {
                    if (Translate(text, texts) is { } translated)
                        array[i] = translated;
                }
                else if (array[i] is { } item)
                    Localize(item, texts);
            }
        }
    }

    private static string? Translate(string text, JsonObject texts) =>
        Placeholder().Match(text) is { Success: true } match && texts[match.Groups[1].Value] is { } value
            ? value.AsString() ?? value.GetString("message") : null;

    [GeneratedRegex("^%([^%]+)%$")]
    private static partial Regex Placeholder();
}

/// <summary>Finds, installs, and removes the extensions of the user.</summary>
public sealed class ExtensionStore(string directory)
{
    private const long MaximumSize = 1L << 30;

    public string InstallDirectory => directory;
    public IReadOnlyList<ExtensionInfo> Extensions { get; private set; } = [];
    public event Action<string>? Error;

    /// <param name="builtInDirectory">The extensions of VSCodium that come with the application.</param>
    /// <param name="dataDirectories">Folders of other editors, whose themes and grammars are used but whose code is not.</param>
    public void Scan(string? builtInDirectory, params IEnumerable<string> dataDirectories)
    {
        Dictionary<string, ExtensionInfo> found = new(StringComparer.OrdinalIgnoreCase);
        void Add(string? parent, bool builtIn, bool dataOnly)
        {
            if (parent is null || !System.IO.Directory.Exists(parent))
                return;
            foreach (string folder in System.IO.Directory.GetDirectories(parent).Order(StringComparer.OrdinalIgnoreCase))
            {
                if (ExtensionInfo.TryLoad(folder, builtIn, dataOnly, message => Error?.Invoke(message)) is { } extension)
                    found[extension.Id] = extension;
            }
        }
        Add(builtInDirectory, true, true);
        foreach (string data in dataDirectories)
            Add(data, false, true);
        Add(directory, false, false);
        Extensions = [.. found.Values];
    }

    /// <summary>Installs a .vsix file.</summary>
    public ExtensionInfo Install(string vsixPath)
    {
        System.IO.Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, ".install-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (ZipArchive archive = ZipFile.OpenRead(vsixPath))
            {
                if (archive.Entries.Sum(entry => entry.Length) > MaximumSize)
                    throw new InvalidDataException("The extension is too large.");
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    string name = entry.FullName.Replace('\\', '/');
                    if (!name.StartsWith("extension/", StringComparison.OrdinalIgnoreCase) || name.EndsWith('/'))
                        continue;
                    string target = Path.GetFullPath(Path.Combine(temporary, name["extension/".Length..]));
                    if (!Workspace.IsInside(temporary, target))
                        throw new InvalidDataException($"The extension contains an unsafe path: {entry.FullName}");
                    System.IO.Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    entry.ExtractToFile(target);
                }
            }
            ExtensionInfo extension = ExtensionInfo.TryLoad(temporary)
                ?? throw new InvalidDataException("The file is not an extension: it has no valid package.json.");
            // The names become a folder name.
            if (extension.Id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || extension.Version.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new InvalidDataException("The extension has an invalid name.");
            string final = Path.Combine(directory, $"{extension.Id}-{extension.Version}");
            foreach (string old in FindInstalled(extension.Id))
                System.IO.Directory.Delete(old, true);
            System.IO.Directory.Move(temporary, final);
            return ExtensionInfo.TryLoad(final)!;
        }
        finally
        {
            if (System.IO.Directory.Exists(temporary))
                System.IO.Directory.Delete(temporary, true);
        }
    }

    public void Uninstall(string id)
    {
        foreach (string folder in FindInstalled(id))
            System.IO.Directory.Delete(folder, true);
    }

    private string[] FindInstalled(string id) => !System.IO.Directory.Exists(directory) ? [] : System.IO.Directory.GetDirectories(directory)
        .Where(folder => ExtensionInfo.TryLoad(folder) is { } extension && extension.Id.Equals(id, StringComparison.OrdinalIgnoreCase)
            && !Path.GetFileName(folder).StartsWith('.')).ToArray();
}

public sealed record RegistryExtension(string Id, string DisplayName, string Description, string Version, string DownloadUrl,
    string? Sha256Url, long Downloads, double? Rating);

/// <summary>A registry with the API of Open VSX, which VSCodium uses too.</summary>
public sealed class ExtensionRegistry(HttpClient http, string baseUrl)
{
    private readonly string root = baseUrl.TrimEnd('/');

    public async Task<IReadOnlyList<RegistryExtension>> SearchAsync(string query, int size = 40, CancellationToken cancellation = default)
    {
        string json = await http.GetStringAsync($"{root}/api/-/search?query={Uri.EscapeDataString(query)}&size={size}&sortBy="
            + (query.Length == 0 ? "downloadCount" : "relevance"), cancellation);
        return [.. Jsonc.ParseObject(json)["extensions"].Items().Select(Read).OfType<RegistryExtension>()];
    }

    /// <param name="id">publisher.name</param>
    /// <param name="cancellation">Stops the request.</param>
    public async Task<RegistryExtension?> GetAsync(string id, CancellationToken cancellation = default)
    {
        string[] parts = id.Split('.', 2);
        if (parts.Length != 2)
            return null;
        using HttpResponseMessage response = await http.GetAsync(
            $"{root}/api/{Uri.EscapeDataString(parts[0])}/{Uri.EscapeDataString(parts[1])}", cancellation);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        JsonObject details = Jsonc.ParseObject(await response.Content.ReadAsStringAsync(cancellation));
        // Extensions with native code have a package for each platform.
        if (details["downloads"].Get("win32-x64").AsString() is { } windows && details["files"] is JsonObject files
            && windows != files.GetString("download"))
        {
            files["download"] = windows;
            files.Remove("sha256");
        }
        return Read(details);
    }

    /// <summary>Downloads an extension with those that it depends on, and installs them.</summary>
    public async Task<ExtensionInfo> InstallAsync(string id, ExtensionStore store, Action<string>? progress = null,
        CancellationToken cancellation = default)
    {
        HashSet<string> done = new(StringComparer.OrdinalIgnoreCase);
        return await InstallAsync(id) ?? throw new InvalidOperationException($"The registry has no extension {id}.");

        async Task<ExtensionInfo?> InstallAsync(string wanted)
        {
            if (!done.Add(wanted) || await GetAsync(wanted, cancellation) is not { } item)
                return null;
            progress?.Invoke($"Downloading {item.Id} {item.Version}...");
            string file = Path.Combine(Path.GetTempPath(), $"soulmate-{Guid.NewGuid():N}.vsix");
            try
            {
                await using (Stream source = await http.GetStreamAsync(item.DownloadUrl, cancellation))
                await using (FileStream target = File.Create(file))
                    await source.CopyToAsync(target, cancellation);
                if (item.Sha256Url is not null)
                {
                    string expected = (await http.GetStringAsync(item.Sha256Url, cancellation)).Trim().Split(' ')[0];
                    await using FileStream check = File.OpenRead(file);
                    string actual = Convert.ToHexString(await SHA256.HashDataAsync(check, cancellation));
                    if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"The checksum of {item.Id} does not match.");
                }
                ExtensionInfo extension = await Task.Run(() => store.Install(file), cancellation);
                foreach (string dependency in extension.Manifest["extensionDependencies"].Strings().Concat(extension.Manifest["extensionPack"].Strings()))
                {
                    if (!store.Extensions.Any(known => known.Id.Equals(dependency, StringComparison.OrdinalIgnoreCase))
                        && !dependency.StartsWith("vscode.", StringComparison.OrdinalIgnoreCase)
                        && await InstallAsync(dependency) is null && !done.Contains(dependency))
                        progress?.Invoke($"{item.Id} needs {dependency}, which the registry does not have.");
                }
                return extension;
            }
            finally
            {
                File.Delete(file);
            }
        }
    }

    private static RegistryExtension? Read(JsonNode node) =>
        node.GetString("namespace") is { } publisher && node.GetString("name") is { } name && node["files"].GetString("download") is { } download
            ? new RegistryExtension($"{publisher}.{name}", node.GetString("displayName") ?? name, node.GetString("description") ?? "",
                node.GetString("version") ?? "", download, node["files"].GetString("sha256"),
                (long)(node["downloadCount"].AsNumber() ?? 0), node["averageRating"].AsNumber())
            : null;
}

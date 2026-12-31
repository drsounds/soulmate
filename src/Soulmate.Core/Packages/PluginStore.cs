using System.Text.Json;
using NuGet.Common;
using NuGet.Frameworks;
using NuGet.Packaging;
using NuGet.Packaging.Core;
using NuGet.Versioning;
using Soulmate.Core;

namespace DrSounds.Soulmate.Internal.Packages;

/// <summary>A plugin that came from NuGet.</summary>
public sealed record InstalledPlugin(string Id, string Version, string Title, string Description, string Authors);

/// <summary>What came out of an installation.</summary>
/// <param name="Plugin">The plugin.</param>
/// <param name="AssemblyPath">Its main assembly, which can be loaded now, or null if the old version is in use until the next start.</param>
public sealed record PluginInstallation(InstalledPlugin Plugin, string? AssemblyPath);

/// <summary>
/// The plugins from NuGet in the folder of the plugins. Each has a folder with the name of its package, which contains the main
/// assembly of the same name and everything that it needs, so that WFC finds it.
/// </summary>
/// <remarks>Windows does not let go of the files of a loaded plugin, so updates and removals wait in a folder for the next start.</remarks>
public sealed class PluginStore
{
    private const string ManifestName = "soulmate.package.json";
    private const string RemovalSuffix = ".remove";
    private const long MaximumSize = 500L << 20;
    /// <summary>What Soulmate itself is built for.</summary>
    private static readonly NuGetFramework Framework = NuGetFramework.Parse("net10.0-windows7.0");

    private readonly string directory, pending;
    private readonly IReadOnlyDictionary<string, NuGetVersion> host;

    /// <param name="directory">The folder of the plugins.</param>
    /// <param name="host">The packages that Soulmate brings, with their versions.</param>
    public PluginStore(string directory, IReadOnlyDictionary<string, Version>? host = null)
    {
        this.directory = directory;
        // WFC only looks for .pending\.pending.dll in it.
        pending = Path.Combine(directory, ".pending");
        this.host = (host ?? new Dictionary<string, Version>()).ToDictionary(item => item.Key, item => new NuGetVersion(item.Value.ToString(3)), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The installed plugins, with the versions that they have after the next start.</summary>
    public IReadOnlyList<InstalledPlugin> Installed
    {
        get
        {
            Dictionary<string, InstalledPlugin> found = new(StringComparer.OrdinalIgnoreCase);
            foreach (string parent in new[] { directory, pending }.Where(Directory.Exists))
            {
                foreach (string folder in Directory.GetDirectories(parent))
                {
                    if (ReadManifest(folder) is { } plugin && plugin.Id.Equals(Path.GetFileName(folder), StringComparison.OrdinalIgnoreCase))
                        found[plugin.Id] = plugin;
                }
            }
            return [.. found.Values.Where(plugin => !File.Exists(RemovalOf(plugin.Id))).OrderBy(plugin => plugin.Title, StringComparer.CurrentCultureIgnoreCase)];
        }
    }

    public InstalledPlugin? Find(string id) => Installed.FirstOrDefault(plugin => plugin.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether something waits for the next start.</summary>
    public bool NeedsRestart(string id) => Directory.Exists(Path.Combine(pending, id)) || File.Exists(RemovalOf(id));

    private string RemovalOf(string id) => Path.Combine(pending, id + RemovalSuffix);

    private static InstalledPlugin? ReadManifest(string folder)
    {
        try
        {
            string path = Path.Combine(folder, ManifestName);
            return File.Exists(path) && JsonSerializer.Deserialize<InstalledPlugin>(File.ReadAllText(path)) is { Id: not null, Version: not null } plugin ? plugin : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Installs the newest version of a plugin, or updates it, together with the packages that it needs.</summary>
    public async Task<PluginInstallation> InstallAsync(PackageFeed feed, string id, Action<string>? progress = null, CancellationToken cancellation = default)
    {
        if (PluginPackageId.TryParse(id) is null)
            throw new InvalidOperationException($"{id} is not a plugin for Soulmate. Those are named {PluginPackageId.Prefix}<VendorId>.<AppId>.");
        FeedPackage latest = await feed.GetLatestAsync(id, cancellation) ?? throw new InvalidOperationException($"{feed.Name} has no package {id}.");
        PackageIdentity package = new(latest.Id, latest.Version);
        progress?.Invoke($"Looking for what {latest.Title} needs...");
        IReadOnlyList<PackageIdentity> needed = await feed.ResolveAsync(package, Framework, host, cancellation);

        string staging = Path.Combine(pending, "staging-" + Guid.NewGuid().ToString("N")), content = Path.Combine(staging, "content"), file = Path.Combine(staging, "package.nupkg");
        Directory.CreateDirectory(content);
        try
        {
            InstalledPlugin? plugin = null;
            long size = 0;
            // The files of the plugin itself come last, so that they win.
            foreach (PackageIdentity item in needed.Append(package))
            {
                progress?.Invoke($"Downloading {item.Id} {item.Version}...");
                await feed.DownloadAsync(item.Id, item.Version, file, cancellation);
                await Task.Run(() =>
                {
                    using PackageArchiveReader reader = new(file);
                    size = Extract(reader, content, size);
                    if (item == package)
                        plugin = Check(reader, content, package);
                }, cancellation);
            }
            await File.WriteAllTextAsync(Path.Combine(content, ManifestName), JsonSerializer.Serialize(plugin), cancellation);
            return new PluginInstallation(plugin!, Place(plugin!.Id, content));
        }
        finally
        {
            Directory.Delete(staging, true);
        }
    }

    private static InstalledPlugin Check(PackageArchiveReader reader, string content, PackageIdentity expected)
    {
        NuspecReader nuspec = reader.NuspecReader;
        string id = nuspec.GetId();
        if (!id.Equals(expected.Id, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"The package {expected.Id} contains {id}.");
        // The name of the file decides about upper and lower case, because WFC looks for the name of the folder.
        string main = Directory.GetFiles(content, "*.dll").Select(path => Path.GetFileNameWithoutExtension(path)).FirstOrDefault(name => name.Equals(id, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException($"{id} is not a plugin for this Soulmate: it has no {id}.dll for .NET 10 or earlier.");
        return new InstalledPlugin(main, nuspec.GetVersion().ToNormalizedString(), nuspec.GetTitle() is { Length: > 0 } title ? title : id, nuspec.GetDescription() ?? "", nuspec.GetAuthors() ?? "");
    }

    /// <summary>Copies the files for this framework and for 64-bit Windows next to each other.</summary>
    private static long Extract(PackageArchiveReader reader, string content, long size)
    {
        string[] files = [.. reader.GetFiles()];
        List<(string Source, string Target)> copies = [];
        foreach (string root in new[] { "lib/", "runtimes/win/lib/", "runtimes/win-x64/lib/" })
        {
            // lib/<framework>/<file>
            var groups = files.Where(file => file.StartsWith(root, StringComparison.OrdinalIgnoreCase)).Select(file => (File: file, Parts: file[root.Length..].Split('/', 2)))
                .Where(item => item.Parts.Length == 2 && item.Parts[1].Length > 0).GroupBy(item => item.Parts[0], StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => NuGetFramework.ParseFolder(Uri.UnescapeDataString(group.Key)), group => group.ToArray());
            if (new FrameworkReducer().GetNearest(Framework, groups.Keys) is { } nearest)
                copies.AddRange(groups[nearest].Select(item => (item.File, item.Parts[1])));
        }
        foreach (string root in new[] { "runtimes/win/native/", "runtimes/win-x64/native/" })
            copies.AddRange(files.Where(file => file.StartsWith(root, StringComparison.OrdinalIgnoreCase)).Select(file => (file, file[root.Length..])));
        foreach ((string source, string target) in copies.Where(copy => Path.GetFileName(copy.Target) != "_._"))
        {
            string path = Path.GetFullPath(Path.Combine(content, target));
            if (!Workspace.IsInside(content, path))
                throw new InvalidDataException($"The package contains an unsafe path: {source}");
            if ((size += reader.GetEntry(source).Length) > MaximumSize)
                throw new InvalidDataException("The plugin is too large.");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Delete(path);
            reader.ExtractFile(source, path, NullLogger.Instance);
        }
        return size;
    }

    private string? Place(string id, string content)
    {
        string final = Path.Combine(directory, id), waiting = Path.Combine(pending, id);
        if (Directory.Exists(waiting))
            Directory.Delete(waiting, true);
        bool used = Directory.Exists(final);
        Directory.Move(content, used ? waiting : final);
        File.Delete(RemovalOf(id));
        return used ? null : Path.Combine(final, id + ".dll");
    }

    /// <summary>Removes a plugin at the next start.</summary>
    public void Uninstall(string id)
    {
        if (Find(id) is not { } plugin)
            throw new InvalidOperationException($"{id} is not installed.");
        Directory.CreateDirectory(pending);
        File.WriteAllText(RemovalOf(plugin.Id), "");
        string waiting = Path.Combine(pending, plugin.Id);
        if (Directory.Exists(waiting))
            Directory.Delete(waiting, true);
    }

    /// <summary>Finishes updates and removals. Call this before the plugins are loaded.</summary>
    /// <returns>What did not work, for example because another window uses the plugin. It is tried again at the next start.</returns>
    public IReadOnlyList<(string Id, Exception Error)> ApplyPending()
    {
        List<(string, Exception)> errors = [];
        if (!Directory.Exists(pending))
            return errors;
        foreach (string marker in Directory.GetFiles(pending, "*" + RemovalSuffix))
        {
            string id = Path.GetFileNameWithoutExtension(marker);
            Try(id, () =>
            {
                MoveAway(Path.Combine(directory, id));
                File.Delete(marker);
            });
        }
        foreach (string folder in Directory.GetDirectories(pending))
        {
            string id = Path.GetFileName(folder);
            if (ReadManifest(folder) is { } plugin && plugin.Id == id)
            {
                Try(id, () =>
                {
                    string final = Path.Combine(directory, id);
                    string? old = MoveAway(final);
                    try
                    {
                        Directory.Move(folder, final);
                    }
                    catch when (old is not null)
                    {
                        Directory.Move(old, final);
                        throw;
                    }
                });
            }
        }
        // Another Soulmate may be installing something right now, so only what is old is left over.
        foreach (string left in Directory.GetDirectories(pending, "old-*").Concat(Directory.GetDirectories(pending, "staging-*")
            .Where(folder => Directory.GetCreationTimeUtc(folder) < DateTime.UtcNow.AddDays(-1))))
            Try(Path.GetFileName(left), () => Directory.Delete(left, true));
        return errors;

        // A folder in use cannot be renamed, so nothing is deleted under a running Soulmate.
        string? MoveAway(string folder)
        {
            if (!Directory.Exists(folder))
                return null;
            string old = Path.Combine(pending, "old-" + Guid.NewGuid().ToString("N"));
            Directory.Move(folder, old);
            return old;
        }

        void Try(string id, Action action)
        {
            try
            {
                action();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                errors.Add((id, exception));
            }
        }
    }
}

using NuGet.Common;
using NuGet.Frameworks;
using NuGet.Packaging.Core;
using NuGet.Protocol;
using NuGet.Protocol.Core.Types;
using NuGet.Versioning;

namespace DrSounds.Soulmate.Internal.Packages;

/// <summary>A package that a feed offers.</summary>
public sealed record FeedPackage(string Id, NuGetVersion Version, string Title, string Description, string Authors, IReadOnlyList<string> Owners, long Downloads);

/// <summary>A NuGet feed: nuget.org, another server, or a folder with .nupkg files.</summary>
public sealed class PackageFeed(string source)
{
    public const string NuGetOrg = "https://api.nuget.org/v3/index.json";
    /// <summary>The account on nuget.org that publishes Soulmate.</summary>
    private const string ApplicationOwner = "drsounds";

    private readonly SourceRepository repository = Repository.Factory.GetCoreV3(source);

    public string Source => source;
    public string Name => Uri.TryCreate(source, UriKind.Absolute, out Uri? uri) && !uri.IsFile ? uri.Host : source;

    // An update has to be found as soon as it is there, and a plugin is only downloaded once.
    private static SourceCacheContext CreateCache() => new() { NoCache = true, DirectDownload = true };

    private async Task<T> GetAsync<T>(CancellationToken cancellation) where T : class, INuGetResource =>
        await repository.GetResourceAsync<T>(cancellation) ?? throw new InvalidOperationException($"{Name} is not a NuGet feed that Soulmate can use.");

    /// <summary>Finds plugins, which are the packages whose identifier follows the pattern.</summary>
    public async Task<IReadOnlyList<FeedPackage>> SearchPluginsAsync(string text, CancellationToken cancellation = default)
    {
        PackageSearchResource search = await GetAsync<PackageSearchResource>(cancellation);
        IEnumerable<IPackageSearchMetadata> found = await search.SearchAsync($"{PluginPackageId.Prefix.TrimEnd('.')} {text}".Trim(),
            new SearchFilter(includePrerelease: false), 0, 100, NullLogger.Instance, cancellation);
        return [.. found.Where(item => PluginPackageId.TryParse(item.Identity.Id) is not null).Select(Read)];
    }

    /// <summary>Gets the newest listed version of a package that is not a preview, or null.</summary>
    public async Task<FeedPackage?> GetLatestAsync(string id, CancellationToken cancellation = default)
    {
        PackageMetadataResource metadata = await GetAsync<PackageMetadataResource>(cancellation);
        using SourceCacheContext cache = CreateCache();
        IEnumerable<IPackageSearchMetadata> versions = await metadata.GetMetadataAsync(id, includePrerelease: false, includeUnlisted: false, cache, NullLogger.Instance, cancellation);
        return versions.MaxBy(item => item.Identity.Version) is { } latest ? Read(latest) : null;
    }

    /// <summary>Gets the newest version of Soulmate if it is newer than this one.</summary>
    /// <remarks>
    /// Anybody can publish a package with an unused name on nuget.org, and this one is an installer that is run. So it only counts
    /// there if it belongs to the account of Soulmate.
    /// </remarks>
    public async Task<FeedPackage?> GetApplicationUpdateAsync(Version current, CancellationToken cancellation = default)
    {
        if (await GetLatestAsync(PluginPackageId.Application, cancellation) is not { } latest || latest.Version <= new NuGetVersion(current.ToString(3)))
            return null;
        if (Name.EndsWith("nuget.org", StringComparison.OrdinalIgnoreCase))
        {
            // Only the search knows the owners.
            PackageSearchResource search = await GetAsync<PackageSearchResource>(cancellation);
            IEnumerable<IPackageSearchMetadata> found = await search.SearchAsync($"PackageId:{PluginPackageId.Application}", new SearchFilter(false), 0, 5, NullLogger.Instance, cancellation);
            if (!found.Any(item => item.Identity.Id.Equals(PluginPackageId.Application, StringComparison.OrdinalIgnoreCase)
                && Read(item).Owners.Contains(ApplicationOwner, StringComparer.OrdinalIgnoreCase)))
                return null;
        }
        return latest;
    }

    public async Task DownloadAsync(string id, NuGetVersion version, string path, CancellationToken cancellation = default)
    {
        FindPackageByIdResource packages = await GetAsync<FindPackageByIdResource>(cancellation);
        using SourceCacheContext cache = CreateCache();
        await using FileStream file = File.Create(path);
        if (!await packages.CopyNupkgToStreamAsync(id, version, file, cache, NullLogger.Instance, cancellation))
            throw new InvalidOperationException($"{Name} has no package {id} {version}.");
    }

    /// <summary>Finds everything that a package needs, without the package itself and without what Soulmate brings.</summary>
    /// <param name="package">The package.</param>
    /// <param name="framework">What the package has to run on.</param>
    /// <param name="host">The packages that Soulmate brings, with their versions.</param>
    /// <param name="cancellation">Stops the requests.</param>
    /// <exception cref="InvalidOperationException">Something is missing, or two packages need different versions.</exception>
    public async Task<IReadOnlyList<PackageIdentity>> ResolveAsync(PackageIdentity package, NuGetFramework framework, IReadOnlyDictionary<string, NuGetVersion> host,
        CancellationToken cancellation = default)
    {
        FindPackageByIdResource packages = await GetAsync<FindPackageByIdResource>(cancellation);
        using SourceCacheContext cache = CreateCache();
        Dictionary<string, NuGetVersion> chosen = new(StringComparer.OrdinalIgnoreCase) { [package.Id] = package.Version };
        List<(string By, PackageDependency Dependency)> needed = [];
        Queue<PackageIdentity> open = new([package]);
        while (open.TryDequeue(out PackageIdentity? current))
        {
            FindPackageByIdDependencyInfo information = await packages.GetDependencyInfoAsync(current.Id, current.Version, cache, NullLogger.Instance, cancellation)
                ?? throw new InvalidOperationException($"{Name} has no package {current.Id} {current.Version}.");
            foreach (PackageDependency dependency in NuGetFrameworkUtility.GetNearest(information.DependencyGroups, framework)?.Packages ?? [])
            {
                if (host.TryGetValue(dependency.Id, out NuGetVersion? present))
                {
                    if (dependency.VersionRange.MinVersion is { } minimum && minimum > present)
                        throw new InvalidOperationException($"{package.Id} {package.Version} needs {dependency.Id} {minimum}, but this Soulmate has {present}. Update Soulmate first.");
                    continue;
                }
                needed.Add((current.Id, dependency));
                if (chosen.TryGetValue(dependency.Id, out NuGetVersion? known) && (dependency.VersionRange.MinVersion is null || known >= dependency.VersionRange.MinVersion))
                    continue;
                // The lowest version that fits, as NuGet does it.
                NuGetVersion version = dependency.VersionRange.FindBestMatch(await packages.GetAllVersionsAsync(dependency.Id, cache, NullLogger.Instance, cancellation))
                    ?? throw new InvalidOperationException($"{current.Id} needs {dependency.Id} {dependency.VersionRange.PrettyPrint()}, which {Name} does not have.");
                chosen[dependency.Id] = version;
                open.Enqueue(new PackageIdentity(dependency.Id, version));
            }
        }
        if (needed.FirstOrDefault(item => !item.Dependency.VersionRange.Satisfies(chosen[item.Dependency.Id])) is { By: not null } conflict)
            throw new InvalidOperationException($"{conflict.By} needs {conflict.Dependency.Id} {conflict.Dependency.VersionRange.PrettyPrint()}, but another package needs {chosen[conflict.Dependency.Id]}.");
        chosen.Remove(package.Id);
        return [.. chosen.Select(item => new PackageIdentity(item.Key, item.Value))];
    }

    private static FeedPackage Read(IPackageSearchMetadata item) => new(item.Identity.Id, item.Identity.Version,
        string.IsNullOrWhiteSpace(item.Title) ? item.Identity.Id : item.Title, item.Description ?? "", item.Authors ?? "",
        (item.Owners ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), item.DownloadCount ?? 0);
}

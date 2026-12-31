using System.IO.Compression;

namespace DrSounds.Soulmate.Internal.Packages;

/// <summary>The package with the installer of Soulmate, tools/Soulmate-&lt;version&gt;-setup.exe.</summary>
public static class ApplicationPackage
{
    /// <summary>Downloads the installer into a folder, whose old content is deleted.</summary>
    /// <returns>The path of the installer.</returns>
    public static async Task<string> DownloadAsync(PackageFeed feed, FeedPackage package, string folder, CancellationToken cancellation = default)
    {
        if (Directory.Exists(folder))
            Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "package.nupkg"), setup = Path.Combine(folder, $"Soulmate-{package.Version}-setup.exe");
        await feed.DownloadAsync(package.Id, package.Version, file, cancellation);
        await Task.Run(() =>
        {
            using ZipArchive archive = ZipFile.OpenRead(file);
            ZipArchiveEntry entry = archive.Entries.FirstOrDefault(entry => entry.FullName.StartsWith("tools/", StringComparison.OrdinalIgnoreCase) && entry.Name.EndsWith("-setup.exe", StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidDataException($"{package.Id} {package.Version} contains no installer.");
            entry.ExtractToFile(setup);
        }, cancellation);
        File.Delete(file);
        return setup;
    }
}

using DrSounds.Soulmate.Internal.Packages;
using NuGet.Common;
using NuGet.Protocol;
using NuGet.Protocol.Core.Types;
namespace Soulmate.Tests;
public class TemporaryTests
{
    [Fact]
    public async Task Latest() => Assert.True((await new PackageFeed(PackageFeed.NuGetOrg).GetLatestAsync("DrSounds.WFC"))!.Version >= new NuGet.Versioning.NuGetVersion("0.3.3"));
    [Fact]
    public async Task Search()
    {
        var search = await Repository.Factory.GetCoreV3(PackageFeed.NuGetOrg).GetResourceAsync<PackageSearchResource>();
        string text = "";
        foreach (string query in new[] { "PackageId:DrSounds.WFC", "DrSounds.Soulmate.App", "DrSounds.WFC templates", "Microsoft.Extensions.Logging console" })
            text += $"@@ {query}: " + string.Join("; ", (await search.SearchAsync(query, new SearchFilter(false), 0, 8, NullLogger.Instance, default)).Select(i => $"{i.Identity} owners={i.Owners} {i.DownloadCount}")) + "\n";
        Assert.Null(await new PackageFeed(PackageFeed.NuGetOrg).GetApplicationUpdateAsync(new Version(0, 1, 0, 0)));
        Assert.Empty(await new PackageFeed(PackageFeed.NuGetOrg).SearchPluginsAsync(""));
        Assert.Fail(text);
    }
}

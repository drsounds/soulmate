using DrSounds.Soulmate.Internal.Packages;
using NuGet.Frameworks;
using NuGet.Packaging;
using NuGet.Packaging.Core;
using NuGet.Versioning;

namespace Soulmate.Tests;

/// <summary>Uses folders with .nupkg files, which NuGet treats like a server.</summary>
public class PackageTests
{
    private const string Id = "DrSounds.Soulmate.App.Acme.Tool";

    private static void Pack(TemporaryFolder feed, string id, string version, string[] files, params (string Id, string Range)[] dependencies)
    {
        PackageBuilder builder = new() { Id = id, Version = new NuGetVersion(version), Description = $"About {id}", Title = id.Split('.')[^1] };
        builder.Authors.Add("Acme");
        foreach (string file in files)
        {
            string source = feed.Write($"files/{id}/{version}/{file}", $"{id} {version} {file}");
            builder.Files.Add(new PhysicalPackageFile { SourcePath = source, TargetPath = file });
        }
        builder.DependencyGroups.Add(new PackageDependencyGroup(NuGetFramework.Parse("net8.0"), dependencies.Select(item => new PackageDependency(item.Id, VersionRange.Parse(item.Range)))));
        using FileStream stream = File.Create(Path.Combine(feed.Path, $"{id}.{version}.nupkg"));
        builder.Save(stream);
    }

    [Theory]
    [InlineData("DrSounds.Soulmate.App.Acme.Tool", true)]
    [InlineData("drsounds.soulmate.app.acme.tool", true)]
    [InlineData("DrSounds.Soulmate.App.Acme", false)]
    [InlineData("DrSounds.Soulmate.App.Acme.Tool.Feature", false)]
    [InlineData("DrSounds.Soulmate.App.Acme.2Tool", false)]
    [InlineData("DrSounds.Soulmate.App.Acme.Tool\n", false)]
    [InlineData("DrSounds.Soulmate.Internal.App", false)]
    [InlineData("Newtonsoft.Json", false)]
    public void KnowsTheNamesOfPlugins(string id, bool expected) => Assert.Equal(expected, PluginPackageId.TryParse(id) is not null);

    [Fact]
    public async Task FindsPlugins()
    {
        using TemporaryFolder folder = new();
        Pack(folder, Id, "1.0.0", [$"lib/net8.0/{Id}.dll"]);
        Pack(folder, Id, "1.1.0", [$"lib/net8.0/{Id}.dll"]);
        Pack(folder, Id, "2.0.0-beta", [$"lib/net8.0/{Id}.dll"]);
        Pack(folder, "DrSounds.Soulmate.App.Acme.Tool.Library", "1.0.0", ["lib/net8.0/Library.dll"]);
        PackageFeed feed = new(folder.Path);
        FeedPackage found = Assert.Single(await feed.SearchPluginsAsync(""));
        Assert.Equal((Id, "1.1.0", "Tool", "Acme"), (found.Id, found.Version.ToString(), found.Title, found.Authors));
        Assert.Equal("1.1.0", (await feed.GetLatestAsync(Id))!.Version.ToString());
        Assert.Null(await feed.GetLatestAsync("DrSounds.Soulmate.App.Acme.Other"));
    }

    [Fact]
    public async Task InstallsUpdatesAndRemovesAPlugin()
    {
        using TemporaryFolder folder = new(), plugins = new();
        Pack(folder, "Library", "1.0.0", ["lib/net462/Library.dll", "lib/netstandard2.0/Library.dll", "lib/netstandard2.0/de/Library.resources.dll",
            "runtimes/win-x64/native/native.dll", "runtimes/linux-x64/native/native.so"]);
        Pack(folder, "Library", "1.5.0", ["lib/netstandard2.0/Library.dll"]);
        Pack(folder, Id, "1.0.0", [$"lib/net8.0/{Id}.dll", $"lib/net472/{Id}.dll", "content/readme.txt"], ("Library", "1.0.0"), ("DrSounds.WFC", "0.3.0"));
        PackageFeed feed = new(folder.Path);
        PluginStore store = new(plugins.Path, new Dictionary<string, Version> { ["DrSounds.WFC"] = new(0, 3, 3, 0) });
        string Read(string name) => File.ReadAllText(Path.Combine(plugins.Path, Id, name));

        // An update waits, because the files of a loaded plugin are in use.
        PluginInstallation first = await store.InstallAsync(feed, Id);
        Assert.Equal(Path.Combine(plugins.Path, Id, Id + ".dll"), first.AssemblyPath);
        Assert.Equal(["de", Id + ".dll", "Library.dll", "native.dll", "soulmate.package.json"],
            Directory.GetFileSystemEntries(Path.Combine(plugins.Path, Id)).Select(path => Path.GetFileName(path)!).Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal($"{Id} 1.0.0 lib/net8.0/{Id}.dll", Read(Id + ".dll"));
        Assert.Equal("Library 1.0.0 lib/netstandard2.0/Library.dll", Read("Library.dll"));
        Assert.Equal("Tool", Assert.Single(store.Installed).Title);
        Assert.False(store.NeedsRestart(Id));

        Pack(folder, Id, "1.1.0", [$"lib/net8.0/{Id}.dll"]);
        Assert.Null((await store.InstallAsync(new PackageFeed(folder.Path), Id)).AssemblyPath);
        Assert.Equal("1.1.0", Assert.Single(store.Installed).Version);
        Assert.True(store.NeedsRestart(Id));
        Assert.StartsWith($"{Id} 1.0.0", Read(Id + ".dll"));
        Assert.Empty(store.ApplyPending());
        Assert.StartsWith($"{Id} 1.1.0", Read(Id + ".dll"));
        Assert.False(File.Exists(Path.Combine(plugins.Path, Id, "Library.dll")));
        Assert.False(store.NeedsRestart(Id));

        // Who changes their mind before the next start keeps the plugin.
        store.Uninstall(Id);
        Assert.Empty(store.Installed);
        await store.InstallAsync(new PackageFeed(folder.Path), Id);
        Assert.Empty(store.ApplyPending());
        Assert.Single(store.Installed);
        store.Uninstall(Id);
        Assert.Empty(store.ApplyPending());
        Assert.Equal([".pending"], Directory.GetFileSystemEntries(plugins.Path).Select(path => Path.GetFileName(path)!));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(plugins.Path, ".pending")));
    }

    [Fact]
    public async Task ExplainsWhyAPluginDoesNotFit()
    {
        using TemporaryFolder folder = new(), plugins = new();
        Pack(folder, "Library", "1.0.0", ["lib/net8.0/Library.dll"]);
        Pack(folder, "Library", "2.0.0", ["lib/net8.0/Library.dll"]);
        Pack(folder, "Other", "1.0.0", ["lib/net8.0/Other.dll"], ("Library", "2.0.0"));
        async Task<string> Fail(string id, string file, params (string, string)[] dependencies)
        {
            Pack(folder, id, "1.0.0", [file], dependencies);
            PluginStore store = new(plugins.Path, new Dictionary<string, Version> { ["DrSounds.WFC"] = new(0, 3, 3) });
            Exception exception = await Assert.ThrowsAnyAsync<Exception>(() => store.InstallAsync(new PackageFeed(folder.Path), id));
            Assert.Empty(store.Installed);
            Assert.True(exception is InvalidOperationException or InvalidDataException, exception.ToString());
            return exception.Message;
        }
        string Name(string app) => $"DrSounds.Soulmate.App.Acme.{app}";
        Assert.Contains("is not a plugin", await Fail("Acme.Tool", "lib/net8.0/Acme.Tool.dll"));
        Assert.Contains($"no {Name("A")}.dll", await Fail(Name("A"), "lib/net8.0/Tool.dll"));
        Assert.Contains($"no {Name("B")}.dll", await Fail(Name("B"), $"lib/net11.0/{Name("B")}.dll"));
        Assert.Contains("Update Soulmate first", await Fail(Name("C"), $"lib/net8.0/{Name("C")}.dll", ("DrSounds.WFC", "0.4.0")));
        Assert.Contains("does not have", await Fail(Name("D"), $"lib/net8.0/{Name("D")}.dll", ("Missing", "1.0.0")));
        Assert.Contains("another package needs 2.0.0", await Fail(Name("E"), $"lib/net8.0/{Name("E")}.dll", ("Library", "[1.0.0]"), ("Other", "1.0.0")));
    }

    [Fact]
    public async Task FindsAndDownloadsANewSoulmate()
    {
        using TemporaryFolder folder = new(), target = new();
        PackageFeed feed = new(folder.Path);
        Assert.Null(await feed.GetApplicationUpdateAsync(new Version(0, 2, 0, 0)));
        Pack(folder, PluginPackageId.Application, "0.3.0", ["tools/Soulmate-0.3.0-setup.exe"]);
        feed = new(folder.Path);
        Assert.Null(await feed.GetApplicationUpdateAsync(new Version(0, 3, 0, 0)));
        FeedPackage update = (await feed.GetApplicationUpdateAsync(new Version(0, 2, 0, 0)))!;
        string setup = await ApplicationPackage.DownloadAsync(feed, update, Path.Combine(target.Path, "update"));
        Assert.EndsWith("tools/Soulmate-0.3.0-setup.exe", File.ReadAllText(setup));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(setup)!));
    }
}

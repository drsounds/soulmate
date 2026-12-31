using System.Diagnostics;
using DrSounds.WFC;
using Microsoft.Win32;
using Soulmate;
using Soulmate.Core;

namespace DrSounds.Soulmate.Internal.Packages.Service.Updates;

/// <summary>A plugin that is installed, with a newer version from the feed.</summary>
public sealed record PluginUpdate(InstalledPlugin Installed, FeedPackage Latest);

/// <summary>Knows the plugins from NuGet, and finds updates for them and for Soulmate itself.</summary>
public sealed class PackageService : WFCService
{
    private static readonly Version Current = typeof(MainFrame).Assembly.GetName().Version!;
    private static string UpdateFolder => Path.Combine(Path.GetTempPath(), "soulmate-update");

    public PackageService(AppPaths paths)
    {
        Title = "Packages";
        Store = new PluginStore(paths.Plugins, new Dictionary<string, Version>
        {
            ["DrSounds.WFC"] = typeof(WFCApp).Assembly.GetName().Version!, [PluginPackageId.Application] = Current
        });
    }

    public PluginStore Store { get; }
    /// <summary>What <see cref="PluginStore.ApplyPending"/> could not do when the application started.</summary>
    public IReadOnlyList<(string Id, Exception Error)> StartErrors { get; private set; } = [];

    internal void ApplyPending() => StartErrors = Store.ApplyPending();

    /// <summary>Whether the installer has put this Soulmate where it is, so that it can also replace it.</summary>
    public static bool IsInstalled
    {
        get
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\Soulmate");
            return key?.GetValue("InstallLocation") is string { Length: > 0 } folder
                && Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)).Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Whether another Soulmate runs from the same folder. The installer could not replace its files.</summary>
    public static bool IsRunningTwice
    {
        get
        {
            Process[] processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Environment.ProcessPath));
            try
            {
                return processes.Any(process => process.Id != Environment.ProcessId && PathOf(process)?.Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase) == true);
            }
            finally
            {
                foreach (Process process in processes)
                    process.Dispose();
            }

            static string? PathOf(Process process)
            {
                try
                {
                    return process.MainModule?.FileName;
                }
                catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    // It belongs to another user, or has just ended.
                    return null;
                }
            }
        }
    }

    public async Task<IReadOnlyList<PluginUpdate>> FindPluginUpdatesAsync(PackageFeed feed, CancellationToken cancellation = default)
    {
        PluginUpdate?[] found = await Task.WhenAll(Store.Installed.Select(async plugin =>
            await feed.GetLatestAsync(plugin.Id, cancellation) is { } latest && NuGet.Versioning.NuGetVersion.TryParse(plugin.Version, out var version) && latest.Version > version
                ? new PluginUpdate(plugin, latest) : null));
        return [.. found.OfType<PluginUpdate>()];
    }

    public Task<FeedPackage?> FindApplicationUpdateAsync(PackageFeed feed, CancellationToken cancellation = default) => feed.GetApplicationUpdateAsync(Current, cancellation);

    public Task<string> DownloadApplicationAsync(PackageFeed feed, FeedPackage update, CancellationToken cancellation = default) =>
        ApplicationPackage.DownloadAsync(feed, update, UpdateFolder, cancellation);
}

using DrSounds.Soulmate.Internal.Packages;
using DrSounds.Soulmate.Internal.Packages.Service.Updates;

namespace Soulmate;

public sealed partial class MainFrame
{
    private bool checking;

    /// <summary>The plugins from NuGet. The application forgets its services when the window closes, while a request may still run.</summary>
    public PackageService Packages { get; private set; } = null!;

    public PackageFeed CreatePackageFeed() => new(Ide.Settings.GetString("soulmate.nuget.source") is { Length: > 0 } source ? source : PackageFeed.NuGetOrg);

    /// <summary>Looks for updates when Soulmate starts, unless update.mode turns it off. Nothing is shown if there is no network.</summary>
    private async Task CheckForUpdatesAtStartAsync()
    {
        if (IsDisposed || Ide.Settings.GetString("update.mode") is "none" or "manual" || !PackageService.IsInstalled && Packages.Store.Installed.Count == 0)
            return;
        try
        {
            await CheckForUpdatesAsync(false);
        }
        catch (Exception exception) when (!IsDisposed)
        {
            Ide.Write("Plugins", $"Updates could not be found: {exception.Message}");
        }
    }

    /// <param name="asked">Whether the user wants to know the result in any case.</param>
    private async Task CheckForUpdatesAsync(bool asked)
    {
        if (checking)
            return;
        checking = true;
        try
        {
            PackageFeed feed = CreatePackageFeed();
            IReadOnlyList<PluginUpdate> plugins = await Packages.FindPluginUpdatesAsync(feed);
            FeedPackage? update = asked || PackageService.IsInstalled ? await Packages.FindApplicationUpdateAsync(feed) : null;
            if (IsDisposed)
                return;
            if (plugins.Count > 0)
            {
                string text = plugins.Count == 1 ? $"{plugins[0].Installed.Title} {plugins[0].Latest.Version} is available." : $"{plugins.Count} plugins have updates.";
                Run(async () =>
                {
                    if (await notifications.ShowAsync("information", text, ["Show"]) == 0)
                    {
                        ShowPanel(PluginList);
                        PluginList.ShowUpdates();
                    }
                });
            }
            if (update is not null)
                Run(() => OfferUpdateAsync(feed, update));
            else if (asked && plugins.Count == 0)
                _ = notifications.ShowAsync("information", "Soulmate and its plugins are up to date.", []);
        }
        finally
        {
            checking = false;
        }
    }

    private async Task OfferUpdateAsync(PackageFeed feed, FeedPackage update)
    {
        if (!PackageService.IsInstalled)
        {
            // For example a build of a developer, which the installer would not replace.
            if (await notifications.ShowAsync("information", $"Soulmate {update.Version} is available.", ["Download"]) == 0)
                OpenUrl(Repository + "/releases");
            return;
        }
        if (await notifications.ShowAsync("information", $"Soulmate {update.Version} is available.", ["Update and Restart", "Later"]) != 0)
            return;
        IdleMessage = $"Downloading Soulmate {update.Version}...";
        string setup;
        try
        {
            setup = await Packages.DownloadApplicationAsync(feed, update);
        }
        finally
        {
            IdleMessage = "Ready";
        }
        if (IsDisposed)
            return;
        while (PackageService.IsRunningTwice)
        {
            if (await notifications.ShowAsync("warning", $"Close the other windows of Soulmate to install {update.Version}.", ["Try Again", "Cancel"]) != 0)
                return;
        }
        // The user can still cancel when a file is not saved.
        SoulmateApp app = (SoulmateApp)App;
        app.PendingSetup = setup;
        Close();
        if (!IsDisposed)
            app.PendingSetup = null;
    }
}

using DrSounds.Soulmate.Internal.Packages.Service.Updates;
using DrSounds.WFC;
using NuGet.Protocol.Core.Types;
using Soulmate;

namespace DrSounds.Soulmate.Internal.Packages.Feature.Plugins;

/// <summary>Finds plugins on NuGet, and installs, updates, and removes them.</summary>
public sealed class PluginsPane : IdePane
{
    private enum View { Installed, Available, Updates }

    private sealed record Item(string Id, string Name, string Version, string Description, string Details, bool IsInstalled, bool HasUpdate);

    private sealed class ItemList : ListBox
    {
        public ItemList() => DoubleBuffered = true;
    }

    private readonly TextBox search = new() { Dock = DockStyle.Top, PlaceholderText = "Search plugins on NuGet" };
    private readonly Label status = new() { Dock = DockStyle.Bottom, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ItemList list = new() { Dock = DockStyle.Fill, DrawMode = DrawMode.OwnerDrawFixed, BorderStyle = BorderStyle.None, IntegralHeight = false };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 400 };
    private readonly ToolStripButton install, uninstall;
    private CancellationTokenSource? stop;
    private TaskCompletionSource? operation;
    private View view;
    private bool busy, closing;

    public PluginsPane(MainFrame main) : base(main, "Plugins", "Plugins", "plugin")
    {
        ToolStrip strip = CreateStrip();
        install = AddButton(strip, "Install", null, () => _ = InstallSelectedAsync());
        uninstall = AddButton(strip, "Uninstall", null, () => _ = UninstallSelectedAsync());
        strip.Items.Add(new ToolStripSeparator());
        AddButton(strip, "Installed", null, () => Show(View.Installed));
        AddButton(strip, "Available", null, () => Show(View.Available));
        AddButton(strip, "Updates", null, ShowUpdates);
        status.Height = status.Font.Height + LogicalToDeviceUnits(8);
        list.ItemHeight = Font.Height * 3 + LogicalToDeviceUnits(12);
        Controls.AddRange([list, status, search, strip]);
        search.TextChanged += (_, _) =>
        {
            timer.Stop();
            timer.Start();
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            _ = RefreshAsync();
        };
        list.DrawItem += DrawItem;
        list.SelectedIndexChanged += (_, _) => UpdateButtons();
        list.Resize += (_, _) => list.Invalidate();
        list.MouseDoubleClick += (_, _) => _ = InstallSelectedAsync();
        UpdateButtons();
    }

    public int Count => list.Items.Count;
    public string Status => status.Text;
    /// <summary>The current install or uninstall, including its final refresh, if any.</summary>
    public Task PendingOperation => operation?.Task ?? Task.CompletedTask;

    private PackageService Service => Main.Packages;
    // A new one each time, because NuGet remembers what a folder contains.
    private PackageFeed Feed => Main.CreatePackageFeed();

    public void Search(string text) => search.Text = text;
    public void ShowUpdates() => Show(View.Updates);

    private void Show(View value)
    {
        view = value;
        search.Text = "";
        // Clearing the text would do it again.
        timer.Stop();
        _ = RefreshAsync();
    }

    private void UpdateButtons()
    {
        Item? item = list.SelectedItem as Item;
        install.Text = item is { HasUpdate: true } ? "Update" : "Install";
        install.Enabled = item is not null && (!item.IsInstalled || item.HasUpdate) && !busy;
        uninstall.Enabled = item is { IsInstalled: true } && !busy;
    }

    public async Task RefreshAsync()
    {
        if (closing)
            return;
        stop?.Cancel();
        using CancellationTokenSource source = new();
        stop = source;
        CancellationToken cancellation = source.Token;
        string text = search.Text.Trim();
        PackageFeed? feed = null;
        try
        {
            feed = Feed;
            Item[] items;
            string message;
            if (text.Length > 0 || view == View.Available)
            {
                status.Text = $"Searching {feed.Name}...";
                IReadOnlyList<FeedPackage> found = await feed.SearchPluginsAsync(text, cancellation);
                Dictionary<string, InstalledPlugin> installed = Service.Store.Installed.ToDictionary(plugin => plugin.Id, StringComparer.OrdinalIgnoreCase);
                items = [.. found.Select(package => new Item(package.Id, package.Title, package.Version.ToString(), package.Description, Describe(package), installed.ContainsKey(package.Id),
                    installed.TryGetValue(package.Id, out InstalledPlugin? plugin) && NuGet.Versioning.NuGetVersion.TryParse(plugin.Version, out var version) && package.Version > version))];
                message = items.Length == 0 ? "Nothing was found." : $"{items.Length} from {feed.Name}";
            }
            else if (view == View.Updates)
            {
                status.Text = "Looking for updates...";
                items = [.. (await Service.FindPluginUpdatesAsync(feed, cancellation)).Select(update => new Item(update.Installed.Id, update.Installed.Title,
                    $"{update.Installed.Version} → {update.Latest.Version}", update.Latest.Description, Describe(update.Latest), true, true))];
                message = items.Length == 0 ? "All plugins are up to date." : items.Length == 1 ? "1 update" : $"{items.Length} updates";
            }
            else
            {
                items = [.. Service.Store.Installed.Select(plugin => new Item(plugin.Id, plugin.Title, plugin.Version, plugin.Description,
                    Service.Store.NeedsRestart(plugin.Id) ? "Start Soulmate again to use this version" : plugin.Id, true, false))];
                message = items.Length == 0 ? "No plugins from NuGet are installed. Choose Available to find some." : $"{items.Length} installed";
            }
            if (cancellation.IsCancellationRequested || closing)
                return;
            status.Text = message;
            list.BeginUpdate();
            list.Items.Clear();
            list.Items.AddRange(items);
            list.EndUpdate();
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            if (!cancellation.IsCancellationRequested && !closing)
                status.Text = $"{feed?.Name ?? "The plugin feed"} could not be read: {exception.Message}";
        }
        finally
        {
            if (ReferenceEquals(stop, source))
                stop = null;
        }
        if (!closing)
            UpdateButtons();
    }

    // Everybody can use any name, so the owners tell who it is from. Other servers do not know them.
    private static string Describe(FeedPackage package) => $"by {(package.Owners.Count > 0 ? string.Join(", ", package.Owners) : package.Authors)}"
        + (package.Downloads > 0 ? $" - {package.Downloads:N0} downloads" : "") + $" - {package.Id}";

    private static bool IsExpected(Exception exception) => exception is NuGetProtocolException or HttpRequestException or IOException or InvalidDataException
        or InvalidOperationException or UnauthorizedAccessException or OperationCanceledException or ArgumentException or NuGet.Packaging.Core.PackagingException;

    private async Task InstallSelectedAsync()
    {
        if (busy || list.SelectedItem is not Item item || item is { IsInstalled: true, HasUpdate: false })
            return;
        if (!item.IsInstalled && MessageBox.Show(Main, $"Install {item.Name}?\n\n{item.Details}\n\nPlugins can do everything that you can do. Only install those that you trust.", "Plugins",
            MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK)
            return;
        await InstallAsync(item.Id);
    }

    /// <summary>Installs or updates a plugin, and starts it if it is new.</summary>
    public Task InstallAsync(string id) => RunAsync(async () =>
    {
        PluginInstallation installation = await Service.Store.InstallAsync(Feed, id, text => Ide.Post(() =>
        {
            if (!closing)
                status.Text = text;
        }));
        if (installation.AssemblyPath is null || Main.IsDisposed || Main.Disposing)
            return $"{installation.Plugin.Title} {installation.Plugin.Version} will be there after the next start.";
        IReadOnlyList<WFCPlugin> plugins = Main.App.Plugins.Load(installation.AssemblyPath);
        if (plugins.FirstOrDefault(plugin => plugin.Error is not null) is { } failed)
            throw new InvalidOperationException($"{failed.Title} is installed, but does not work: {failed.Error!.Message}", failed.Error);
        return $"{installation.Plugin.Title} is installed.";
    });

    private async Task UninstallSelectedAsync()
    {
        if (!busy && list.SelectedItem is Item { IsInstalled: true } item
            && MessageBox.Show(Main, $"Uninstall {item.Name}?", "Plugins", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK)
            await UninstallAsync(item.Id);
    }

    /// <summary>Stops a plugin now. Its files are deleted at the next start.</summary>
    public Task UninstallAsync(string id) => RunAsync(() =>
    {
        string folder = Path.Combine(Ide.Paths.Plugins, id);
        string title = Service.Store.Find(id)?.Title ?? id;
        foreach (WFCPlugin plugin in Main.App.Plugins.All.Where(plugin => Path.GetDirectoryName(plugin.FilePath)?.Equals(folder, StringComparison.OrdinalIgnoreCase) == true).ToArray())
            Main.App.Plugins.Unregister(plugin);
        Service.Store.Uninstall(id);
        return Task.FromResult($"{title} is uninstalled.");
    });

    private async Task RunAsync(Func<Task<string>> action)
    {
        if (busy || closing)
            return;
        busy = true;
        TaskCompletionSource completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        operation = completed;
        try
        {
            UpdateButtons();
            string message;
            try
            {
                message = await action();
            }
            // The code of the plugin runs too, and can throw anything.
            catch (Exception exception)
            {
                message = exception.Message;
                Ide.Write("Plugins", exception.ToString());
            }
            if (!closing)
            {
                await RefreshAsync();
                if (!closing)
                    status.Text = message;
            }
        }
        finally
        {
            busy = false;
            try
            {
                if (!closing)
                    UpdateButtons();
            }
            finally
            {
                if (ReferenceEquals(operation, completed))
                    operation = null;
                completed.TrySetResult();
            }
        }
    }

    private void DrawItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0)
            return;
        Item item = (Item)list.Items[e.Index];
        bool selected = e.State.HasFlag(DrawItemState.Selected);
        WFCColorTable colors = WFCVisualManager.GetInstance().ColorTable;
        using (SolidBrush brush = new(selected ? colors.MenuItemSelected : list.BackColor))
            e.Graphics.FillRectangle(brush, e.Bounds);
        Color fore = selected ? colors.MenuSelectedText : list.ForeColor;
        int gap = LogicalToDeviceUnits(6), size = LogicalToDeviceUnits(16), line = Font.Height + 1;
        e.Graphics.DrawImage(Icons.Get("plugin", size), e.Bounds.X + gap, e.Bounds.Y + gap, size, size);
        Rectangle bounds = Rectangle.FromLTRB(e.Bounds.X + size + 2 * gap, e.Bounds.Y + gap, e.Bounds.Right - gap, e.Bounds.Y + gap + line);
        const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
        using (Font bold = new(Font, FontStyle.Bold))
            TextRenderer.DrawText(e.Graphics, $"{item.Name}  {item.Version}{(item.IsInstalled && !item.HasUpdate ? "  ✓" : "")}", bold, bounds, fore, flags);
        bounds.Offset(0, line);
        TextRenderer.DrawText(e.Graphics, item.Description.ReplaceLineEndings(" "), Font, bounds, fore, flags);
        bounds.Offset(0, line);
        TextRenderer.DrawText(e.Graphics, item.Details, Font, bounds, selected ? fore : colors.DisabledText, flags);
        using Pen pen = new(colors.PaneBorder);
        e.Graphics.DrawLine(pen, e.Bounds.X, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            closing = true;
            stop?.Cancel();
            timer.Dispose();
        }
        base.Dispose(disposing);
    }
}

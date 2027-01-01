using DrSounds.WFC;
using Soulmate.Core;

namespace Soulmate;

/// <summary>Finds extensions in the registry, and installs and removes them.</summary>
public sealed class ExtensionsPane : IdePane
{
    private sealed record Item(string Id, string Name, string Version, string Description, string Details, bool IsInstalled, bool CanUninstall);

    private sealed class ItemList : ListBox
    {
        public ItemList() => DoubleBuffered = true;
    }

    private readonly TextBox search = new() { Dock = DockStyle.Top, PlaceholderText = "Search extensions" };
    private readonly Label status = new() { Dock = DockStyle.Bottom, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ItemList list = new() { Dock = DockStyle.Fill, DrawMode = DrawMode.OwnerDrawFixed, BorderStyle = BorderStyle.None, IntegralHeight = false };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 400 };
    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(60) };
    private readonly ToolStripButton install, uninstall;
    private CancellationTokenSource? stop;
    private bool busy;
    private bool closing;
    private int operations;

    public ExtensionsPane(MainFrame main) : base(main, "Extensions", "Extensions", "extensions")
    {
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Soulmate");
        ToolStrip strip = CreateStrip();
        install = AddButton(strip, "Install", null, () => _ = InstallSelectedAsync());
        uninstall = AddButton(strip, "Uninstall", null, () => _ = UninstallSelectedAsync());
        strip.Items.Add(new ToolStripSeparator());
        AddButton(strip, "Installed", null, () => search.Text = "");
        AddButton(strip, "Popular", null, () => search.Text = "@popular");
        AddButton(strip, "Recommended", null, () => search.Text = "@recommended");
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
        Ide.ExtensionsChanged += Reload;
        Reload();
    }

    public int Count => list.Items.Count;
    private void Reload() => _ = RefreshAsync();

    public void Search(string text) => search.Text = text;

    private ExtensionRegistry Registry => new(http, Ide.Settings.GetString("soulmate.registry"));

    private void UpdateButtons()
    {
        Item? item = list.SelectedItem as Item;
        install.Enabled = item is { IsInstalled: false } && !busy;
        uninstall.Enabled = item is { CanUninstall: true } && !busy;
    }

    private async Task RefreshAsync()
    {
        if (closing)
            return;
        stop?.Cancel();
        using CancellationTokenSource source = new();
        stop = source;
        CancellationToken cancellation = source.Token;
        operations++;
        string text = search.Text.Trim();
        try
        {
            Item[] items;
            if (text.Length == 0)
            {
                items = [.. Ide.Store.Extensions.Where(extension => !extension.IsBuiltIn).OrderBy(extension => extension.DisplayName).Select(extension =>
                    new Item(extension.Id, extension.DisplayName, extension.Version, extension.Description,
                        extension.DataOnly ? $"{extension.Publisher} - from VSCodium, for its themes and grammars" : extension.Publisher, true, !extension.DataOnly))];
                status.Text = items.Length == 0 ? "No extensions are installed. Search to find some." : $"{items.Length} installed";
            }
            else
            {
                status.Text = "Searching the registry...";
                IReadOnlyList<RegistryExtension> found = text switch
                {
                    "@popular" => await Registry.SearchAsync("", cancellation: cancellation),
                    "@recommended" => await GetRecommendedAsync(cancellation),
                    _ => await Registry.SearchAsync(text, cancellation: cancellation)
                };
                items = [.. found.Select(extension => new Item(extension.Id, extension.DisplayName, extension.Version, extension.Description,
                    $"{extension.Id} - {extension.Downloads:N0} downloads" + (extension.Rating is { } rating ? $" - {rating:0.0} of 5" : ""),
                    FindInstalled(extension.Id) is not null, FindInstalled(extension.Id) is not null))];
                if (!cancellation.IsCancellationRequested && !closing)
                    status.Text = items.Length == 0 ? "Nothing was found." : $"{items.Length} from {new Uri(Ide.Settings.GetString("soulmate.registry")).Host}";
            }
            if (cancellation.IsCancellationRequested || closing)
                return;
            list.BeginUpdate();
            list.Items.Clear();
            list.Items.AddRange(items);
            list.EndUpdate();
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or UriFormatException)
        {
            if (!cancellation.IsCancellationRequested && !closing)
                status.Text = $"The registry could not be reached: {exception.Message}";
        }
        finally
        {
            if (ReferenceEquals(stop, source))
                stop = null;
            EndOperation();
        }
        if (!closing)
            UpdateButtons();
    }

    private ExtensionInfo? FindInstalled(string id) =>
        Ide.Store.Extensions.FirstOrDefault(extension => extension is { IsBuiltIn: false, DataOnly: false } && extension.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    /// <summary>The recommendations of .vscode/extensions.json and of the workspace file.</summary>
    public static IReadOnlyList<string> GetRecommendations(Workspace workspace)
    {
        var sections = workspace.Folders.Select(folder => Jsonc.TryReadObject(Path.Combine(folder.VSCodeDirectory, "extensions.json")))
            .Append(workspace.GetSection("extensions")).ToArray();
        HashSet<string> unwanted = new(sections.SelectMany(section => section?["unwantedRecommendations"].Strings() ?? []), StringComparer.OrdinalIgnoreCase);
        return [.. sections.SelectMany(section => section?["recommendations"].Strings() ?? []).Where(id => !unwanted.Contains(id)).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    private async Task<IReadOnlyList<RegistryExtension>> GetRecommendedAsync(CancellationToken cancellation)
    {
        ExtensionRegistry registry = Registry;
        RegistryExtension?[] found = await Task.WhenAll(GetRecommendations(Ide.Workspace).Select(id => registry.GetAsync(id, cancellation)));
        return [.. found.OfType<RegistryExtension>()];
    }

    private async Task InstallSelectedAsync()
    {
        if (list.SelectedItem is Item { IsInstalled: false } item)
            await InstallAsync(item.Id);
    }

    public Task InstallAsync(string id) => RunAsync($"{id} is installed.", () => Registry.InstallAsync(id, Ide.Store, text => Ide.Post(() =>
    {
        if (!closing)
            status.Text = text;
    })));

    public Task InstallFileAsync(string path) => RunAsync($"{Path.GetFileName(path)} is installed.", () => Task.Run(() => Ide.Store.Install(path)));

    private async Task UninstallSelectedAsync()
    {
        if (busy || list.SelectedItem is not Item { CanUninstall: true } item || MessageBox.Show(Main, $"Uninstall {item.Name}?", "Extensions",
            MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
            return;
        await RunAsync($"{item.Name} is uninstalled.", async () =>
        {
            // Windows cannot delete files that Deno still uses.
            if (Ide.Extensions is { } host)
                await host.StopAsync();
            await Task.Run(() => Ide.Store.Uninstall(item.Id));
        });
    }

    private async Task RunAsync(string message, Func<Task> action)
    {
        if (busy || closing)
            return;
        busy = true;
        operations++;
        UpdateButtons();
        try
        {
            await action();
            await Ide.ReloadExtensionsAsync();
            await RefreshAsync();
            if (!closing)
                status.Text = message;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or TaskCanceledException)
        {
            if (!closing)
                status.Text = exception.Message;
            Ide.Write("Extensions", exception.Message);
        }
        finally
        {
            busy = false;
            if (!closing)
                UpdateButtons();
            EndOperation();
        }
    }

    private void EndOperation()
    {
        operations--;
        if (closing && operations == 0)
            http.Dispose();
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
        e.Graphics.DrawImage(Icons.Get("extensions", size), e.Bounds.X + gap, e.Bounds.Y + gap, size, size);
        Rectangle bounds = Rectangle.FromLTRB(e.Bounds.X + size + 2 * gap, e.Bounds.Y + gap, e.Bounds.Right - gap, e.Bounds.Y + gap + line);
        const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
        using (Font bold = new(Font, FontStyle.Bold))
            TextRenderer.DrawText(e.Graphics, $"{item.Name}  {item.Version}{(item.IsInstalled ? "  ✓" : "")}", bold, bounds, fore, flags);
        bounds.Offset(0, line);
        TextRenderer.DrawText(e.Graphics, item.Description, Font, bounds, fore, flags);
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
            Ide.ExtensionsChanged -= Reload;
            stop?.Cancel();
            timer.Dispose();
            if (operations == 0)
                http.Dispose();
        }
        base.Dispose(disposing);
    }
}

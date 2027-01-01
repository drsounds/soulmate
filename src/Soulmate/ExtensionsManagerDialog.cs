using DrSounds.Soulmate.Internal.Packages.Feature.Plugins;

namespace Soulmate;

/// <summary>Manages VS Code extensions and Soulmate plugins in one window.</summary>
public sealed class ExtensionsManagerDialog : Form
{
    private readonly MainFrame main;
    private readonly PluginsPane plugins;

    private ExtensionsManagerDialog(MainFrame main)
    {
        this.main = main;
        Text = "Extensions and Plugins";
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;
        Size = LogicalToDeviceUnits(new Size(850, 600));
        MinimumSize = LogicalToDeviceUnits(new Size(500, 350));

        TabControl tabs = new() { Dock = DockStyle.Fill };
        TabPage extensionsPage = new("Extensions");
        TabPage pluginsPage = new("Plugins");
        ExtensionsPane extensions = new(main) { Dock = DockStyle.Fill };
        plugins = new PluginsPane(main) { Dock = DockStyle.Fill };
        extensionsPage.Controls.Add(extensions);
        pluginsPage.Controls.Add(plugins);
        tabs.TabPages.AddRange([extensionsPage, pluginsPage]);

        Button close = new() { Text = "Close", DialogResult = DialogResult.Cancel, AutoSize = true, Anchor = AnchorStyles.Right };
        FlowLayoutPanel buttons = new() { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
        buttons.Controls.Add(close);
        Controls.Add(tabs);
        Controls.Add(buttons);
        CancelButton = close;
        AppearanceDialogFrame.Apply(this, main.Ide);
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        await RefreshPluginsAsync(main, plugins);
    }

    private static async Task RefreshPluginsAsync(MainFrame main, PluginsPane pane)
    {
        try
        {
            await pane.RefreshAsync();
        }
        catch (Exception exception)
        {
            main.Ide.Write("Plugins", exception.ToString());
        }
    }

    private static async Task RefreshMainAfterAsync(MainFrame main, Task pending)
    {
        await pending;
        if (!main.IsDisposed && !main.Disposing && !main.PluginList.IsDisposed && !main.PluginList.Disposing)
            await RefreshPluginsAsync(main, main.PluginList);
    }

    /// <summary>Shows the manager modally and refreshes the main plugin pane afterward.</summary>
    public static void ShowFor(MainFrame main)
    {
        ArgumentNullException.ThrowIfNull(main);
        using ExtensionsManagerDialog dialog = new(main);
        try
        {
            dialog.ShowDialog(main);
        }
        finally
        {
            Task pending = dialog.plugins.PendingOperation;
            dialog.Dispose();
            _ = RefreshMainAfterAsync(main, pending);
        }
    }
}

using DrSounds.WFC;

namespace Soulmate;

/// <summary>
/// A panel that a plugin adds to a side bar, with a command in the View menu. Register it in <see cref="WFCPlugin.OnActivate"/>.
/// </summary>
public abstract class PanelFeature : WFCFeature
{
    private readonly SideBar bar;
    private WFCDockablePane? panel;
    private MainFrame? main;

    /// <param name="title">The title of the tab and of the command.</param>
    /// <param name="bar">Where the panel is until the user moves it.</param>
    protected PanelFeature(string title, SideBar bar = SideBar.Secondary)
    {
        Title = title;
        this.bar = bar;
        ShowCommand = RegisterCommand("Show");
        CommandMap.OnCommand(ShowCommand, () => main?.ShowPanel(panel!));
        CommandMap.OnUpdateCommandUI(ShowCommand, state =>
        {
            state.Enable(panel is not null);
            state.SetCheck(panel is not null && main?.IsPanelVisible(panel) == true);
        });
    }

    /// <summary>The command that brings the panel to the front.</summary>
    public WFCCommand ShowCommand { get; }

    /// <summary>Creates the panel, for example an <see cref="IdePane"/>, which has the colors of the theme.</summary>
    protected abstract WFCDockablePane CreatePanel(MainFrame main);

    protected override void OnAttachFrame(WFCFrameContext context)
    {
        if (context.Frame is not MainFrame frame)
            return;
        WFCDockablePane created = CreatePanel(frame);
        // The name identifies the panel in the saved layout.
        if (created.Name.Length == 0)
            created.Name = Id;
        if (created.Text.Length == 0)
            created.Text = Title;
        frame.AddPanel(context, created, bar);
        context.AddMenuCommand("&View", ShowCommand, Title.Replace("&", "&&"));
        (main, panel) = (frame, created);
    }

    protected override void OnDetachFrame(WFCFrame frame) => (main, panel) = (null, null);
}

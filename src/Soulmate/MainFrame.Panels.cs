using DrSounds.WFC;
using Soulmate.Core;

namespace Soulmate;

/// <summary>The two side bars of VS Code. The primary one is at the left, unless workbench.sideBar.location says otherwise.</summary>
public enum SideBar { Primary, Secondary }

public sealed partial class MainFrame
{
    private const string LocationSetting = "workbench.sideBar.location";
    private readonly List<(WFCDockablePane Pane, Func<DockPlace> Usual)> panels = [];

    /// <summary>The side where the layout has the primary side bar now.</summary>
    public DockPlace PrimarySide { get; private set; } = DockPlace.Left;
    public DockPlace SideOf(SideBar bar) => (bar == SideBar.Primary) == (PrimarySide == DockPlace.Left) ? DockPlace.Left : DockPlace.Right;
    public bool IsSideBarVisible(SideBar bar) => Docks.Layout[SideOf(bar)].IsShown;

    /// <summary>All panels, also those that are hidden.</summary>
    public IReadOnlyList<WFCDockablePane> Panels => [.. panels.Select(panel => panel.Pane)];
    public DockPlace PlaceOf(WFCDockablePane pane) => Docks.Layout.RegionOf(TabOf(pane)).Place;
    /// <summary>Whether the panel has a tab, although another one can be in front of it.</summary>
    public bool IsPanelVisible(WFCDockablePane pane) => Docks.Find(pane) is { } item && Docks.Layout.IsShown(item);
    private DockItem TabOf(WFCDockablePane pane) => Docks.Find(pane) ?? throw new ArgumentException($"{pane.Text} is not a panel of this window.", nameof(pane));

    /// <summary>The tab for commands about tabs: the one that was used last, or that of the active editor.</summary>
    public DockItem? ActiveTab => Docks.ActiveItem is { } item && Docks.Layout.IsShown(item) ? item : Docks.Find(ActiveEditor);

    // --- Set up ----------------------------------------------------------------------------------

    private DockWorkspace CreateDocks()
    {
        PrimarySide = state.GetString("sideBarLocation") == "right" ? DockPlace.Right : DockPlace.Left;
        DockWorkspace docks = new(this, DockLayout.Load(state["layout"]), LogicalToDeviceUnits(new Size(270, 220)), () =>
        [
            ("Go to File", KeyText(IdeCommand.GoToFile)), ("Show All Commands", KeyText(IdeCommand.CommandPalette)),
            ("Open Folder", KeyText(IdeCommand.OpenFolder)), ("Find in Files", KeyText(IdeCommand.FindInFiles))
        ], HandleKey);
        docks.Activated += item =>
        {
            if (DockTab.Of(item)?.Control is EditorView { TextDocument: { } document } view && view != ActiveEditor)
                Select(document);
            else if (DockTab.Of(item)?.Control is WFCView custom && customDocuments.FirstOrDefault(entry => entry.Value.View == custom).Key is { } selected)
                Select(selected);
        };
        docks.CloseRequested += items => CloseTabs(items);
        docks.MenuRequested += ShowTabMenu;
        // What plugins see of their panes.
        docks.Changed += () =>
        {
            panels.ForEach(panel => panel.Pane.ShowPane(IsPanelVisible(panel.Pane)));
            extensionTrees.Values.ToList().ForEach(pane => pane.SetVisible(IsPanelVisible(pane)));
        };
        return docks;
    }

    private void CreatePanels()
    {
        AddPanel(Explorer, () => SideOf(SideBar.Primary));
        AddPanel(Search, () => SideOf(SideBar.Primary));
        AddPanel(ExtensionList, () => SideOf(SideBar.Primary));
        // Few people need it all the time, so it has no tab until it is opened.
        bool isNew = Docks.Layout.Find(PluginList.Name) is null;
        AddPanel(PluginList, () => SideOf(SideBar.Primary));
        if (isNew)
            Docks.Layout.Close(TabOf(PluginList));
        AddPanel(Outline, () => SideOf(SideBar.Secondary));
        AddPanel(ProblemList, () => DockPlace.Bottom);
        AddPanel(OutputText, () => DockPlace.Bottom);
        ApplySideBarLocation();
        Docks.Update();
    }

    private void AddPanel(WFCDockablePane pane, Func<DockPlace> usual)
    {
        void Focus()
        {
            if (!pane.ContainsFocus && !pane.SelectNextControl(null, true, true, true, false))
                pane.Focus();
        }
        Docks.Layout.Add(pane.Name, new DockTab(pane, () => pane.Text, pane.Image, null, Focus), usual());
        pane.TextChanged += (_, _) => Docks.TitlesChanged();
        panels.Add((pane, usual));
    }

    /// <summary>Adds the panel of a plugin as a tab of a side bar. Where the user has moved it wins.</summary>
    internal void AddPanel(WFCFrameContext context, WFCDockablePane pane, SideBar bar)
    {
        AddPanel(pane, () => SideOf(bar));
        Docks.Update();
        context.OnDetach(() =>
        {
            // The layout remembers the place, in case that the plugin comes back.
            if (Docks.Find(pane) is { } item)
                item.Content = null;
            panels.RemoveAll(panel => panel.Pane == pane);
            Docks.Update();
            pane.Dispose();
        });
    }

    /// <summary>Tells what went wrong with plugins.</summary>
    private void PluginsLoaded()
    {
        (string Name, Exception Error)[] failures = [.. App.Plugins.LoadErrors.Select(error => (error.FilePath, error.Exception)),
            .. Packages.StartErrors,
            .. App.Plugins.All.Where(plugin => plugin.Error is not null).Select(plugin => (plugin.Title, plugin.Error!))];
        foreach ((string name, Exception error) in failures)
            Ide.Write("Plugins", $"{name} could not be loaded: {error}");
        if (failures.Length > 0)
            _ = notifications.ShowAsync("warning", $"{(failures.Length == 1 ? "A plugin" : $"{failures.Length} plugins")} could not be loaded. The Output pane has the details.", []);
    }

    private void SaveLayout()
    {
        state["sideBarLocation"] = PrimarySide == DockPlace.Right ? "right" : "left";
        state["layout"] = Docks.Layout.Save(item => !item.Name.StartsWith(UntitledPrefix));
    }

    // --- Commands --------------------------------------------------------------------------------

    /// <summary>While a panel has the focus, it gets commands first, for example Copy.</summary>
    public override bool OnCmdMsg(WFCCommandMessage message) =>
        // Can be called by the constructor of the base class.
        DockTab.Of(Docks?.FocusedItem)?.Control is WFCDockablePane pane && pane.OnCmdMsg(message)
        || base.OnCmdMsg(message);

    /// <summary>Brings a panel to the front, and shows its side if it was hidden.</summary>
    public void ShowPanel(WFCDockablePane pane, bool activate = true)
    {
        if (activate)
            Docks.Activate(TabOf(pane));
        else
            Docks.Show(TabOf(pane));
    }

    private void TogglePanel(WFCDockablePane pane)
    {
        if (pane.ContainsFocus && IsPanelVisible(pane))
            CloseTabs([TabOf(pane)]);
        else
            ShowPanel(pane);
    }

    public void ToggleSideBar(SideBar bar)
    {
        DockPlace side = SideOf(bar);
        bool focused = Docks.FocusedItem is { } item && Docks.Layout.RegionOf(item).Place == side;
        if (!Docks.Layout.Toggle(side))
        {
            _ = notifications.ShowAsync("information", $"There is no tab at the {side.ToString().ToLowerInvariant()}. Drag one there, or choose View > Move Tab.", []);
            return;
        }
        Docks.Update();
        if (focused)
            FocusEditor();
    }

    /// <summary>Shows the active editor if another tab is in front of it, so that commands do not change what the user cannot see.</summary>
    private void RevealEditor()
    {
        if (Docks.Find(ActiveEditor) is { } item && (item.Group!.Active != item || !Docks.Layout.IsShown(item)))
            Docks.Activate(item);
    }

    /// <summary>Whether a tab is one that the commands for the next and previous tab go to.</summary>
    private bool IsMainTab(DockItem item) => Docks.Layout.IsShown(item) && (DockTab.Of(item)?.Control is EditorView || Docks.Layout.RegionOf(item).Place is DockPlace.Main or DockPlace.Window);

    private void SelectNextTab(int direction)
    {
        DockItem[] items = [.. Docks.Layout.Items.Where(IsMainTab)];
        if (items.Length == 0)
            return;
        int index = Array.IndexOf(items, ActiveTab);
        if (index < 0)
            index = Array.IndexOf(items, Docks.Find(ActiveEditor));
        Docks.Activate(items[index < 0 ? 0 : (index + direction + items.Length) % items.Length]);
    }

    // --- Move ------------------------------------------------------------------------------------

    private static string Describe(DockPlace place) => place switch
    {
        DockPlace.Main => "Main View", DockPlace.Left => "Left Side", DockPlace.Right => "Right Side", DockPlace.Top => "Top", DockPlace.Bottom => "Bottom", _ => "New Window"
    };

    private IEnumerable<DockPlace> PlacesFor(DockItem item)
    {
        DockPlace current = Docks.Layout.RegionOf(item).Place;
        return new[] { DockPlace.Main, DockPlace.Left, DockPlace.Right, DockPlace.Bottom, DockPlace.Window }.Where(place => place != current);
    }

    /// <summary>Moves a file or a panel to the main view, to a side, or to a window. It gets a tab if others are there.</summary>
    public void MoveTab(DockItem item, DockPlace place)
    {
        if (place == DockPlace.Window)
        {
            MoveTabToWindow(item);
            return;
        }
        if (Docks.Layout.RegionOf(item).Place == place)
            return;
        Docks.Layout.Move([item], place);
        Docks.Activate(item);
    }

    public void MovePanel(WFCDockablePane pane, DockPlace place) => MoveTab(TabOf(pane), place);

    private void MoveTabToWindow(DockItem item)
    {
        Size size = LogicalToDeviceUnits(DockTab.Of(item)?.Control is EditorView ? new Size(700, 500) : new Size(340, 440));
        Docks.Float([item], new Rectangle(new Point(Left + (Width - size.Width) / 2, Top + (Height - size.Height) / 2), size));
    }

    /// <summary>Puts a tab beside the others of its group.</summary>
    public void SplitTab(DockItem item, DockZone zone)
    {
        if (Docks.Layout.Move([item], item.Group!, zone))
            Docks.Activate(item);
    }

    /// <summary>Moves the active tab into the group beside it, or into a new one if it is in the last group.</summary>
    private void MoveTabToGroup(int direction)
    {
        DockItem item = ActiveTab!;
        DockGroup[] groups = [.. Docks.Layout.RegionOf(item).Groups.Where(group => group.IsShown)];
        int index = Array.IndexOf(groups, item.Group) + direction;
        if (index < 0 || index >= groups.Length)
            SplitTab(item, direction > 0 ? DockZone.Right : DockZone.Left);
        else if (Docks.Layout.Move([item], groups[index], DockZone.Fill))
            Docks.Activate(item);
    }

    private async Task ChooseTabToMoveAsync()
    {
        if (await PickAsync(Docks.Layout.Items.Where(item => item.Content is not null).OrderByDescending(item => item == ActiveTab)
            .Select(item => new QuickItem(DockTab.Of(item)!.Title, Describe(Docks.Layout.RegionOf(item).Place), item)), "Move which tab or panel?") is not DockItem { Group: not null } chosen)
            return;
        if (await PickAsync(PlacesFor(chosen).Select(place => new QuickItem(Describe(place), null, place)), $"Move {DockTab.Of(chosen)?.Title} to where?") is DockPlace target && chosen is { Group: not null, Content: not null })
            MoveTab(chosen, target);
    }

    /// <summary>Brings all files back to the main view, and all panels to their usual sides.</summary>
    private void ResetLayout()
    {
        DockLayout old = Docks.Layout, layout = new();
        foreach (DockItem item in old.Items.Where(item => DockTab.Of(item)?.Control is EditorView || customDocuments.Values.Any(entry => entry.View == DockTab.Of(item)?.Control)))
            layout.Add(item.Name, item.Content!, DockPlace.Main);
        foreach ((WFCDockablePane pane, Func<DockPlace> usual) in panels)
        {
            DockItem item = layout.Add(pane.Name, Docks.Find(pane)!.Content!, usual());
            if (pane == PluginList)
                layout.Close(item);
        }
        Docks.Replace(layout);
        if (ActiveTextDocument is { } document)
            Show(document);
    }

    // --- Flip ------------------------------------------------------------------------------------

    /// <summary>Swaps everything at the left with everything at the right, and remembers it in the settings of the user.</summary>
    public void FlipSideBars()
    {
        string wanted = PrimarySide == DockPlace.Left ? "right" : "left";
        SetUserSetting(LocationSetting, wanted);
        if (Ide.Settings.GetString(LocationSetting) != wanted)
            _ = notifications.ShowAsync("information", $"The settings of this workspace set {LocationSetting}, which wins over your own.", []);
    }

    private void ApplySideBarLocation()
    {
        DockPlace wanted = Ide.Settings.GetString(LocationSetting) == "right" ? DockPlace.Right : DockPlace.Left;
        if (wanted == PrimarySide)
            return;
        PrimarySide = wanted;
        Docks.Layout.Flip();
        Docks.Update();
    }
}

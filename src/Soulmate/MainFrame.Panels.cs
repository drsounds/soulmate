using System.Text.Json.Nodes;
using DrSounds.WFC;
using Soulmate.Core;

namespace Soulmate;

/// <summary>The two side bars of VS Code. The primary one is at the left, unless workbench.sideBar.location says otherwise.</summary>
public enum SideBar { Primary, Secondary }

public sealed partial class MainFrame
{
    private const string LocationSetting = "workbench.sideBar.location";
    /// <summary>The names of the panels that went away with their side bar, and come back with it.</summary>
    private readonly HashSet<string> folded = [];
    private bool layoutLoaded;

    /// <summary>The side where the layout has the primary side bar now.</summary>
    public DockStyle PrimarySide { get; private set; } = DockStyle.Left;

    public DockStyle SideOf(SideBar bar) => bar == SideBar.Primary ? PrimarySide : Opposite(PrimarySide);

    private static DockStyle Opposite(DockStyle side) => side == DockStyle.Left ? DockStyle.Right : DockStyle.Left;

    public bool IsSideBarVisible(SideBar bar) => PanelsAt(SideOf(bar)).Any(pane => pane.IsPaneVisible);

    private WFCDockablePane[] PanelsAt(DockStyle side) => [.. Panes.Where(pane => pane.DockSide == side)];

    private Size PanelSize => LogicalToDeviceUnits(new Size(270, 220));

    private void CreatePanels()
    {
        foreach (WFCDockablePane pane in new WFCDockablePane[] { Explorer, Search, ExtensionList, Outline, ProblemList, OutputText })
            pane.Size = PanelSize;
        PrimarySide = state.GetString("sideBarLocation") == "right" ? DockStyle.Right : DockStyle.Left;
        folded.UnionWith(state["foldedPanels"].Strings());
        DockPane(Explorer, SideOf(SideBar.Primary));
        AttachPane(Search, Explorer);
        AttachPane(ExtensionList, Explorer);
        DockPane(Outline, SideOf(SideBar.Secondary));
        DockPane(ProblemList, DockStyle.Bottom);
        AttachPane(OutputText, ProblemList);
    }

    /// <summary>Called when the panels are where the user had them the last time.</summary>
    private void PanelsLoaded()
    {
        layoutLoaded = true;
        ApplySideBarLocation();
        (string Name, Exception Error)[] failures = [.. App.Plugins.LoadErrors.Select(error => (error.FilePath, error.Exception)),
            .. App.Plugins.All.Where(plugin => plugin.Error is not null).Select(plugin => (plugin.Title, plugin.Error!))];
        foreach ((string name, Exception error) in failures)
            Ide.Write("Plugins", $"{name} could not be loaded: {error}");
        if (failures.Length > 0)
            _ = notifications.ShowAsync("warning", $"{(failures.Length == 1 ? "A plugin" : $"{failures.Length} plugins")} could not be loaded. The Output pane has the details.", []);
    }

    private void SavePanels()
    {
        state["sideBarLocation"] = PrimarySide == DockStyle.Right ? "right" : "left";
        state["foldedPanels"] = ToArray(folded);
    }

    /// <summary>Shows a panel in front, together with the others if its side bar was hidden.</summary>
    public void ShowPanel(WFCDockablePane pane)
    {
        if (folded.Contains(pane.Name))
            Unfold(pane.DockSide);
        pane.ShowPane(true, true);
    }

    private void TogglePanel(WFCDockablePane pane)
    {
        if (pane.ContainsFocus && pane.IsPaneVisible)
            pane.ShowPane(false);
        else
            ShowPanel(pane);
    }

    public void ToggleSideBar(SideBar bar)
    {
        DockStyle side = SideOf(bar);
        WFCDockablePane[] panes = PanelsAt(side);
        if (panes.Length == 0)
        {
            _ = notifications.ShowAsync("information", $"There is no panel at the {side.ToString().ToLowerInvariant()}. Drag one there, or choose View > Move Panel.", []);
            return;
        }
        WFCDockablePane[] visible = [.. panes.Where(pane => pane.IsPaneVisible)];
        if (visible.Length == 0)
        {
            Unfold(side);
            return;
        }
        bool focused = visible.Any(pane => pane.ContainsFocus);
        foreach (WFCDockablePane pane in visible)
        {
            folded.Add(pane.Name);
            pane.ShowPane(false);
        }
        if (focused)
            FocusEditor();
    }

    /// <summary>Brings back the panels that were hidden together, or all if the user has closed them one by one.</summary>
    private void Unfold(DockStyle side)
    {
        WFCDockablePane[] panes = PanelsAt(side), hidden = [.. panes.Where(pane => folded.Contains(pane.Name))];
        foreach (WFCDockablePane pane in hidden.Length > 0 ? hidden : panes)
        {
            folded.Remove(pane.Name);
            pane.ShowPane(true);
        }
    }

    /// <summary>Moves a panel to a side, where it gets a tab if other panels are there.</summary>
    public void MovePanel(WFCDockablePane pane, DockStyle side)
    {
        if (pane.DockSide == side)
            return;
        WFCDockablePane[] others = PanelsAt(side);
        if ((others.FirstOrDefault(other => other.IsPaneVisible) ?? others.FirstOrDefault()) is { } target)
            AttachPane(pane, target);
        else
            DockPane(pane, side);
        ShowPanel(pane);
    }

    private async Task ChoosePanelToMoveAsync()
    {
        static string Describe(DockStyle side) => side switch { DockStyle.Left => "Left", DockStyle.Right => "Right", DockStyle.Bottom => "Bottom", DockStyle.Top => "Top", _ => "Floating" };
        if (await PickAsync(Panes.Select(pane => new QuickItem(pane.Text, Describe(pane.DockSide), pane)), "Move which panel?") is not WFCDockablePane chosen)
            return;
        if (await PickAsync(new[] { DockStyle.Left, DockStyle.Right, DockStyle.Bottom }.Where(side => side != chosen.DockSide).Select(side => new QuickItem(Describe(side), null, side)),
            $"Move {chosen.Text} to which side?") is DockStyle target && !chosen.IsDisposed)
            MovePanel(chosen, target);
    }

    /// <summary>Swaps everything at the left with everything at the right, and remembers it in the settings of the user.</summary>
    public void FlipSideBars()
    {
        string wanted = PrimarySide == DockStyle.Left ? "right" : "left";
        SetUserSetting(LocationSetting, wanted);
        if (Ide.Settings.GetString(LocationSetting) != wanted)
            _ = notifications.ShowAsync("information", $"The settings of this workspace set {LocationSetting}, which wins over your own.", []);
    }

    private void ApplySideBarLocation()
    {
        DockStyle wanted = Ide.Settings.GetString(LocationSetting) == "right" ? DockStyle.Right : DockStyle.Left;
        if (!layoutLoaded || wanted == PrimarySide)
            return;
        // The saved layout has everything: the order, tabs, and widths, and also the panels of plugins that are turned off.
        string path = Path.Combine(Path.GetTempPath(), $"soulmate-layout-{Guid.NewGuid():N}.json");
        try
        {
            SaveBarState(path);
            JsonObject layout = Jsonc.ReadObject(path);
            foreach (JsonNode item in layout["PaneGroups"].Items().Concat(layout["PaneSites"].Items()))
            {
                if (item.GetString("Side") is "Left" or "Right")
                    item["Side"] = item.GetString("Side") == "Left" ? "Right" : "Left";
            }
            File.WriteAllText(path, layout.ToJsonString());
            if (LoadBarState(path))
                PrimarySide = wanted;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Ide.Write("Soulmate", $"The side bars could not be flipped: {exception.Message}");
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Adds the panel of a plugin as a tab of a side bar. Where the user has moved it wins.</summary>
    internal void AddPanel(WFCFrameContext context, WFCDockablePane pane, SideBar bar)
    {
        DockStyle side = SideOf(bar);
        WFCDockablePane? target = PanelsAt(side).FirstOrDefault();
        if (pane.Size == new Size(200, 200))
            pane.Size = PanelSize;
        context.AddPane(pane, side);
        // Later, the pane is already where the user had it.
        if (!layoutLoaded && target is not null)
            AttachPane(pane, target);
    }
}

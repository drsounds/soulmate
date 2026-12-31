using DrSounds.WFC;
using Soulmate.Core;

namespace Soulmate;

/// <summary>The content of a tab: the editor of a file, or a panel. All tabs work in the same way.</summary>
public sealed class DockTab(Control control, Func<string> title, Image? image, Func<string?>? toolTip, Action focus)
{
    public Control Control { get; } = control;
    public string Title => title();
    public Image? Image { get; } = image;
    public string? ToolTip => toolTip?.Invoke();
    public void Focus() => focus();

    public static DockTab? Of(DockItem? item) => item?.Content as DockTab;
}

/// <summary>Where a drop goes, and the rectangle on the screen that shows it.</summary>
public sealed record DockTarget(DockGroup? Group, DockZone Zone, int Index, DockPlace? Edge, Rectangle Preview);

/// <summary>Shows a <see cref="DockLayout"/> in the main window and in windows of its own.</summary>
public sealed class DockWorkspace : IDisposable
{
    private readonly Form owner;
    private readonly Dictionary<DockGroup, DockGroupView> views = [];
    private readonly Dictionary<DockRegion, DockWindow> windows = [];
    private readonly ToolTip toolTip = new();
    private bool updating, disposed;

    public DockWorkspace(Form owner, DockLayout layout, Size usualSize, Func<IReadOnlyList<(string Text, string Keys)>> hints, Func<Keys, bool> handleKey)
    {
        this.owner = owner;
        Layout = layout;
        UsualSize = usualSize;
        Hints = hints;
        HandleKey = handleKey;
        Area = new DockArea(this, null) { Dock = DockStyle.Fill };
        owner.Activated += (_, _) => WindowActivated(owner);
    }

    public DockLayout Layout { get; private set; }
    /// <summary>The part of the main window with the main view and the sides.</summary>
    public DockArea Area { get; }
    /// <summary>The tab that was used last.</summary>
    public DockItem? ActiveItem { get; private set; }
    public Size UsualSize { get; }
    internal Func<IReadOnlyList<(string Text, string Keys)>> Hints { get; }
    internal Func<Keys, bool> HandleKey { get; }
    internal int Gap => owner.LogicalToDeviceUnits(4);
    internal int Minimum => owner.LogicalToDeviceUnits(60);

    /// <summary>Occurs when the user or the application uses a tab.</summary>
    public event Action<DockItem>? Activated;
    /// <summary>Occurs when the user wants to close tabs.</summary>
    public event Action<IReadOnlyList<DockItem>>? CloseRequested;
    public event Action<DockItem, Point>? MenuRequested;
    /// <summary>Occurs after tabs have been added, moved, or closed.</summary>
    public event Action? Changed;

    public DockItem? Find(Control? control) => control is null ? null : Layout.Items.FirstOrDefault(item => DockTab.Of(item)?.Control == control);

    /// <summary>The control that has the focus belongs to this tab.</summary>
    public DockItem? FocusedItem => views.Values.FirstOrDefault(view => view.ContainsFocus)?.Group.Active;

    public void Replace(DockLayout layout)
    {
        Control? active = DockTab.Of(ActiveItem)?.Control;
        Layout = layout;
        ActiveItem = Find(active);
        Update();
    }

    // --- Show ------------------------------------------------------------------------------------

    /// <summary>Brings the controls to where the layout has them.</summary>
    public void Update()
    {
        if (updating || disposed)
            return;
        updating = true;
        try
        {
            if (ActiveItem is { Group: null } or { HasTab: false })
                ActiveItem = null;
            foreach (DockRegion region in Layout.Windows.Where(region => region.IsShown && !windows.ContainsKey(region) && owner.Visible))
                windows[region] = new DockWindow(this, region, owner);
            // All new places first, so that no control is in a group when it is disposed.
            foreach (DockRegion region in Layout.Regions)
            {
                DockArea? area = region.Place != DockPlace.Window ? Area : windows.GetValueOrDefault(region)?.Area;
                if (area is null || region.Place == DockPlace.Window && !region.IsShown)
                    continue;
                foreach (DockGroup group in region.Groups)
                {
                    if (!views.TryGetValue(group, out DockGroupView? view))
                        views[group] = view = new DockGroupView(this, group) { Visible = false };
                    if (view.Parent != area)
                        area.Controls.Add(view);
                    view.TakeContents();
                }
            }
            HashSet<DockGroup> current = [.. Layout.Regions.Where(region => region.Place != DockPlace.Window || region.IsShown).SelectMany(region => region.Groups)];
            foreach ((DockGroup group, DockGroupView view) in views.Where(entry => !current.Contains(entry.Key)).ToArray())
            {
                views.Remove(group);
                view.ReleaseContents();
                toolTip.SetToolTip(view, null);
                view.Dispose();
            }
            foreach ((DockRegion region, DockWindow window) in windows.Where(entry => !entry.Key.IsShown || !Layout.Windows.Contains(entry.Key)).ToArray())
            {
                windows.Remove(region);
                window.Dispose();
            }
            Area.Arrange();
            foreach (DockWindow window in windows.Values)
            {
                window.Area.Arrange();
                if (!window.Visible)
                    window.Show(owner);
            }
        }
        finally
        {
            updating = false;
        }
        TitlesChanged();
        Changed?.Invoke();
    }

    /// <summary>Puts the views at their places without moving any tabs.</summary>
    internal void Place(DockArrangement arrangement, DockArea area)
    {
        foreach ((DockGroup group, Rectangle bounds) in arrangement.Groups)
        {
            if (!views.TryGetValue(group, out DockGroupView? view))
                continue;
            view.Bounds = bounds;
            view.ShowActive();
            view.Visible = true;
        }
        foreach (DockGroupView view in area.Controls.OfType<DockGroupView>().Where(view => arrangement.Groups.All(entry => entry.Group != view.Group)))
            view.Visible = false;
    }

    /// <summary>Paints the tabs again after a title has changed.</summary>
    public void TitlesChanged()
    {
        if (disposed)
            return;
        foreach (DockGroupView view in views.Values)
            view.TabsChanged();
        foreach (DockWindow window in windows.Values)
            window.TitleChanged();
    }

    /// <summary>Paints everything in the colors of the theme.</summary>
    public void Repaint()
    {
        Area.Invalidate(true);
        foreach (DockWindow window in windows.Values)
            window.Invalidate(true);
    }

    // --- Use -------------------------------------------------------------------------------------

    /// <summary>Brings a tab to the front, but leaves the focus where it is.</summary>
    public void Show(DockItem item)
    {
        Layout.Activate(item);
        Update();
    }

    /// <summary>Brings a tab to the front and gives it the focus.</summary>
    public void Activate(DockItem item)
    {
        Show(item);
        Use(item);
        if (windows.GetValueOrDefault(Layout.RegionOf(item)) is { } window)
            window.Activate();
        DockTab.Of(item)?.Focus();
    }

    private void Use(DockItem item)
    {
        ActiveItem = item;
        Activated?.Invoke(item);
        foreach (DockGroupView view in views.Values)
            view.Invalidate();
    }

    /// <summary>The focus has moved into a group.</summary>
    internal void Entered(DockGroupView view)
    {
        if (updating || disposed || view.Group.Active is not { } item || item == ActiveItem)
            return;
        Layout.Activate(item);
        Use(item);
    }

    /// <summary>The focus was already in a control of the window, so that there is no Enter event.</summary>
    internal void WindowActivated(Form window)
    {
        if (window.IsHandleCreated && !disposed)
        {
            window.BeginInvoke(() =>
            {
                if (views.Values.FirstOrDefault(view => view.ContainsFocus) is { } view)
                    Entered(view);
            });
        }
    }

    internal void RequestClose(IReadOnlyList<DockItem> items) => CloseRequested?.Invoke(items);
    internal void RequestMenu(DockItem item, Point location) => MenuRequested?.Invoke(item, location);

    internal void SetToolTip(Control view, string? text)
    {
        if (toolTip.GetToolTip(view) != (text ?? ""))
            toolTip.SetToolTip(view, text);
    }

    // --- Drag and drop ---------------------------------------------------------------------------

    /// <summary>Finds where tabs would go that are dropped at a point of the screen.</summary>
    /// <param name="items">The tabs.</param>
    /// <param name="point">The point.</param>
    /// <param name="inside">Whether the point is in a part of a window that has tabs. Elsewhere, the tabs get a new window.</param>
    public DockTarget? FindTarget(IReadOnlyList<DockItem> items, Point point, out bool inside)
    {
        // The window that was used last is in front.
        DockArea area = windows.Values.OrderByDescending(window => window.LastActivated).FirstOrDefault(window => window.Bounds.Contains(point))?.Area ?? Area;
        inside = area.RectangleToScreen(area.ClientRectangle).Contains(point);
        if (!inside)
            return null;
        if (area == Area && FindEdge(area, point) is { } edge)
            return edge;
        DockGroupView? view = area.Controls.OfType<DockGroupView>().FirstOrDefault(view => view.Visible && Rectangle.Inflate(view.RectangleToScreen(view.ClientRectangle), Gap, Gap).Contains(point));
        if (view is null)
            return null;
        if (view.FindTab(view.PointToClient(point), out Rectangle marker) is int index and >= 0)
            return new DockTarget(view.Group, DockZone.Fill, index, null, view.RectangleToScreen(marker));
        Rectangle content = view.RectangleToScreen(view.ContentBounds);
        bool all = view.Group.Tabs.Any() && view.Group.Tabs.All(items.Contains);
        if (all)
            return null;
        DockZone zone = view.Group.Tabs.Any() ? DockLayout.ZoneAt(content, point) : DockZone.Fill;
        if (zone == DockZone.Fill && items.All(view.Group.Items.Contains))
            return null;
        return new DockTarget(view.Group, zone, -1, null, Half(content, zone));
    }

    private static Rectangle Half(Rectangle bounds, DockZone zone) => zone switch
    {
        DockZone.Left => bounds with { Width = bounds.Width / 2 },
        DockZone.Right => new Rectangle(bounds.X + bounds.Width / 2, bounds.Y, bounds.Width - bounds.Width / 2, bounds.Height),
        DockZone.Top => bounds with { Height = bounds.Height / 2 },
        DockZone.Bottom => new Rectangle(bounds.X, bounds.Y + bounds.Height / 2, bounds.Width, bounds.Height - bounds.Height / 2),
        _ => bounds
    };

    /// <summary>The outermost pixels of the main window dock at a side of it.</summary>
    private DockTarget? FindEdge(DockArea area, Point point)
    {
        Rectangle bounds = area.RectangleToScreen(area.ClientRectangle);
        int edge = owner.LogicalToDeviceUnits(12), width = Math.Min(UsualSize.Width, bounds.Width / 3), height = Math.Min(UsualSize.Height, bounds.Height / 3);
        (DockPlace Place, Rectangle Preview)? found =
            point.X < bounds.X + edge ? (DockPlace.Left, bounds with { Width = width })
            : point.X >= bounds.Right - edge ? (DockPlace.Right, new Rectangle(bounds.Right - width, bounds.Y, width, bounds.Height))
            : point.Y >= bounds.Bottom - edge ? (DockPlace.Bottom, new Rectangle(bounds.X, bounds.Bottom - height, bounds.Width, height))
            : null;
        return found is { } side ? new DockTarget(null, DockZone.Fill, -1, side.Place, side.Preview) : null;
    }

    /// <summary>Moves tabs to where <see cref="FindTarget"/> says.</summary>
    public void Drop(IReadOnlyList<DockItem> items, DockTarget target)
    {
        // Something may have been closed during the drag.
        items = [.. items.Where(item => item.Group is not null && item.HasTab)];
        if (items.Count == 0 || target.Group is { } group && !Layout.Groups.Contains(group))
            return;
        DockItem active = items.MaxBy(item => item.LastUsed)!;
        if (target.Edge is { } edge ? Layout.Move(items, edge, true) : Layout.Move(items, target.Group!, target.Zone, target.Index))
            Activate(active);
    }

    /// <summary>Gives tabs a window of their own.</summary>
    public void Float(IReadOnlyList<DockItem> items, Rectangle bounds)
    {
        items = [.. items.Where(item => item.Group is not null && item.HasTab)];
        if (items.Count == 0)
            return;
        DockItem active = items.MaxBy(item => item.LastUsed)!;
        // A window with nothing else only moves.
        if (Layout.RegionOf(active) is { Place: DockPlace.Window } region && region.Groups.SelectMany(group => group.Tabs).All(items.Contains) && windows.TryGetValue(region, out DockWindow? window))
            window.Location = bounds.Location;
        else
            Layout.MoveToWindow(items, bounds);
        Activate(active);
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        // Closed panels of closed windows have no parent that would dispose them.
        foreach (Control control in Layout.Items.Select(item => DockTab.Of(item)?.Control).OfType<Control>().Where(control => control.Parent is null).ToArray())
            control.Dispose();
        foreach (DockWindow window in windows.Values)
            window.Dispose();
        toolTip.Dispose();
    }
}

/// <summary>The groups of a window with dividers between them.</summary>
public sealed class DockArea : Control
{
    private readonly DockWorkspace workspace;
    private readonly DockRegion? window;
    private DockArrangement arrangement = new([], []);
    private DockDivider? dragged;
    private int offset;

    internal DockArea(DockWorkspace workspace, DockRegion? window)
    {
        this.workspace = workspace;
        this.window = window;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
    }

    internal void Arrange()
    {
        if (ClientSize.Width <= 0 || ClientSize.Height <= 0)
            return;
        arrangement = window is null ? workspace.Layout.Arrange(ClientRectangle, workspace.Gap, workspace.Minimum, workspace.UsualSize) : DockLayout.ArrangeWindow(window, ClientRectangle, workspace.Gap);
        workspace.Place(arrangement, this);
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Arrange();
    }

    protected override void OnPaint(PaintEventArgs e) => e.Graphics.Clear(WFCVisualManager.GetInstance().ColorTable.PaneBackground);

    private DockDivider? DividerAt(Point point) => arrangement.Dividers.FirstOrDefault(divider => divider.Bounds.Contains(point));

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        dragged = e.Button == MouseButtons.Left ? DividerAt(e.Location) : null;
        if (dragged is not null)
            offset = dragged.IsVertical ? e.X - dragged.Bounds.X : e.Y - dragged.Bounds.Y;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (dragged is null)
        {
            Cursor = DividerAt(e.Location) switch { { IsVertical: true } => Cursors.VSplit, not null => Cursors.HSplit, _ => Cursors.Default };
            return;
        }
        int distance = dragged.IsVertical ? e.X - offset - dragged.Bounds.X : e.Y - offset - dragged.Bounds.Y;
        if (distance == 0)
            return;
        DockLayout.Resize(dragged, distance, workspace.Minimum);
        Arrange();
        dragged = arrangement.Dividers.FirstOrDefault(divider => divider.Region == dragged.Region && divider.Before == dragged.Before && divider.After == dragged.After);
        Update();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        dragged = null;
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        dragged = null;
    }
}

/// <summary>A window with tabs that the user has dragged out of the main window.</summary>
internal sealed class DockWindow : Form
{
    private readonly DockWorkspace workspace;
    private readonly DockRegion region;

    public DockWindow(DockWorkspace workspace, DockRegion region, Form owner)
    {
        this.workspace = workspace;
        this.region = region;
        Owner = owner;
        Font = owner.Font;
        ShowInTaskbar = MinimizeBox = ShowIcon = false;
        StartPosition = FormStartPosition.Manual;
        Opacity = owner.Opacity;
        // The screen may be gone.
        Bounds = Screen.AllScreens.Any(screen => screen.WorkingArea.IntersectsWith(Rectangle.Inflate(region.Bounds, -40, -20))) ? region.Bounds
            : new Rectangle(owner.Location + new Size(LogicalToDeviceUnits(60), LogicalToDeviceUnits(60)), region.Bounds.Size);
        Area = new DockArea(workspace, region) { Dock = DockStyle.Fill };
        Controls.Add(Area);
    }

    public DockArea Area { get; }
    public long LastActivated { get; private set; } = Environment.TickCount64;
    protected override bool ShowWithoutActivation => true;

    public void TitleChanged()
    {
        string title = DockTab.Of(region.Groups.Where(group => group.IsShown).MaxBy(group => group.LastUsed)?.Active)?.Title ?? "";
        if (Text != title)
            Text = title;
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        LastActivated = Environment.TickCount64;
        workspace.WindowActivated(this);
    }

    protected override void OnMove(EventArgs e)
    {
        base.OnMove(e);
        RememberBounds();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        RememberBounds();
    }

    private void RememberBounds()
    {
        if (Visible && WindowState == FormWindowState.Normal)
            region.Bounds = Bounds;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.CloseReason != CloseReason.UserClosing)
            return;
        // The window goes away when its last tab does.
        e.Cancel = true;
        BeginInvoke(() => workspace.RequestClose([.. region.Groups.SelectMany(group => group.Tabs)]));
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) => workspace.HandleKey(keyData) || base.ProcessCmdKey(ref msg, keyData);
}

/// <summary>Follows the mouse with tabs, and shows where they would go.</summary>
internal sealed class DockDrag : IMessageFilter, IDisposable
{
    private sealed class PreviewWindow : Form
    {
        public PreviewWindow(Form? owner)
        {
            Owner = owner;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = SystemColors.Highlight;
            Opacity = 0.4;
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                const int transparent = 0x20, toolWindow = 0x80, topMost = 0x8, noActivate = 0x08000000;
                CreateParams parameters = base.CreateParams;
                parameters.ExStyle |= transparent | toolWindow | topMost | noActivate;
                return parameters;
            }
        }
    }

    private readonly DockWorkspace workspace;
    private readonly IReadOnlyList<DockItem> items;
    private readonly DockGroupView source;
    private readonly Size size;
    private readonly PreviewWindow preview;
    private DockTarget? target;
    private bool floats, disposed;

    public DockDrag(DockWorkspace workspace, DockGroupView source, IReadOnlyList<DockItem> items)
    {
        this.workspace = workspace;
        this.source = source;
        this.items = items;
        // A window needs some space in addition to that of the group, but not that of the whole main view.
        size = new Size(Math.Min(source.Width, source.LogicalToDeviceUnits(700)) + source.LogicalToDeviceUnits(16), Math.Min(source.Height, source.LogicalToDeviceUnits(500)) + source.LogicalToDeviceUnits(40));
        preview = new PreviewWindow(source.FindForm());
        Application.AddMessageFilter(this);
    }

    public event Action? Cancelled;

    /// <param name="point">The mouse on the screen.</param>
    /// <param name="free">Whether the tabs get a window wherever the mouse is.</param>
    public void Move(Point point, bool free)
    {
        target = workspace.FindTarget(items, point, out bool inside);
        floats = free || !inside;
        if (free)
            target = null;
        // While the mouse is captured, Windows does not ask for the cursor.
        Cursor.Current = target is not null || floats ? Cursors.SizeAll : Cursors.No;
        if (target is null && !floats)
        {
            preview.Hide();
            return;
        }
        preview.Bounds = target?.Preview ?? FloatBounds(point);
        if (!preview.Visible)
            preview.Show();
    }

    private Rectangle FloatBounds(Point point) => new(new Point(point.X - source.LogicalToDeviceUnits(60), point.Y - source.LogicalToDeviceUnits(12)), size);

    public void Drop(Point point)
    {
        (DockTarget? place, bool free) = (target, floats);
        Dispose();
        if (place is not null)
            workspace.Drop(items, place);
        else if (free)
            workspace.Float(items, FloatBounds(point));
    }

    public bool PreFilterMessage(ref Message m)
    {
        const int WM_KEYDOWN = 0x100;
        if (m.Msg != WM_KEYDOWN || (Keys)m.WParam != Keys.Escape)
            return false;
        Cancelled?.Invoke();
        return true;
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        Application.RemoveMessageFilter(this);
        preview.Dispose();
    }
}

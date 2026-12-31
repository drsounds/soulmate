using System.Drawing.Drawing2D;
using DrSounds.WFC;
using Soulmate.Core;

namespace Soulmate;

/// <summary>A group of tabs in the colors of the theme, with the content of the one in front.</summary>
internal sealed class DockGroupView : Control
{
    private readonly DockWorkspace workspace;
    private readonly List<(DockItem Item, Rectangle Bounds)> tabs = [];
    private Rectangle more;
    private int firstTab;
    private DockItem? hot;
    private bool hotClose, compact;
    private Point? pressed;
    private IReadOnlyList<DockItem> pressedItems = [];
    private DockDrag? drag;

    public DockGroupView(DockWorkspace workspace, DockGroup group)
    {
        this.workspace = workspace;
        Group = group;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
        AccessibleRole = AccessibleRole.PageTabList;
    }

    public DockGroup Group { get; }
    private int StripHeight => Font.Height + LogicalToDeviceUnits(11);
    /// <summary>The part below the tabs.</summary>
    public Rectangle ContentBounds => Rectangle.FromLTRB(1, StripHeight + 1, Math.Max(1, ClientSize.Width - 1), Math.Max(StripHeight + 1, ClientSize.Height - 1));

    // --- Contents --------------------------------------------------------------------------------

    /// <summary>Makes the controls of all tabs children of this one.</summary>
    public void TakeContents()
    {
        Control[] wanted = [.. Group.Items.Select(item => DockTab.Of(item)?.Control).OfType<Control>()];
        foreach (Control control in Controls.Cast<Control>().Except(wanted).ToArray())
            Controls.Remove(control);
        foreach (Control control in wanted.Where(control => control.Parent != this))
        {
            control.Visible = false;
            control.Dock = DockStyle.None;
            Controls.Add(control);
        }
    }

    /// <summary>Lets go of the controls, so that they are not disposed together with the group.</summary>
    public void ReleaseContents() => Controls.Clear();

    public void ShowActive()
    {
        Control? active = DockTab.Of(Group.Active)?.Control;
        if (active is not null)
        {
            active.Bounds = ContentBounds;
            active.Visible = true;
        }
        foreach (Control control in Controls.Cast<Control>().Where(control => control != active).ToArray())
            control.Visible = false;
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        ShowActive();
        TabsChanged();
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        ShowActive();
        TabsChanged();
    }

    protected override void OnEnter(EventArgs e)
    {
        base.OnEnter(e);
        workspace.Entered(this);
    }

    // --- Tabs ------------------------------------------------------------------------------------

    /// <summary>Computes the places of the tabs. If there is not enough space, a button lists all of them.</summary>
    public void TabsChanged()
    {
        tabs.Clear();
        more = Rectangle.Empty;
        DockItem[] items = [.. Group.Tabs];
        int[] widths = [.. items.Select(MeasureTab)];
        compact = false;
        int left = LogicalToDeviceUnits(3), top = LogicalToDeviceUnits(3), space = ClientSize.Width - left * 2;
        if (widths.Sum() > space)
        {
            // Without space, only the tab in front has a close button.
            compact = true;
            for (int i = 0; i < items.Length; i++)
                widths[i] -= items[i] == Group.Active ? 0 : LogicalToDeviceUnits(22);
        }
        if (widths.Sum() > space)
        {
            int size = LogicalToDeviceUnits(18);
            more = new Rectangle(ClientSize.Width - size - 1, top, size, StripHeight - top);
            space -= size;
            int active = Math.Max(0, Array.IndexOf(items, Group.Active));
            // As far to the left as possible, but with the active tab, and without empty space at the end.
            firstTab = Math.Min(firstTab, active);
            while (firstTab < active && widths[firstTab..(active + 1)].Sum() > space)
                firstTab++;
            while (firstTab > 0 && widths[(firstTab - 1)..].Sum() <= space)
                firstTab--;
        }
        else
            firstTab = 0;
        for (int i = firstTab, x = left; i < items.Length && (x - left < space); x += widths[i], i++)
            tabs.Add((items[i], new Rectangle(x, top, Math.Min(widths[i], left + space - x), StripHeight - top)));
        Invalidate();
    }

    private int MeasureTab(DockItem item)
    {
        DockTab tab = DockTab.Of(item)!;
        int text = TextRenderer.MeasureText(tab.Title, Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
        return text + LogicalToDeviceUnits(tab.Image is null ? 32 : 50);
    }

    private Rectangle CloseBounds(Rectangle tab)
    {
        int size = LogicalToDeviceUnits(15);
        return new Rectangle(tab.Right - size - LogicalToDeviceUnits(5), tab.Y + (tab.Height - size) / 2, size, size);
    }

    private bool HasClose(DockItem item) => !compact || item == Group.Active;
    private DockItem? TabAt(Point point) => tabs.FirstOrDefault(tab => tab.Bounds.Contains(point)).Item;
    private bool IsOnClose(Point point) => tabs.Exists(tab => HasClose(tab.Item) && tab.Bounds.Contains(point) && CloseBounds(tab.Bounds).Contains(point));

    /// <summary>Finds between which tabs something is dropped.</summary>
    /// <returns>The index among the items of the group, or -1 if the point is not on the strip with the tabs.</returns>
    public int FindTab(Point point, out Rectangle marker)
    {
        marker = Rectangle.Empty;
        if (point.Y >= StripHeight)
            return -1;
        int width = LogicalToDeviceUnits(4), top = LogicalToDeviceUnits(3);
        foreach ((DockItem item, Rectangle bounds) in tabs)
        {
            if (point.X >= bounds.X + bounds.Width / 2)
                continue;
            marker = new Rectangle(Math.Max(0, bounds.X - width / 2), top, width, StripHeight - top);
            return Group.Items.ToList().IndexOf(item);
        }
        marker = new Rectangle(tabs.Count > 0 ? tabs[^1].Bounds.Right - width / 2 : 0, top, width, StripHeight - top);
        return tabs.Count > 0 ? Group.Items.ToList().IndexOf(tabs[^1].Item) + 1 : Group.Items.Count;
    }

    // --- Mouse -----------------------------------------------------------------------------------

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || e.Y >= StripHeight)
            return;
        if (more.Contains(e.Location))
        {
            ShowTabList();
            return;
        }
        if (IsOnClose(e.Location))
            return;
        // The empty part of the strip drags the whole group.
        DockItem? item = TabAt(e.Location);
        pressedItems = item is null ? [.. Group.Tabs] : [item];
        if ((item ?? Group.Active) is { } used)
            workspace.Activate(used);
        pressed = pressedItems.Count > 0 ? e.Location : null;
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (pressed is not { } start)
        {
            SetHot(TabAt(e.Location), IsOnClose(e.Location));
            return;
        }
        Size tolerance = SystemInformation.DragSize;
        if (drag is null && Math.Abs(e.X - start.X) <= tolerance.Width && Math.Abs(e.Y - start.Y) <= tolerance.Height)
            return;
        if (drag is null)
        {
            drag = new DockDrag(workspace, this, pressedItems);
            drag.Cancelled += EndDrag;
        }
        drag.Move(PointToScreen(e.Location), ModifierKeys.HasFlag(Keys.Control));
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (drag is { } current)
        {
            // This control may be gone after the drop.
            Point point = PointToScreen(e.Location);
            drag = null;
            pressed = null;
            workspace.Area.BeginInvoke(() => current.Drop(point));
            return;
        }
        pressed = null;
        if (TabAt(e.Location) is not { } item)
            return;
        if (e.Button == MouseButtons.Middle || e.Button == MouseButtons.Left && IsOnClose(e.Location))
            workspace.Area.BeginInvoke(() => workspace.RequestClose([item]));
        else if (e.Button == MouseButtons.Right)
        {
            workspace.Activate(item);
            workspace.RequestMenu(item, PointToScreen(e.Location));
        }
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture)
            EndDrag();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        SetHot(null, false);
    }

    private void EndDrag()
    {
        pressed = null;
        drag?.Dispose();
        drag = null;
    }

    private void SetHot(DockItem? item, bool close)
    {
        if (item == hot && close == hotClose)
            return;
        (hot, hotClose) = (item, close);
        workspace.SetToolTip(this, close ? "Close" : DockTab.Of(item)?.ToolTip);
        Invalidate(new Rectangle(0, 0, Width, StripHeight + 1));
    }

    private void ShowTabList()
    {
        ContextMenuStrip menu = new();
        WFCPopupMenu.EnableAnimation(menu);
        foreach (DockItem item in Group.Tabs)
        {
            DockTab tab = DockTab.Of(item)!;
            ToolStripMenuItem entry = new(tab.Title.Replace("&", "&&"), tab.Image) { Checked = item == Group.Active };
            entry.Click += (_, _) => workspace.Activate(item);
            menu.Items.Add(entry);
        }
        menu.Closed += (_, _) => workspace.Area.BeginInvoke(menu.Dispose);
        menu.Show(this, new Point(more.X, more.Bottom));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            EndDrag();
        base.Dispose(disposing);
    }

    // --- Paint -----------------------------------------------------------------------------------

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        WFCColorTable colors = WFCVisualManager.GetInstance().ColorTable;
        g.Clear(colors.PaneBackground);
        if (tabs.Count == 0)
        {
            PaintHints(g, ClientRectangle, colors);
            return;
        }
        using (Pen border = new(colors.PaneBorder))
            g.DrawRectangle(border, 0, StripHeight, ClientSize.Width - 1, ClientSize.Height - StripHeight - 1);
        foreach ((DockItem item, Rectangle bounds) in tabs.Where(tab => tab.Item != Group.Active))
            PaintTab(g, item, bounds, colors);
        foreach ((DockItem item, Rectangle bounds) in tabs.Where(tab => tab.Item == Group.Active))
            PaintTab(g, item, bounds, colors);
        if (!more.IsEmpty)
            TextRenderer.DrawText(g, "▾", Font, more, colors.PaneTabText, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    private void PaintTab(Graphics g, DockItem item, Rectangle tab, WFCColorTable colors)
    {
        DockTab content = DockTab.Of(item)!;
        bool selected = item == Group.Active, isHot = item == hot;
        Rectangle bounds = tab;
        if (!selected)
            bounds.Y += LogicalToDeviceUnits(2);
        bounds.Height = StripHeight - bounds.Y;
        int corner = LogicalToDeviceUnits(3);
        using GraphicsPath path = new();
        path.AddLines([new Point(bounds.Left, bounds.Bottom), new Point(bounds.Left, bounds.Top + corner), new Point(bounds.Left + corner, bounds.Top),
            new Point(bounds.Right - corner - 1, bounds.Top), new Point(bounds.Right - 1, bounds.Top + corner), new Point(bounds.Right - 1, bounds.Bottom)]);
        Color top = selected ? colors.PaneTabSelected : colors.ToolStripGradientBegin, end = selected ? colors.PaneTabSelected : colors.ToolStripGradientEnd;
        if (isHot && !selected)
            (top, end) = (colors.ButtonSelectedGradientBegin, colors.ButtonSelectedGradientEnd);
        using (LinearGradientBrush brush = new(new Rectangle(bounds.X, bounds.Y - 1, Math.Max(1, bounds.Width), bounds.Height + 2), top, end, LinearGradientMode.Vertical))
            g.FillPath(brush, path);
        using (Pen pen = new(colors.PaneBorder))
            g.DrawPath(pen, path);
        if (selected)
        {
            // The selected tab is one with its page.
            using Pen open = new(colors.PaneTabSelected);
            g.DrawLine(open, bounds.Left + 1, bounds.Bottom, bounds.Right - 2, bounds.Bottom);
        }
        if (item == workspace.ActiveItem)
        {
            using SolidBrush accent = new(colors.ButtonSelectedBorder);
            g.FillRectangle(accent, bounds.Left + corner, bounds.Top, bounds.Width - 2 * corner, LogicalToDeviceUnits(2));
        }
        Color text = selected ? colors.PaneTabSelectedText : isHot ? colors.ToolStripSelectedText : colors.ToolStripText;
        Rectangle close = CloseBounds(tab);
        int left = bounds.X + LogicalToDeviceUnits(8);
        if (content.Image is { } image)
        {
            int size = LogicalToDeviceUnits(16);
            g.DrawImage(image, new Rectangle(left - LogicalToDeviceUnits(2), bounds.Y + (bounds.Height - size) / 2, size, size));
            left += LogicalToDeviceUnits(18);
        }
        TextRenderer.DrawText(g, content.Title, Font, Rectangle.FromLTRB(left, bounds.Y, Math.Max(left, HasClose(item) ? close.X : bounds.Right - LogicalToDeviceUnits(2)), bounds.Bottom), text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        if (!selected && !isHot || !HasClose(item))
            return;
        if (isHot && hotClose)
        {
            using SolidBrush brush = new(colors.ButtonSelectedGradientEnd);
            using Pen pen = new(colors.ButtonSelectedBorder);
            g.FillRectangle(brush, close);
            g.DrawRectangle(pen, close.X, close.Y, close.Width - 1, close.Height - 1);
        }
        int inset = LogicalToDeviceUnits(4);
        close.Inflate(-inset, -inset);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (Pen cross = new(hotClose && isHot ? colors.ToolStripSelectedText : text, LogicalToDeviceUnits(15) / 10f))
        {
            g.DrawLine(cross, close.Left, close.Top, close.Right - 1, close.Bottom - 1);
            g.DrawLine(cross, close.Right - 1, close.Top, close.Left, close.Bottom - 1);
        }
        g.SmoothingMode = SmoothingMode.Default;
    }

    /// <summary>Without tabs, the main view shows what the user can do.</summary>
    private void PaintHints(Graphics g, Rectangle client, WFCColorTable colors)
    {
        IReadOnlyList<(string Text, string Keys)> lines = workspace.Hints();
        int size = LogicalToDeviceUnits(96), row = Font.Height + LogicalToDeviceUnits(8);
        int height = size + LogicalToDeviceUnits(16) + lines.Count * row;
        int y = client.Y + Math.Max(0, (client.Height - height) / 2), middle = client.X + client.Width / 2;
        if (client.Height > height)
            g.DrawImage(Icons.Get("soulmate", size), middle - size / 2, y);
        y += size + LogicalToDeviceUnits(16);
        using Font bold = new(Font, FontStyle.Bold);
        foreach ((string text, string keys) in lines)
        {
            TextRenderer.DrawText(g, text, Font, new Rectangle(client.X, y, middle - client.X - LogicalToDeviceUnits(6), row), colors.PaneTabText, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, keys, bold, new Rectangle(middle + LogicalToDeviceUnits(6), y, client.Right - middle, row), colors.PaneTabText, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            y += row;
        }
    }
}

using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using DrSounds.WFC;

namespace Soulmate;

/// <summary>Paints the tabs of the documents in the colors of the theme, with a button that closes them.</summary>
internal sealed partial class DocumentTabs : NativeWindow
{
    private const int WM_ERASEBKGND = 0x14, WM_PAINT = 0x0F, WM_PRINTCLIENT = 0x318;
    private readonly TabControl tabs;
    private readonly Func<IReadOnlyList<(string Text, string Keys)>> hints;
    private int hot = -1;
    private bool hotClose;

    public DocumentTabs(TabControl tabs, Func<IReadOnlyList<(string Text, string Keys)>> hints)
    {
        this.tabs = tabs;
        this.hints = hints;
        tabs.Padding = new Point(tabs.LogicalToDeviceUnits(22), tabs.LogicalToDeviceUnits(5));
        tabs.HandleCreated += (_, _) => AssignHandle(tabs.Handle);
        tabs.HandleDestroyed += (_, _) => ReleaseHandle();
        if (tabs.IsHandleCreated)
            AssignHandle(tabs.Handle);
        tabs.MouseMove += (_, e) => SetHot(HitTest(e.Location));
        tabs.MouseLeave += (_, _) => SetHot((-1, false));
        tabs.MouseUp += (_, e) =>
        {
            (int index, bool close) = HitTest(e.Location);
            if (index >= 0 && (e.Button == MouseButtons.Middle || e.Button == MouseButtons.Left && close))
                CloseRequested?.Invoke(tabs.TabPages[index]);
            else if (index >= 0 && e.Button == MouseButtons.Right)
            {
                tabs.SelectedIndex = index;
                MenuRequested?.Invoke(tabs.PointToScreen(e.Location));
            }
        };
    }

    public event Action<TabPage>? CloseRequested;
    public event Action<Point>? MenuRequested;

    private (int Index, bool Close) HitTest(Point point)
    {
        for (int i = 0; i < tabs.TabCount; i++)
        {
            if (tabs.GetTabRect(i).Contains(point))
                return (i, CloseBounds(tabs.GetTabRect(i)).Contains(point));
        }
        return (-1, false);
    }

    private void SetHot((int Index, bool Close) value)
    {
        if (value == (hot, hotClose))
            return;
        (hot, hotClose) = value;
        tabs.Invalidate(new Rectangle(0, 0, tabs.Width, tabs.DisplayRectangle.Top));
    }

    private Rectangle CloseBounds(Rectangle tab)
    {
        int size = tabs.LogicalToDeviceUnits(15);
        return new Rectangle(tab.Right - size - tabs.LogicalToDeviceUnits(5), tab.Y + (tab.Height - size) / 2, size, size);
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case WM_ERASEBKGND:
                m.Result = 1;
                return;
            case WM_PAINT:
                nint context = BeginPaint(m.HWnd, out PaintStruct paint);
                try
                {
                    Paint(context);
                }
                finally
                {
                    EndPaint(m.HWnd, in paint);
                }
                return;
            case WM_PRINTCLIENT:
                Paint(m.WParam);
                return;
        }
        base.WndProc(ref m);
    }

    private void Paint(nint context)
    {
        Rectangle client = tabs.ClientRectangle;
        if (client.Width <= 0 || client.Height <= 0)
            return;
        using BufferedGraphics buffer = BufferedGraphicsManager.Current.Allocate(context, client);
        Graphics g = buffer.Graphics;
        WFCColorTable colors = WFCVisualManager.GetInstance().ColorTable;
        using (SolidBrush back = new(colors.PaneBackground))
            g.FillRectangle(back, client);
        if (tabs.TabCount == 0)
            PaintHints(g, client, colors);
        else
        {
            using Pen border = new(colors.PaneBorder);
            Rectangle page = tabs.DisplayRectangle;
            page.Inflate(1, 1);
            g.DrawRectangle(border, page.X, page.Y, page.Width - 1, page.Height - 1);
            for (int i = 0; i < tabs.TabCount; i++)
            {
                if (i != tabs.SelectedIndex)
                    PaintTab(g, i, colors, page.Y);
            }
            if (tabs.SelectedIndex >= 0)
                PaintTab(g, tabs.SelectedIndex, colors, page.Y);
        }
        buffer.Render();
    }

    private void PaintTab(Graphics g, int index, WFCColorTable colors, int bottom)
    {
        Rectangle bounds = tabs.GetTabRect(index);
        bool selected = index == tabs.SelectedIndex;
        if (!selected)
            bounds.Y += tabs.LogicalToDeviceUnits(2);
        bounds.Height = bottom - bounds.Y;
        int corner = tabs.LogicalToDeviceUnits(3);
        using GraphicsPath path = new();
        path.AddLines([new Point(bounds.Left, bounds.Bottom), new Point(bounds.Left, bounds.Top + corner), new Point(bounds.Left + corner, bounds.Top),
            new Point(bounds.Right - corner - 1, bounds.Top), new Point(bounds.Right - 1, bounds.Top + corner), new Point(bounds.Right - 1, bounds.Bottom)]);
        Color top = selected ? colors.PaneTabSelected : colors.ToolStripGradientBegin, end = selected ? colors.PaneTabSelected : colors.ToolStripGradientEnd;
        if (index == hot && !selected)
            (top, end) = (colors.ButtonSelectedGradientBegin, colors.ButtonSelectedGradientEnd);
        using (LinearGradientBrush brush = new(new Rectangle(bounds.X, bounds.Y - 1, bounds.Width, bounds.Height + 2), top, end, LinearGradientMode.Vertical))
            g.FillPath(brush, path);
        using (Pen pen = new(colors.PaneBorder))
            g.DrawPath(pen, path);
        if (selected)
        {
            // The selected tab is one with its page.
            using Pen open = new(colors.PaneTabSelected);
            g.DrawLine(open, bounds.Left + 1, bounds.Bottom, bounds.Right - 2, bounds.Bottom);
        }
        Color text = selected ? colors.PaneTabSelectedText : index == hot ? colors.ToolStripSelectedText : colors.ToolStripText;
        Rectangle close = CloseBounds(tabs.GetTabRect(index));
        Rectangle label = Rectangle.FromLTRB(bounds.X + tabs.LogicalToDeviceUnits(8), bounds.Y, close.X, bounds.Bottom);
        TextRenderer.DrawText(g, tabs.TabPages[index].Text, tabs.Font, label, text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        if (!selected && index != hot)
            return;
        if (index == hot && hotClose)
        {
            using SolidBrush brush = new(colors.ButtonSelectedGradientEnd);
            using Pen pen = new(colors.ButtonSelectedBorder);
            g.FillRectangle(brush, close);
            g.DrawRectangle(pen, close.X, close.Y, close.Width - 1, close.Height - 1);
        }
        int inset = tabs.LogicalToDeviceUnits(4);
        close.Inflate(-inset, -inset);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (Pen cross = new(hotClose && index == hot ? colors.ToolStripSelectedText : text, tabs.LogicalToDeviceUnits(15) / 10f))
        {
            g.DrawLine(cross, close.Left, close.Top, close.Right - 1, close.Bottom - 1);
            g.DrawLine(cross, close.Right - 1, close.Top, close.Left, close.Bottom - 1);
        }
        g.SmoothingMode = SmoothingMode.Default;
    }

    /// <summary>Without documents, the area shows what the user can do.</summary>
    private void PaintHints(Graphics g, Rectangle client, WFCColorTable colors)
    {
        IReadOnlyList<(string Text, string Keys)> lines = hints();
        int size = tabs.LogicalToDeviceUnits(96), row = tabs.Font.Height + tabs.LogicalToDeviceUnits(8);
        int height = size + tabs.LogicalToDeviceUnits(16) + lines.Count * row;
        int y = client.Y + Math.Max(0, (client.Height - height) / 2), middle = client.X + client.Width / 2;
        if (client.Height > height)
            g.DrawImage(Icons.Get("soulmate", size), middle - size / 2, y);
        y += size + tabs.LogicalToDeviceUnits(16);
        using Font bold = new(tabs.Font, FontStyle.Bold);
        foreach ((string text, string keys) in lines)
        {
            TextRenderer.DrawText(g, text, tabs.Font, new Rectangle(client.X, y, middle - client.X - tabs.LogicalToDeviceUnits(6), row), colors.PaneTabText, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, keys, bold, new Rectangle(middle + tabs.LogicalToDeviceUnits(6), y, client.Right - middle, row), colors.PaneTabText, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            y += row;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct PaintStruct
    {
        public nint Context;
        public int Erase, Left, Top, Right, Bottom, Restore, Update;
        public fixed byte Reserved[32];
    }

    [LibraryImport("user32.dll")]
    private static partial nint BeginPaint(nint window, out PaintStruct paint);
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EndPaint(nint window, in PaintStruct paint);
}

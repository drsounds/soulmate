using DrSounds.WFC;
using Soulmate.Core;

namespace Soulmate;

public sealed class QuickItem(string label, string? description = null, object? value = null)
{
    public string Label { get; } = label;
    public string? Description { get; } = description;
    public object? Value { get; } = value;
    /// <summary>A text at the right, such as the keys of a command.</summary>
    public string? Hint { get; init; }
    public Image? Image { get; init; }
    public bool Checked { get; set; }
}

/// <summary>The box at the top of the window for commands, files, and the questions of extensions.</summary>
public sealed class QuickPick : Form
{
    private const int MaximumItems = 300;
    private readonly TextBox input = new() { BorderStyle = BorderStyle.FixedSingle, Dock = DockStyle.Top };
    private readonly Label prompt = new() { Dock = DockStyle.Top, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
    private readonly ItemList list = new();
    private readonly Func<string, IReadOnlyList<QuickItem>>? provider;
    private readonly TaskCompletionSource<object?> completion = new();
    private bool finished, hasImages;

    private sealed class ItemList : ListBox
    {
        public ItemList()
        {
            Dock = DockStyle.Fill;
            DrawMode = DrawMode.OwnerDrawFixed;
            BorderStyle = BorderStyle.None;
            IntegralHeight = false;
            DoubleBuffered = true;
        }
    }

    /// <param name="ide">For the colors.</param>
    /// <param name="provider">Finds the items for a text, or null to ask only for a text.</param>
    public QuickPick(Ide ide, Func<string, IReadOnlyList<QuickItem>>? provider)
    {
        this.provider = provider;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        KeyPreview = true;
        AccessibleName = "Quick Pick";
        Padding = new Padding(LogicalToDeviceUnits(6));
        WFCColorTable colors = WFCVisualManager.GetInstance().ColorTable;
        BackColor = colors.MenuStripGradientEnd;
        prompt.ForeColor = colors.MenuStripText;
        prompt.Height = prompt.Font.Height + LogicalToDeviceUnits(8);
        prompt.Visible = false;
        ColorTheme? theme = ide.HasColorTheme ? ide.Theme : null;
        list.BackColor = theme?.Get("quickInput.background", "editorWidget.background") is { } back ? theme.Opaque(back) : theme?.Background ?? SystemColors.Window;
        list.ForeColor = theme?.Get("quickInput.foreground", "foreground") is { } fore ? theme.Opaque(fore) : theme?.Foreground ?? SystemColors.WindowText;
        input.BackColor = theme?.Get("input.background") is { } inputBack ? theme.Opaque(inputBack) : list.BackColor;
        input.ForeColor = theme?.Get("input.foreground") is { } inputFore ? theme.Opaque(inputFore) : list.ForeColor;
        input.Font = list.Font = new Font(Font.FontFamily, Font.Size + 1);
        list.ItemHeight = list.Font.Height + LogicalToDeviceUnits(6);
        ScrollBars.Apply(list, theme?.IsDark == true);
        Panel gap = new() { Dock = DockStyle.Top, Height = LogicalToDeviceUnits(5) };
        list.Visible = gap.Visible = provider is not null;
        Controls.AddRange([list, gap, prompt, input]);
        list.DrawItem += DrawItem;
        list.MouseClick += (_, e) =>
        {
            int index = list.IndexFromPoint(e.Location);
            if (index >= 0)
                Choose((QuickItem)list.Items[index]);
        };
        input.TextChanged += (_, _) => RefreshItems();
        Deactivate += (_, _) => Finish(null);
        FormClosed += (_, _) => Finish(null);
    }

    public bool AllowsSeveral { get; init; }
    public string Placeholder { init => input.PlaceholderText = value; }
    public string? Prompt { init { prompt.Text = value; prompt.Visible = !string.IsNullOrEmpty(value); } }
    public bool IsPassword { init => input.UseSystemPasswordChar = value; }
    public string Value => input.Text;
    public IReadOnlyList<QuickItem> Items => [.. list.Items.Cast<QuickItem>()];

    /// <summary>Shows the box over a window. The result is an item, a list of items, a text, or null after Esc.</summary>
    public Task<object?> ShowAsync(Form owner, string text = "")
    {
        input.Text = text;
        Rectangle area = owner.RectangleToScreen(owner.ClientRectangle);
        int width = Math.Min(LogicalToDeviceUnits(620), area.Width - LogicalToDeviceUnits(40));
        int height = provider is null ? input.Height + Padding.Vertical + (prompt.Visible ? prompt.Height : 0) : Math.Min(LogicalToDeviceUnits(380), area.Height * 3 / 4);
        Bounds = new Rectangle(area.X + (area.Width - width) / 2, area.Y + LogicalToDeviceUnits(30), width, height);
        RefreshItems();
        Show(owner);
        input.Focus();
        input.Select(text.Length, 0);
        if (provider is null)
            input.SelectAll();
        return completion.Task;
    }

    /// <summary>Asks the provider again, such as after more files were found.</summary>
    public void RefreshItems()
    {
        if (provider is null || finished)
            return;
        object? selected = (list.SelectedItem as QuickItem)?.Value;
        IReadOnlyList<QuickItem> items = provider(input.Text);
        hasImages = items.Any(item => item.Image is not null);
        list.BeginUpdate();
        list.Items.Clear();
        list.Items.AddRange([.. items.Take(MaximumItems)]);
        int index = selected is null ? -1 : list.Items.Cast<QuickItem>().ToList().FindIndex(item => Equals(item.Value, selected));
        if (list.Items.Count > 0)
            list.SelectedIndex = index > 0 && input.Text.Length == 0 ? index : 0;
        list.EndUpdate();
    }

    private void DrawItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0)
            return;
        QuickItem item = (QuickItem)list.Items[e.Index];
        bool selected = e.State.HasFlag(DrawItemState.Selected);
        WFCColorTable colors = WFCVisualManager.GetInstance().ColorTable;
        using (SolidBrush brush = new(selected ? colors.MenuItemSelected : list.BackColor))
            e.Graphics.FillRectangle(brush, e.Bounds);
        if (selected)
        {
            using Pen pen = new(colors.MenuItemBorder);
            e.Graphics.DrawRectangle(pen, e.Bounds.X, e.Bounds.Y, e.Bounds.Width - 1, e.Bounds.Height - 1);
        }
        Color fore = selected ? colors.MenuSelectedText : list.ForeColor, dim = Color.FromArgb(150, fore);
        int gap = LogicalToDeviceUnits(6), size = LogicalToDeviceUnits(16);
        Rectangle bounds = Rectangle.Inflate(e.Bounds, -gap, 0);
        const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
        if (AllowsSeveral)
        {
            ControlPaint.DrawCheckBox(e.Graphics, new Rectangle(bounds.X, bounds.Y + (bounds.Height - size) / 2, size, size), item.Checked ? ButtonState.Checked | ButtonState.Flat : ButtonState.Flat);
            bounds = Rectangle.FromLTRB(bounds.X + size + gap, bounds.Y, bounds.Right, bounds.Bottom);
        }
        if (item.Image is { } image)
            e.Graphics.DrawImage(image, bounds.X, bounds.Y + (bounds.Height - size) / 2, size, size);
        if (hasImages)
        {
            bounds = Rectangle.FromLTRB(bounds.X + size + gap, bounds.Y, bounds.Right, bounds.Bottom);
        }
        Color shade = Color.FromArgb((fore.R + (selected ? colors.MenuItemSelected.R : list.BackColor.R)) / 2,
            (fore.G + (selected ? colors.MenuItemSelected.G : list.BackColor.G)) / 2, (fore.B + (selected ? colors.MenuItemSelected.B : list.BackColor.B)) / 2);
        if (!string.IsNullOrEmpty(item.Hint))
        {
            TextRenderer.DrawText(e.Graphics, item.Hint, Font, bounds, shade, flags | TextFormatFlags.Right);
            bounds.Width -= TextRenderer.MeasureText(item.Hint, Font).Width + gap;
        }
        TextRenderer.DrawText(e.Graphics, item.Label, list.Font, bounds, fore, flags);
        int used = TextRenderer.MeasureText(e.Graphics, item.Label, list.Font, bounds.Size, flags).Width;
        if (!string.IsNullOrEmpty(item.Description) && used < bounds.Width)
            TextRenderer.DrawText(e.Graphics, item.Description, Font, Rectangle.FromLTRB(bounds.X + used, bounds.Y, bounds.Right, bounds.Bottom), shade, flags);
    }

    private void Choose(QuickItem? item)
    {
        if (AllowsSeveral && item is not null)
        {
            item.Checked = !item.Checked;
            list.Invalidate();
        }
        else if (item is not null)
            Finish(item);
    }

    /// <summary>Accepts what is selected, as Enter does.</summary>
    public void Accept()
    {
        if (provider is null)
            Finish(input.Text);
        else if (AllowsSeveral)
            Finish(list.Items.Cast<QuickItem>().Where(item => item.Checked).ToArray());
        else if (list.SelectedItem is QuickItem item)
            Finish(item);
    }

    private void Finish(object? result)
    {
        if (finished)
            return;
        finished = true;
        // The next box or the editor gets the focus first, and then the code that waits continues.
        if (!IsDisposed)
        {
            Owner?.Activate();
            Close();
        }
        completion.TrySetResult(result);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        int page = Math.Max(1, list.ClientSize.Height / list.ItemHeight - 1);
        switch (keyData)
        {
            case Keys.Escape: Finish(null); return true;
            case Keys.Enter: Accept(); return true;
            case Keys.Down: Move(1); return true;
            case Keys.Up: Move(-1); return true;
            case Keys.PageDown: Move(page); return true;
            case Keys.PageUp: Move(-page); return true;
            case Keys.Space when AllowsSeveral && list.SelectedItem is QuickItem item: Choose(item); return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);

        void Move(int by)
        {
            int count = list.Items.Count;
            if (count > 0)
                list.SelectedIndex = Math.Abs(by) == 1 ? (list.SelectedIndex + by + count) % count : Math.Clamp(list.SelectedIndex + by, 0, count - 1);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using Pen pen = new(WFCVisualManager.GetInstance().ColorTable.MenuBorder);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            const int CS_DROPSHADOW = 0x20000;
            CreateParams parameters = base.CreateParams;
            parameters.ClassStyle |= CS_DROPSHADOW;
            return parameters;
        }
    }
}

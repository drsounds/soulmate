using DrSounds.WFC;
using Soulmate.Core;

namespace Soulmate;

/// <summary>A pane in the colors of the theme.</summary>
public abstract class IdePane : WFCDockablePane
{
    protected IdePane(MainFrame main, string name, string title, string icon)
    {
        Main = main;
        Ide = main.Ide;
        Name = name;
        Text = title;
        Image = Icons.Get(icon);
        Ide.ThemeChanged += ApplyTheme;
    }

    protected MainFrame Main { get; }
    protected Ide Ide { get; }

    protected Color PaneBackColor => Color("sideBar.background", Ide.Theme.Background, SystemColors.Window);
    protected Color PaneForeColor => Color("sideBar.foreground", Ide.Theme.Foreground, SystemColors.WindowText);

    /// <summary>Without a color theme, the panes look like the rest of Windows.</summary>
    protected Color Color(string name, Color themed, Color system) =>
        !Ide.HasColorTheme ? system : Ide.Theme.Get(name) is { } color ? Ide.Theme.Opaque(color) : themed;

    protected virtual void ApplyTheme()
    {
        BackColor = PaneBackColor;
        ForeColor = PaneForeColor;
        Apply(Controls);

        void Apply(ControlCollection controls)
        {
            foreach (Control control in controls)
            {
                switch (control)
                {
                    case ToolStrip:
                        break;
                    case TextBoxBase { ReadOnly: false } or ComboBox:
                        control.BackColor = Color("input.background", Ide.Theme.Background, SystemColors.Window);
                        control.ForeColor = Color("input.foreground", Ide.Theme.Foreground, SystemColors.WindowText);
                        break;
                    default:
                        control.BackColor = PaneBackColor;
                        control.ForeColor = PaneForeColor;
                        if (control is TreeView or ListView or ListBox or RichTextBox)
                            ScrollBars.Apply(control, Ide.HasColorTheme && Ide.Theme.IsDark);
                        break;
                }
                Apply(control.Controls);
            }
        }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        ApplyTheme();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        // A pane that floats is not in the main window, which would handle its keys otherwise.
        if (IsFloating && Main.HandleKey(keyData))
            return true;
        if (keyData == Keys.Escape && !IsEditing)
        {
            Main.FocusEditor();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected virtual bool IsEditing => false;

    protected static ToolStrip CreateStrip() => new() { Dock = DockStyle.Top, GripStyle = ToolStripGripStyle.Hidden, CanOverflow = true };

    protected static ToolStripButton AddButton(ToolStrip strip, string text, string? icon, Action action)
    {
        ToolStripButton button = new(text) { ToolTipText = text };
        if (icon is not null)
        {
            button.Image = Icons.Get(icon);
            button.DisplayStyle = ToolStripItemDisplayStyle.Image;
        }
        button.Click += (_, _) => action();
        strip.Items.Add(button);
        return button;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            Ide.ThemeChanged -= ApplyTheme;
        base.Dispose(disposing);
    }
}

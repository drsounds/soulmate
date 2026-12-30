using System.Text;

namespace Soulmate;

/// <summary>The output of tasks, extensions, and language servers, each on a channel of its own.</summary>
public sealed class OutputPane : IdePane
{
    private const int Limit = 1 << 20;
    private readonly Dictionary<string, StringBuilder> channels = [];
    private readonly ToolStripComboBox selector = new() { DropDownStyle = ComboBoxStyle.DropDownList, AutoSize = false, Width = 180 };
    private readonly RichTextBox text = new()
    {
        Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, ReadOnly = true, WordWrap = false, Font = new Font("Consolas", 9.5f), DetectUrls = false, HideSelection = false
    };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 60 };
    private readonly StringBuilder pending = new();

    public OutputPane(MainFrame main) : base(main, "Output", "Output", "output")
    {
        ToolStrip strip = CreateStrip();
        selector.Width = LogicalToDeviceUnits(180);
        strip.Items.Add(new ToolStripLabel("Show output from:"));
        strip.Items.Add(selector);
        AddButton(strip, "Clear Output", "stop", () => Write(Selected, null));
        AddButton(strip, "Word Wrap", "wrap", () => text.WordWrap = !text.WordWrap);
        Controls.Add(text);
        Controls.Add(strip);
        selector.SelectedIndexChanged += (_, _) => ShowSelected();
        timer.Tick += (_, _) => Flush();
        text.MouseDoubleClick += (_, e) =>
        {
            int line = text.GetLineFromCharIndex(text.GetCharIndexFromPosition(e.Location));
            if (line < text.Lines.Length)
                Main.OpenLocationIn(text.Lines[line]);
        };
        Ide.Output += Write;
        Write("Soulmate", "");
        Write(TaskRunner.Channel, "");
    }

    private string Selected => selector.SelectedItem as string ?? "Soulmate";
    public string GetText(string channel) => channels.TryGetValue(channel, out StringBuilder? content) ? content.ToString() : "";

    public void Select(string channel)
    {
        if (!channels.ContainsKey(channel))
            Write(channel, "");
        selector.SelectedItem = channel;
    }

    private void Write(string channel, string? value)
    {
        if (!channels.TryGetValue(channel, out StringBuilder? content))
        {
            channels[channel] = content = new StringBuilder();
            selector.Items.Add(channel);
            if (selector.SelectedIndex < 0)
                selector.SelectedIndex = 0;
        }
        if (value is null)
            content.Clear();
        else
            content.Append(value);
        bool cut = content.Length > Limit;
        if (cut)
            content.Remove(0, content.Length - Limit / 2);
        if (channel != Selected)
            return;
        if (value is null || cut)
            ShowSelected();
        else if (value.Length > 0)
        {
            // A fast task writes thousands of lines, which are shown together.
            pending.Append(value);
            timer.Start();
        }
    }

    private void Flush()
    {
        timer.Stop();
        if (pending.Length == 0 || text.IsDisposed)
            return;
        text.AppendText(pending.ToString());
        pending.Clear();
        text.SelectionStart = text.TextLength;
        text.ScrollToCaret();
    }

    private void ShowSelected()
    {
        pending.Clear();
        text.Text = GetText(Selected);
        text.SelectionStart = text.TextLength;
        text.ScrollToCaret();
    }

    protected override void ApplyTheme()
    {
        base.ApplyTheme();
        BackColor = text.BackColor = Color("panel.background", Ide.Theme.Background, SystemColors.Window);
        // This also changes the text that is already there.
        text.ForeColor = Color("terminal.foreground", Ide.Theme.Foreground, SystemColors.WindowText);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Ide.Output -= Write;
            timer.Dispose();
        }
        base.Dispose(disposing);
    }
}

using DrSounds.WFC;

namespace Soulmate;

/// <summary>Shows the messages of extensions one after the other, on a yellow bar like that of Office and Internet Explorer.</summary>
internal sealed class NotificationBar : ToolStrip
{
    private sealed record Notification(string Level, string Text, IReadOnlyList<string> Items, TaskCompletionSource<int?> Completion);

    private readonly Queue<Notification> waiting = new();
    private Notification? current;

    public NotificationBar()
    {
        Dock = DockStyle.Top;
        GripStyle = ToolStripGripStyle.Hidden;
        Visible = false;
        BackColor = SystemColors.Info;
        ForeColor = SystemColors.InfoText;
        RenderMode = ToolStripRenderMode.System;
        ShowItemToolTips = true;
    }

    /// <returns>The index of the button that the user has chosen, or null.</returns>
    public Task<int?> ShowAsync(string level, string text, IReadOnlyList<string> items)
    {
        Notification notification = new(level, text, items, new TaskCompletionSource<int?>());
        waiting.Enqueue(notification);
        if (current is null)
            ShowNext();
        return notification.Completion.Task;
    }

    private void ShowNext()
    {
        Items.Clear();
        current = waiting.TryDequeue(out Notification? next) ? next : null;
        Visible = current is not null;
        if (current is null)
            return;
        Items.Add(new ToolStripLabel(Icons.Get(current.Level switch { "error" => "error", "warning" => "problems", _ => "information" }, LogicalToDeviceUnits(16))));
        string line = current.Text.ReplaceLineEndings(" ");
        Items.Add(new ToolStripLabel((line.Length > 160 ? line[..160] + "..." : line).Replace("&", "&&")) { ToolTipText = current.Text, ForeColor = ForeColor });
        ToolStripButton close = new("✕") { Alignment = ToolStripItemAlignment.Right, ToolTipText = "Close", ForeColor = ForeColor };
        close.Click += (_, _) => Finish(null);
        Items.Add(close);
        for (int i = 0; i < current.Items.Count; i++)
        {
            int index = i;
            ToolStripButton button = new(current.Items[i].Replace("&", "&&")) { ForeColor = ForeColor };
            button.Click += (_, _) => Finish(index);
            Items.Add(new ToolStripSeparator());
            Items.Add(button);
        }
        if (current.Items.Count > 0)
            return;
        // A message without a question goes away by itself.
        Notification shown = current;
        System.Windows.Forms.Timer timer = new() { Interval = 10000 };
        timer.Tick += (_, _) =>
        {
            timer.Dispose();
            if (current == shown && !IsDisposed)
                Finish(null);
        };
        timer.Start();
    }

    private void Finish(int? result)
    {
        Notification? finished = current;
        ShowNext();
        finished?.Completion.TrySetResult(result);
    }
}

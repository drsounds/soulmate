using Soulmate.Core;

namespace Soulmate;

/// <summary>The errors and warnings of language servers, extensions, and tasks.</summary>
public sealed class ProblemsPane : IdePane
{
    private const int Limit = 2000;
    private readonly ListView list = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, BorderStyle = BorderStyle.None, HideSelection = false, ShowItemToolTips = true, MultiSelect = false
    };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 100 };

    public ProblemsPane(MainFrame main) : base(main, "Problems", "Problems", "problems")
    {
        ImageList images = new() { ColorDepth = ColorDepth.Depth32Bit, ImageSize = LogicalToDeviceUnits(new Size(16, 16)) };
        foreach (string name in new[] { "error", "problems", "information" })
            images.Images.Add(name, Icons.Get(name, images.ImageSize.Width));
        list.SmallImageList = images;
        list.Columns.Add("Description", LogicalToDeviceUnits(520));
        list.Columns.Add("Code", LogicalToDeviceUnits(80));
        list.Columns.Add("Source", LogicalToDeviceUnits(90));
        list.Columns.Add("File", LogicalToDeviceUnits(220));
        list.Columns.Add("Line", LogicalToDeviceUnits(60), HorizontalAlignment.Right);
        Controls.Add(list);
        list.ClientSizeChanged += (_, _) => FitDescription();
        list.ItemActivate += (_, _) => Open();
        timer.Tick += (_, _) => Fill();
        Ide.ProblemsChanged += Schedule;
    }

    public int Count => list.Items.Count;

    // Servers report file after file, so the list waits a moment.
    private void Schedule() => timer.Start();

    /// <summary>The description gets the width that the other columns leave.</summary>
    private void FitDescription()
    {
        int others = list.Columns.Cast<ColumnHeader>().Skip(1).Sum(column => column.Width);
        int width = Math.Max(LogicalToDeviceUnits(200), list.ClientSize.Width - others);
        if (list.Columns[0].Width != width)
            list.Columns[0].Width = width;
    }

    private void Open()
    {
        if (list.SelectedItems is [{ Tag: ProblemEntry entry }])
            Main.OpenLocation(entry.Path, entry.Problem.Range);
    }

    private void Fill()
    {
        timer.Stop();
        list.BeginUpdate();
        list.Items.Clear();
        ProblemEntry[] entries = [.. Ide.Problems.OrderBy(entry => entry.Problem.Severity).ThenBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase).ThenBy(entry => entry.Problem.Range.Start)];
        list.Items.AddRange([.. entries.Take(Limit).Select(entry => new ListViewItem([entry.Problem.Message.ReplaceLineEndings(" "), entry.Problem.Code ?? "", entry.Problem.Source ?? "",
            Ide.Workspace.AsRelativePath(entry.Path), (entry.Problem.Range.Start.Line + 1).ToString()],
            entry.Problem.Severity switch { ProblemSeverity.Error => "error", ProblemSeverity.Warning => "problems", _ => "information" })
        { Tag = entry, ToolTipText = entry.Problem.Message })]);
        list.EndUpdate();
        Text = entries.Length == 0 ? "Problems" : $"Problems ({entries.Length})";
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Ide.ProblemsChanged -= Schedule;
            timer.Dispose();
        }
        base.Dispose(disposing);
    }
}

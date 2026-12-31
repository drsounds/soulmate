using Soulmate.Core;

namespace Soulmate;

/// <summary>The symbols of the file in the active editor.</summary>
public sealed class OutlinePane : IdePane
{
    private readonly TreeView tree = new() { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, HideSelection = false, ShowLines = false, FullRowSelect = true, ShowNodeToolTips = true };
    private readonly Label empty = new() { Dock = DockStyle.Top, Padding = new Padding(8) };
    private readonly ImageList images = new() { ColorDepth = ColorDepth.Depth32Bit };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 500 };
    private IReadOnlyList<CodeSymbol> shown = [];
    private string? shownKey;
    private int request;

    public OutlinePane(MainFrame main) : base(main, "Outline", "Outline", "symbol")
    {
        images.ImageSize = LogicalToDeviceUnits(new Size(16, 16));
        images.Images.Add(Icons.Get("symbol", images.ImageSize.Width));
        tree.ImageList = images;
        tree.ItemHeight = LogicalToDeviceUnits(21);
        empty.Height = LogicalToDeviceUnits(60);
        Controls.Add(tree);
        Controls.Add(empty);
        tree.NodeMouseClick += (_, e) =>
        {
            // A click on the plus sign only opens the node.
            if (e.Button == MouseButtons.Left && tree.HitTest(e.Location).Location is TreeViewHitTestLocations.Label or TreeViewHitTestLocations.Image)
                Open(e.Node);
        };
        tree.KeyDown += (_, e) =>
        {
            if (e.KeyData != Keys.Enter)
                return;
            Open(tree.SelectedNode);
            e.Handled = e.SuppressKeyPress = true;
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Main.Run(RefreshAsync);
        };
        Ide.ActiveChanged += Schedule;
        Ide.DocumentChanged += Schedule;
        Ide.ClientsChanged += Schedule;
        Show(null, []);
    }

    public TreeView Tree => tree;

    // The user may still be typing.
    private void Schedule()
    {
        timer.Stop();
        timer.Start();
    }

    private async Task RefreshAsync()
    {
        int current = ++request;
        EditorDocument? document = Ide.Active?.TextDocument;
        IReadOnlyList<CodeSymbol> found = document is null ? []
            : await Ide.AskAsync(document, LanguageFeatures.Symbols, client => client.SymbolsAsync(document.Key, default), list => list.Count > 0) ?? [];
        if (current == request && !IsDisposed)
            Show(document?.Key, found);
    }

    private void Show(string? key, IReadOnlyList<CodeSymbol> symbols)
    {
        empty.Text = key is null ? "No file is open." : "No symbols were found in this file.";
        empty.Visible = symbols.Count == 0;
        if (key == shownKey && symbols.SequenceEqual(shown))
            return;
        // What the user has closed stays closed while they edit the same file.
        HashSet<string> closed = key == shownKey ? [.. Nodes(tree.Nodes).Where(node => node.Nodes.Count > 0 && !node.IsExpanded).Select(node => node.FullPath)] : [];
        (shownKey, shown) = (key, symbols);
        tree.BeginUpdate();
        tree.Nodes.Clear();
        List<TreeNode> parents = [];
        foreach (CodeSymbol symbol in symbols)
        {
            TreeNode node = new(symbol.Name) { Tag = symbol, ToolTipText = symbol.Detail };
            int depth = Math.Min(symbol.Depth, parents.Count);
            (depth == 0 ? tree.Nodes : parents[depth - 1].Nodes).Add(node);
            parents.RemoveRange(depth, parents.Count - depth);
            parents.Add(node);
        }
        tree.ExpandAll();
        foreach (TreeNode node in Nodes(tree.Nodes).Where(node => closed.Contains(node.FullPath)).ToArray())
            node.Collapse(true);
        if (tree.Nodes.Count > 0)
            tree.Nodes[0].EnsureVisible();
        tree.EndUpdate();
    }

    private static IEnumerable<TreeNode> Nodes(TreeNodeCollection nodes) => nodes.Cast<TreeNode>().SelectMany(node => Nodes(node.Nodes).Prepend(node));

    private void Open(TreeNode? node)
    {
        if (node?.Tag is CodeSymbol symbol && shownKey is not null && Ide.Active is { TextDocument: { } document } view && document.Key == shownKey)
        {
            view.Select(symbol.Range);
            view.Editor.Focus();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Ide.ActiveChanged -= Schedule;
            Ide.DocumentChanged -= Schedule;
            Ide.ClientsChanged -= Schedule;
            timer.Dispose();
            images.Dispose();
        }
        base.Dispose(disposing);
    }
}

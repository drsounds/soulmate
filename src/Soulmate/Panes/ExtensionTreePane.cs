using System.Text.Json.Nodes;
using DrSounds.WFC;
using Soulmate.Core;

namespace Soulmate;

/// <summary>A tree view supplied by an extension.</summary>
public sealed class ExtensionTreePane : IdePane
{
    private readonly int registration;
    private readonly TreeView tree = new() { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, HideSelection = false, ShowLines = false, FullRowSelect = true, ShowNodeToolTips = true };
    private readonly HashSet<TreeNode> loaded = [];
    private int refresh;

    public ExtensionTreePane(MainFrame main, ExtensionHost host, int registration, string viewId, string title)
        : base(main, $"ExtensionTree_{registration}", title, "symbol")
    {
        Host = host;
        this.registration = registration;
        ViewId = viewId;
        ToolStrip strip = CreateStrip();
        Main.AddContributedItems(strip.Items, "view/title", null, false,
            new Dictionary<string, object?> { ["view"] = viewId });
        Controls.Add(tree);
        if (strip.Items.Count > 0)
            Controls.Add(strip);
        tree.BeforeExpand += (_, e) =>
        {
            if (e.Node is { } node && !loaded.Contains(node))
                Main.Run(() => LoadChildrenAsync(node, (node.Tag as JsonObject)?.GetString("handle")));
        };
        tree.NodeMouseDoubleClick += (_, e) => Activate(e.Node);
        tree.AfterSelect += (_, e) =>
        {
            if (e.Node is { } node)
                Host.SetTreeViewSelection(registration, (node.Tag as JsonObject)?.GetString("handle"));
        };
        tree.KeyDown += (_, e) =>
        {
            if (e.KeyData != Keys.Enter)
                return;
            Activate(tree.SelectedNode);
            e.Handled = e.SuppressKeyPress = true;
        };
        tree.NodeMouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Right)
                ShowContextMenu(e.Node, e.Location);
        };
        Main.Ide.ThemeChanged += ApplyTreeTheme;
        Main.Ide.Post(Refresh);
    }

    public ExtensionHost Host { get; }
    public string ViewId { get; }
    public void SetVisible(bool visible) => Host.SetTreeViewVisibility(registration, visible);

    public void RefreshTree()
    {
        if (IsDisposed)
            return;
        int current = ++refresh;
        loaded.Clear();
        tree.BeginUpdate();
        tree.Nodes.Clear();
        tree.EndUpdate();
        Main.Run(async () =>
        {
            JsonArray children = await Host.GetTreeChildrenAsync(registration);
            if (current != refresh || IsDisposed)
                return;
            AddNodes(tree.Nodes, children);
        });
    }

    private async Task LoadChildrenAsync(TreeNode parent, string? handle)
    {
        JsonArray children = await Host.GetTreeChildrenAsync(registration, handle);
        if (IsDisposed || parent.TreeView is null)
            return;
        tree.BeginUpdate();
        parent.Nodes.Clear();
        AddNodes(parent.Nodes, children);
        loaded.Add(parent);
        tree.EndUpdate();
    }

    private void AddNodes(TreeNodeCollection parent, JsonArray children)
    {
        foreach (JsonNode? item in children)
        {
            if (item is not JsonObject descriptor)
                continue;
            TreeNode node = new(descriptor.GetString("label") ?? "")
            {
                Tag = (JsonObject)descriptor.DeepClone(),
                ToolTipText = descriptor.GetString("tooltip") ?? ""
            };
            if (descriptor.Get("collapsible").AsBool() == true)
                node.Nodes.Add(new TreeNode());
            parent.Add(node);
        }
    }

    private void Activate(TreeNode? node)
    {
        if ((node?.Tag as JsonObject)?.GetString("command") is not { Length: > 0 } command)
            return;
        JsonObject descriptor = (JsonObject)node!.Tag!;
        JsonArray args = new()
        {
            new JsonObject
            {
                ["$treeItem"] = new JsonObject { ["id"] = registration, ["handle"] = descriptor.GetString("handle") }
            }
        };
        if (descriptor["arguments"] is JsonArray contributed)
        {
            args.Clear();
            foreach (JsonNode? argument in contributed)
                args.Add(argument?.DeepClone());
        }
        Main.Run(() => Main.RunCommandAsync(command, args));
    }

    private void ShowContextMenu(TreeNode? node, Point location)
    {
        if (node is null)
            return;
        ContextMenuStrip menu = new();
        WFCPopupMenu.EnableAnimation(menu);
        JsonObject? descriptor = node.Tag as JsonObject;
        string? contextValue = descriptor?.GetString("contextValue");
        Main.AddContributedItems(menu.Items, "view/item/context", null, false,
            new Dictionary<string, object?> { ["view"] = ViewId, ["viewItem"] = contextValue },
            new JsonArray(new JsonObject { ["$treeItem"] = new JsonObject { ["id"] = registration, ["handle"] = descriptor?.GetString("handle") } }));
        if (menu.Items.Count == 0)
        {
            menu.Dispose();
            return;
        }
        menu.Closed += (_, _) => menu.Dispose();
        menu.Show(tree, location);
    }

    private void ApplyTreeTheme()
    {
        tree.BackColor = PaneBackColor;
        tree.ForeColor = PaneForeColor;
        ScrollBars.Apply(tree, Ide.HasColorTheme && Ide.Theme.IsDark);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Main.Ide.ThemeChanged -= ApplyTreeTheme;
            tree.Dispose();
        }
        base.Dispose(disposing);
    }
}

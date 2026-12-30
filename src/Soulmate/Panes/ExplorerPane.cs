using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.VisualBasic.FileIO;
using Soulmate.Core;

namespace Soulmate;

/// <summary>The files and folders of the workspace.</summary>
public sealed class ExplorerPane : IdePane
{
    private sealed record Entry(string Path, bool IsDirectory, WorkspaceFolder? Root = null);

    private readonly TreeView tree = new()
    {
        Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, LabelEdit = true, HideSelection = false, ShowLines = false, FullRowSelect = true, ShowRootLines = true
    };
    private readonly ImageList images = new() { ColorDepth = ColorDepth.Depth32Bit };
    private readonly LinkLabel empty = new() { Dock = DockStyle.Top, Padding = new Padding(8), AutoSize = false };
    /// <summary>The folder where a new file or folder is being named.</summary>
    private (string Directory, bool IsDirectory)? creating;

    public ExplorerPane(MainFrame main) : base(main, "Explorer", "Explorer", "explorer")
    {
        images.ImageSize = LogicalToDeviceUnits(new Size(16, 16));
        images.Images.Add("folder", Icons.Get("folder", images.ImageSize.Width));
        images.Images.Add("open", Icons.Get("open", images.ImageSize.Width));
        images.Images.Add("workspace", Icons.Get("workspace", images.ImageSize.Width));
        tree.ImageList = images;
        tree.ItemHeight = LogicalToDeviceUnits(21);
        empty.Height = LogicalToDeviceUnits(80);
        empty.Text = "No folder is open.\nOpen Folder...\nOpen Workspace...";
        empty.Links.Add(empty.Text.IndexOf("Open Folder"), "Open Folder...".Length, IdeCommand.OpenFolder);
        empty.Links.Add(empty.Text.IndexOf("Open Workspace"), "Open Workspace...".Length, IdeCommand.OpenWorkspace);
        empty.LinkClicked += (_, e) => main.ExecuteCommand((IdeCommand)e.Link!.LinkData!);
        ToolStrip strip = CreateStrip();
        AddButton(strip, "New File", "new", () => Create(false));
        AddButton(strip, "New Folder", "folder", () => Create(true));
        AddButton(strip, "Refresh", "redo", Reload);
        AddButton(strip, "Collapse All", "outdent", CollapseAll);
        Controls.Add(tree);
        Controls.Add(empty);
        Controls.Add(strip);

        tree.BeforeExpand += (_, e) => Fill(e.Node!);
        tree.AfterExpand += (_, e) => SetFolderImage(e.Node!, true);
        tree.AfterCollapse += (_, e) => SetFolderImage(e.Node!, false);
        tree.NodeMouseDoubleClick += (_, e) =>
        {
            if (e.Node?.Tag is Entry { IsDirectory: false } entry)
                Main.OpenFile(entry.Path);
        };
        tree.NodeMouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Right)
                tree.SelectedNode = e.Node;
        };
        tree.KeyDown += Tree_KeyDown;
        tree.BeforeLabelEdit += (_, e) => e.CancelEdit = creating is null && e.Node!.Tag is not Entry { Root: null };
        tree.AfterLabelEdit += Tree_AfterLabelEdit;
        tree.ItemDrag += (_, e) =>
        {
            if (e.Item is TreeNode { Tag: Entry { Root: null } entry })
                tree.DoDragDrop(new DataObject(DataFormats.FileDrop, new[] { entry.Path }), DragDropEffects.Copy);
        };
        ContextMenuStrip menu = new();
        menu.Opening += (_, e) =>
        {
            FillMenu(menu.Items);
            e.Cancel = false;
        };
        tree.ContextMenuStrip = menu;
        Ide.WorkspaceChanged += Reload;
        Ide.SettingsChanged += Update;
        Reload();
    }

    public TreeView Tree => tree;
    public bool HasTreeFocus => tree.Focused;
    protected override bool IsEditing => tree.SelectedNode?.IsEditing == true;

    private string? SelectedPath => (tree.SelectedNode?.Tag as Entry)?.Path;

    private string? SelectedDirectory => tree.SelectedNode?.Tag switch
    {
        Entry { IsDirectory: true } entry => entry.Path,
        Entry entry => Path.GetDirectoryName(entry.Path),
        _ => Ide.Workspace.Folders.FirstOrDefault()?.Path
    };

    // --- Content ---------------------------------------------------------------------------------

    public void Reload()
    {
        HashSet<string> expanded = new(Nodes(tree.Nodes).Where(node => node.IsExpanded).Select(node => ((Entry)node.Tag!).Path), StringComparer.OrdinalIgnoreCase);
        string? selected = SelectedPath;
        bool first = tree.Nodes.Count == 0;
        tree.BeginUpdate();
        tree.Nodes.Clear();
        foreach (WorkspaceFolder folder in Ide.Workspace.Folders)
        {
            TreeNode node = CreateNode(new Entry(folder.Path, true, folder), folder.Name);
            node.ImageKey = node.SelectedImageKey = "workspace";
            node.ToolTipText = folder.Path;
            tree.Nodes.Add(node);
            if (first || expanded.Contains(folder.Path) || Ide.Workspace.Folders.Count == 1)
                node.Expand();
        }
        Expand(tree.Nodes);
        tree.EndUpdate();
        empty.Visible = Ide.Workspace.Folders.Count == 0;
        if (selected is not null)
            Reveal(selected, false);

        void Expand(TreeNodeCollection nodes)
        {
            foreach (TreeNode node in nodes)
            {
                if (expanded.Contains(((Entry)node.Tag!).Path))
                    node.Expand();
                if (node.IsExpanded)
                    Expand(node.Nodes);
            }
        }
    }

    /// <summary>Compares the folders that have been read with the disk, and keeps everything else as it is.</summary>
    public new void Update()
    {
        if (IsEditing)
            return;
        tree.BeginUpdate();
        foreach (TreeNode root in tree.Nodes)
            UpdateNode(root);
        tree.EndUpdate();

        void UpdateNode(TreeNode node)
        {
            if (node.Tag is not Entry { IsDirectory: true } || IsUnread(node))
                return;
            Fill(node, true);
            foreach (TreeNode child in node.Nodes)
                UpdateNode(child);
        }
    }

    private static bool IsUnread(TreeNode node) => node.Nodes is [{ Tag: null }];

    private static IEnumerable<TreeNode> Nodes(TreeNodeCollection nodes) =>
        nodes.Cast<TreeNode>().Where(node => node.Tag is Entry).SelectMany(node => Nodes(node.Nodes).Prepend(node));

    private void Fill(TreeNode node, bool again = false)
    {
        if (node.Tag is not Entry entry || !again && !IsUnread(node))
            return;
        Dictionary<string, TreeNode> known = node.Nodes.Cast<TreeNode>().Where(child => child.Tag is Entry)
            .ToDictionary(child => child.Text + (((Entry)child.Tag!).IsDirectory ? "/" : ""), StringComparer.OrdinalIgnoreCase);
        List<TreeNode> nodes = [];
        try
        {
            string? root = Ide.Workspace.GetFolder(entry.Path)?.Path;
            System.Text.Json.Nodes.JsonNode? exclude = Ide.Settings.Get("files.exclude", entry.Path);
            foreach (FileSystemInfo info in new DirectoryInfo(entry.Path).EnumerateFileSystemInfos()
                .OrderBy(info => info is not DirectoryInfo).ThenBy(info => info.Name, NaturalComparer.Instance))
            {
                if (root is not null && FileIndex.IsExcluded(exclude, Path.GetRelativePath(root, info.FullName).Replace('\\', '/')))
                    continue;
                bool isDirectory = info is DirectoryInfo;
                nodes.Add(known.GetValueOrDefault(info.Name + (isDirectory ? "/" : "")) ?? CreateNode(new Entry(info.FullName, isDirectory), info.Name));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (node.Nodes.Count == 0 || IsUnread(node))
                nodes.Add(new TreeNode(exception.Message));
        }
        if (again && nodes.SequenceEqual(node.Nodes.Cast<TreeNode>()))
            return;
        bool expanded = node.IsExpanded;
        HashSet<TreeNode> open = [.. nodes.Where(child => child.IsExpanded)];
        TreeNode? selected = tree.SelectedNode;
        node.Nodes.Clear();
        node.Nodes.AddRange([.. nodes]);
        foreach (TreeNode child in open)
            child.Expand();
        if (expanded && again)
            node.Expand();
        if (selected?.TreeView is not null)
            tree.SelectedNode = selected;
    }

    private TreeNode CreateNode(Entry entry, string text)
    {
        TreeNode node = new(text) { Tag = entry };
        node.ImageKey = node.SelectedImageKey = entry.IsDirectory ? "folder" : GetFileImage(entry.Path);
        if (entry.IsDirectory)
            node.Nodes.Add(new TreeNode());
        return node;
    }

    private static void SetFolderImage(TreeNode node, bool open)
    {
        if (node.Tag is Entry { Root: null })
            node.ImageKey = node.SelectedImageKey = open ? "open" : "folder";
    }

    private string GetFileImage(string path)
    {
        string extension = Path.GetExtension(path).ToLowerInvariant();
        string key = extension.Length == 0 || extension == ".exe" ? ".*" : extension;
        if (!images.Images.ContainsKey(key))
            images.Images.Add(key, ShellIcon.Get(key == ".*" ? "file" : "file" + key, images.ImageSize.Width) ?? Icons.Get("file", images.ImageSize.Width));
        return key;
    }

    private void CollapseAll()
    {
        foreach (TreeNode root in tree.Nodes)
        {
            foreach (TreeNode child in root.Nodes)
                child.Collapse();
        }
    }

    /// <summary>Selects a file, and opens the folders above it.</summary>
    public bool Reveal(string path, bool openFolders = true)
    {
        TreeNodeCollection nodes = tree.Nodes;
        while (true)
        {
            TreeNode? next = nodes.Cast<TreeNode>().Where(node => node.Tag is Entry entry && Workspace.IsInside(entry.Path, path))
                .MaxBy(node => ((Entry)node.Tag!).Path.Length);
            if (next is null)
                return false;
            if (Workspace.PathEquals(((Entry)next.Tag!).Path, path))
            {
                tree.SelectedNode = next;
                next.EnsureVisible();
                return true;
            }
            if (!openFolders && !next.IsExpanded)
                return false;
            next.Expand();
            nodes = next.Nodes;
        }
    }

    // --- Actions ---------------------------------------------------------------------------------

    private void FillMenu(ToolStripItemCollection items)
    {
        items.Clear();
        Entry? entry = tree.SelectedNode?.Tag as Entry;
        if (entry is { IsDirectory: false })
        {
            Add("&Open", () => Main.OpenFile(entry.Path), "open");
            items.Add(new ToolStripSeparator());
        }
        if (SelectedDirectory is not null)
        {
            Add("New &File...", () => Create(false), "new");
            Add("New F&older...", () => Create(true), "folder");
        }
        if (entry is not null)
        {
            Add("&Reveal in File Explorer", () => Process.Start("explorer.exe", $"/select,\"{entry.Path}\""));
            Add("Open in External &Terminal", () => Main.OpenTerminal(SelectedDirectory!), "terminal");
            if (entry.IsDirectory)
                Add("Find in F&older...", () => Main.ShowSearch(null, Path.GetRelativePath(Ide.Workspace.GetFolder(entry.Path)?.Path ?? entry.Path, entry.Path).Replace('\\', '/')), "findfiles");
            items.Add(new ToolStripSeparator());
            Add("&Copy Path", () => Clipboard.SetText(entry.Path), "copy");
            Add("Copy Re&lative Path", () => Clipboard.SetText(Ide.Workspace.AsRelativePath(entry.Path)));
        }
        if (entry is { Root: null })
        {
            items.Add(new ToolStripSeparator());
            Add("Rena&me...", () => tree.SelectedNode!.BeginEdit());
            Add("&Delete", Delete);
        }
        items.Add(new ToolStripSeparator());
        Add("&Add Folder to Workspace...", () => Main.ExecuteCommand(IdeCommand.AddFolder), "workspace");
        if (entry?.Root is { } root)
            Add("Remove Folder from &Workspace", () => Main.RemoveFolder(root));
        if (entry is not null)
            Main.AddContributedItems(items, "explorer/context", entry.Path, entry.IsDirectory);

        void Add(string text, Action action, string? icon = null)
        {
            ToolStripMenuItem item = new(text, icon is null ? null : Icons.Get(icon));
            item.Click += (_, _) => action();
            items.Add(item);
        }
    }

    private void Tree_KeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.KeyData)
        {
            case Keys.Enter when tree.SelectedNode is { Tag: Entry entry } node:
                if (entry.IsDirectory)
                    node.Toggle();
                else
                    Main.OpenFile(entry.Path);
                break;
            case Keys.F2: tree.SelectedNode?.BeginEdit(); break;
            case Keys.Delete: Delete(); break;
            default: return;
        }
        e.Handled = e.SuppressKeyPress = true;
    }

    /// <summary>Adds a node, whose name the user then types.</summary>
    private void Create(bool isDirectory)
    {
        if (SelectedDirectory is not { } directory || !Reveal(directory))
            return;
        TreeNode parent = tree.SelectedNode!;
        parent.Expand();
        TreeNode node = new(isDirectory ? "New Folder" : "new.txt") { ImageKey = isDirectory ? "folder" : GetFileImage("a.txt") };
        node.SelectedImageKey = node.ImageKey;
        parent.Nodes.Insert(0, node);
        parent.Expand();
        creating = (directory, isDirectory);
        tree.SelectedNode = node;
        tree.Focus();
        node.BeginEdit();
    }

    private void Tree_AfterLabelEdit(object? sender, NodeLabelEditEventArgs e)
    {
        TreeNode node = e.Node!;
        (string Directory, bool IsDirectory)? created = creating;
        creating = null;
        e.CancelEdit = true;
        string name = (e.Label ?? "").Trim();
        // The tree must not change while it handles the event.
        BeginInvoke(() =>
        {
            try
            {
                if (created is { } target)
                {
                    node.Remove();
                    if (name.Length == 0)
                        return;
                    string path = Path.GetFullPath(name, target.Directory);
                    if (File.Exists(path) || Directory.Exists(path))
                        throw new IOException($"{name} already exists.");
                    if (target.IsDirectory)
                        Directory.CreateDirectory(path);
                    else
                    {
                        // As in VS Code, "folder/file.txt" creates the folder too.
                        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                        using (new FileStream(path, FileMode.CreateNew))
                        {
                        }
                    }
                    Update();
                    Reveal(path);
                    if (!target.IsDirectory)
                        Main.OpenFile(path);
                }
                else if (name.Length > 0 && node.Tag is Entry entry && name != node.Text)
                {
                    string path = Path.GetFullPath(name, Path.GetDirectoryName(entry.Path)!);
                    if (entry.IsDirectory)
                        Directory.Move(entry.Path, path);
                    else
                        File.Move(entry.Path, path);
                    Main.FileMoved(entry.Path, path);
                    Update();
                    Reveal(path);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                MessageBox.Show(Main, exception.Message, "Explorer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        });
    }

    private void Delete()
    {
        if (tree.SelectedNode?.Tag is not Entry { Root: null } entry || MessageBox.Show(Main,
            $"Move {Path.GetFileName(entry.Path)}{(entry.IsDirectory ? " and its contents" : "")} to the Recycle Bin?", "Delete", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
            return;
        try
        {
            if (entry.IsDirectory)
                FileSystem.DeleteDirectory(entry.Path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            else
                FileSystem.DeleteFile(entry.Path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            MessageBox.Show(Main, exception.Message, "Delete", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        Update();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Ide.WorkspaceChanged -= Reload;
            Ide.SettingsChanged -= Update;
            images.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// <summary>Sorts file2 before file10, like Windows.</summary>
internal sealed partial class NaturalComparer : IComparer<string>
{
    public static NaturalComparer Instance { get; } = new();
    public int Compare(string? x, string? y) => StrCmpLogicalW(x ?? "", y ?? "");

    [LibraryImport("shlwapi.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int StrCmpLogicalW(string x, string y);
}

/// <summary>The icons that Windows has for types of files.</summary>
internal static partial class ShellIcon
{
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct FileInfo
    {
        public nint Icon;
        public int Index;
        public uint Attributes;
        public fixed char DisplayName[260];
        public fixed char TypeName[80];
    }

    public static unsafe Bitmap? Get(string fileName, int size)
    {
        const uint icon = 0x100, smallIcon = 0x1, useAttributes = 0x10, normal = 0x80;
        FileInfo info = default;
        if (SHGetFileInfoW(fileName, normal, ref info, (uint)sizeof(FileInfo), icon | (size <= 20 ? smallIcon : 0) | useAttributes) == 0 || info.Icon == 0)
            return null;
        try
        {
            using Icon handle = Icon.FromHandle(info.Icon);
            using Bitmap original = handle.ToBitmap();
            return new Bitmap(original, size, size);
        }
        finally
        {
            DestroyIcon(info.Icon);
        }
    }

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint SHGetFileInfoW(string path, uint attributes, ref FileInfo info, uint size, uint flags);
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(nint icon);
}

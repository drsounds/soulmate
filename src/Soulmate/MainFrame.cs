using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Nodes;
using DrSounds.Soulmate.Internal.Packages.Feature.Plugins;
using DrSounds.Soulmate.Internal.Packages.Service.Updates;
using DrSounds.WFC;
using Soulmate.Core;

namespace Soulmate;

/// <summary>The main window: menus, toolbars, panes, and the documents in tabs.</summary>
public sealed partial class MainFrame : WFCFrame
{
    private static readonly (string Name, Func<WFCVisualManager?> Create)[] OfficeThemes =
    [
        ("Office 2003 Blue", () => new WFCVisualManagerOffice2003()),
        ("Office 2003 Olive", () => new WFCVisualManagerOffice2003(WFCOffice2003Style.Olive)),
        ("Office 2003 Silver", () => new WFCVisualManagerOffice2003(WFCOffice2003Style.Silver)),
        ("Visual Studio 2005", () => new WFCVisualManagerVS2005()),
        ("Visual Studio 2008", () => new WFCVisualManagerVS2008()),
        ("Visual Studio 2010", () => new WFCVisualManagerVS2010()),
        ("Visual Studio 2012", () => new WFCVisualManagerVS2012()),
        ("Office 2007 Blue", () => new WFCVisualManagerOffice2007()),
        ("Office 2007 Black", () => new WFCVisualManagerOffice2007(WFCOffice2007Style.ObsidianBlack)),
        ("Office 2007 Silver", () => new WFCVisualManagerOffice2007(WFCOffice2007Style.Silver)),
        ("Office 2010 Blue", () => new WFCVisualManagerOffice2010(WFCOffice2010Style.Blue)),
        ("Office 2010 Black", () => new WFCVisualManagerOffice2010(WFCOffice2010Style.Black)),
        ("Windows 7", () => new WFCVisualManagerWindows7()),
        ("Windows", () => new WFCVisualManagerWindows())
    ];

    private readonly CommandLine commandLine;
    private readonly KeyBindings keys = new();
    private readonly WorkspaceWatcher watcher;
    private readonly TaskRunner tasks;
    private readonly NotificationBar notifications = new();
    private readonly WFCStatusBar statusBar = new();
    private readonly TabControl tabs;
    private readonly EditorTemplate template;
    private readonly List<(ToolStripMenuItem Item, string Id)> menuItems = [];
    private readonly Dictionary<int, ExtensionTreePane> extensionTrees = [];
    private readonly Dictionary<string, object?> customContext = [];
    private readonly ToolStripMenuItem recentMenu = new("Open &Recent");
    private readonly ContextMenuStrip editorMenu = new();
    private string? appliedTheme;
    private bool tinted, restored;

    [SetsRequiredMembers]
    public MainFrame(Ide ide, CommandLine commandLine)
    {
        Ide = ide;
        App = null!;
        this.commandLine = commandLine;
        template = new EditorTemplate(ide);
        watcher = new WorkspaceWatcher(ide);
        tasks = new TaskRunner(ide, CreateResolver);
        UseStandardBars = false;
        Icon = Icons.CreateIcon("soulmate");
        Size = LogicalToDeviceUnits(new Size(1240, 800));
        StartPosition = FormStartPosition.CenterScreen;
        LoadState();
        // The base class keeps the documents in a TabControl, which only knows the order. The tabs that the user sees are those of Docks.
        tabs = Controls.OfType<TabControl>().Single();
        tabs.Dock = DockStyle.None;
        tabs.Bounds = new Rectangle(-10, -10, 1, 1);
        tabs.Enabled = tabs.TabStop = false;
        tabs.SelectedIndexChanged += (_, _) => DocumentSelected();
        Docks = CreateDocks();
        // Behind the bar for notifications, which gets its space first.
        Controls.Add(Docks.Area);
        Controls.Add(notifications);

        LoadKeyBindings();
        CreateMenus();
        CreateToolBars();
        statusBar.SetIndicators(null, IdeCommand.StatusProblems, IdeCommand.StatusPosition, IdeCommand.StatusIndentation, IdeCommand.StatusEncoding, IdeCommand.StatusEol, IdeCommand.StatusLanguage);
        Controls.Add(statusBar);

        Explorer = new ExplorerPane(this);
        Search = new SearchPane(this);
        ExtensionList = new ExtensionsPane(this);
        PluginList = new PluginsPane(this);
        ProblemList = new ProblemsPane(this);
        OutputText = new OutputPane(this);
        Outline = new OutlinePane(this);
        CreatePanels();

        AddHandlers();
        DragAcceptFiles();
        editorMenu.Opening += (_, e) =>
        {
            FillEditorMenu();
            e.Cancel = false;
        };
        template.Opened += EditorOpened;
        template.Saved += DocumentSaved;
        tasks.Started += () => ShowOutput(TaskRunner.Channel, false);
        watcher.Changed += FilesChanged;
        Activated += (_, _) => CheckOpenFiles();
        Deactivate += (_, _) =>
        {
            if (ide.Settings.GetString("files.autoSave") is "onFocusChange" or "onWindowChange")
                SaveAllWithFiles();
        };
        ide.SetExtensionRequestHandler(HandleExtensionRequestAsync);
        ide.WorkspaceChanged += WorkspaceChanged;
        ide.SettingsChanged += ApplyAppearance;
        ide.SettingsChanged += ApplySideBarLocation;
        ide.ThemeChanged += ApplyAppearance;
        ide.ExtensionsChanged += LoadKeyBindings;
        ide.ExtensionHostStarting += AttachExtensionTreeViews;
        ide.ProblemsChanged += UpdateStatus;
        ApplyAppearance();
        UpdateTitle();
    }

    public Ide Ide { get; }
    public ExplorerPane Explorer { get; }
    public SearchPane Search { get; }
    public ProblemsPane ProblemList { get; }
    public OutputPane OutputText { get; }
    public ExtensionsPane ExtensionList { get; }
    public PluginsPane PluginList { get; }
    public OutlinePane Outline { get; }
    /// <summary>All tabs of files and panels, and where they are.</summary>
    public DockWorkspace Docks { get; }
    public EditorView? ActiveEditor => (GetActiveView() as EditorHost)?.Editor;
    public EditorDocument? ActiveTextDocument => GetActiveDocument() as EditorDocument;
    /// <summary>The box that is open for commands or files.</summary>
    public QuickPick? CurrentPick { get; private set; }

    private void AttachExtensionTreeViews(ExtensionHost host)
    {
        foreach (int id in extensionTrees.Keys.ToArray())
            RemoveExtensionTree(id, extensionTrees[id].Host);
        host.TreeViewRegistered += (id, viewId) => Ide.Post(() =>
        {
            if (Ide.Extensions != host)
                return;
            RemoveExtensionTree(id, host);
            ExtensionTreePane pane = new(this, host, id, viewId, ExtensionTreeTitle(viewId));
            extensionTrees[id] = pane;
            AddPanel(pane, () => SideOf(SideBar.Primary));
            Docks.Update();
        });
        host.TreeViewUnregistered += id => Ide.Post(() => RemoveExtensionTree(id, host));
        host.TreeViewChanged += id => Ide.Post(() =>
        {
            if (extensionTrees.TryGetValue(id, out ExtensionTreePane? pane) && pane.Host == host)
                pane.RefreshTree();
        });
    }

    private string ExtensionTreeTitle(string viewId)
    {
        foreach (ExtensionInfo extension in Ide.Store.Extensions)
        {
            if (extension.Contributes.Get("views") is not JsonObject groups)
                continue;
            foreach (JsonNode? view in groups.SelectMany(group => group.Value.Items()))
            {
                if (view?.GetString("id") == viewId)
                    return view.GetString("name") ?? viewId;
            }
        }
        return viewId;
    }

    private void RemoveExtensionTree(int id, ExtensionHost host)
    {
        if (!extensionTrees.TryGetValue(id, out ExtensionTreePane? pane) || pane.Host != host)
            return;
        extensionTrees.Remove(id);
        if (Docks.Find(pane) is { } item)
            Docks.Layout.Remove(item);
        panels.RemoveAll(panel => panel.Pane == pane);
        Docks.Update();
        pane.Dispose();
    }

    /// <summary>Whether the window leaves the focus where it is when it opens, for tests.</summary>
    public bool ShowInactive { get; init; }
    protected override bool ShowWithoutActivation => ShowInactive;

    // --- Life ------------------------------------------------------------------------------------

    protected override void OnLoad(EventArgs e)
    {
        if (!App.DocTemplates.Contains(template))
            App.AddDocTemplate(template);
        if (state["maximized"].AsBool() == true)
            WindowState = FormWindowState.Maximized;
        base.OnLoad(e);
        // The colors that the user has chosen in the Colors dialog were loaded just now, but a color theme wins.
        appliedTheme = null;
        ApplyAppearance();
        Packages = App.Services.GetFirst<PackageService>()!;
        PluginsLoaded();
        _ = PluginList.RefreshAsync();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        // Windows with tabs can only open now.
        Docks.Update();
        Run(async () =>
        {
            await StartAsync();
            await CheckForUpdatesAtStartAsync();
        });
    }

    /// <summary>Ends when the workspace and the files of the last time or of the command line are open.</summary>
    public Task Started => started.Task;
    private readonly TaskCompletionSource started = new();

    private async Task StartAsync()
    {
        string? folder = commandLine.Paths.Select(item => item.Path).FirstOrDefault(IsWorkspacePath);
        (string Path, TextPosition? Position)[] files = [.. commandLine.Paths.Where(item => !IsWorkspacePath(item.Path))];
        bool restore = commandLine.Paths.Count == 0 && !commandLine.NewWindow;
        if (restore && state.GetString("workspace") is { } last && (Directory.Exists(last) || File.Exists(last)))
            folder = last;
        if (restore)
            files = [.. state["files"].Strings().Where(File.Exists).Select(path => (path, (TextPosition?)null))];
        string? active = restore ? state.GetString("activeFile") : null;
        if (folder is null || !await OpenWorkspaceAsync(folder, false))
            await Ide.OpenAsync(Workspace.Empty());
        (DockItem Item, DockGroup Group)[] inFront = [.. Docks.Layout.Groups.Where(group => group.Chosen is not null).Select(group => (group.Chosen!, group))];
        foreach ((string path, TextPosition? position) in files)
        {
            if (!File.Exists(path) && MessageBox.Show(this, $"{path} does not exist. Create it?", "Soulmate", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                File.WriteAllText(path, "");
            if (File.Exists(path))
                OpenLocation(path, position is { } at ? new TextRange(at, at) : null);
        }
        Docks.Layout.Remove(item => item.Content is null && item.Name.StartsWith(FilePrefix));
        foreach ((DockItem item, DockGroup group) in inFront)
        {
            if (item.HasTab && item.Group == group)
                group.Choose(item);
        }
        Docks.Update();
        if (active is not null && FindDocument(active) is { } document)
            Show(document);
        restored = true;
        started.TrySetResult();

        static bool IsWorkspacePath(string path) => Directory.Exists(path) || path.EndsWith(Workspace.FileExtension, StringComparison.OrdinalIgnoreCase) && File.Exists(path);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // The file names are remembered before the documents close.
        if (ConfirmAll(Ide.Documents, out EditorDocument[] discarded)
            && ConfirmCustomDocuments(CustomDocuments, out WFCDocument[] discardedCustom))
        {
            SaveState();
            // The base class would ask again.
            foreach (EditorDocument document in discarded)
                document.SetModified(false);
            foreach (WFCDocument document in discardedCustom)
                document.SetModified(false);
        }
        else
            e.Cancel = true;
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Docks.Dispose();
            CurrentPick?.Close();
            watcher.Dispose();
            tasks.Dispose();
            editorMenu.Dispose();
        }
        base.Dispose(disposing);
        if (disposing)
            Ide.Dispose();
    }

    /// <summary>Runs something that waits, and shows what goes wrong.</summary>
    public async void Run(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
            // The user has changed their mind.
        }
        catch (Exception exception) when (!IsDisposed)
        {
            Ide.Write("Soulmate", exception.ToString());
            _ = notifications.ShowAsync("error", exception.Message, []);
        }
        catch (ObjectDisposedException)
        {
            // The window has been closed.
        }
    }

    // --- State -----------------------------------------------------------------------------------

    private JsonObject state = new();
    private readonly List<string> recent = [];

    private void LoadState()
    {
        if (File.Exists(Ide.Paths.StateFile))
            state = Jsonc.TryReadObject(Ide.Paths.StateFile) ?? new JsonObject();
        recent.AddRange(state["recent"].Strings());
        int[] bounds = [.. state["bounds"].Items().Select(item => item.AsInt() ?? 0)];
        if (bounds is not [int x, int y, > 200 and int width, > 150 and int height])
            return;
        Rectangle area = new(x, y, width, height);
        // The screen may be gone.
        if (!Screen.AllScreens.Any(screen => screen.WorkingArea.IntersectsWith(Rectangle.Inflate(area, -100, -50))))
            return;
        StartPosition = FormStartPosition.Manual;
        Bounds = area;
    }

    private void SaveState()
    {
        if (!restored)
            return;
        Rectangle bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        state["bounds"] = new JsonArray(bounds.X, bounds.Y, bounds.Width, bounds.Height);
        state["maximized"] = WindowState == FormWindowState.Maximized;
        state["workspace"] = Ide.Workspace.FilePath ?? Ide.Workspace.Folders.FirstOrDefault()?.Path;
        state["files"] = ToArray(Documents.Select(document => document.FilePath).OfType<string>());
        state["activeFile"] = ActiveTextDocument?.FilePath;
        SaveLayout();
        WriteState();
    }

    private static JsonArray ToArray(IEnumerable<string> values) => new([.. values.Select(value => (JsonNode)value)]);

    private void WriteState()
    {
        state["recent"] = ToArray(recent);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Ide.Paths.StateFile)!);
            File.WriteAllText(Ide.Paths.StateFile, state.ToJsonString(Jsonc.WriteOptions));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Ide.Write("Soulmate", $"The state could not be saved: {exception.Message}");
        }
    }

    private void AddRecent(string path)
    {
        recent.RemoveAll(item => Workspace.PathEquals(item, path));
        recent.Insert(0, path);
        if (recent.Count > 30)
            recent.RemoveRange(30, recent.Count - 30);
        WriteState();
    }

    // --- Appearance ------------------------------------------------------------------------------

    private void ApplyAppearance()
    {
        string wanted = Ide.Settings.GetString("soulmate.officeTheme");
        if (appliedTheme != wanted)
        {
            appliedTheme = wanted;
            WFCVisualManager? manager;
            try
            {
                manager = AppearanceVisualStyles.Create(wanted)
                    ?? (OfficeThemes.FirstOrDefault(theme => theme.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase)).Create ?? OfficeThemes[0].Create)();
            }
            catch (Exception exception)
            {
                Ide.Write("Plugins", $"Visual style {wanted} could not be created: {exception}");
                manager = OfficeThemes[0].Create();
            }
            WFCVisualManager.SetDefaultManager(manager);
        }
        UseThemedFrame = Ide.Settings.GetBool("soulmate.themedFrame");
        bool tint = Ide.HasColorTheme && Ide.Settings.GetBool("soulmate.tintToolbars");
        if (tint)
            WFCVisualManager.SetSkin(new WFCSkin(Ide.Theme.Tint ?? Color.Empty, Ide.Theme.Accent ?? Color.Empty));
        else if (tinted)
            WFCVisualManager.SetSkin(null);
        tinted = tint;
    }

    protected override void OnChangeVisualManager()
    {
        base.OnChangeVisualManager();
        // Can be called by the constructor of the base class.
        Docks?.Repaint();
    }

    private void UpdateTitle()
    {
        Text = Ide.Workspace.IsEmpty ? "Soulmate" : $"{Ide.Workspace.Name} - Soulmate";
    }

    // --- Keys ------------------------------------------------------------------------------------

    private void LoadKeyBindings()
    {
        keys.Clear();
        foreach (CommandInfo command in CommandTable.All)
            keys.Add(command.Keys, command.Id, command.When);
        keys.Add("f1", "workbench.action.showCommands");
        keys.Add("ctrl+w", "workbench.action.closeActiveEditor");
        keys.Add("ctrl+pagedown", "workbench.action.nextEditor");
        keys.Add("ctrl+pageup", "workbench.action.previousEditor");
        // The menu shows the last one, which has to stay the usual one.
        foreach (string id in new[] { "workbench.action.showCommands", "workbench.action.closeActiveEditor", "workbench.action.nextEditor", "workbench.action.previousEditor" })
            keys.Add(CommandTable.Find(id)!.Keys, id);
        foreach (ExtensionInfo extension in Ide.Store.Extensions.Where(extension => !extension.DataOnly && extension.Main is not null))
        {
            JsonNode? bindings = extension.Contributes.Get("keybindings");
            foreach (JsonNode binding in bindings is JsonArray array ? array.OfType<JsonNode>() : bindings is null ? [] : [bindings])
                keys.Add(binding.GetString("win") ?? binding.GetString("key"), binding.GetString("command"), binding.GetString("when"), binding.Get("args"));
        }
        try
        {
            if (File.Exists(Ide.Paths.KeybindingsFile))
            {
                foreach (JsonNode binding in Jsonc.Parse(File.ReadAllText(Ide.Paths.KeybindingsFile)).Items())
                    keys.Add(binding.GetString("key"), binding.GetString("command"), binding.GetString("when"), binding.Get("args"));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Ide.Write("Soulmate", $"keybindings.json: {exception.Message}");
        }
        UpdateMenuKeys();
    }

    private string KeyText(Enum command) => KeyText(CommandTable.Get(command).Id);

    private string KeyText(string id) => keys.GetText(id) is { Length: > 0 } text ? text : id switch
    {
        // The editor and the text boxes handle these.
        "undo" => "Ctrl+Z", "redo" => "Ctrl+Y", "editor.action.clipboardCutAction" => "Ctrl+X", "editor.action.clipboardCopyAction" => "Ctrl+C",
        "editor.action.clipboardPasteAction" => "Ctrl+V", "editor.action.selectAll" => "Ctrl+A", "workbench.action.quit" => "Alt+F4", _ => ""
    };

    private void UpdateMenuKeys()
    {
        foreach ((ToolStripMenuItem item, string id) in menuItems)
            item.ShortcutKeyDisplayString = KeyText(id);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) => HandleKey(keyData) || base.ProcessCmdKey(ref msg, keyData);

    public bool HandleKey(Keys keyData)
    {
        bool waited = keys.IsWaiting;
        if (!keys.Process(keyData, GetContext, out KeyBinding? binding))
            return false;
        if (keys.IsWaiting)
            SetMessageText($"({KeyBindings.Format(keyData)}) was pressed. Waiting for the second key...");
        else if (waited)
            SetMessageText(binding is null ? "This combination of keys is not a command." : IdleMessage);
        if (binding is not null)
            Run(() => RunCommandAsync(binding.Command, binding.Arguments is null ? null : new JsonArray(binding.Arguments.DeepClone())));
        return true;
    }

    /// <summary>The names in "when" conditions.</summary>
    private object? GetContext(string name)
    {
        EditorView? editor = ActiveEditor;
        string? path = editor?.TextDocument?.Key;
        bool focused = editor?.Editor.Focused == true;
        return name switch
        {
            "editorTextFocus" or "editorFocus" or "textInputFocus" or "inputFocus" when focused => true,
            "textInputFocus" or "inputFocus" => FindFocus() is TextBoxBase,
            "editorTextFocus" or "editorFocus" or "editorReadonly" => false,
            "editorIsOpen" => editor is not null,
            "editorHasSelection" => editor is not null && editor.Editor.SelectionStart != editor.Editor.SelectionEnd,
            "editorLangId" or "resourceLangId" => editor?.Language.Id,
            "resourceExtname" => Path.GetExtension(path),
            "resourceFilename" => Path.GetFileName(path),
            "resourceScheme" => path is null ? null : Path.IsPathRooted(path) ? "file" : "untitled",
            "resourcePath" => path,
            "suggestWidgetVisible" => editor?.Editor.AutoCActive == true,
            "editorHasDocumentFormattingProvider" or "editorHasFormattingProvider" => editor?.TextDocument is { } document && Ide.ClientsFor(document, LanguageFeatures.Formatting).Count > 0,
            "filesExplorerFocus" or "explorerViewletFocus" => Explorer.HasTreeFocus,
            "explorerViewletVisible" => IsPanelVisible(Explorer),
            "sideBarVisible" => IsSideBarVisible(SideBar.Primary),
            "auxiliaryBarVisible" => IsSideBarVisible(SideBar.Secondary),
            "isWindows" => true,
            "isLinux" or "isMac" or "isWeb" or "inDebugMode" or "terminalFocus" => false,
            "workspaceFolderCount" => Ide.Workspace.Folders.Count,
            "workbenchState" => Ide.Workspace.FilePath is not null ? "workspace" : Ide.Workspace.Folders.Count > 0 ? "folder" : "empty",
            _ when name.StartsWith("config.") => Ide.Settings.Get(name["config.".Length..]) is { } value ? value.AsBool() ?? (object?)value.AsString() ?? value.AsNumber() : null,
            _ => customContext.GetValueOrDefault(name)
        };
    }

    private Control? FindFocus()
    {
        Control? control = (ActiveForm as DockWindow ?? (ContainerControl)this).ActiveControl;
        while (control is ContainerControl { ActiveControl: { } inner })
            control = inner;
        return control;
    }

    public void FocusEditor()
    {
        if (ActiveEditor is { } view && Docks.Find(view) is { } item)
            Docks.Activate(item);
    }
}

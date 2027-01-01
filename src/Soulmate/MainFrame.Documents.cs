using System.Diagnostics;
using System.Drawing.Printing;
using DrSounds.Soulmate.Core.Concept.Project;
using DrSounds.WFC;
using Soulmate.Core;

namespace Soulmate;

public sealed partial class MainFrame
{
    private readonly List<(string Path, TextPosition Position)> history = [];
    private int historyIndex = -1;
    private const string FilePrefix = "file:", UntitledPrefix = "untitled:";
    private bool checkingFiles, travelling, closing;
    private DockItem? moving;
    private readonly Dictionary<WFCDocument, (WFCView View, WFCDocTemplate Template)> customDocuments = [];
    private readonly Dictionary<WFCDocument, DateTime> customFileTimes = [];

    // WFC keeps this view in its hidden tab, while the actual view is hosted by the dock workspace.
    private sealed class CustomViewProxy(WFCView view) : WFCView
    {
        public override bool OnCmdMsg(WFCCommandMessage message) => view.OnCmdMsg(message);
        public override bool CanUndo => view.CanUndo;
        public override bool CanRedo => view.CanRedo;
        public override bool CanCut => view.CanCut;
        public override bool CanCopy => view.CanCopy;
        public override bool CanPaste => view.CanPaste;
        public override bool CanPrint => view.CanPrint;
        public override void Undo() => view.Undo();
        public override void Redo() => view.Redo();
        public override void Cut() => view.Cut();
        public override void Copy() => view.Copy();
        public override void Paste() => view.Paste();
        public override PrintDocument? CreatePrintDocument() => view.CreatePrintDocument();
    }

    /// <summary>The documents in the order of their tabs.</summary>
    private IEnumerable<EditorDocument> Documents => DocumentsOf(Docks.Layout.Items);

    public EditorDocument? FindDocument(string key) => Ide.Documents.FirstOrDefault(document => Workspace.PathEquals(document.Key, key));

    private static IEnumerable<EditorDocument> DocumentsOf(IEnumerable<DockItem> items) => items.Select(item => DockTab.Of(item)?.Control).OfType<EditorView>().Select(view => view.TextDocument).OfType<EditorDocument>();

    private static string NameOf(EditorDocument document) => document.FilePath is { } path ? FilePrefix + path : UntitledPrefix + document.Title;

    private void Show(EditorDocument document)
    {
        if (document.View is { } view && Docks.Find(view) is { } item)
            Docks.Show(item);
        Select(document);
    }

    /// <summary>Tells the base class which document commands are for.</summary>
    private void Select(WFCDocument document)
    {
        if (tabs.TabPages.Cast<TabPage>().FirstOrDefault(page => page.Tag == document) is { } page)
            tabs.SelectedTab = page;
    }

    /// <summary>The base class has chosen a document, such as one that was opened again.</summary>
    private void DocumentSelected()
    {
        if (closing)
            return;
        if (ActiveEditor is { } view && Docks.Find(view) is { } item)
            Docks.Show(item);
        ActiveEditorChanged();
    }

    /// <summary>Gives a new view its tab.</summary>
    private void EditorOpened(EditorView view)
    {
        EditorDocument document = view.TextDocument!;
        string name = NameOf(document);
        if (Docks.Layout.Find(name) is { Content: not null })
            name += $"#{Guid.NewGuid():N}";
        DockItem item = Docks.Layout.Add(name, new DockTab(view, () => document.Title + (document.IsModified ? "*" : ""), null, () => document.FilePath, () => view.Editor.Focus()), DockPlace.Main);
        document.ModifiedChanged += (_, _) => Docks.TitlesChanged();
        view.Closed += _ =>
        {
            // A file that was renamed comes back at the same place.
            if (Docks.Find(view) is not { } closed)
                return;
            if (moving == closed)
                closed.Content = null;
            else
                Docks.Layout.Remove(closed);
            Docks.Update();
        };
        Docks.Show(item);
    }

    // --- Open ------------------------------------------------------------------------------------

    public EditorDocument? OpenFile(string path)
    {
        path = Path.GetFullPath(path);
        if (App.DocTemplates.FirstOrDefault(candidate => candidate != template &&
            string.Equals(candidate.FileExtension, Path.GetExtension(path), StringComparison.OrdinalIgnoreCase)) is { } custom)
            return OpenCustomFile(path, custom) as EditorDocument;
        EditorDocument? document = OpenDocument(path, template) as EditorDocument;
        if (document is null)
            return null;
        Prepare(document);
        AddRecent(path);
        // It may have been open behind another tab.
        Show(document);
        FocusEditor();
        return document;
    }

    /// <summary>Opens a file with its registered WFC template, or as text if none matches.</summary>
    public WFCDocument? OpenAnyFile(string path)
    {
        path = Path.GetFullPath(path);
        WFCDocTemplate? custom = App.DocTemplates.FirstOrDefault(candidate => candidate != template &&
            string.Equals(candidate.FileExtension, Path.GetExtension(path), StringComparison.OrdinalIgnoreCase));
        return custom is null ? OpenFile(path) : OpenCustomFile(path, custom);
    }

    private WFCDocument? OpenCustomFile(string path, WFCDocTemplate custom)
    {
        WFCDocument? document = OpenDocument(path, custom);
        if (document is null)
            return null;
        if (document is EditorDocument editor)
        {
            Prepare(editor);
            Show(editor);
            FocusEditor();
        }
        else
            DockCustomDocument(document, custom);
        AddRecent(path);
        return document;
    }

    /// <summary>Creates a file from a New dialog type, including a plugin's document/view pair.</summary>
    public WFCDocument? NewFile(FileType type, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (type.Template is not { } custom)
            return NewFile(type.CreateContent(name ?? type.DefaultFileName), type.LanguageId);
        WFCDocument? document = NewDocument(custom);
        if (document is not null)
            DockCustomDocument(document, custom);
        return document;
    }

    private void DockCustomDocument(WFCDocument document, WFCDocTemplate custom)
    {
        if (customDocuments.TryGetValue(document, out var existing))
        {
            if (Docks.Find(existing.View) is { } open)
                Docks.Activate(open);
            return;
        }
        TabPage page = tabs.TabPages.Cast<TabPage>().First(page => page.Tag == document);
        WFCView view = page.Controls.OfType<WFCView>().First();
        page.Controls.Remove(view);
        page.Controls.Add(new CustomViewProxy(view) { Document = document, Dock = DockStyle.Fill });
        customDocuments.Add(document, (view, custom));
        if (document.FilePath is { } opened)
            customFileTimes[document] = File.GetLastWriteTimeUtc(opened);
        string name = document.FilePath is { } path ? FilePrefix + path : UntitledPrefix + document.Title;
        if (Docks.Layout.Find(name) is { Content: not null })
            name += $"#{Guid.NewGuid():N}";
        Image image = custom.Icon.ToBitmap();
        DockItem item = Docks.Layout.Add(name, new DockTab(view, () => document.Title + (document.IsModified ? "*" : ""),
            image, () => document.FilePath, () => view.Focus()), DockPlace.Main);
        EventHandler changed = (_, _) => Docks.TitlesChanged();
        document.ModifiedChanged += changed;
        page.Disposed += (_, _) =>
        {
            document.ModifiedChanged -= changed;
            customDocuments.Remove(document);
            customFileTimes.Remove(document);
            if (Docks.Find(view) is { } closed)
                Docks.Layout.Remove(closed);
            view.Document = null;
            view.Dispose();
            image.Dispose();
            Docks.Update();
        };
        Docks.Activate(item);
    }

    public EditorDocument? OpenLocation(string path, TextRange? range)
    {
        AddHistory();
        EditorDocument? document = Path.IsPathRooted(path) ? OpenFile(path) : FindDocument(path);
        if (document is null)
            return null;
        Show(document);
        if (range is { } place)
            document.View!.Select(place);
        AddHistory();
        return document;
    }

    /// <summary>Opens the place that a line of output names, such as src\a.cs(12,3) or a.ts:12:3.</summary>
    public void OpenLocationIn(string line)
    {
        System.Text.RegularExpressions.Match match = System.Text.RegularExpressions.Regex.Match(line, @"((?:[A-Za-z]:)?[^\s:*?""<>|()]+\.\w+)[:(](\d+)(?:[:,](\d+))?");
        if (!match.Success)
            return;
        string name = match.Groups[1].Value;
        string? path = Ide.Workspace.Folders.Select(folder => Path.GetFullPath(name, folder.Path)).Append(Path.GetFullPath(name)).FirstOrDefault(File.Exists);
        TextPosition position = new(Math.Max(0, int.Parse(match.Groups[2].Value) - 1), match.Groups[3].Success ? Math.Max(0, int.Parse(match.Groups[3].Value) - 1) : 0);
        if (path is not null)
            OpenLocation(path, new TextRange(position, position));
    }

    public EditorDocument? NewFile(string text = "", string? languageId = null)
    {
        if (NewDocument(template) is not EditorDocument document)
            return null;
        Prepare(document);
        if (languageId is not null)
            SetLanguage(document, languageId);
        if (text.Length > 0)
        {
            document.View!.ReplaceText(text, false);
            document.SetModified(true);
        }
        FocusEditor();
        return document;
    }

    private readonly HashSet<EditorView> prepared = [];

    private void Prepare(EditorDocument document)
    {
        if (document.View is not { } view || !prepared.Add(view))
            return;
        view.SetContextMenu(editorMenu);
        view.SelectionChanged += changed =>
        {
            if (changed == ActiveEditor)
                UpdateStatus();
        };
        view.Changed += changed =>
        {
            if (Ide.Settings.GetString("files.autoSave") == "afterDelay" && changed.TextDocument is { FilePath: not null } edited)
                Run(async () =>
                {
                    await Task.Delay(Math.Clamp(Ide.Settings.GetInt("files.autoSaveDelay", 1000), 100, 60000));
                    if (edited is { IsModified: true, FilePath: { } path } && edited.View is not null)
                        Save(edited, path);
                });
        };
        view.Closed += closed => prepared.Remove(closed);
        UpdateTitle();
        ActiveEditorChanged();
    }

    private void ActiveEditorChanged()
    {
        if (Ide.Settings.GetString("files.autoSave") == "onFocusChange")
            SaveAllWithFiles();
        EditorView? view = ActiveEditor;
        Ide.Active = view;
        if (view is { IsInitialized: true })
            view.NotifySelection();
        else if (view is null)
            Ide.Extensions?.SetActiveEditor(null, default, default, 4, true);
        UpdateStatus();
    }

    protected override void OnDragDrop(DragEventArgs drgevent)
    {
        // Folders open as a workspace, which the base class does not know.
        if (drgevent.Data?.GetData(DataFormats.FileDrop) is string[] paths && paths.FirstOrDefault(IsFolderOrWorkspace) is { } folder)
            BeginInvoke(() => Run(() => OpenWorkspaceAsync(folder)));
        else if (drgevent.Data?.GetData(DataFormats.FileDrop) is string[] files)
            BeginInvoke(() => Array.ForEach(files, file => OpenFile(file)));
    }

    // --- Save ------------------------------------------------------------------------------------

    public bool Save(EditorDocument document, string path)
    {
        try
        {
            // Another program may have changed the file since it was opened.
            if (Workspace.PathEquals(path, document.FilePath) && File.Exists(path) && File.GetLastWriteTimeUtc(path) != document.FileTime
                && MessageBox.Show(this, $"{document.Title} has been changed by another program. Overwrite it?", "Soulmate", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return false;
            template.SaveDocument(document, path);
            UpdateTitle();
            UpdateStatus();
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, exception.Message, "Soulmate", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    public bool SaveAs(EditorDocument document)
    {
        string extension = document.Language.Extensions.FirstOrDefault() ?? ".txt";
        using SaveFileDialog dialog = new()
        {
            Filter = "All files (*.*)|*.*", FileName = document.FilePath is null ? document.Title + extension : Path.GetFileName(document.FilePath),
            InitialDirectory = Path.GetDirectoryName(document.FilePath) ?? Ide.Workspace.Folders.FirstOrDefault()?.Path ?? "", OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return false;
        if (FindDocument(dialog.FileName) is { } other && other != document)
        {
            MessageBox.Show(this, $"{other.Title} is open in another tab. Close it first.", "Soulmate", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        if (!Save(document, dialog.FileName))
            return false;
        AddRecent(dialog.FileName);
        return true;
    }

    private async Task<bool> SaveAsync(EditorDocument document)
    {
        if (document.FilePath is not { } path)
            return SaveAs(document);
        if (Ide.Settings.GetBool("editor.formatOnSave", path, document.Language.Id))
            await FormatAsync(document, false);
        return document.View is not null && Save(document, path);
    }

    private void SaveAllWithFiles()
    {
        foreach (EditorDocument document in Ide.Documents.Where(document => document is { IsModified: true, FilePath: not null }).ToArray())
            Save(document, document.FilePath!);
    }

    /// <summary>The plugin documents currently open in this frame.</summary>
    public IReadOnlyCollection<WFCDocument> CustomDocuments => customDocuments.Keys.ToArray();

    /// <summary>Saves a plugin document; prompts for a path when necessary.</summary>
    public bool SaveCustomDocument(WFCDocument document, bool saveAs = false)
    {
        if (!customDocuments.TryGetValue(document, out var entry))
            throw new ArgumentException("The document is not a custom document of this window.", nameof(document));
        string? path = saveAs ? null : document.FilePath;
        if (path is null)
        {
            using SaveFileDialog dialog = new()
            {
                Filter = entry.Template.FileFilter + "|All files (*.*)|*.*",
                DefaultExt = entry.Template.FileExtension.TrimStart('.'), AddExtension = true,
                FileName = document.FilePath is null ? document.Title : Path.GetFileName(document.FilePath)
            };
            if (dialog.ShowDialog(this) != DialogResult.OK)
                return false;
            path = dialog.FileName;
        }
        return SaveCustomDocument(document, path);
    }

    /// <summary>Saves a plugin document to a specified path.</summary>
    public bool SaveCustomDocument(WFCDocument document, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!customDocuments.TryGetValue(document, out var entry))
            throw new ArgumentException("The document is not a custom document of this window.", nameof(document));
        path = Path.GetFullPath(path);
        if (tabs.TabPages.Cast<TabPage>().Select(page => page.Tag).OfType<WFCDocument>()
            .Any(other => other != document && other.FilePath is { } otherPath && Workspace.PathEquals(path, otherPath)))
        {
            MessageBox.Show(this, "That file is already open in another tab.", "Soulmate", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        try
        {
            if (Workspace.PathEquals(path, document.FilePath) && File.Exists(path)
                && customFileTimes.TryGetValue(document, out DateTime known) && File.GetLastWriteTimeUtc(path) != known
                && MessageBox.Show(this, $"{document.Title} has been changed by another program. Overwrite it?", "Soulmate",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return false;
            entry.Template.SaveDocument(document, path);
            customFileTimes[document] = File.GetLastWriteTimeUtc(path);
            if (Docks.Find(entry.View) is { } item)
                item.Name = FilePrefix + Path.GetFullPath(path);
            Docks.TitlesChanged();
            AddRecent(path);
            return true;
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "Document error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    /// <summary>Confirms unsaved plugin documents without closing any of them.</summary>
    public bool ConfirmCustomDocuments(IEnumerable<WFCDocument> documents, out WFCDocument[] discarded)
    {
        List<WFCDocument> discard = [];
        discarded = [];
        foreach (WFCDocument document in documents.Where(document => document.IsModified).ToArray())
        {
            if (customDocuments.TryGetValue(document, out var entry) && Docks.Find(entry.View) is { } item)
                Docks.Activate(item);
            DialogResult answer = MessageBox.Show(this, $"Do you want to save the changes to {document.Title}?", "Soulmate",
                MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
            if (answer == DialogResult.No)
                discard.Add(document);
            else if (answer != DialogResult.Yes || !SaveCustomDocument(document))
                return false;
        }
        discarded = [.. discard];
        return true;
    }

    private void DocumentSaved(EditorDocument document, string? oldKey)
    {
        if (oldKey is not null)
        {
            if (Docks.Find(document.View!) is { } item)
                item.Name = NameOf(document);
            Docks.TitlesChanged();
            string language = document.Language.Id;
            Ide.Remove(document, oldKey, language);
            if (!document.HasFixedLanguage)
                document.DetectLanguage(document.FilePath);
            document.View?.ApplyLanguage();
            Ide.Announce(document);
            document.View?.NotifySelection();
        }
        else
            Ide.Saved(document);
        ConfigurationSaved(document.FilePath!);
    }

    /// <summary>Uses a file with settings after it has changed, in the editor or outside.</summary>
    private void ConfigurationSaved(string path)
    {
        string name = Path.GetFileName(path).ToLowerInvariant();
        bool inFolder = Path.GetFileName(Path.GetDirectoryName(path)) == ".vscode";
        if (Workspace.PathEquals(path, Ide.Paths.SettingsFile) || inFolder && name == "settings.json")
            Ide.ApplySettings();
        else if (Workspace.PathEquals(path, Ide.Paths.KeybindingsFile))
            LoadKeyBindings();
        else if (Workspace.PathEquals(path, Ide.Workspace.FilePath))
        {
            Run(async () =>
            {
                string[] before = [.. Ide.Workspace.Folders.Select(folder => folder.Path)];
                Ide.Workspace.Reload();
                if (before.SequenceEqual(Ide.Workspace.Folders.Select(folder => folder.Path)))
                    Ide.ApplySettings();
                else
                    await Ide.FoldersChangedAsync();
            });
        }
        else if (name.EndsWith(".code-snippets") || Workspace.IsInside(Ide.Paths.SnippetsDirectory, path))
            Ide.Languages.ForgetSnippets();
    }

    // --- Close -----------------------------------------------------------------------------------

    /// <summary>Asks about changes. Those to throw away are only thrown away if the user does not cancel.</summary>
    private bool ConfirmAll(IEnumerable<EditorDocument> documents, out EditorDocument[] discarded)
    {
        List<EditorDocument> list = [];
        discarded = [];
        foreach (EditorDocument document in documents.Where(document => document.IsModified).ToArray())
        {
            Show(document);
            DialogResult answer = MessageBox.Show(this, $"Do you want to save the changes to {document.Title}?", "Soulmate", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
            if (answer == DialogResult.No)
                list.Add(document);
            else if (answer != DialogResult.Yes || !(document.FilePath is { } path ? Save(document, path) : SaveAs(document)))
                return false;
        }
        discarded = [.. list];
        return true;
    }

    public bool CloseEditor(EditorDocument document) => CloseEditors([document]);

    public bool CloseEditors(IReadOnlyList<EditorDocument> documents)
    {
        if (!ConfirmAll(documents, out EditorDocument[] discarded))
            return false;
        foreach (EditorDocument document in discarded)
            document.SetModified(false);
        DockGroup? group = ActiveTab?.Group;
        closing = true;
        try
        {
            foreach (EditorDocument document in documents)
                CloseDocument(document);
        }
        finally
        {
            closing = false;
        }
        // The tab at the right becomes active, or else the editor that was used last.
        if (Docks.Layout.Items.Where(item => DockTab.Of(item)?.Control is EditorView)
            .OrderByDescending(item => item.Group == group && group?.Active == item).ThenByDescending(item => item.Group!.Active == item).ThenByDescending(item => item.LastUsed).FirstOrDefault() is { } next)
            Select(((EditorView)DockTab.Of(next)!.Control).TextDocument!);
        ActiveEditorChanged();
        FocusEditor();
        return true;
    }

    /// <summary>Closes files, after asking about changes, and hides panels.</summary>
    public bool CloseTabs(IReadOnlyList<DockItem> items)
    {
        EditorDocument[] documents = [.. DocumentsOf(items)];
        WFCDocument[] custom = [.. customDocuments.Where(entry => items.Any(item => DockTab.Of(item)?.Control == entry.Value.View)).Select(entry => entry.Key)];
        DockItem[] panels = [.. items.Where(item => DockTab.Of(item)?.Control is not EditorView && !customDocuments.Values.Any(entry => entry.View == DockTab.Of(item)?.Control))];
        if (!ConfirmCustomDocuments(custom, out WFCDocument[] discarded))
            return false;
        if (documents.Length > 0 && !CloseEditors(documents))
            return false;
        foreach (WFCDocument document in discarded)
            document.SetModified(false);
        foreach (WFCDocument document in custom)
            CloseDocument(document);
        bool focused = panels.Contains(Docks.ActiveItem);
        Array.ForEach(panels, Docks.Layout.Close);
        Docks.Update();
        if (focused)
            FocusEditor();
        return true;
    }

    /// <summary>The panel that was used last, if it is a tab of the main view or of a window.</summary>
    private DockItem? ActivePanelTab => Docks.ActiveItem is { } item && DockTab.Of(item)?.Control is not EditorView && IsMainTab(item) ? item : null;

    private void CloseActiveTab()
    {
        if (ActiveTab is { } active && customDocuments.Values.Any(entry => entry.View == DockTab.Of(active)?.Control))
            CloseTabs([active]);
        else if (ActivePanelTab is { } item)
            CloseTabs([item]);
        else if (ActiveTextDocument is { } document)
            CloseEditor(document);
    }

    private void ShowTabMenu(DockItem chosen, Point location)
    {
        EditorDocument? document = DocumentsOf([chosen]).FirstOrDefault();
        DockGroup group = chosen.Group!;
        DockItem[] others = [.. group.Tabs.Where(item => item != chosen)];
        ContextMenuStrip menu = new();
        WFCPopupMenu.EnableAnimation(menu);
        void Add(string text, Action action, bool enabled = true)
        {
            ToolStripMenuItem item = new(text) { Enabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add("&Close", () => CloseTabs([chosen]));
        Add("Close &Others", () => CloseTabs(others), others.Length > 0);
        Add("Close &All", () => CloseTabs([chosen, .. others]));
        menu.Items.Add(new ToolStripSeparator());
        Add("Split Ri&ght", () => SplitTab(chosen, DockZone.Right), others.Length > 0);
        Add("Split &Down", () => SplitTab(chosen, DockZone.Bottom), others.Length > 0);
        ToolStripMenuItem move = new("&Move to");
        foreach (DockPlace place in PlacesFor(chosen))
        {
            ToolStripMenuItem item = new(Describe(place));
            item.Click += (_, _) => MoveTab(chosen, place);
            move.DropDownItems.Add(item);
        }
        menu.Items.Add(move);
        if (document is null)
        {
            menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
            menu.Show(location);
            return;
        }
        menu.Items.Add(new ToolStripSeparator());
        Add("Copy &Path", () => Clipboard.SetText(document.FilePath!), document.FilePath is not null);
        Add("Copy &Relative Path", () => Clipboard.SetText(Ide.Workspace.AsRelativePath(document.FilePath!)), document.FilePath is not null);
        Add("Reveal in &Explorer Pane", () => Reveal(document.FilePath!), document.FilePath is not null && Ide.Workspace.GetFolder(document.FilePath) is not null);
        Add("Reveal in &File Explorer", () => Process.Start("explorer.exe", $"/select,\"{document.FilePath}\""), document.FilePath is not null);
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(location);
    }

    private void Reveal(string path)
    {
        ShowPanel(Explorer);
        Explorer.Reveal(path);
    }

    // --- Changes by others -----------------------------------------------------------------------

    private void FilesChanged(IReadOnlyDictionary<string, string> changes)
    {
        Explorer.Update();
        foreach ((string path, string type) in changes)
        {
            Ide.Extensions?.NotifyFile(path, type);
            // What the editor has saved itself is already known.
            if (type != "deleted" && FindDocument(path) is null)
                ConfigurationSaved(path);
        }
        CheckOpenFiles();
    }

    /// <summary>Reads files again that another program has changed, unless the user has changed them too.</summary>
    private void CheckOpenFiles()
    {
        if (checkingFiles)
            return;
        checkingFiles = true;
        try
        {
            foreach (EditorDocument document in Ide.Documents.ToArray())
            {
                if (document.IsModified || document.FilePath is not { } path || !File.Exists(path) || File.GetLastWriteTimeUtc(path) == document.FileTime)
                    continue;
                document.Reload(path);
                ConfigurationSaved(path);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // The other program may still be writing. The next change or activation tries again.
        }
        finally
        {
            checkingFiles = false;
        }
    }

    /// <summary>Lets open documents follow a file or folder that the user has renamed.</summary>
    public void FileMoved(string oldPath, string newPath)
    {
        foreach (EditorDocument document in Ide.Documents.Where(document => document.FilePath is not null && Workspace.IsInside(oldPath, document.FilePath)).ToArray())
        {
            string path = newPath + document.FilePath![oldPath.Length..];
            string? changed = document.IsModified ? document.CurrentText : null;
            TextPosition caret = document.View!.CaretPosition;
            document.SetModified(false);
            moving = Docks.Find(document.View);
            if (moving is not null)
                moving.Name = FilePrefix + path;
            CloseDocument(document);
            EditorDocument? moved = OpenFile(path);
            if (moved is null)
                Docks.Layout.Remove(item => item == moving);
            moving = null;
            if (moved is null)
                continue;
            if (changed is not null)
            {
                moved.View!.ReplaceText(changed, false);
                moved.SetModified(true);
            }
            moved.View!.Select(new TextRange(caret, caret));
        }
    }

    // --- History ---------------------------------------------------------------------------------

    private void AddHistory()
    {
        if (travelling || ActiveEditor is not { TextDocument: { } document } view)
            return;
        (string, TextPosition) place = (document.Key, view.CaretPosition);
        if (historyIndex >= 0 && history[historyIndex].Path == place.Item1 && history[historyIndex].Position.Line == place.Item2.Line)
            return;
        history.RemoveRange(historyIndex + 1, history.Count - historyIndex - 1);
        history.Add(place);
        if (history.Count > 100)
            history.RemoveAt(0);
        historyIndex = history.Count - 1;
    }

    private void Travel(int direction)
    {
        // The place where the user is now has to stay reachable.
        if (direction < 0 && historyIndex == history.Count - 1)
            AddHistory();
        int index = historyIndex + direction;
        if (index < 0 || index >= history.Count)
            return;
        historyIndex = index;
        (string path, TextPosition position) = history[index];
        travelling = true;
        try
        {
            if (!Path.IsPathRooted(path) || File.Exists(path))
                OpenLocation(path, new TextRange(position, position));
        }
        finally
        {
            travelling = false;
        }
    }
}

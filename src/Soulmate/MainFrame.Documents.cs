using System.Diagnostics;
using DrSounds.WFC;
using Soulmate.Core;

namespace Soulmate;

public sealed partial class MainFrame
{
    private readonly List<(string Path, TextPosition Position)> history = [];
    private int historyIndex = -1;
    private bool checkingFiles, travelling;

    /// <summary>The documents in the order of their tabs.</summary>
    private IEnumerable<EditorDocument> Documents => tabs.TabPages.Cast<TabPage>().Select(page => page.Tag).OfType<EditorDocument>();

    public EditorDocument? FindDocument(string key) => Ide.Documents.FirstOrDefault(document => Workspace.PathEquals(document.Key, key));

    private void Show(EditorDocument document)
    {
        if (tabs.TabPages.Cast<TabPage>().FirstOrDefault(page => page.Tag == document) is { } page)
            tabs.SelectedTab = page;
    }

    // --- Open ------------------------------------------------------------------------------------

    public EditorDocument? OpenFile(string path)
    {
        path = Path.GetFullPath(path);
        EditorDocument? document = OpenDocument(path) as EditorDocument;
        if (document is null)
            return null;
        Prepare(document);
        AddRecent(path);
        document.View?.Editor.Focus();
        return document;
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

    private void DocumentSaved(EditorDocument document, string? oldKey)
    {
        if (oldKey is not null)
        {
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
        foreach (EditorDocument document in documents)
        {
            // The tab at the right becomes active, not always the first one.
            int index = tabs.SelectedIndex;
            CloseDocument(document);
            if (tabs.TabCount > 0)
                tabs.SelectedIndex = Math.Clamp(index, 0, tabs.TabCount - 1);
        }
        ActiveEditorChanged();
        FocusEditor();
        return true;
    }

    private void ShowTabMenu(Point location)
    {
        if (ActiveTextDocument is not { } document)
            return;
        ContextMenuStrip menu = new();
        void Add(string text, Action action, bool enabled = true)
        {
            ToolStripMenuItem item = new(text) { Enabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add("&Close", () => CloseEditor(document));
        Add("Close &Others", () => CloseEditors([.. Documents.Where(other => other != document)]), tabs.TabCount > 1);
        Add("Close &All", () => CloseEditors([.. Documents]));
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
        Explorer.ShowPane(true, true);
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
            CloseDocument(document);
            if (OpenFile(path) is not { } moved)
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

using System.Diagnostics;
using System.Text.Json.Nodes;
using DrSounds.WFC;
using Soulmate.Core;

namespace Soulmate;

public sealed partial class MainFrame
{
    private const string Repository = "https://github.com/drsounds/soulmate";
    private string[] files = [];
    private Task? listing;

    private void AddHandlers()
    {
        void On(Enum command, Action action, Func<bool>? enabled = null, Func<bool>? isChecked = null)
        {
            CommandMap.OnCommand(command, () =>
            {
                // A panel can be in front of the editor that the command is for.
                if (enabled == HasEditor)
                    RevealEditor();
                action();
            });
            CommandMap.OnUpdateCommandUI(command, state =>
            {
                state.Enable(enabled?.Invoke() ?? true);
                if (isChecked is not null)
                    state.SetCheck(isChecked());
            });
        }
        void OnAsync(Enum command, Func<Task> action, Func<bool>? enabled = null) => On(command, () => Run(action), enabled);
        bool HasEditor() => ActiveEditor is not null;
        bool HasTab() => ActiveTab is not null;
        bool HasFolder() => Ide.Workspace.Folders.Count > 0;

        On(WFCCommand.FileNew, () => NewFile());
        On(IdeCommand.NewFileDialog, ChooseNewFile);
        OnAsync(IdeCommand.NewProjectDialog, ChooseNewProjectAsync);
        On(WFCCommand.FileOpen, ChooseFile);
        On(IdeCommand.OpenFile, ChooseFile);
        On(IdeCommand.NewWindow, () => Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--new-window") { UseShellExecute = false }));
        On(IdeCommand.OpenFolder, ChooseFolder);
        On(IdeCommand.OpenWorkspace, ChooseWorkspace);
        On(IdeCommand.SaveWorkspaceAs, () => SaveWorkspaceAs(), HasFolder);
        On(IdeCommand.AddFolder, AddWorkspaceFolder);
        OnAsync(IdeCommand.CloseFolder, async () =>
        {
            if (LeaveWorkspace())
                await Ide.OpenAsync(Workspace.Empty());
        }, () => !Ide.Workspace.IsEmpty);
        OnAsync(WFCCommand.FileSave, async () =>
        {
            if (GetActiveDocument() is EditorDocument document)
                await SaveAsync(document);
            else if (GetActiveDocument() is { } custom && customDocuments.ContainsKey(custom))
                SaveCustomDocument(custom);
        }, () => GetActiveDocument() is not null);
        On(WFCCommand.FileSaveAs, () =>
        {
            if (GetActiveDocument() is EditorDocument document)
                SaveAs(document);
            else if (GetActiveDocument() is { } custom && customDocuments.ContainsKey(custom))
                SaveCustomDocument(custom, true);
        }, () => GetActiveDocument() is not null);
        OnAsync(IdeCommand.SaveAll, SaveAllAsync, () => Ide.Documents.Any(document => document.IsModified) || CustomDocuments.Any(document => document.IsModified));
        On(WFCCommand.FileClose, CloseActiveTab, () => ActivePanelTab is not null || GetActiveDocument() is not null);
        On(IdeCommand.ClearRecent, () =>
        {
            recent.Clear();
            WriteState();
        });
        On(IdeCommand.OpenSettings, () => OpenConfiguration(Ide.Paths.SettingsFile, "{\n}\n"));
        On(IdeCommand.OpenKeybindings, () => OpenConfiguration(Ide.Paths.KeybindingsFile,
            "// Key bindings, in the format of VS Code. For example: { \"key\": \"ctrl+shift+l\", \"command\": \"editor.action.deleteLines\", \"when\": \"editorTextFocus\" }\n[\n]\n"));
        On(IdeCommand.OpenWorkspaceSettings, () =>
        {
            if (Ide.Workspace.FilePath is { } workspaceFile)
                OpenFile(workspaceFile);
            else
                OpenConfiguration(Path.Combine(Ide.Workspace.Folders[0].VSCodeDirectory, "settings.json"), "{\n}\n");
        }, () => !Ide.Workspace.IsEmpty);
        OnAsync(IdeCommand.OpenSnippets, ChooseSnippetsAsync);
        OnAsync(IdeCommand.SelectColorTheme, ChooseColorThemeAsync);
        On(IdeCommand.UserSettingsDialog, () =>
        {
            if (SettingsDialogs.ShowUser(this))
                Ide.ApplySettings();
        });
        On(IdeCommand.ProjectSettingsDialog, () =>
        {
            if (SettingsDialogs.ShowProject(this))
                Ide.ApplySettings();
        }, HasFolder);
        On(IdeCommand.ManageExtensions, () => ExtensionsManagerDialog.ShowFor(this));
        On(IdeCommand.AppearanceDialog, () => AppearanceDialog.Show(this));

        On(IdeCommand.SelectAll, () =>
        {
            if (FindFocus() is TextBoxBase box)
                box.SelectAll();
            else
                ActiveEditor?.Editor.SelectAll();
        });
        On(IdeCommand.Find, () => ActiveEditor!.ShowFind(false), HasEditor);
        On(IdeCommand.Replace, () => ActiveEditor!.ShowFind(true), HasEditor);
        On(IdeCommand.FindNext, () => ActiveEditor!.FindNext(false), HasEditor);
        On(IdeCommand.FindPrevious, () => ActiveEditor!.FindNext(true), HasEditor);
        On(IdeCommand.FindInFiles, () => ShowSearch(ActiveEditor?.Editor.SelectedText, null));
        On(IdeCommand.ToggleComment, () => ActiveEditor!.ToggleLineComment(), HasEditor);
        On(IdeCommand.ToggleBlockComment, () => ActiveEditor!.ToggleBlockComment(), HasEditor);
        On(IdeCommand.AddNextOccurrence, () => ActiveEditor!.AddNextOccurrence(), HasEditor);
        foreach (IdeCommand command in new[]
        {
            IdeCommand.DuplicateLine, IdeCommand.DeleteLine, IdeCommand.MoveLineUp, IdeCommand.MoveLineDown, IdeCommand.Indent, IdeCommand.Outdent,
            IdeCommand.ZoomIn, IdeCommand.ZoomOut, IdeCommand.ZoomReset, IdeCommand.FoldAll, IdeCommand.UnfoldAll, IdeCommand.ToggleFold
        })
            On(command, () => ActiveEditor!.Execute(command), HasEditor);
        OnAsync(IdeCommand.FormatDocument, () => FormatAsync(ActiveTextDocument!, true), HasEditor);
        OnAsync(IdeCommand.TriggerSuggest, () => ActiveEditor!.CompleteAsync(), HasEditor);
        OnAsync(IdeCommand.Rename, RenameAsync, HasEditor);
        OnAsync(IdeCommand.InsertSnippet, InsertSnippetAsync, HasEditor);

        On(IdeCommand.CommandPalette, () => ShowPalette(">"));
        On(IdeCommand.GoToFile, () => ShowPalette(""));
        On(IdeCommand.GoToSymbol, () => ShowPalette("@"), HasEditor);
        On(IdeCommand.GoToLine, () => ShowPalette(":"), HasEditor);
        foreach ((IdeCommand command, WFCDockablePane pane) in new (IdeCommand, WFCDockablePane)[]
        {
            (IdeCommand.ViewExplorer, Explorer), (IdeCommand.ViewSearch, Search), (IdeCommand.ViewProblems, ProblemList), (IdeCommand.ViewOutput, OutputText), (IdeCommand.ViewExtensions, ExtensionList),
            (IdeCommand.ViewOutline, Outline), (IdeCommand.ViewPlugins, PluginList)
        })
            // A pane behind another tab comes to the front, and one with the focus goes away.
            On(command, () => TogglePanel(pane), null, () => IsPanelVisible(pane));
        On(IdeCommand.PrimarySideBar, () => ToggleSideBar(SideBar.Primary), null, () => IsSideBarVisible(SideBar.Primary));
        On(IdeCommand.SecondarySideBar, () => ToggleSideBar(SideBar.Secondary), null, () => IsSideBarVisible(SideBar.Secondary));
        On(IdeCommand.FlipSideBars, FlipSideBars);
        OnAsync(IdeCommand.MoveTab, ChooseTabToMoveAsync);
        On(IdeCommand.MoveTabRight, () => MoveTabToGroup(1), HasTab);
        On(IdeCommand.MoveTabLeft, () => MoveTabToGroup(-1), HasTab);
        On(IdeCommand.SplitTabDown, () => SplitTab(ActiveTab!, DockZone.Bottom), HasTab);
        On(IdeCommand.MoveTabToWindow, () => MoveTabToWindow(ActiveTab!), HasTab);
        On(IdeCommand.ResetLayout, ResetLayout);
        On(IdeCommand.WordWrap, () => ActiveEditor!.WordWrap = !ActiveEditor.WordWrap, HasEditor, () => ActiveEditor?.WordWrap == true);
        On(IdeCommand.Whitespace, () => ActiveEditor!.Editor.ViewWhitespace = ActiveEditor.Editor.ViewWhitespace == ScintillaNET.WhitespaceMode.Invisible
            ? ScintillaNET.WhitespaceMode.VisibleAlways : ScintillaNET.WhitespaceMode.Invisible, HasEditor, () => ActiveEditor is { } view && view.Editor.ViewWhitespace != ScintillaNET.WhitespaceMode.Invisible);
        On(IdeCommand.CustomizeToolbars, ShowCustomizeDialog);
        On(IdeCommand.TintToolbars, () => SetUserSetting("soulmate.tintToolbars", !Ide.Settings.GetBool("soulmate.tintToolbars")), null, () => Ide.Settings.GetBool("soulmate.tintToolbars"));
        On(IdeCommand.ThemedFrame, () => SetUserSetting("soulmate.themedFrame", !Ide.Settings.GetBool("soulmate.themedFrame")), null, () => Ide.Settings.GetBool("soulmate.themedFrame"));
        OnAsync(IdeCommand.ChangeLanguage, ChooseLanguageAsync, HasEditor);
        On(IdeCommand.NextEditor, () => SelectNextTab(1), HasTab);
        On(IdeCommand.PreviousEditor, () => SelectNextTab(-1), HasTab);

        OnAsync(IdeCommand.GoToDefinition, () => GoToLocationsAsync(LanguageFeatures.Definition), HasEditor);
        OnAsync(IdeCommand.FindReferences, () => GoToLocationsAsync(LanguageFeatures.References), HasEditor);
        On(IdeCommand.GoBack, () => Travel(-1), () => historyIndex > 0);
        On(IdeCommand.GoForward, () => Travel(1), () => historyIndex < history.Count - 1);
        On(IdeCommand.NextProblem, () => GoToProblem(1), () => Ide.Problems.Any());
        On(IdeCommand.PreviousProblem, () => GoToProblem(-1), () => Ide.Problems.Any());
        OnAsync(IdeCommand.ShowHover, () => ActiveEditor!.ShowHoverAsync(ActiveEditor.Editor.CurrentPosition), HasEditor);

        OnAsync(IdeCommand.RunWithoutDebugging, RunProgramAsync, HasFolder);
        OnAsync(IdeCommand.RunTask, ChooseTaskAsync, HasFolder);
        OnAsync(IdeCommand.RunBuildTask, () => RunGroupAsync("build"), HasFolder);
        OnAsync(IdeCommand.RunTestTask, () => RunGroupAsync("test"), HasFolder);
        On(IdeCommand.TerminateTask, tasks.Stop, () => tasks.IsRunning);
        On(IdeCommand.OpenTasks, () => OpenFolderConfiguration("tasks.json", """
            {
                // Tasks, in the format of VS Code: https://code.visualstudio.com/docs/editor/tasks
                "version": "2.0.0",
                "tasks": [
                    {
                        "label": "build",
                        "type": "shell",
                        "command": "dotnet build",
                        "group": { "kind": "build", "isDefault": true },
                        "problemMatcher": "$msCompile"
                    }
                ]
            }

            """), HasFolder);
        On(IdeCommand.OpenLaunch, () => OpenFolderConfiguration("launch.json", """
            {
                // Run Without Debugging starts these. A debugger is not available yet.
                "version": "0.2.0",
                "configurations": [
                    { "type": "node", "request": "launch", "name": "Run Current File", "program": "${file}" }
                ]
            }

            """), HasFolder);
        On(IdeCommand.OpenTerminal, () => OpenTerminal(Path.GetDirectoryName(ActiveTextDocument?.FilePath) is { } directory && !HasFolder() ? directory
            : Ide.Workspace.Folders.FirstOrDefault()?.Path ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));

        On(IdeCommand.InstallVsix, () =>
        {
            using OpenFileDialog dialog = new() { Filter = "Extensions (*.vsix)|*.vsix" };
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                ShowPanel(ExtensionList);
                Run(() => ExtensionList.InstallFileAsync(dialog.FileName));
            }
        });
        OnAsync(IdeCommand.RestartExtensions, Ide.RestartServicesAsync);
        On(IdeCommand.ShowRecommendations, () =>
        {
            ShowPanel(ExtensionList);
            ExtensionList.Search("@recommended");
        });
        OnAsync(IdeCommand.CheckForUpdates, () => CheckForUpdatesAsync(true));
        On(IdeCommand.OpenPlugins, () =>
        {
            Directory.CreateDirectory(Ide.Paths.Plugins);
            Process.Start("explorer.exe", $"\"{Ide.Paths.Plugins}\"");
        });
        On(IdeCommand.Documentation, () => OpenUrl(Repository + "#readme"));
        On(IdeCommand.ReportIssue, () => OpenUrl(Repository + "/issues"));
        On(WFCCommand.AppAbout, ShowAbout);

        On(IdeCommand.StatusPosition, () => ShowPalette(":"));
        On(IdeCommand.StatusProblems, () => ShowPanel(ProblemList));
        On(IdeCommand.StatusEncoding, () => { });
        OnAsync(IdeCommand.StatusLanguage, ChooseLanguageAsync);
        OnAsync(IdeCommand.StatusIndentation, ChooseIndentationAsync);
        OnAsync(IdeCommand.StatusEol, async () =>
        {
            if (await PickAsync(["LF", "CRLF"], "The end of lines") is not string choice || ActiveEditor is not { } view)
                return;
            ScintillaNET.Eol eol = choice == "LF" ? ScintillaNET.Eol.Lf : ScintillaNET.Eol.CrLf;
            view.Editor.EolMode = eol;
            view.Editor.ConvertEols(eol);
            UpdateStatus();
        });
    }

    // --- Commands by name ------------------------------------------------------------------------

    /// <summary>Runs a command of the application or of an extension.</summary>
    public async Task<JsonNode?> RunCommandAsync(string id, JsonArray? arguments = null)
    {
        if (await RunOwnCommandAsync(id, arguments) is (true, var result))
            return result;
        if (Ide.Extensions is not { } host)
            throw new InvalidOperationException($"The command {id} does not exist, or belongs to an extension that is not running.");
        return await host.ExecuteCommandAsync(id, arguments);
    }

    private async Task<(bool Handled, JsonNode? Result)> RunOwnCommandAsync(string id, JsonArray? arguments)
    {
        JsonNode? first = arguments is { Count: > 0 } ? arguments[0] : null;
        if (CommandTable.Find(id) is { } command)
        {
            ExecuteCommand(command.Command);
            return (true, null);
        }
        switch (id)
        {
            case "vscode.open" when first.AsString() is { } uri:
                if (uri.StartsWith("http://") || uri.StartsWith("https://"))
                    OpenUrl(uri);
                else
                    OpenFile(ExtensionHost.FromUri(uri));
                return (true, null);
            case "vscode.openFolder":
                if (first.AsString() is { } folder)
                    await OpenWorkspaceAsync(ExtensionHost.FromUri(folder));
                else
                    ChooseFolder();
                return (true, null);
            case "revealInExplorer" when first.AsString() is { } shown:
                Reveal(ExtensionHost.FromUri(shown));
                return (true, null);
            case "workbench.action.openSettings" or "workbench.action.openGlobalSettings":
                ExecuteCommand(IdeCommand.OpenSettings);
                return (true, null);
            case "workbench.extensions.search":
                ShowPanel(ExtensionList);
                ExtensionList.Search(first.AsString() ?? "");
                return (true, null);
            case "workbench.action.reloadWindow":
                await Ide.ReloadExtensionsAsync();
                return (true, null);
            case "type" when first.GetString("text") is { } text && ActiveEditor is { } view:
                view.Editor.ReplaceSelection(text);
                return (true, null);
            default:
                return (false, null);
        }
    }

    // --- Command palette -------------------------------------------------------------------------

    private async Task<object?> ShowPickAsync(QuickPick pick, string text = "")
    {
        CurrentPick?.Close();
        CurrentPick = pick;
        try
        {
            return await pick.ShowAsync(this, text);
        }
        finally
        {
            if (CurrentPick == pick)
                CurrentPick = null;
        }
    }

    private async Task<string?> AskAsync(string prompt, string value = "", string? placeholder = null, bool isPassword = false) =>
        await ShowPickAsync(new QuickPick(Ide, null) { Prompt = prompt, Placeholder = placeholder ?? "", IsPassword = isPassword }, value) as string;

    /// <summary>Lets the user choose one of several items, and returns its value, or its text if it has none.</summary>
    private async Task<object?> PickAsync(IEnumerable<QuickItem> items, string placeholder)
    {
        QuickItem[] all = [.. items];
        return await ShowPickAsync(new QuickPick(Ide, text => Filter(all, text)) { Placeholder = placeholder }) is QuickItem chosen ? chosen.Value ?? chosen.Label : null;
    }

    private Task<object?> PickAsync(IEnumerable<string> items, string placeholder) => PickAsync(items.Select(item => new QuickItem(item)), placeholder);

    private static IReadOnlyList<QuickItem> Filter(IReadOnlyList<QuickItem> items, string text) => text.Length == 0 ? items
        : [.. items.Select(item => (Item: item, Score: Math.Max(FuzzyMatch.Score(text, item.Label), item.Description is null ? -1 : FuzzyMatch.Score(text, item.Description) - 200)))
            .Where(entry => entry.Score >= 0).OrderByDescending(entry => entry.Score).Select(entry => entry.Item)];

    /// <summary>The box of Ctrl+P: files, or commands after ">", symbols after "@", and a line after ":".</summary>
    public void ShowPalette(string prefix) => Run(async () =>
    {
        ListFiles();
        QuickItem[]? symbols = null;
        QuickItem[] commands = [.. GetCommandItems()];
        EditorView? editor = ActiveEditor;
        QuickPick pick = null!;
        pick = new QuickPick(Ide, Provide) { Placeholder = "Files by name, > for commands, @ for symbols, : for a line" };
        if (await ShowPickAsync(pick, prefix) is not QuickItem chosen)
            return;
        switch (chosen.Value)
        {
            case string id: await RunCommandAsync(id); break;
            case FileInfo file: OpenLocation(file.FullName, SplitLine(pick.Value).Position is { } at ? new TextRange(at, at) : null); break;
            case TextRange range when editor is { IsDisposed: false }:
                AddHistory();
                editor.Select(range);
                AddHistory();
                break;
        }

        IReadOnlyList<QuickItem> Provide(string text)
        {
            if (text.StartsWith('>'))
                return Filter(commands, text[1..].Trim());
            if (text.StartsWith('@'))
            {
                if (symbols is null)
                {
                    symbols = [];
                    Run(LoadSymbolsAsync);
                }
                // Without a text, the order of the document is better than that of the names.
                return Filter(symbols, text[1..].Trim());
            }
            if (text.StartsWith(':'))
            {
                if (editor is null)
                    return [];
                string[] parts = text[1..].Split([':', ',']);
                int count = editor.Editor.Lines.Count;
                if (!int.TryParse(parts[0], out int line))
                    return [new QuickItem($"Type a line from 1 to {count}.")];
                TextPosition position = new(Math.Clamp(line, 1, count) - 1, parts.Length > 1 && int.TryParse(parts[1], out int column) ? Math.Max(0, column - 1) : 0);
                return [new QuickItem($"Go to line {position.Line + 1}{(position.Character > 0 ? $", column {position.Character + 1}" : "")}", null, new TextRange(position, position))];
            }
            return FindFiles(SplitLine(text).Path);
        }

        async Task LoadSymbolsAsync()
        {
            if (editor?.TextDocument is not { } document)
                return;
            editor.FlushChanges();
            IReadOnlyList<CodeSymbol>? found = await Ide.AskAsync(document, LanguageFeatures.Symbols, client => client.SymbolsAsync(document.Key, default), list => list.Count > 0);
            symbols = found is null ? [new QuickItem("No symbols were found in this file.")] : [.. found.Select(symbol =>
                new QuickItem(new string(' ', symbol.Depth * 4) + symbol.Name, symbol.Detail, symbol.Range) { Image = Icons.Get("symbol", LogicalToDeviceUnits(16)) })];
            if (!pick.IsDisposed)
                pick.RefreshItems();
        }

        static (string Path, TextPosition? Position) SplitLine(string text) => CommandLine.SplitPosition(text);
    });

    private IEnumerable<QuickItem> GetCommandItems()
    {
        QuickItem Create(string id, string title, string? icon) => new(title, null, id) { Hint = KeyText(id), Image = icon is null ? null : Icons.Get(icon, LogicalToDeviceUnits(16)) };
        List<QuickItem> items = [.. CommandTable.All.Where(info => info.Command is not IdeCommand.CommandPalette).Select(info => Create(info.Id, $"{info.Category}: {info.Title.TrimEnd('.')}", info.Icon))];
        HashSet<string> hidden = [.. Ide.Store.Extensions.SelectMany(extension => extension.Contributes.Get("menus").Get("commandPalette").Items())
            .Where(entry => !WhenClause.Evaluate(entry.GetString("when"), GetContext)).Select(entry => entry.GetString("command")).OfType<string>()];
        items.AddRange(ContributedCommands().Where(command => !hidden.Contains(command.Id)).Select(command => Create(command.Id, command.Title, "extensions")));
        return items.OrderBy(item => item.Label, StringComparer.CurrentCultureIgnoreCase);
    }

    private void ListFiles()
    {
        if (listing is { IsCompleted: false })
            return;
        Workspace workspace = Ide.Workspace;
        listing = List();

        async Task List()
        {
            string[] found = await Task.Run(() => FileIndex.Enumerate(workspace, Ide.Settings).Take(200000).ToArray());
            if (workspace != Ide.Workspace)
                return;
            files = found;
            CurrentPick?.RefreshItems();
        }
    }

    private IReadOnlyList<QuickItem> FindFiles(string text)
    {
        QuickItem Create(string path)
        {
            string directory = Path.GetDirectoryName(Ide.Workspace.AsRelativePath(path)) ?? "";
            return new QuickItem(Path.GetFileName(path), directory, new FileInfo(path)) { Image = Icons.Get("file", LogicalToDeviceUnits(16)) };
        }
        text = text.Trim().Replace('/', '\\');
        IEnumerable<string> open = Ide.Documents.Select(document => document.FilePath).OfType<string>();
        if (text.Length == 0)
            return [.. open.Concat(recent.Where(path => Ide.Workspace.GetFolder(path) is not null && File.Exists(path))).Concat(files).Distinct(StringComparer.OrdinalIgnoreCase).Take(100).Select(Create)];
        // The name of a file counts more than its folder.
        return [.. files.Concat(open).Distinct(StringComparer.OrdinalIgnoreCase).AsParallel()
            .Select(path => (Path: path, Score: Math.Max(FuzzyMatch.Score(text, Path.GetFileName(path)) is >= 0 and int name ? name + 1000 : -1, FuzzyMatch.Score(text, Ide.Workspace.AsRelativePath(path)))))
            .Where(entry => entry.Score >= 0).OrderByDescending(entry => entry.Score).ThenBy(entry => entry.Path.Length).Take(100).ToArray().Select(entry => Create(entry.Path))];
    }

    // --- Workspace -------------------------------------------------------------------------------

    private void ChooseFile()
    {
        using OpenFileDialog dialog = new() { Filter = "All files (*.*)|*.*", Multiselect = true, InitialDirectory = Path.GetDirectoryName(ActiveTextDocument?.FilePath) ?? Ide.Workspace.Folders.FirstOrDefault()?.Path ?? "" };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        foreach (string path in dialog.FileNames)
            OpenFile(path);
    }

    private void ChooseFolder()
    {
        using FolderBrowserDialog dialog = new() { Description = "Open Folder", UseDescriptionForTitle = true };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            Run(() => OpenWorkspaceAsync(dialog.SelectedPath));
    }

    private void ChooseWorkspace()
    {
        using OpenFileDialog dialog = new() { Title = "Open Workspace", Filter = "Code workspaces (*.code-workspace)|*.code-workspace" };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            Run(() => OpenWorkspaceAsync(dialog.FileName));
    }

    /// <summary>Opens a folder or a .code-workspace file.</summary>
    public async Task<bool> OpenWorkspaceAsync(string path, bool ask = true)
    {
        if (ask && !LeaveWorkspace())
            return false;
        Workspace workspace;
        try
        {
            workspace = Directory.Exists(path) ? Workspace.OpenFolder(path) : Workspace.Load(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            MessageBox.Show(this, $"{path} could not be opened: {exception.Message}", "Soulmate", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
        AddRecent(workspace.FilePath ?? workspace.Folders[0].Path);
        await Ide.OpenAsync(workspace);
        IReadOnlyList<string> recommended = [.. ExtensionsPane.GetRecommendations(workspace).Where(id => Ide.Store.Extensions.All(extension => !extension.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))];
        if (recommended.Count > 0)
            Run(async () =>
            {
                if (await notifications.ShowAsync("information", $"This workspace recommends extensions: {string.Join(", ", recommended)}", ["Show"]) == 0)
                    ExecuteCommand(IdeCommand.ShowRecommendations);
            });
        return true;
    }

    /// <summary>Asks about documents and about folders that were added, and closes the documents.</summary>
    private bool LeaveWorkspace()
    {
        if (Ide.Workspace is { IsModified: true, Folders.Count: > 1 })
        {
            DialogResult answer = MessageBox.Show(this, "Do you want to save the workspace?", "Soulmate", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (answer == DialogResult.Cancel || answer == DialogResult.Yes && !SaveWorkspaceAs())
                return false;
        }
        return CloseTabs([.. Docks.Layout.Items.Where(item => DockTab.Of(item)?.Control is EditorView
            || customDocuments.Values.Any(entry => entry.View == DockTab.Of(item)?.Control))]);
    }

    private bool SaveWorkspaceAs()
    {
        using SaveFileDialog dialog = new()
        {
            Title = "Save Current Workspace As", Filter = "Code workspaces (*.code-workspace)|*.code-workspace", DefaultExt = "code-workspace",
            FileName = Path.GetFileName(Ide.Workspace.FilePath) ?? Ide.Workspace.Folders[0].Name + Workspace.FileExtension,
            InitialDirectory = Path.GetDirectoryName(Ide.Workspace.FilePath) ?? Ide.Workspace.Folders[0].Path
        };
        return dialog.ShowDialog(this) == DialogResult.OK && SaveWorkspaceAs(dialog.FileName);
    }

    public bool SaveWorkspaceAs(string path)
    {
        try
        {
            Ide.Workspace.SaveAs(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, exception.Message, "Soulmate", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
        AddRecent(path);
        UpdateTitle();
        return true;
    }

    private void AddWorkspaceFolder()
    {
        using FolderBrowserDialog dialog = new() { Description = "Add Folder to Workspace", UseDescriptionForTitle = true };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        Ide.Workspace.AddFolder(dialog.SelectedPath);
        Run(SaveFoldersAsync);
    }

    public void RemoveFolder(WorkspaceFolder folder)
    {
        Ide.Workspace.RemoveFolder(folder);
        Run(SaveFoldersAsync);
    }

    private async Task SaveFoldersAsync()
    {
        // As in VS Code, a workspace with a file is saved at once, and one without stays until the user saves it.
        if (Ide.Workspace.FilePath is not null)
            Ide.Workspace.Save();
        await Ide.FoldersChangedAsync();
    }

    private void WorkspaceChanged()
    {
        files = [];
        listing = null;
        customContext.Clear();
        RemoveExtensionItems();
        watcher.Watch(Ide.Workspace);
        UpdateTitle();
        ListFiles();
    }

    // --- Settings --------------------------------------------------------------------------------

    private void SetUserSetting(string name, JsonNode? value)
    {
        Ide.Settings.Set(name, value);
        Ide.ApplySettings();
        CheckOpenFiles();
    }

    private void OpenConfiguration(string path, string content)
    {
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }
        OpenFile(path);
    }

    private void OpenFolderConfiguration(string name, string content) => OpenConfiguration(Path.Combine(
        (Ide.Workspace.GetFolder(ActiveTextDocument?.FilePath) ?? Ide.Workspace.Folders[0]).VSCodeDirectory, name), content);

    private async Task ChooseColorThemeAsync()
    {
        IEnumerable<QuickItem> items = Ide.Languages.Themes.OrderBy(theme => theme.IsDark).ThenBy(theme => theme.Label)
            .Select(theme => new QuickItem(theme.Label, theme.IsDark ? "dark" : "light", theme.Id)).Prepend(new QuickItem("(Office colors only)", "no color theme", ""));
        if (await PickAsync(items, "Color theme") is string id)
            SetUserSetting("workbench.colorTheme", id.Length > 0 ? id : null);
    }

    private async Task ChooseSnippetsAsync()
    {
        if (await PickAsync(Ide.Languages.Languages.OrderBy(language => language.Name).Select(language => new QuickItem(language.Name, language.Id, language.Id)), "Snippets for which language?") is string id)
            OpenConfiguration(Path.Combine(Ide.Paths.SnippetsDirectory, id + ".json"),
                "{\n\t// For example:\n\t// \"Print\": { \"prefix\": \"log\", \"body\": [\"console.log('$1');\", \"$0\"], \"description\": \"Log to the console\" }\n}\n");
    }

    private async Task ChooseLanguageAsync()
    {
        if (ActiveTextDocument is { } document && await PickAsync(Ide.Languages.Languages.OrderBy(language => language.Name)
            .Select(language => new QuickItem(language.Name, language.Id, language.Id)), "Language of this file") is string id)
            SetLanguage(document, id);
    }

    private void SetLanguage(EditorDocument document, string id)
    {
        Ide.Remove(document, document.Key);
        document.Language = Ide.Languages.Get(id);
        document.HasFixedLanguage = true;
        document.View?.ApplyLanguage();
        Ide.Announce(document);
    }

    private async Task ChooseIndentationAsync()
    {
        if (await PickAsync([.. new[] { 2, 4, 8 }.Select(size => new QuickItem($"Spaces: {size}", null, size)), .. new[] { 2, 4, 8 }.Select(size => new QuickItem($"Tab Size: {size}", null, -size))], "Indentation") is not int choice
            || ActiveEditor is not { } view)
            return;
        view.Editor.UseTabs = choice < 0;
        view.Editor.TabWidth = view.Editor.IndentWidth = Math.Abs(choice);
        UpdateStatus();
        view.NotifySelection();
    }

    // --- Editing ---------------------------------------------------------------------------------

    private async Task SaveAllAsync()
    {
        foreach (EditorDocument document in Ide.Documents.Where(document => document.IsModified).ToArray())
        {
            if (!await SaveAsync(document))
                return;
        }
        foreach (WFCDocument document in CustomDocuments.Where(document => document.IsModified).ToArray())
        {
            if (!SaveCustomDocument(document))
                return;
        }
    }

    public async Task FormatAsync(EditorDocument document, bool report)
    {
        if (document.View is not { } view)
            return;
        view.FlushChanges();
        if (Ide.ClientsFor(document, LanguageFeatures.Formatting).Count == 0)
        {
            if (report)
                _ = notifications.ShowAsync("information", $"There is no formatter for {document.Language.Name}. An extension may have one.", []);
            return;
        }
        string before = document.CurrentText;
        // A formatter that hangs must not keep a file from being saved.
        using CancellationTokenSource stop = new(TimeSpan.FromSeconds(10));
        IReadOnlyList<TextEdit>? edits;
        try
        {
            edits = await Ide.AskAsync(document, LanguageFeatures.Formatting, client => client.FormatAsync(document.Key, view.Editor.TabWidth, !view.Editor.UseTabs, stop.Token), list => list.Count > 0);
        }
        catch (OperationCanceledException)
        {
            Ide.Write("Languages", "Formatting took too long.");
            return;
        }
        // The edits are for the text that was sent.
        if (edits is not null && !view.IsDisposed && document.CurrentText == before)
            view.Apply(edits);
    }

    private async Task RenameAsync()
    {
        if (ActiveEditor is not { TextDocument: { } document } view)
            return;
        view.FlushChanges();
        if (Ide.ClientsFor(document, LanguageFeatures.Rename).Count == 0)
        {
            _ = notifications.ShowAsync("information", $"Renaming is not available for {document.Language.Name}.", []);
            return;
        }
        TextPosition position = view.CaretPosition;
        int caret = view.Editor.CurrentPosition, start = view.Editor.WordStartPosition(caret, true);
        string word = view.Editor.GetTextRange(start, view.Editor.WordEndPosition(caret, true) - start);
        if (word.Length == 0 || await AskAsync("New name", word) is not { Length: > 0 } name || name == word)
            return;
        var edits = await Ide.AskAsync(document, LanguageFeatures.Rename, client => client.RenameAsync(document.Key, position, name, default), result => result.Count > 0);
        if (edits is null)
            _ = notifications.ShowAsync("information", $"{word} cannot be renamed.", []);
        else
            ApplyEdits(edits);
    }

    /// <summary>Changes several files. They stay open, so that the user can look at the changes, undo them, or save them.</summary>
    public bool ApplyEdits(IReadOnlyDictionary<string, IReadOnlyList<TextEdit>> edits)
    {
        EditorDocument? active = ActiveTextDocument;
        bool success = true;
        foreach ((string key, IReadOnlyList<TextEdit> changes) in edits)
        {
            string path = key.Contains("://") || key.StartsWith("untitled:") ? ExtensionHost.FromUri(key) : key;
            EditorDocument? document = FindDocument(path) ?? (File.Exists(path) ? OpenFile(path) : null);
            if (document?.View is { } view)
                view.Apply(changes);
            else
                success = false;
        }
        if (active is not null)
            Show(active);
        return success;
    }

    private async Task InsertSnippetAsync()
    {
        if (ActiveEditor is not { } view || await PickAsync(view.GetSnippets().Select(snippet => new QuickItem(snippet.Name, snippet.Prefix, snippet)), $"Snippet for {view.Language.Name}") is not SnippetInfo chosen)
            return;
        view.InsertText(chosen.Body, true, view.Editor.SelectionStart, view.Editor.SelectionEnd);
        view.Editor.Focus();
    }

    // --- Navigation ------------------------------------------------------------------------------

    public void ShowSearch(string? text, string? include)
    {
        ShowPanel(Search);
        Search.Start(text is not null && text.Contains('\n') ? null : text, include);
    }

    private async Task GoToLocationsAsync(LanguageFeatures feature)
    {
        if (ActiveEditor is not { TextDocument: { } document } view)
            return;
        view.FlushChanges();
        TextPosition position = view.CaretPosition;
        IReadOnlyList<CodeLocation>? found = await Ide.AskAsync(document, feature, client => feature == LanguageFeatures.Definition
            ? client.DefinitionAsync(document.Key, position, default) : client.ReferencesAsync(document.Key, position, default), list => list.Count > 0);
        if (found is null)
        {
            SetMessageText(feature == LanguageFeatures.Definition ? "No definition was found." : "No references were found.");
            return;
        }
        CodeLocation? target = found is [var only] ? only : await PickAsync(await Task.Run(() => found.Select(Describe).ToArray()), $"{found.Count} places") as CodeLocation;
        if (target is not null)
            OpenLocation(target.Path, target.Range);

        QuickItem Describe(CodeLocation location)
        {
            string line = "";
            try
            {
                line = File.ReadLines(location.Path).Skip(location.Range.Start.Line).FirstOrDefault()?.Trim() ?? "";
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // The place is still useful without its text.
            }
            return new QuickItem(line, $"{Ide.Workspace.AsRelativePath(location.Path)}:{location.Range.Start.Line + 1}", location);
        }
    }

    private void GoToProblem(int direction)
    {
        ProblemEntry[] entries = [.. Ide.Problems.OrderBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase).ThenBy(entry => entry.Problem.Range.Start)];
        if (entries.Length == 0)
            return;
        string path = ActiveTextDocument?.Key ?? "";
        TextPosition position = ActiveEditor?.CaretPosition ?? default;
        int Compare(ProblemEntry entry) => StringComparer.OrdinalIgnoreCase.Compare(entry.Path, path) is not 0 and int order ? order : entry.Problem.Range.Start.CompareTo(position);
        ProblemEntry next = direction > 0 ? entries.FirstOrDefault(entry => Compare(entry) > 0) ?? entries[0] : entries.LastOrDefault(entry => Compare(entry) < 0) ?? entries[^1];
        OpenLocation(next.Path, new TextRange(next.Problem.Range.Start, next.Problem.Range.Start));
        SetMessageText(next.Problem.Message.ReplaceLineEndings(" "));
    }

    // --- Tasks and programs ----------------------------------------------------------------------

    private VariableResolver CreateResolver(WorkspaceFolder? folder, string fileName) => new()
    {
        Folder = folder ?? Ide.Workspace.Folders.FirstOrDefault(), Workspace = Ide.Workspace, File = ActiveTextDocument?.FilePath,
        Line = (ActiveEditor?.CaretPosition.Line ?? 0) + 1, SelectedText = ActiveEditor?.Editor.SelectedText ?? "", GetSetting = name => Ide.Settings.Get(name),
        GetInput = id => AskInput(TaskInfo.FindInput(Ide.Workspace, folder, fileName, id), id)
    };

    /// <summary>Asks for ${input:...} in a dialog, because the variables are resolved at once.</summary>
    private string? AskInput(JsonNode? input, string id)
    {
        using Form dialog = new()
        {
            Text = "Input", FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, StartPosition = FormStartPosition.CenterParent,
            ClientSize = LogicalToDeviceUnits(new Size(420, 110))
        };
        int margin = LogicalToDeviceUnits(12);
        Label label = new() { Text = input.GetString("description") ?? id, Location = new Point(margin, margin), Size = new Size(dialog.ClientSize.Width - 2 * margin, LogicalToDeviceUnits(20)), AutoEllipsis = true };
        string[] options = [.. input.Get("options").Items().Select(option => option.AsString() ?? option.GetString("value")).OfType<string>()];
        Control box = options.Length > 0 ? new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList } : new TextBox { UseSystemPasswordChar = input.Get("password").AsBool() == true };
        if (box is ComboBox combo)
        {
            combo.Items.AddRange(options);
            combo.SelectedIndex = Math.Max(0, Array.IndexOf(options, input.GetString("default")));
        }
        else
            box.Text = input.GetString("default") ?? "";
        box.SetBounds(margin, LogicalToDeviceUnits(36), dialog.ClientSize.Width - 2 * margin, box.Height);
        Button accept = new() { Text = "OK", DialogResult = DialogResult.OK }, cancel = new() { Text = "Cancel", DialogResult = DialogResult.Cancel };
        accept.Size = cancel.Size = LogicalToDeviceUnits(new Size(80, 26));
        cancel.Location = new Point(dialog.ClientSize.Width - margin - cancel.Width, dialog.ClientSize.Height - margin - cancel.Height);
        accept.Location = new Point(cancel.Left - margin / 2 - accept.Width, cancel.Top);
        dialog.Controls.AddRange([label, box, accept, cancel]);
        dialog.AcceptButton = accept;
        dialog.CancelButton = cancel;
        return dialog.ShowDialog(this) == DialogResult.OK ? box.Text : null;
    }

    private IReadOnlyList<TaskInfo> LoadTasks() => TaskInfo.Load(Ide.Workspace, message => Ide.Write("Tasks", message));

    private async Task ChooseTaskAsync()
    {
        IReadOnlyList<TaskInfo> all = LoadTasks();
        if (all.Count == 0)
        {
            if (await notifications.ShowAsync("information", "This workspace has no tasks.", ["Configure Tasks"]) == 0)
                ExecuteCommand(IdeCommand.OpenTasks);
            return;
        }
        if (await PickAsync(all.Select(task => new QuickItem(task.Label, Ide.Workspace.Folders.Count > 1 ? task.Folder?.Name : task.IsDetected ? "package.json" : null, task)), "Task to run") is TaskInfo chosen)
            await RunTaskAsync(chosen, all);
    }

    private async Task RunGroupAsync(string group)
    {
        IReadOnlyList<TaskInfo> all = LoadTasks();
        TaskInfo[] candidates = [.. all.Where(task => task.Group == group)];
        TaskInfo? chosen = candidates.FirstOrDefault(task => task.IsDefault) ?? (candidates.Length == 1 ? candidates[0] : null);
        if (chosen is null && candidates.Length > 1)
            chosen = await PickAsync(candidates.Select(task => new QuickItem(task.Label, task.Folder?.Name, task)), $"Which {group} task?") as TaskInfo;
        else if (chosen is null)
        {
            await ChooseTaskAsync();
            return;
        }
        if (chosen is not null)
            await RunTaskAsync(chosen, all);
    }

    private async Task<bool> RunTaskAsync(TaskInfo task, IReadOnlyList<TaskInfo> all)
    {
        SaveAllWithFiles();
        bool success = await tasks.RunAsync(task, all);
        if (!IsDisposed && !success && Ide.Problems.Any(entry => entry.Owner.StartsWith("task:")))
            ShowPanel(ProblemList, false);
        return success;
    }

    private async Task RunProgramAsync()
    {
        IReadOnlyList<LaunchInfo> all = LaunchInfo.Load(Ide.Workspace, message => Ide.Write("Tasks", message));
        if (all.Count == 0)
        {
            if (await notifications.ShowAsync("information", "This workspace has no launch configurations.", ["Open launch.json"]) == 0)
                ExecuteCommand(IdeCommand.OpenLaunch);
            return;
        }
        LaunchInfo? chosen = all is [var only] ? only : await PickAsync(all.Select(launch => new QuickItem(launch.Name, launch.Folder?.Name, launch)), "What to run") as LaunchInfo;
        if (chosen is null)
            return;
        SaveAllWithFiles();
        await StartProgramAsync(chosen, all);
    }

    private async Task StartProgramAsync(LaunchInfo launch, IReadOnlyList<LaunchInfo> all)
    {
        if (launch.PreLaunchTask is { } label)
        {
            IReadOnlyList<TaskInfo> known = LoadTasks();
            TaskInfo? task = label.StartsWith("${defaultBuildTask}") ? known.FirstOrDefault(item => item is { Group: "build", IsDefault: true }) : known.FirstOrDefault(item => item.Label == label);
            if (task is null)
                throw new InvalidOperationException($"The task \"{label}\" of preLaunchTask does not exist.");
            if (!await RunTaskAsync(task, known))
                throw new InvalidOperationException($"The task \"{label}\" has failed, so {launch.Name} was not started.");
        }
        if (launch.Compound.Count > 0)
        {
            await Task.WhenAll(launch.Compound.Select(name => all.FirstOrDefault(item => item.Name == name && item != launch)).OfType<LaunchInfo>().Select(item => StartProgramAsync(item, all)));
            return;
        }
        (ProcessStartInfo? process, string? url) = launch.CreateStart(CreateResolver(launch.Folder, "launch"));
        if (url is not null)
            OpenUrl(url);
        else if (process is not null && launch.Definition.GetString("console") == "externalTerminal")
            Process.Start(process)?.Dispose();
        else if (process is not null)
            await tasks.RunAsync(launch.Name, process);
    }

    public void OpenTerminal(string directory)
    {
        ProcessStartInfo info = new("powershell.exe") { WorkingDirectory = directory, UseShellExecute = true };
        Process.Start(info)?.Dispose();
    }

    private void OpenUrl(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && uri.Scheme is "http" or "https" or "mailto")
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
        else
            Ide.Write("Soulmate", $"Not opened, because it is not a web address: {url}");
    }

    public void ShowOutput(string channel, bool activate)
    {
        ShowPanel(OutputText, activate);
        OutputText.Select(channel);
    }

    private void ShowAbout()
    {
        TaskDialogPage page = new()
        {
            Caption = "About Soulmate", Heading = $"Soulmate {typeof(MainFrame).Assembly.GetName().Version?.ToString(3)}", Icon = new TaskDialogIcon(Icons.Get("soulmate", LogicalToDeviceUnits(32))),
            Text = "An editor for Windows that works with the workspaces, themes, and extensions of VS Code, in the look of Office 2003.\n\n"
                + "Made with DrSounds.WFC, Scintilla, TextMateSharp, NuGet, Deno, and the open source parts of VSCodium. Extensions come from Open VSX, and plugins from NuGet.\n\nLGPL 2.1. The licenses of the other parts are in THIRD-PARTY-NOTICES.md."
        };
        TaskDialog.ShowDialog(this, page);
    }
}

using System.Text.Json.Nodes;
using DrSounds.WFC;
using Soulmate.Core;

namespace Soulmate;

public sealed partial class MainFrame
{
    private readonly Dictionary<int, ToolStripStatusLabel> extensionItems = [];

    // --- Menus -----------------------------------------------------------------------------------

    private void CreateMenus()
    {
        MenuStrip menu = new();
        // The underlined letters, by the command.
        ToolStripMenuItem Menu(string text, params object?[] entries)
        {
            ToolStripMenuItem top = new(text);
            menu.Items.Add(top);
            Fill(top, entries);
            return top;
        }
        void Fill(ToolStripMenuItem parent, object?[] entries)
        {
            foreach (object? entry in entries)
            {
                switch (entry)
                {
                    case null: parent.DropDownItems.Add(new ToolStripSeparator()); break;
                    case ToolStripItem item: parent.DropDownItems.Add(item); break;
                    case Enum command: Add(parent, command, null); break;
                    case (Enum command, string text): Add(parent, command, text); break;
                }
            }
        }
        void Add(ToolStripMenuItem parent, Enum command, string? text)
        {
            if (command is WFCCommand.ViewToolBars)
            {
                AddMenuCommand(parent, command, text!);
                return;
            }
            CommandInfo info = CommandTable.Get(command);
            ToolStripMenuItem item = AddMenuCommand(parent, command, text ?? info.Title);
            if (info.Icon is { } icon)
                item.Image = Icons.Get(icon);
            menuItems.Add((item, info.Id));
            SetMessageString(command, $"{info.Title.TrimEnd('.')} ({info.Id})", KeyText(info.Id) is { Length: > 0 } key ? $"{info.Title.TrimEnd('.')} ({key})" : info.Title.TrimEnd('.'));
        }

        ToolStripMenuItem newMenu = new("&New");
        Fill(newMenu, [(WFCCommand.FileNew, "&Text File"), (IdeCommand.NewFileDialog, "&File..."), (IdeCommand.NewProjectDialog, "&Project...")]);
        Menu("&File", newMenu, (IdeCommand.NewWindow, "New &Window"), null,
            (IdeCommand.OpenFile, "&Open File..."), (IdeCommand.OpenFolder, "Open &Folder..."), (IdeCommand.OpenWorkspace, "Open Wor&kspace..."), recentMenu, null,
            (IdeCommand.AddFolder, "A&dd Folder to Workspace..."), (IdeCommand.SaveWorkspaceAs, "Save Current Works&pace As..."), null,
            (WFCCommand.FileSave, "&Save"), (WFCCommand.FileSaveAs, "Save &As..."), (IdeCommand.SaveAll, "Save A&ll"), null,
            (WFCCommand.FilePrintSetup, "Print Set&up..."), (WFCCommand.FilePrintPreview, "Print Pre&view"), (WFCCommand.FilePrint, "Prin&t..."), null,
            (WFCCommand.FileClose, "&Close Editor"), IdeCommand.CloseFolder, null, (WFCCommand.AppExit, "E&xit"));
        recentMenu.DropDownItems.Add(new ToolStripMenuItem("(none)") { Enabled = false });
        recentMenu.DropDownOpening += (_, _) => FillRecentMenu();

        Menu("&Edit", (WFCCommand.EditUndo, "&Undo"), (WFCCommand.EditRedo, "&Redo"), null, (WFCCommand.EditCut, "Cu&t"), (WFCCommand.EditCopy, "&Copy"),
            (WFCCommand.EditPaste, "&Paste"), (IdeCommand.SelectAll, "Select &All"), null, (IdeCommand.Find, "&Find"), (IdeCommand.Replace, "R&eplace"),
            (IdeCommand.FindNext, "Find &Next"), (IdeCommand.FindInFiles, "F&ind in Files"), null, (IdeCommand.ToggleComment, "Toggle &Line Comment"),
            (IdeCommand.ToggleBlockComment, "Toggle &Block Comment"), (IdeCommand.FormatDocument, "Format &Document"), (IdeCommand.Rename, "Rena&me Symbol"),
            (IdeCommand.InsertSnippet, "Insert &Snippet..."), null, IdeCommand.Indent, IdeCommand.Outdent, IdeCommand.DuplicateLine, IdeCommand.DeleteLine,
            IdeCommand.MoveLineUp, IdeCommand.MoveLineDown, IdeCommand.AddNextOccurrence);

        ToolStripMenuItem theme = new("&Theme");
        foreach ((string name, _) in OfficeThemes)
        {
            ToolStripMenuItem item = new(name);
            item.Click += (_, _) => SetUserSetting("soulmate.officeTheme", name);
            theme.DropDownItems.Add(item);
        }
        theme.DropDownOpening += (_, _) =>
        {
            foreach (ToolStripMenuItem item in theme.DropDownItems.OfType<ToolStripMenuItem>().Take(OfficeThemes.Length))
                item.Checked = item.Text!.Equals(Ide.Settings.GetString("soulmate.officeTheme"), StringComparison.OrdinalIgnoreCase);
        };
        ToolStripMenuItem folding = new("F&olding");
        Fill(folding, [IdeCommand.ToggleFold, IdeCommand.FoldAll, IdeCommand.UnfoldAll]);
        ToolStripMenuItem zoom = new("&Zoom");
        Fill(zoom, [IdeCommand.ZoomIn, IdeCommand.ZoomOut, IdeCommand.ZoomReset]);
        ToolStripMenuItem moveTab = new("&Move Tab");
        Fill(moveTab, [(IdeCommand.MoveTab, "&Choose Tab and Place..."), null, (IdeCommand.MoveTabRight, "Into &Next Group"), (IdeCommand.MoveTabLeft, "Into &Previous Group"),
            (IdeCommand.SplitTabDown, "Into Group &Below"), (IdeCommand.MoveTabToWindow, "Into New &Window"), null, (IdeCommand.ResetLayout, "&Reset Layout")]);
        Menu("&View", (IdeCommand.CommandPalette, "&Command Palette..."), null, (IdeCommand.ViewExplorer, "&Explorer"), (IdeCommand.ViewSearch, "&Search"),
            (IdeCommand.ViewExtensions, "E&xtensions"), (IdeCommand.ViewPlugins, "Plu&gins"), (IdeCommand.ViewProblems, "&Problems"), (IdeCommand.ViewOutput, "&Output"), (IdeCommand.ViewOutline, "Outli&ne"), null,
            (IdeCommand.PrimarySideBar, "Primary Side B&ar"), (IdeCommand.SecondarySideBar, "Secondar&y Side Bar"), (IdeCommand.FlipSideBars, "Fl&ip Left and Right Side Bars"), moveTab, null,
            (WFCCommand.ViewToolBars, "Too&lbars"), (WFCCommand.ViewStatusBar, "Status &Bar"), theme, null,
            (IdeCommand.WordWrap, "&Word Wrap"), (IdeCommand.Whitespace, "&Render Whitespace"), zoom, folding);
        Fill(theme, [null, (IdeCommand.AppearanceDialog, "&Appearance..."), (IdeCommand.SelectColorTheme, "VS Code &Color Theme..."), (IdeCommand.TintToolbars, "&Tint with Color Theme"), (IdeCommand.ThemedFrame, "Styled Title &Bar and Borders"), (WFCCommand.ViewSkin, "C&olors...")]);

        Menu("&Go", (IdeCommand.GoToFile, "Go to &File..."), (IdeCommand.GoToSymbol, "Go to &Symbol in Editor..."), (IdeCommand.GoToLine, "Go to &Line..."), null,
            (IdeCommand.GoToDefinition, "Go to &Definition"), (IdeCommand.FindReferences, "Find All &References"), null, (IdeCommand.GoBack, "&Back"), (IdeCommand.GoForward, "F&orward"), null,
            (IdeCommand.NextProblem, "Next &Problem"), (IdeCommand.PreviousProblem, "Pre&vious Problem"), null, (IdeCommand.NextEditor, "&Next Editor"), IdeCommand.PreviousEditor);

        Menu("&Run", (IdeCommand.RunWithoutDebugging, "&Run Without Debugging"), (IdeCommand.OpenLaunch, "Open &Launch Configurations"), null, (IdeCommand.RunTask, "Run &Task..."),
            (IdeCommand.RunBuildTask, "Run &Build Task"), (IdeCommand.RunTestTask, "Run T&est Task"), (IdeCommand.TerminateTask, "&Stop Running Tasks"), (IdeCommand.OpenTasks, "&Configure Tasks"), null,
            (IdeCommand.OpenTerminal, "Open E&xternal Terminal"));

        Menu("&Tools", (IdeCommand.ManageExtensions, "&Manage Extensions and Plugins..."), (IdeCommand.ViewExtensions, "&Extensions"), (IdeCommand.InstallVsix, "&Install from VSIX..."), (IdeCommand.ShowRecommendations, "Show &Recommended Extensions"),
            (IdeCommand.RestartExtensions, "Restart Extension &Host"), null, (IdeCommand.ViewPlugins, "&Plugins"), (IdeCommand.OpenPlugins, "Open Plugins &Folder"), null, (IdeCommand.CustomizeToolbars, "&Customize Toolbars..."), null,
            (IdeCommand.UserSettingsDialog, "User &Settings..."), (IdeCommand.ProjectSettingsDialog, "&Project Settings..."), (IdeCommand.OpenSettings, "User Settings &JSON"),
            (IdeCommand.OpenWorkspaceSettings, "&Workspace Settings JSON"), (IdeCommand.OpenKeybindings, "&Keyboard Shortcuts"), (IdeCommand.OpenSnippets, "S&nippets"));

        Menu("&Help", (IdeCommand.Documentation, "&Documentation"), (IdeCommand.ReportIssue, "&Report Issue"), (IdeCommand.CheckForUpdates, "&Check for Updates..."), null, (WFCCommand.AppAbout, "&About Soulmate"));
        Controls.Add(menu);
        MainMenuStrip = menu;
        UpdateMenuKeys();
    }

    private void FillRecentMenu()
    {
        foreach (ToolStripItem item in recentMenu.DropDownItems.Cast<ToolStripItem>().ToArray())
            item.Dispose();
        recentMenu.DropDownItems.Clear();
        foreach (string path in recent.OrderBy(path => !IsFolderOrWorkspace(path)).Take(20))
        {
            ToolStripMenuItem item = new(path.Replace("&", "&&"), Icons.Get(path.EndsWith(Workspace.FileExtension) ? "workspace" : IsFolderOrWorkspace(path) ? "folder" : "file"));
            item.Click += (_, _) => OpenRecent(path);
            recentMenu.DropDownItems.Add(item);
        }
        if (recentMenu.DropDownItems.Count > 0)
            recentMenu.DropDownItems.Add(new ToolStripSeparator());
        AddMenuCommand(recentMenu, IdeCommand.ClearRecent, "&Clear Recently Opened");
    }

    private static bool IsFolderOrWorkspace(string path) => path.EndsWith(Workspace.FileExtension, StringComparison.OrdinalIgnoreCase) || Directory.Exists(path);

    private void OpenRecent(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            recent.Remove(path);
            WriteState();
            _ = notifications.ShowAsync("warning", $"{path} does not exist any more.", []);
        }
        else if (IsFolderOrWorkspace(path))
            Run(() => OpenWorkspaceAsync(path));
        else
            OpenFile(path);
    }

    private void FillEditorMenu()
    {
        foreach (ToolStripItem item in editorMenu.Items.Cast<ToolStripItem>().ToArray())
            item.Dispose();
        editorMenu.Items.Clear();
        foreach (Enum? command in new Enum?[]
        {
            IdeCommand.GoToDefinition, IdeCommand.FindReferences, IdeCommand.Rename, IdeCommand.FormatDocument, null, WFCCommand.EditCut, WFCCommand.EditCopy, WFCCommand.EditPaste, null,
            IdeCommand.ToggleComment, IdeCommand.InsertSnippet, IdeCommand.CommandPalette
        })
        {
            if (command is null)
            {
                editorMenu.Items.Add(new ToolStripSeparator());
                continue;
            }
            CommandInfo info = CommandTable.Get(command);
            ToolStripMenuItem item = new(info.Title, info.Icon is null ? null : Icons.Get(info.Icon)) { ShortcutKeyDisplayString = KeyText(info.Id) };
            item.Click += (_, _) => ExecuteCommand(command);
            editorMenu.Items.Add(item);
        }
        AddContributedItems(editorMenu.Items, "editor/context", ActiveTextDocument?.Key, false);
    }

    /// <summary>Adds the commands of extensions to a context menu, as contributes.menus says.</summary>
    public void AddContributedItems(ToolStripItemCollection items, string location, string? path, bool isFolder,
        IReadOnlyDictionary<string, object?>? contextValues = null, JsonArray? commandArguments = null)
    {
        object? Context(string name) => contextValues?.TryGetValue(name, out object? value) == true ? value : name switch
        {
            "explorerResourceIsFolder" => isFolder,
            "resourceExtname" => Path.GetExtension(path),
            "resourceFilename" => Path.GetFileName(path),
            "resourceLangId" when path is not null && !isFolder => Ide.Languages.Detect(path).Id,
            _ => GetContext(name)
        };
        bool first = true;
        foreach (ExtensionInfo extension in Ide.Store.Extensions.Where(extension => !extension.DataOnly && extension.Main is not null))
        {
            foreach (JsonNode entry in extension.Contributes.Get("menus").Get(location).Items())
            {
                if (entry.GetString("command") is not { } id || !WhenClause.Evaluate(entry.GetString("when"), Context) || ContributedCommands().FirstOrDefault(command => command.Id == id) is not { Id: not null } found)
                    continue;
                if (first)
                    items.Add(new ToolStripSeparator());
                first = false;
                ToolStripMenuItem item = new(found.Title.Replace("&", "&&")) { ShortcutKeyDisplayString = KeyText(id) };
                JsonArray? arguments = commandArguments?.DeepClone() as JsonArray;
                if (entry.Get("args") is JsonArray contributed)
                {
                    arguments ??= [];
                    foreach (JsonNode? argument in contributed)
                        arguments.Add(argument?.DeepClone());
                }
                else if (entry.Get("args") is { } argument)
                {
                    arguments ??= [];
                    arguments.Add(argument.DeepClone());
                }
                item.Click += (_, _) => Run(() => RunCommandAsync(id, arguments?.DeepClone() as JsonArray
                    ?? (path is null ? null : new JsonArray(ExtensionHost.ToUri(path)))));
                items.Add(item);
            }
        }
    }

    private IEnumerable<(string Id, string Title)> ContributedCommands()
    {
        foreach (ExtensionInfo extension in Ide.Store.Extensions.Where(extension => !extension.DataOnly && extension.Main is not null))
        {
            JsonNode? commands = extension.Contributes.Get("commands");
            foreach (JsonNode command in commands is JsonArray array ? array.OfType<JsonNode>() : commands is null ? [] : [commands])
            {
                if (command.GetString("command") is { } id)
                    yield return (id, (command.GetString("category") is { Length: > 0 } category ? $"{category}: " : "") + (command.GetString("title") ?? id));
            }
        }
    }

    // --- Toolbars --------------------------------------------------------------------------------

    private void CreateToolBars()
    {
        int size = LogicalToDeviceUnits(16);
        WFCToolBarButton Button(Enum command)
        {
            CommandInfo info = CommandTable.Get(command);
            return new WFCToolBarButton { Command = command, Image = info.Icon is null ? null : Icons.Get(info.Icon, size), Text = info.Icon is null ? info.Title.TrimEnd('.') : "", ToolTipText = info.Title.TrimEnd('.') };
        }
        WFCToolBar Bar(string name, params Enum?[] commands)
        {
            WFCToolBar bar = new() { Name = name, Title = name };
            bar.ToolBarCtrl.ImageScalingSize = new Size(size, size);
            bar.ToolBarCtrl.AddButtons([.. commands.Select(command => command is null ? WFCToolBarButton.Separator() : Button(command))]);
            return bar;
        }
        WFCToolBar standard = Bar("Standard", WFCCommand.FileNew, IdeCommand.OpenFile, IdeCommand.OpenFolder, IdeCommand.OpenWorkspace, WFCCommand.FileSave, IdeCommand.SaveAll, null, WFCCommand.FilePrint, null,
            WFCCommand.EditCut, WFCCommand.EditCopy, WFCCommand.EditPaste, null, WFCCommand.EditUndo, WFCCommand.EditRedo, null,
            IdeCommand.Find, IdeCommand.FindInFiles, IdeCommand.GoToFile, IdeCommand.CommandPalette);
        WFCToolBar view = Bar("View", IdeCommand.ViewExplorer, IdeCommand.ViewExtensions, IdeCommand.ViewProblems, IdeCommand.ViewOutput, IdeCommand.SelectColorTheme);
        WFCToolBar text = Bar("Text Editor", IdeCommand.GoBack, IdeCommand.GoForward, null, IdeCommand.GoToDefinition, IdeCommand.FindReferences, IdeCommand.GoToSymbol, null,
            IdeCommand.ToggleComment, IdeCommand.Outdent, IdeCommand.Indent, IdeCommand.FormatDocument, null, IdeCommand.WordWrap, IdeCommand.Whitespace);
        WFCToolBar run = Bar("Run", IdeCommand.RunWithoutDebugging, IdeCommand.TerminateTask, null, IdeCommand.RunBuildTask, IdeCommand.RunTask, null, IdeCommand.OpenTerminal);
        DockControlBar(standard);
        DockControlBarAfter(view, standard);
        DockControlBar(text);
        DockControlBarAfter(run, text);
        foreach (IGrouping<string, CommandInfo> category in CommandTable.All.Where(info => info.Command is IdeCommand).GroupBy(info => info.Category))
            AddCustomizeCommands(category.Key, [.. category.Select(info => Button(info.Command))]);
    }

    // --- Status bar ------------------------------------------------------------------------------

    private void UpdateStatus()
    {
        EditorView? view = ActiveEditor;
        void Set(IdeCommand command, string text)
        {
            int index = statusBar.CommandToIndex(command);
            if (index < 0)
                return;
            statusBar.SetPaneText(index, text);
            statusBar.Items[index].Visible = text.Length > 0;
        }
        int errors = 0, warnings = 0;
        foreach (ProblemEntry entry in Ide.Problems)
        {
            if (entry.Problem.Severity == ProblemSeverity.Error)
                errors++;
            else if (entry.Problem.Severity == ProblemSeverity.Warning)
                warnings++;
        }
        Set(IdeCommand.StatusProblems, $"{errors} {(errors == 1 ? "error" : "errors")}, {warnings} {(warnings == 1 ? "warning" : "warnings")}");
        if (view?.TextDocument is not { } document)
        {
            foreach (IdeCommand command in new[] { IdeCommand.StatusPosition, IdeCommand.StatusIndentation, IdeCommand.StatusEncoding, IdeCommand.StatusEol, IdeCommand.StatusLanguage })
                Set(command, "");
            return;
        }
        TextPosition position = view.CaretPosition;
        int selected = view.Editor.Selections.Sum(selection => selection.End - selection.Start);
        Set(IdeCommand.StatusPosition, view.Editor.Selections.Count > 1 ? $"{view.Editor.Selections.Count} selections" : $"Ln {position.Line + 1}, Col {position.Character + 1}{(selected > 0 ? $" ({selected} selected)" : "")}");
        Set(IdeCommand.StatusIndentation, $"{(view.Editor.UseTabs ? "Tab Size" : "Spaces")}: {view.Editor.TabWidth}");
        Set(IdeCommand.StatusEncoding, document.EncodingName);
        Set(IdeCommand.StatusEol, view.Editor.EolMode == ScintillaNET.Eol.Lf ? "LF" : "CRLF");
        Set(IdeCommand.StatusLanguage, document.Language.Name);
    }

    private void SetExtensionItem(int id, string text, string? toolTip, bool visible, string? command, JsonArray? arguments)
    {
        if (!extensionItems.TryGetValue(id, out ToolStripStatusLabel? item))
        {
            extensionItems[id] = item = new ToolStripStatusLabel();
            item.Click += (_, _) =>
            {
                if (item.Tag is (string wanted, JsonArray values))
                    Run(() => RunCommandAsync(wanted, values));
            };
            statusBar.Items.Insert(1, item);
        }
        // Icons such as $(check) are glyphs of a font for the web.
        item.Text = System.Text.RegularExpressions.Regex.Replace(text, @"\$\([\w~-]+\)\s*", "").Replace("&", "&&");
        item.ToolTipText = toolTip;
        item.Visible = visible && item.Text.Length > 0;
        item.Tag = command is null ? null : (command, arguments ?? []);
    }

    private void RemoveExtensionItems()
    {
        foreach (ToolStripStatusLabel item in extensionItems.Values)
            item.Dispose();
        extensionItems.Clear();
    }
}

using DrSounds.WFC;

namespace Soulmate;

/// <summary>The commands of the application. The names of VS Code for them are in <see cref="CommandTable"/>.</summary>
[WFCCommands]
public enum IdeCommand
{
    NewWindow = 1, OpenFile, OpenFolder, OpenWorkspace, SaveWorkspaceAs, AddFolder, CloseFolder, SaveAll, ClearRecent,
    OpenSettings, OpenWorkspaceSettings, OpenKeybindings, SelectColorTheme, OpenSnippets,
    SelectAll = 40, Find, Replace, FindNext, FindPrevious, FindInFiles, ToggleComment, ToggleBlockComment, DuplicateLine, DeleteLine,
    MoveLineUp, MoveLineDown, AddNextOccurrence, Indent, Outdent, FormatDocument, TriggerSuggest, Rename, InsertSnippet,
    CommandPalette = 80, ViewExplorer, ViewSearch, ViewProblems, ViewOutput, ViewExtensions, WordWrap, Whitespace, ZoomIn, ZoomOut, ZoomReset,
    FoldAll, UnfoldAll, ToggleFold, CustomizeToolbars, TintToolbars, ThemedFrame, ChangeLanguage, NextEditor, PreviousEditor,
    ViewOutline, PrimarySideBar, SecondarySideBar, FlipSideBars, MoveTab, MoveTabRight, MoveTabLeft, SplitTabDown, MoveTabToWindow, ResetLayout,
    GoToFile = 120, GoToSymbol, GoToLine, GoToDefinition, FindReferences, GoBack, GoForward, NextProblem, PreviousProblem, ShowHover,
    RunWithoutDebugging = 150, RunTask, RunBuildTask, RunTestTask, TerminateTask, OpenTasks, OpenLaunch, OpenTerminal,
    InstallVsix = 180, RestartExtensions, ShowRecommendations, OpenPlugins, ViewPlugins, CheckForUpdates,
    Documentation = 200, ReportIssue,
    StatusPosition = 220, StatusIndentation, StatusEncoding, StatusEol, StatusLanguage, StatusProblems,
    NewFileDialog = 240, NewProjectDialog, UserSettingsDialog, ProjectSettingsDialog, ManageExtensions, AppearanceDialog
}

public sealed record CommandInfo(Enum Command, string Id, string Category, string Title, string? Keys = null, string? Icon = null, string? When = null);

public static class CommandTable
{
    private const string Editor = "editorTextFocus";

    public static IReadOnlyList<CommandInfo> All { get; } =
    [
        new(WFCCommand.FileNew, "workbench.action.files.newUntitledFile", "File", "New File", "ctrl+n", "new"),
        new(IdeCommand.NewFileDialog, "soulmate.newFile", "File", "New File...", null, "file"),
        new(IdeCommand.NewProjectDialog, "soulmate.newProject", "File", "New Project...", null, "folder"),
        new(IdeCommand.NewWindow, "workbench.action.newWindow", "File", "New Window", "ctrl+shift+n"),
        new(IdeCommand.OpenFile, "workbench.action.files.openFile", "File", "Open File...", "ctrl+o", "open"),
        new(IdeCommand.OpenFolder, "workbench.action.files.openFolder", "File", "Open Folder...", "ctrl+k ctrl+o", "folder"),
        new(IdeCommand.OpenWorkspace, "workbench.action.openWorkspace", "File", "Open Workspace...", null, "workspace"),
        new(IdeCommand.SaveWorkspaceAs, "workbench.action.saveWorkspaceAs", "File", "Save Current Workspace As..."),
        new(IdeCommand.AddFolder, "workbench.action.addRootFolder", "File", "Add Folder to Workspace..."),
        new(IdeCommand.CloseFolder, "workbench.action.closeFolder", "File", "Close Workspace", "ctrl+k f"),
        new(WFCCommand.FileSave, "workbench.action.files.save", "File", "Save", "ctrl+s", "save"),
        new(WFCCommand.FileSaveAs, "workbench.action.files.saveAs", "File", "Save As...", "ctrl+shift+s"),
        new(IdeCommand.SaveAll, "workbench.action.files.saveAll", "File", "Save All", "ctrl+k s", "saveall"),
        new(WFCCommand.FileClose, "workbench.action.closeActiveEditor", "File", "Close Editor", "ctrl+f4"),
        new(WFCCommand.FilePrint, "soulmate.print", "File", "Print...", null, "print"),
        new(WFCCommand.FilePrintPreview, "soulmate.printPreview", "File", "Print Preview"),
        new(WFCCommand.FilePrintSetup, "soulmate.printSetup", "File", "Print Setup..."),
        new(WFCCommand.AppExit, "workbench.action.quit", "File", "Exit"),
        new(IdeCommand.ClearRecent, "workbench.action.clearRecentFiles", "File", "Clear Recently Opened"),
        new(IdeCommand.OpenSettings, "workbench.action.openSettingsJson", "Preferences", "Open User Settings", "ctrl+,"),
        new(IdeCommand.OpenWorkspaceSettings, "workbench.action.openWorkspaceSettingsFile", "Preferences", "Open Workspace Settings"),
        new(IdeCommand.OpenKeybindings, "workbench.action.openGlobalKeybindingsFile", "Preferences", "Open Keyboard Shortcuts", "ctrl+k ctrl+s"),
        new(IdeCommand.OpenSnippets, "workbench.action.openSnippets", "Preferences", "Configure Snippets"),
        new(IdeCommand.SelectColorTheme, "workbench.action.selectTheme", "Preferences", "Color Theme...", "ctrl+k ctrl+t", "theme"),
        new(IdeCommand.UserSettingsDialog, "soulmate.userSettings", "Preferences", "User Settings..."),
        new(IdeCommand.ProjectSettingsDialog, "soulmate.projectSettings", "Preferences", "Project Settings..."),
        new(IdeCommand.AppearanceDialog, "soulmate.appearance", "Preferences", "Appearance...", null, "theme"),
        new(IdeCommand.ManageExtensions, "soulmate.manageExtensions", "Extensions", "Manage Extensions and Plugins...", null, "extensions"),

        // The editor and text boxes handle these keys themselves.
        new(WFCCommand.EditUndo, "undo", "Edit", "Undo", null, "undo"),
        new(WFCCommand.EditRedo, "redo", "Edit", "Redo", null, "redo"),
        new(WFCCommand.EditCut, "editor.action.clipboardCutAction", "Edit", "Cut", null, "cut"),
        new(WFCCommand.EditCopy, "editor.action.clipboardCopyAction", "Edit", "Copy", null, "copy"),
        new(WFCCommand.EditPaste, "editor.action.clipboardPasteAction", "Edit", "Paste", null, "paste"),
        new(IdeCommand.SelectAll, "editor.action.selectAll", "Edit", "Select All"),
        new(IdeCommand.Find, "actions.find", "Edit", "Find", "ctrl+f", "find"),
        new(IdeCommand.Replace, "editor.action.startFindReplaceAction", "Edit", "Replace", "ctrl+h"),
        new(IdeCommand.FindNext, "editor.action.nextMatchFindAction", "Edit", "Find Next", "f3"),
        new(IdeCommand.FindPrevious, "editor.action.previousMatchFindAction", "Edit", "Find Previous", "shift+f3"),
        new(IdeCommand.FindInFiles, "workbench.action.findInFiles", "Edit", "Find in Files", "ctrl+shift+f", "findfiles"),
        new(IdeCommand.ToggleComment, "editor.action.commentLine", "Edit", "Toggle Line Comment", "ctrl+/", "comment", Editor),
        new(IdeCommand.ToggleBlockComment, "editor.action.blockComment", "Edit", "Toggle Block Comment", "shift+alt+a", null, Editor),
        new(IdeCommand.DuplicateLine, "editor.action.copyLinesDownAction", "Edit", "Copy Line Down", "shift+alt+down", null, Editor),
        new(IdeCommand.DeleteLine, "editor.action.deleteLines", "Edit", "Delete Line", "ctrl+shift+k", null, Editor),
        new(IdeCommand.MoveLineUp, "editor.action.moveLinesUpAction", "Edit", "Move Line Up", "alt+up", null, Editor),
        new(IdeCommand.MoveLineDown, "editor.action.moveLinesDownAction", "Edit", "Move Line Down", "alt+down", null, Editor),
        new(IdeCommand.AddNextOccurrence, "editor.action.addSelectionToNextFindMatch", "Edit", "Add Next Occurrence", "ctrl+d", null, Editor),
        new(IdeCommand.Indent, "editor.action.indentLines", "Edit", "Indent Line", "ctrl+]", "indent", Editor),
        new(IdeCommand.Outdent, "editor.action.outdentLines", "Edit", "Outdent Line", "ctrl+[", "outdent", Editor),
        new(IdeCommand.FormatDocument, "editor.action.formatDocument", "Edit", "Format Document", "shift+alt+f", "format"),
        new(IdeCommand.TriggerSuggest, "editor.action.triggerSuggest", "Edit", "Trigger Suggest", "ctrl+space", null, Editor),
        new(IdeCommand.Rename, "editor.action.rename", "Edit", "Rename Symbol", "f2", null, Editor),
        new(IdeCommand.InsertSnippet, "editor.action.insertSnippet", "Edit", "Insert Snippet..."),

        new(IdeCommand.CommandPalette, "workbench.action.showCommands", "View", "Command Palette...", "ctrl+shift+p", "palette"),
        new(IdeCommand.ViewExplorer, "workbench.view.explorer", "View", "Explorer", "ctrl+shift+e", "explorer"),
        new(IdeCommand.ViewSearch, "workbench.view.search", "View", "Search", null, "findfiles"),
        new(IdeCommand.ViewProblems, "workbench.actions.view.problems", "View", "Problems", "ctrl+shift+m", "problems"),
        new(IdeCommand.ViewOutput, "workbench.action.output.toggleOutput", "View", "Output", "ctrl+shift+u", "output"),
        new(IdeCommand.ViewExtensions, "workbench.view.extensions", "View", "Extensions", "ctrl+shift+x", "extensions"),
        new(IdeCommand.ViewOutline, "outline.focus", "View", "Outline", null, "symbol"),
        new(IdeCommand.PrimarySideBar, "workbench.action.toggleSidebarVisibility", "View", "Primary Side Bar", "ctrl+b"),
        new(IdeCommand.SecondarySideBar, "workbench.action.toggleAuxiliaryBar", "View", "Secondary Side Bar", "ctrl+alt+b"),
        new(IdeCommand.FlipSideBars, "workbench.action.toggleSidebarPosition", "View", "Flip Left and Right Side Bars"),
        new(IdeCommand.MoveTab, "workbench.action.moveView", "View", "Move Tab or Panel..."),
        new(IdeCommand.MoveTabRight, "workbench.action.moveEditorToNextGroup", "View", "Move Tab into Next Group", "ctrl+alt+right"),
        new(IdeCommand.MoveTabLeft, "workbench.action.moveEditorToPreviousGroup", "View", "Move Tab into Previous Group", "ctrl+alt+left"),
        new(IdeCommand.SplitTabDown, "workbench.action.moveEditorToBelowGroup", "View", "Move Tab into Group Below"),
        new(IdeCommand.MoveTabToWindow, "workbench.action.moveEditorToNewWindow", "View", "Move Tab into New Window"),
        new(IdeCommand.ResetLayout, "workbench.action.resetViewLocations", "View", "Reset Layout"),
        new(IdeCommand.WordWrap, "editor.action.toggleWordWrap", "View", "Word Wrap", "alt+z", "wrap"),
        new(IdeCommand.Whitespace, "editor.action.toggleRenderWhitespace", "View", "Render Whitespace", null, "whitespace"),
        new(IdeCommand.ZoomIn, "editor.action.fontZoomIn", "View", "Zoom In", "ctrl+="),
        new(IdeCommand.ZoomOut, "editor.action.fontZoomOut", "View", "Zoom Out", "ctrl+-"),
        new(IdeCommand.ZoomReset, "editor.action.fontZoomReset", "View", "Reset Zoom", "ctrl+numpad0"),
        new(IdeCommand.FoldAll, "editor.foldAll", "View", "Fold All", "ctrl+k ctrl+0"),
        new(IdeCommand.UnfoldAll, "editor.unfoldAll", "View", "Unfold All", "ctrl+k ctrl+j"),
        new(IdeCommand.ToggleFold, "editor.toggleFold", "View", "Toggle Fold", "ctrl+k ctrl+l"),
        new(IdeCommand.CustomizeToolbars, "soulmate.customizeToolbars", "View", "Customize Toolbars..."),
        new(IdeCommand.TintToolbars, "soulmate.toggleTint", "View", "Tint with Color Theme"),
        new(IdeCommand.ThemedFrame, "soulmate.toggleThemedFrame", "View", "Styled Title Bar and Borders"),
        new(WFCCommand.ViewSkin, "soulmate.colors", "View", "Colors..."),
        new(WFCCommand.ViewStatusBar, "workbench.action.toggleStatusbarVisibility", "View", "Status Bar"),
        new(IdeCommand.ChangeLanguage, "workbench.action.editor.changeLanguageMode", "View", "Change Language Mode", "ctrl+k m"),
        new(IdeCommand.NextEditor, "workbench.action.nextEditor", "View", "Next Editor", "ctrl+tab"),
        new(IdeCommand.PreviousEditor, "workbench.action.previousEditor", "View", "Previous Editor", "ctrl+shift+tab"),

        new(IdeCommand.GoToFile, "workbench.action.quickOpen", "Go", "Go to File...", "ctrl+p", "gotofile"),
        new(IdeCommand.GoToSymbol, "workbench.action.gotoSymbol", "Go", "Go to Symbol in Editor...", "ctrl+shift+o", "symbol"),
        new(IdeCommand.GoToLine, "workbench.action.gotoLine", "Go", "Go to Line...", "ctrl+g"),
        new(IdeCommand.GoToDefinition, "editor.action.revealDefinition", "Go", "Go to Definition", "f12", "definition"),
        new(IdeCommand.FindReferences, "editor.action.goToReferences", "Go", "Find All References", "shift+f12", "references"),
        new(IdeCommand.GoBack, "workbench.action.navigateBack", "Go", "Back", "alt+left", "back"),
        new(IdeCommand.GoForward, "workbench.action.navigateForward", "Go", "Forward", "alt+right", "forward"),
        new(IdeCommand.NextProblem, "editor.action.marker.next", "Go", "Next Problem", "f8"),
        new(IdeCommand.PreviousProblem, "editor.action.marker.prev", "Go", "Previous Problem", "shift+f8"),
        new(IdeCommand.ShowHover, "editor.action.showHover", "Go", "Show Hover", "ctrl+k ctrl+i", null, Editor),

        new(IdeCommand.RunWithoutDebugging, "workbench.action.debug.run", "Run", "Run Without Debugging", "ctrl+f5", "run"),
        new(IdeCommand.RunTask, "workbench.action.tasks.runTask", "Run", "Run Task...", null, "task"),
        new(IdeCommand.RunBuildTask, "workbench.action.tasks.build", "Run", "Run Build Task", "ctrl+shift+b", "build"),
        new(IdeCommand.RunTestTask, "workbench.action.tasks.test", "Run", "Run Test Task"),
        new(IdeCommand.TerminateTask, "workbench.action.tasks.terminate", "Run", "Stop Running Tasks", "shift+f5", "stop"),
        new(IdeCommand.OpenTasks, "workbench.action.tasks.configureTaskRunner", "Run", "Configure Tasks"),
        new(IdeCommand.OpenLaunch, "workbench.action.debug.configure", "Run", "Open Launch Configurations"),
        new(IdeCommand.OpenTerminal, "workbench.action.terminal.openNativeConsole", "Run", "Open External Terminal", "ctrl+shift+c", "terminal"),

        new(IdeCommand.InstallVsix, "workbench.extensions.action.installVSIX", "Extensions", "Install from VSIX..."),
        new(IdeCommand.RestartExtensions, "workbench.action.restartExtensionHost", "Extensions", "Restart Extension Host"),
        new(IdeCommand.ShowRecommendations, "workbench.extensions.action.showRecommendedExtensions", "Extensions", "Show Recommended Extensions"),
        new(IdeCommand.ViewPlugins, "soulmate.showPlugins", "View", "Plugins", null, "plugin"),
        new(IdeCommand.CheckForUpdates, "update.checkForUpdate", "Help", "Check for Updates..."),
        new(IdeCommand.OpenPlugins, "soulmate.openPluginsFolder", "Extensions", "Open Plugins Folder"),
        new(IdeCommand.Documentation, "workbench.action.openDocumentationUrl", "Help", "Documentation"),
        new(IdeCommand.ReportIssue, "workbench.action.openIssueReporter", "Help", "Report Issue"),
        new(WFCCommand.AppAbout, "workbench.action.showAboutDialog", "Help", "About Soulmate")
    ];

    private static readonly Dictionary<string, CommandInfo> ById = All.ToDictionary(info => info.Id);
    private static readonly Dictionary<int, CommandInfo> ByNumber = All.ToDictionary(info => WFCCommandId.From(info.Command));

    public static CommandInfo? Find(string id) => ById.GetValueOrDefault(id);
    public static CommandInfo Get(Enum command) => ByNumber[WFCCommandId.From(command)];
}

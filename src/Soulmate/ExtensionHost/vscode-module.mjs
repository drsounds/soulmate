// What `import * as vscode from "vscode"` gives to extensions that are ES modules.
import { api } from "./vscode.mjs";
export default api;
export const {
  CallHierarchyItem, CancellationError, CancellationTokenSource, CodeAction, CodeActionKind, CodeLens, Color, ColorInformation,
  ColorPresentation, CompletionItem, CompletionList, CustomExecution, DebugAdapterExecutable, Diagnostic,
  DiagnosticRelatedInformation, Disposable, DocumentHighlight, DocumentLink, DocumentSymbol, EventEmitter, FileSystemError,
  FoldingRange, Hover, InlayHint, InlineCompletionItem, Location, MarkdownString, ParameterInformation, Position, ProcessExecution,
  Range, RelativePattern, Selection, SelectionRange, SemanticTokens, SemanticTokensBuilder, SemanticTokensLegend, ShellExecution,
  SignatureHelp, SignatureInformation, SnippetString, SymbolInformation, TabInputText, Task, TaskGroup, TextEdit, ThemeColor,
  ThemeIcon, TreeItem, Uri, WorkspaceEdit, DiagnosticSeverity, DiagnosticTag, CompletionItemKind, CompletionItemTag,
  CompletionTriggerKind, SymbolKind, SymbolTag, EndOfLine, ConfigurationTarget, StatusBarAlignment, ViewColumn, ProgressLocation,
  TextEditorRevealType, TextEditorCursorStyle, TextEditorLineNumbersStyle, TextEditorSelectionChangeKind, TextDocumentSaveReason,
  TextDocumentChangeReason, OverviewRulerLane, DecorationRangeBehavior, FileType, FileChangeType, IndentAction, FoldingRangeKind,
  DocumentHighlightKind, CodeActionTriggerKind, SignatureHelpTriggerKind, InlayHintKind, TreeItemCollapsibleState, ExtensionKind,
  ExtensionMode, ColorThemeKind, UIKind, LogLevel, QuickPickItemKind, LanguageStatusSeverity, TaskScope, TaskRevealKind,
  TaskPanelKind, InputBoxValidationSeverity, InlineCompletionTriggerKind, NotebookCellKind, CommentThreadCollapsibleState,
  DebugConfigurationProviderTriggerKind, version, commands, window, workspace, languages, env, extensions, l10n, debug, tasks,
  authentication, scm, tests, comments,
  notebooks,
} = api;

// The value types of the vscode module.
import { fileURLToPath } from "node:url";
import nodePath from "node:path";

export class Disposable {
  #callback;
  constructor(callback) { this.#callback = callback; }
  static from(...items) { return new Disposable(() => items.forEach((item) => item?.dispose?.())); }
  dispose() { const callback = this.#callback; this.#callback = undefined; callback?.(); }
}

export class EventEmitter {
  #listeners = new Set();
  event = (listener, thisArg, disposables) => {
    const entry = { listener, thisArg };
    this.#listeners.add(entry);
    const disposable = new Disposable(() => this.#listeners.delete(entry));
    if (Array.isArray(disposables)) disposables.push(disposable);
    return disposable;
  };
  fire(value) {
    for (const { listener, thisArg } of [...this.#listeners]) {
      try { listener.call(thisArg, value); } catch (error) { console.error(error); }
    }
  }
  dispose() { this.#listeners.clear(); }
}

export class CancellationTokenSource {
  #emitter = new EventEmitter();
  token = { isCancellationRequested: false, onCancellationRequested: this.#emitter.event };
  cancel() { if (!this.token.isCancellationRequested) { this.token.isCancellationRequested = true; this.#emitter.fire(); } }
  dispose() { this.#emitter.dispose(); }
}
export class CancellationError extends Error { constructor() { super("Canceled"); this.name = "Canceled"; } }

export class Uri {
  constructor(scheme, authority, path, query, fragment) {
    Object.assign(this, { scheme, authority: authority ?? "", path: path ?? "", query: query ?? "", fragment: fragment ?? "" });
  }
  static file(path) {
    path = path.replaceAll("\\", "/");
    let authority = "";
    if (path.startsWith("//")) {
      const end = path.indexOf("/", 2);
      authority = end < 0 ? path.slice(2) : path.slice(2, end);
      path = end < 0 ? "/" : path.slice(end);
    }
    if (!path.startsWith("/")) path = "/" + path;
    return new Uri("file", authority, path);
  }
  static parse(value) {
    const match = /^(?:([^:/?#]+):)?(?:\/\/([^/?#]*))?([^?#]*)(?:\?([^#]*))?(?:#(.*))?$/s.exec(value);
    const decode = (text) => { try { return decodeURIComponent(text ?? ""); } catch { return text; } };
    let path = decode(match[3]);
    if (match[1] === "file" && !path.startsWith("/")) path = "/" + path;
    return new Uri(match[1] ?? "file", decode(match[2]), path, decode(match[4]), decode(match[5]));
  }
  static from(parts) { return new Uri(parts.scheme, parts.authority, parts.path, parts.query, parts.fragment); }
  static joinPath(base, ...parts) { return base.with({ path: nodePath.posix.join(base.path, ...parts) }); }
  static isUri(value) { return value instanceof Uri; }
  get fsPath() {
    let path = this.authority && this.scheme === "file" ? `//${this.authority}${this.path}` : this.path;
    if (/^\/[A-Za-z]:/.test(path)) path = path[1].toLowerCase() + path.slice(2);
    return nodePath.sep === "\\" ? path.replaceAll("/", "\\") : path;
  }
  with(change) {
    const part = (name) => change[name] === null ? "" : change[name] ?? this[name];
    return new Uri(part("scheme"), part("authority"), part("path"), part("query"), part("fragment"));
  }
  toString(skipEncoding) {
    const encode = skipEncoding ? (text) => text : encodeURIComponent;
    // VS Code writes the drive in lower case.
    const path = this.path.replace(/^\/([A-Z]):/, (_, drive) => `/${drive.toLowerCase()}:`).split("/").map(encode).join("/");
    return `${this.scheme}:${this.authority || this.scheme === "file" ? "//" + this.authority : ""}${path}`
      + (this.query ? "?" + encode(this.query) : "") + (this.fragment ? "#" + encode(this.fragment) : "");
  }
  toJSON() { return { $mid: 1, fsPath: this.fsPath, external: this.toString(), path: this.path, scheme: this.scheme }; }
}
export const toUri = (value) => value instanceof Uri ? value : value instanceof URL ? Uri.file(fileURLToPath(value))
  : typeof value === "string" ? Uri.parse(value) : Uri.from(value);

export class Position {
  constructor(line, character) {
    if (line < 0 || character < 0) throw new Error("illegal argument: a position cannot be negative");
    this.line = line; this.character = character;
  }
  compareTo(other) { return this.line - other.line || this.character - other.character; }
  isBefore(other) { return this.compareTo(other) < 0; }
  isBeforeOrEqual(other) { return this.compareTo(other) <= 0; }
  isAfter(other) { return this.compareTo(other) > 0; }
  isAfterOrEqual(other) { return this.compareTo(other) >= 0; }
  isEqual(other) { return this.compareTo(other) === 0; }
  translate(line = 0, character = 0) {
    if (typeof line === "object") ({ lineDelta: line = 0, characterDelta: character = 0 } = line);
    return new Position(this.line + line, this.character + character);
  }
  with(line = this.line, character = this.character) {
    if (typeof line === "object") ({ line = this.line, character = this.character } = line);
    return new Position(line, character);
  }
}
export class Range {
  constructor(a, b, c, d) {
    let start = typeof a === "number" ? new Position(a, b) : new Position(a.line, a.character);
    let end = typeof a === "number" ? new Position(c, d) : new Position(b.line, b.character);
    if (start.isAfter(end)) [start, end] = [end, start];
    this.start = start; this.end = end;
  }
  get isEmpty() { return this.start.isEqual(this.end); }
  get isSingleLine() { return this.start.line === this.end.line; }
  contains(other) {
    return other.start ? this.contains(other.start) && this.contains(other.end)
      : this.start.isBeforeOrEqual(other) && this.end.isAfterOrEqual(other);
  }
  isEqual(other) { return this.start.isEqual(other.start) && this.end.isEqual(other.end); }
  intersection(other) {
    const start = this.start.isAfter(other.start) ? this.start : other.start;
    const end = this.end.isBefore(other.end) ? this.end : other.end;
    return start.isAfter(end) ? undefined : new Range(start, end);
  }
  union(other) {
    return new Range(this.start.isBefore(other.start) ? this.start : other.start, this.end.isAfter(other.end) ? this.end : other.end);
  }
  with(start = this.start, end = this.end) {
    if (start.start || start.end) ({ start = this.start, end = this.end } = start);
    return new Range(start, end);
  }
}
export class Selection extends Range {
  constructor(a, b, c, d) {
    super(a, b, c, d);
    this.anchor = typeof a === "number" ? new Position(a, b) : a;
    this.active = typeof a === "number" ? new Position(c, d) : b;
  }
  get isReversed() { return this.active.isBefore(this.anchor); }
}
export class Location {
  constructor(uri, range) { this.uri = uri; this.range = range instanceof Position ? new Range(range, range) : range; }
}
export class TextEdit {
  constructor(range, newText) { this.range = range; this.newText = newText; }
  static replace(range, text) { return new TextEdit(range, text); }
  static insert(position, text) { return new TextEdit(new Range(position, position), text); }
  static delete(range) { return new TextEdit(range, ""); }
  static setEndOfLine(eol) { const edit = new TextEdit(new Range(0, 0, 0, 0), ""); edit.newEol = eol; return edit; }
}
export class WorkspaceEdit {
  #changes = new Map();
  #files = [];
  #add(uri, edit) {
    const key = uri.toString();
    if (!this.#changes.has(key)) this.#changes.set(key, [uri, []]);
    this.#changes.get(key)[1].push(edit);
  }
  replace(uri, range, text) { this.#add(uri, TextEdit.replace(range, text)); }
  insert(uri, position, text) { this.#add(uri, TextEdit.insert(position, text)); }
  delete(uri, range) { this.#add(uri, TextEdit.delete(range)); }
  set(uri, edits) { this.#changes.set(uri.toString(), [uri, edits.map((edit) => Array.isArray(edit) ? edit[0] : edit)]); }
  get(uri) { return this.#changes.get(uri.toString())?.[1] ?? []; }
  has(uri) { return this.#changes.has(uri.toString()); }
  entries() { return [...this.#changes.values()]; }
  get size() { return this.#changes.size + this.#files.length; }
  createFile(uri, options) { this.#files.push({ kind: "create", uri, options }); }
  deleteFile(uri, options) { this.#files.push({ kind: "delete", uri, options }); }
  renameFile(oldUri, newUri, options) { this.#files.push({ kind: "rename", uri: oldUri, newUri, options }); }
  get fileOperations() { return this.#files; }
}

export class MarkdownString {
  constructor(value = "", supportThemeIcons = false) { this.value = value; this.supportThemeIcons = supportThemeIcons; }
  appendText(text) { this.value += text; return this; }
  appendMarkdown(text) { this.value += text; return this; }
  appendCodeblock(code, language = "") { this.value += `\n\`\`\`${language}\n${code}\n\`\`\`\n`; return this; }
}
export class SnippetString {
  #stop = 0;
  constructor(value = "") { this.value = value; }
  appendText(text) { this.value += text.replace(/[\\$}]/g, "\\$&"); return this; }
  appendTabstop(number = ++this.#stop) { this.value += `$${number}`; return this; }
  appendPlaceholder(value, number = ++this.#stop) {
    if (typeof value === "function") { const nested = new SnippetString(); value(nested); value = nested.value; }
    this.value += `\${${number}:${value}}`; return this;
  }
  appendChoice(values, number = ++this.#stop) { this.value += `\${${number}|${values.join(",")}|}`; return this; }
  appendVariable(name, value) { this.value += `\${${name}:${value}}`; return this; }
}
export class Hover { constructor(contents, range) { this.contents = Array.isArray(contents) ? contents : [contents]; this.range = range; } }
export class CompletionItem { constructor(label, kind) { this.label = label; this.kind = kind; } }
export class CompletionList { constructor(items = [], isIncomplete = false) { this.items = items; this.isIncomplete = isIncomplete; } }
export class Diagnostic { constructor(range, message, severity = 0) { this.range = range; this.message = message; this.severity = severity; } }
export class DiagnosticRelatedInformation { constructor(location, message) { this.location = location; this.message = message; } }
export class DocumentSymbol {
  constructor(name, detail, kind, range, selectionRange) { Object.assign(this, { name, detail, kind, range, selectionRange, children: [] }); }
}
export class SymbolInformation {
  constructor(name, kind, containerName, location) { Object.assign(this, { name, kind, containerName, location }); }
}
export class ThemeColor { constructor(id) { this.id = id; } }
export class ThemeIcon { constructor(id, color) { this.id = id; this.color = color; } static File = new ThemeIcon("file"); static Folder = new ThemeIcon("folder"); }
export class RelativePattern {
  constructor(base, pattern) {
    this.baseUri = base.uri ?? (typeof base === "string" ? Uri.file(base) : base);
    this.base = this.baseUri.fsPath; this.pattern = pattern;
  }
}
export class CodeLens { constructor(range, command) { this.range = range; this.command = command; } get isResolved() { return !!this.command; } }
export class CodeActionKind {
  constructor(value) { this.value = value; }
  append(part) { return new CodeActionKind(this.value ? `${this.value}.${part}` : part); }
  contains(other) { return this.value === "" || other.value === this.value || other.value.startsWith(this.value + "."); }
  intersects(other) { return this.contains(other) || other.contains(this); }
  static Empty = new CodeActionKind("");
  static QuickFix = new CodeActionKind("quickfix");
  static Refactor = new CodeActionKind("refactor");
  static RefactorExtract = new CodeActionKind("refactor.extract");
  static RefactorInline = new CodeActionKind("refactor.inline");
  static RefactorRewrite = new CodeActionKind("refactor.rewrite");
  static Source = new CodeActionKind("source");
  static SourceOrganizeImports = new CodeActionKind("source.organizeImports");
  static SourceFixAll = new CodeActionKind("source.fixAll");
}
export class CodeAction { constructor(title, kind) { this.title = title; this.kind = kind; } }
export class TreeItem {
  constructor(label, collapsibleState = 0) {
    if (label instanceof Uri) this.resourceUri = label; else this.label = label;
    this.collapsibleState = collapsibleState;
  }
}
export class FileSystemError extends Error {
  constructor(message, code = "Unknown") { super(String(message ?? code)); this.code = code; }
  static FileNotFound(uri) { return new FileSystemError(uri, "FileNotFound"); }
  static FileExists(uri) { return new FileSystemError(uri, "FileExists"); }
  static FileIsADirectory(uri) { return new FileSystemError(uri, "FileIsADirectory"); }
  static FileNotADirectory(uri) { return new FileSystemError(uri, "FileNotADirectory"); }
  static NoPermissions(uri) { return new FileSystemError(uri, "NoPermissions"); }
  static Unavailable(uri) { return new FileSystemError(uri, "Unavailable"); }
}
export class ParameterInformation { constructor(label, documentation) { this.label = label; this.documentation = documentation; } }
export class SignatureInformation { constructor(label, documentation) { this.label = label; this.documentation = documentation; this.parameters = []; } }
export class SignatureHelp { signatures = []; activeSignature = 0; activeParameter = 0; }
export class DocumentHighlight { constructor(range, kind = 0) { this.range = range; this.kind = kind; } }
export class DocumentLink { constructor(range, target) { this.range = range; this.target = target; } }
export class FoldingRange { constructor(start, end, kind) { this.start = start; this.end = end; this.kind = kind; } }
export class SelectionRange { constructor(range, parent) { this.range = range; this.parent = parent; } }
export class Color { constructor(red, green, blue, alpha) { Object.assign(this, { red, green, blue, alpha }); } }
export class ColorInformation { constructor(range, color) { this.range = range; this.color = color; } }
export class ColorPresentation { constructor(label) { this.label = label; } }
export class InlayHint { constructor(position, label, kind) { Object.assign(this, { position, label, kind }); } }
export class InlineCompletionItem { constructor(insertText, range) { this.insertText = insertText; this.range = range; } }
export class SemanticTokensLegend { constructor(tokenTypes, tokenModifiers = []) { this.tokenTypes = tokenTypes; this.tokenModifiers = tokenModifiers; } }
export class SemanticTokens { constructor(data, resultId) { this.data = data; this.resultId = resultId; } }
export class SemanticTokensBuilder { push() {} build() { return new SemanticTokens(new Uint32Array(0)); } }
export class CallHierarchyItem { constructor(kind, name, detail, uri, range, selectionRange) { Object.assign(this, { kind, name, detail, uri, range, selectionRange }); } }
export class Task { constructor(definition, scope, name, source, execution, problemMatchers) { Object.assign(this, { definition, scope, name, source, execution, problemMatchers }); } }
export class ShellExecution { constructor(commandLine, args, options) { Object.assign(this, { commandLine, args, options }); } }
export class ProcessExecution { constructor(process, args, options) { Object.assign(this, { process, args, options }); } }
export class CustomExecution { constructor(callback) { this.callback = callback; } }
export class TaskGroup {
  constructor(id) { this.id = id; }
  static Build = new TaskGroup("build"); static Test = new TaskGroup("test"); static Clean = new TaskGroup("clean"); static Rebuild = new TaskGroup("rebuild");
}
export class DebugAdapterExecutable { constructor(command, args, options) { Object.assign(this, { command, args, options }); } }
export class TabInputText { constructor(uri) { this.uri = uri; } }

const sequence = (first, ...names) => Object.freeze(Object.fromEntries(names.flatMap((name, i) => [[name, i + first], [i + first, name]])));
export const enums = {
  DiagnosticSeverity: sequence(0, "Error", "Warning", "Information", "Hint"),
  DiagnosticTag: sequence(1, "Unnecessary", "Deprecated"),
  CompletionItemKind: sequence(0, "Text", "Method", "Function", "Constructor", "Field", "Variable", "Class", "Interface", "Module", "Property",
    "Unit", "Value", "Enum", "Keyword", "Snippet", "Color", "File", "Reference", "Folder", "EnumMember", "Constant", "Struct", "Event", "Operator", "TypeParameter"),
  CompletionItemTag: sequence(1, "Deprecated"),
  CompletionTriggerKind: sequence(0, "Invoke", "TriggerCharacter", "TriggerForIncompleteCompletions"),
  SymbolKind: sequence(0, "File", "Module", "Namespace", "Package", "Class", "Method", "Property", "Field", "Constructor", "Enum", "Interface",
    "Function", "Variable", "Constant", "String", "Number", "Boolean", "Array", "Object", "Key", "Null", "EnumMember", "Struct", "Event", "Operator", "TypeParameter"),
  SymbolTag: sequence(1, "Deprecated"),
  EndOfLine: sequence(1, "LF", "CRLF"),
  ConfigurationTarget: sequence(1, "Global", "Workspace", "WorkspaceFolder"),
  StatusBarAlignment: sequence(1, "Left", "Right"),
  ViewColumn: { ...sequence(1, "One", "Two", "Three", "Four"), Active: -1, Beside: -2 },
  ProgressLocation: Object.freeze({ SourceControl: 1, Window: 10, Notification: 15 }),
  TextEditorRevealType: sequence(0, "Default", "InCenter", "InCenterIfOutsideViewport", "AtTop"),
  TextEditorCursorStyle: sequence(1, "Line", "Block", "Underline", "LineThin", "BlockOutline", "UnderlineThin"),
  TextEditorLineNumbersStyle: sequence(0, "Off", "On", "Relative", "Interval"),
  TextEditorSelectionChangeKind: sequence(1, "Keyboard", "Mouse", "Command"),
  TextDocumentSaveReason: sequence(1, "Manual", "AfterDelay", "FocusOut"),
  TextDocumentChangeReason: sequence(1, "Undo", "Redo"),
  OverviewRulerLane: Object.freeze({ Left: 1, Center: 2, Right: 4, Full: 7 }),
  DecorationRangeBehavior: sequence(0, "OpenOpen", "ClosedClosed", "OpenClosed", "ClosedOpen"),
  FileType: Object.freeze({ Unknown: 0, File: 1, Directory: 2, SymbolicLink: 64 }),
  FileChangeType: sequence(1, "Changed", "Created", "Deleted"),
  IndentAction: sequence(0, "None", "Indent", "IndentOutdent", "Outdent"),
  FoldingRangeKind: sequence(1, "Comment", "Imports", "Region"),
  DocumentHighlightKind: sequence(0, "Text", "Read", "Write"),
  CodeActionTriggerKind: sequence(1, "Invoke", "Automatic"),
  SignatureHelpTriggerKind: sequence(1, "Invoke", "TriggerCharacter", "ContentChange"),
  InlayHintKind: sequence(1, "Type", "Parameter"),
  TreeItemCollapsibleState: sequence(0, "None", "Collapsed", "Expanded"),
  ExtensionKind: sequence(1, "UI", "Workspace"),
  ExtensionMode: sequence(1, "Production", "Development", "Test"),
  ColorThemeKind: sequence(1, "Light", "Dark", "HighContrast", "HighContrastLight"),
  UIKind: sequence(1, "Desktop", "Web"),
  LogLevel: sequence(0, "Off", "Trace", "Debug", "Info", "Warning", "Error"),
  QuickPickItemKind: Object.freeze({ Separator: -1, Default: 0 }),
  LanguageStatusSeverity: sequence(0, "Information", "Warning", "Error"),
  TaskScope: sequence(1, "Global", "Workspace"),
  TaskRevealKind: sequence(1, "Always", "Silent", "Never"),
  TaskPanelKind: sequence(1, "Shared", "Dedicated", "New"),
  InputBoxValidationSeverity: sequence(1, "Info", "Warning", "Error"),
  InlineCompletionTriggerKind: sequence(0, "Invoke", "Automatic"),
  NotebookCellKind: sequence(1, "Markup", "Code"),
  CommentThreadCollapsibleState: sequence(0, "Collapsed", "Expanded"),
  DebugConfigurationProviderTriggerKind: sequence(1, "Initial", "Dynamic"),
};

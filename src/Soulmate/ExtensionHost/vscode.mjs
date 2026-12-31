// The part of the vscode module that Soulmate supports. What is missing is reported in the Output pane, not hidden.
import fs from "node:fs/promises";
import nodePath from "node:path";
import { notify, request } from "./rpc.mjs";
import * as types from "./types.mjs";

const { Uri, Position, Range, Selection, Disposable, EventEmitter, CancellationTokenSource, toUri } = types;
const { DiagnosticSeverity, EndOfLine, FileType } = types.enums;

export const state = { folders: [], workspaceName: undefined, workspaceFile: undefined, settings: {}, extensions: new Map(), dark: false, appRoot: "", language: "en" };
export const commandHandlers = new Map();
export const documents = new Map();
export const providers = new Map();
const treeProviders = new Map();
const events = {};
const event = (name) => (events[name] ??= new EventEmitter()).event;
export const fire = (name, value) => (events[name] ??= new EventEmitter()).fire(value);
const reported = new Set();
const unsupported = (name) => {
  if (reported.has(name)) return;
  reported.add(name);
  notify("log", { level: "warning", message: `An extension uses vscode.${name}, which Soulmate does not support yet.` });
};
const nothing = (name) => () => { unsupported(name); return new Disposable(() => {}); };

// --- Documents ---------------------------------------------------------------------------------

export class TextDocument {
  #lines;
  constructor(uri, languageId, version, text) {
    this.uri = uri; this.languageId = languageId; this.isDirty = false; this.isClosed = false; this.encoding = "utf8";
    this.update(version, text);
  }
  update(version, text) {
    this.version = version;
    this.#lines = text.split(/\r\n|\r|\n/);
    this.text = text;
    this.eol = text.includes("\r\n") ? EndOfLine.CRLF : EndOfLine.LF;
    this.starts = [0];
    const ends = /\r\n|\r|\n/g;
    while (ends.exec(text)) this.starts.push(ends.lastIndex);
  }
  get fileName() { return this.uri.scheme === "file" ? this.uri.fsPath : this.uri.path; }
  get isUntitled() { return this.uri.scheme === "untitled"; }
  get lineCount() { return this.#lines.length; }
  save() { return request("saveDocument", { uri: this.uri.toString() }); }
  getText(range) {
    return range ? this.text.slice(this.offsetAt(range.start), this.offsetAt(range.end)) : this.text;
  }
  lineAt(line) {
    const lineNumber = typeof line === "number" ? line : line.line;
    const text = this.#lines[lineNumber];
    if (text === undefined) throw new Error("Illegal value for `line`");
    const last = lineNumber + 1 >= this.#lines.length;
    const first = text.search(/\S/);
    return {
      lineNumber, text, range: new Range(lineNumber, 0, lineNumber, text.length),
      rangeIncludingLineBreak: last ? new Range(lineNumber, 0, lineNumber, text.length) : new Range(lineNumber, 0, lineNumber + 1, 0),
      firstNonWhitespaceCharacterIndex: first < 0 ? text.length : first, isEmptyOrWhitespace: first < 0,
    };
  }
  offsetAt(position) {
    const { line, character } = this.validatePosition(position);
    return this.starts[line] + character;
  }
  positionAt(offset) {
    offset = Math.max(0, Math.min(offset, this.text.length));
    let low = 0, high = this.starts.length - 1;
    while (low < high) { const middle = (low + high + 1) >> 1; if (this.starts[middle] <= offset) low = middle; else high = middle - 1; }
    return new Position(low, Math.min(offset - this.starts[low], this.#lines[low].length));
  }
  validatePosition(position) {
    const line = Math.max(0, Math.min(position.line, this.#lines.length - 1));
    if (line !== position.line) return position.line < 0 ? new Position(0, 0) : new Position(line, this.#lines[line].length);
    return new Position(line, Math.max(0, Math.min(position.character, this.#lines[line].length)));
  }
  validateRange(range) { return new Range(this.validatePosition(range.start), this.validatePosition(range.end)); }
  getWordRangeAtPosition(position, regex = /(-?\d*\.\d\w*)|([^`~!@#%^&*()\-=+[{\]}\\|;:'",.<>/?\s]+)/g) {
    const text = this.#lines[position.line] ?? "";
    const search = new RegExp(regex.source, regex.flags.includes("g") ? regex.flags : regex.flags + "g");
    for (let match; (match = search.exec(text));) {
      if (!match[0].length) { search.lastIndex++; continue; }
      if (match.index <= position.character && match.index + match[0].length >= position.character)
        return new Range(position.line, match.index, position.line, match.index + match[0].length);
    }
    return undefined;
  }
}

const plainRange = (range) => ({ start: { line: range.start.line, character: range.start.character }, end: { line: range.end.line, character: range.end.character } });
const plainEdit = (edit) => ({ range: plainRange(edit.range), newText: edit.newText ?? "" });
export const toRange = (range) => new Range(range.start.line, range.start.character, range.end.line, range.end.character);

class TextEditor {
  constructor(document) { this.document = document; this._selections = [new Selection(0, 0, 0, 0)]; this.options = { tabSize: 4, insertSpaces: true }; this.viewColumn = 1; this.visibleRanges = []; }
  get selections() { return this._selections; }
  set selections(value) {
    this._selections = value;
    notify("setSelection", { uri: this.document.uri.toString(), selections: value.map((item) => ({ anchor: item.anchor, active: item.active })) });
  }
  get selection() { return this._selections[0]; }
  set selection(value) { this.selections = [value]; }
  async edit(callback) {
    const edits = [];
    callback({
      replace: (where, text) => edits.push({ range: where.start ? where : new Range(where, where), newText: text }),
      insert: (position, text) => edits.push({ range: new Range(position, position), newText: text }),
      delete: (range) => edits.push({ range, newText: "" }), setEndOfLine: () => {},
    });
    return !edits.length || await request("applyEdit", { changes: { [this.document.uri.toString()]: edits.map(plainEdit) } });
  }
  insertSnippet(snippet, where) {
    const range = where === undefined ? this.selection : Array.isArray(where) ? where[0] : where;
    return request("insertSnippet", { uri: this.document.uri.toString(), snippet: snippet.value, range: plainRange(range.start ? range : new Range(range, range)) });
  }
  setDecorations() {}
  revealRange(range) { notify("reveal", { uri: this.document.uri.toString(), range: plainRange(range) }); }
  show() {} hide() {}
}
let activeEditor;
export function setActiveEditor(uri, selections, options) {
  const document = uri && documents.get(uri);
  const changed = activeEditor?.document !== document;
  if (changed) activeEditor = document ? new TextEditor(document) : undefined;
  if (activeEditor) {
    if (selections) activeEditor._selections = selections.map((item) => new Selection(item.anchor.line, item.anchor.character, item.active.line, item.active.character));
    if (options) activeEditor.options = options;
  }
  if (changed) { fire("activeEditor", activeEditor); fire("visibleEditors", activeEditor ? [activeEditor] : []); }
  else if (activeEditor && selections) fire("selection", { textEditor: activeEditor, selections: activeEditor.selections });
}

export function openDocument({ uri, languageId, text, version = 1 }) {
  let document = documents.get(uri);
  if (!document) {
    document = new TextDocument(Uri.parse(uri), languageId, version, text);
    documents.set(uri, document);
    fire("open", document);
  }
  return document;
}
export function changeDocument({ uri, text, dirty }) {
  const document = documents.get(uri);
  if (!document) return;
  const end = document.positionAt(document.text.length), length = document.text.length;
  document.isDirty = dirty ?? true;
  if (document.text === text) return;
  document.update(document.version + 1, text);
  fire("change", { document, contentChanges: [{ range: new Range(new Position(0, 0), end), rangeOffset: 0, rangeLength: length, text }], reason: undefined });
}
export function closeDocument({ uri }) {
  const document = documents.get(uri);
  if (!document) return;
  documents.delete(uri);
  document.isClosed = true;
  fire("close", document);
}

// --- Selectors ---------------------------------------------------------------------------------

function globToRegex(glob) {
  let result = "", braces = 0;
  for (let i = 0; i < glob.length; i++) {
    const c = glob[i];
    if (c === "*" && glob[i + 1] === "*") { i++; if (glob[i + 1] === "/") { i++; result += "(?:[^/]+/)*"; } else result += ".*"; }
    else if (c === "*") result += "[^/]*";
    else if (c === "?") result += "[^/]";
    else if (c === "{") { braces++; result += "(?:"; }
    else if (c === "}" && braces) { braces--; result += ")"; }
    else if (c === "," && braces) result += "|";
    else result += c.replace(/[.+^$()|[\]\\{}]/g, "\\$&");
  }
  return new RegExp(`^${result}$`, "i");
}
const unix = (path) => path.replaceAll("\\", "/");
function matchesGlob(pattern, uri) {
  if (typeof pattern === "object") {
    const base = unix(pattern.base).toLowerCase(), path = unix(uri.fsPath);
    return path.toLowerCase().startsWith(base) && globToRegex(pattern.pattern).test(path.slice(base.length).replace(/^\//, ""));
  }
  const path = unix(uri.fsPath);
  return globToRegex(unix(pattern)).test(path) || globToRegex("**/" + unix(pattern).replace(/^\//, "")).test(path);
}
export function score(selector, document) {
  if (Array.isArray(selector)) return Math.max(0, ...selector.map((item) => score(item, document)));
  if (typeof selector === "string") return selector === "*" ? 5 : selector === document.languageId ? 10 : 0;
  if (!selector) return 0;
  let result = 0;
  if (selector.scheme) { if (selector.scheme === document.uri.scheme) result = 10; else if (selector.scheme !== "*") return 0; else result = 5; }
  if (selector.language) { if (selector.language === document.languageId) result = 10; else if (selector.language !== "*") return 0; else result = Math.max(result, 5); }
  if (selector.pattern) { if (matchesGlob(selector.pattern, document.uri)) result = 10; else return 0; }
  return result;
}

let lastProvider = 0;
let lastTreeProvider = 0;
function register(kind) {
  return (selector, provider, ...rest) => {
    const id = ++lastProvider;
    providers.set(id, { kind, selector, provider });
    // Functions and classes cannot go to the application, which only needs to know the languages.
    const languages = [selector].flat().map((item) => typeof item === "string" ? { language: item }
      : { language: item?.language, scheme: item?.scheme, pattern: typeof item?.pattern === "string" ? item.pattern : item?.pattern?.pattern && "**/" + item.pattern.pattern });
    notify("registerProvider", { id, kind, selector: languages, triggers: kind === "completion" ? rest.filter((item) => typeof item === "string") : [] });
    return new Disposable(() => { providers.delete(id); notify("unregisterProvider", { id }); });
  };
}

function registerTreeDataProvider(viewId, provider) {
  const id = ++lastTreeProvider;
  const state = { provider, elements: new Map(), nextElement: 0, visible: false, selection: [] };
  treeProviders.set(id, state);
  const changed = provider.onDidChangeTreeData?.(() => notify("refreshTreeView", { id }));
  notify("registerTreeView", { id, viewId });
  return new Disposable(() => {
    changed?.dispose();
    treeProviders.delete(id);
    notify("unregisterTreeView", { id, viewId });
  });
}

export async function getTreeChildren({ id, element }) {
  const state = treeProviders.get(id);
  if (!state) return [];
  if (element == null) state.elements.clear();
  const parent = element == null ? undefined : state.elements.get(element);
  const children = await state.provider.getChildren(parent);
  return (children ?? []).map((value) => {
    const item = state.provider.getTreeItem ? state.provider.getTreeItem(value) : value;
    const handle = String(++state.nextElement);
    state.elements.set(handle, value);
    const label = item.label;
    const command = item.command;
    const arguments_ = command?.arguments?.map((argument) => {
      for (const [key, element] of state.elements)
        if (element === argument) return { $treeItem: { id, handle: key } };
      return argument;
    });
    return {
      handle, label: typeof label === "string" ? label : label?.label ?? String(value),
      tooltip: typeof item.tooltip === "string" ? item.tooltip : item.tooltip?.value,
      contextValue: item.contextValue,
      collapsible: item.collapsibleState === 1 || item.collapsibleState === 2,
      command: command?.command,
      arguments: arguments_,
    };
  });
}
export function resolveTreeItem({ id, handle }) {
  return treeProviders.get(id)?.elements.get(handle);
}
export function setTreeViewVisibility({ id, visible }) {
  const state = treeProviders.get(id);
  if (!state || state.visible === visible) return;
  state.visible = visible;
  state.visibility?.fire(visible);
}
export function setTreeViewSelection({ id, handle }) {
  const state = treeProviders.get(id);
  if (!state?.selectionEmitter) return;
  const item = handle == null ? undefined : state.elements.get(handle);
  state.selection = item === undefined ? [] : [item];
  state.selectionEmitter.fire({ selection: state.selection });
}

// --- Answers to the application, in the types of the language server protocol -------------------

const markdown = (content) => typeof content === "string" ? content : content?.value ?? "";
const locations = (result) => [result ?? []].flat().map((item) => {
  const range = item.targetSelectionRange ?? item.targetRange ?? item.range;
  return { uri: (item.targetUri ?? item.uri).toString(), range: plainRange(range) };
});
const symbols = (list) => (list ?? []).map((item) => ({
  name: item.name, detail: item.detail ?? item.containerName ?? "", kind: item.kind + 1,
  range: plainRange(item.range ?? item.location.range), selectionRange: plainRange(item.selectionRange ?? item.location?.range ?? item.range),
  children: symbols(item.children),
}));
export const plainWorkspaceEdit = (edit) => ({ changes: Object.fromEntries((edit?.entries() ?? []).map(([uri, edits]) => [uri.toString(), edits.map(plainEdit)])) });

function completion(item, document, position) {
  const label = typeof item.label === "string" ? item.label : item.label.label;
  const insert = item.textEdit?.newText ?? item.insertText ?? label;
  const range = item.textEdit?.range ?? item.range?.replacing ?? item.range?.inserting ?? item.range ?? document.getWordRangeAtPosition(position)?.with({ end: position });
  return {
    label, kind: (item.kind ?? 0) + 1, detail: item.detail, sortText: item.sortText, filterText: item.filterText,
    insertText: typeof insert === "string" ? insert : insert.value, insertTextFormat: typeof insert === "string" ? 1 : 2,
    textEdit: range ? { range: plainRange(range), newText: typeof insert === "string" ? insert : insert.value } : undefined,
  };
}

/** Asks the providers of a kind for a document. */
export async function provide({ kind, uri, position, trigger, newName, options }, token) {
  const document = documents.get(uri);
  if (!document) return null;
  const matching = [...providers.values()].filter((entry) => entry.kind === kind).map((entry) => ({ ...entry, score: score(entry.selector, document) }))
    .filter((entry) => entry.score > 0).sort((a, b) => b.score - a.score).map((entry) => entry.provider);
  const at = position && document.validatePosition(position);
  const all = async (call) => {
    const results = await Promise.allSettled(matching.map(async (provider) => await call(provider)));
    results.filter((item) => item.status === "rejected").forEach((item) => console.error(item.reason));
    return results.filter((item) => item.status === "fulfilled" && item.value != null).map((item) => item.value);
  };
  switch (kind) {
    case "completion": {
      const context = trigger ? { triggerKind: 1, triggerCharacter: trigger } : { triggerKind: 0, triggerCharacter: undefined };
      const lists = await all((provider) => provider.provideCompletionItems(document, at, token, context));
      return lists.flatMap((list) => Array.isArray(list) ? list : list.items ?? []).slice(0, 2000).map((item) => completion(item, document, at));
    }
    case "hover": {
      const hovers = await all((provider) => provider.provideHover(document, at, token));
      const text = hovers.flatMap((hover) => [hover.contents].flat().map(markdown)).filter(Boolean).join("\n\n");
      return text ? { contents: { kind: "markdown", value: text } } : null;
    }
    case "definition": return (await all((provider) => provider.provideDefinition(document, at, token))).flatMap(locations);
    case "references": return (await all((provider) => provider.provideReferences(document, at, { includeDeclaration: true }, token))).flatMap(locations);
    case "symbols": return (await all((provider) => provider.provideDocumentSymbols(document, token))).flatMap(symbols);
    case "rename": {
      for (const provider of matching) {
        const edit = await provider.provideRenameEdits(document, at, newName, token);
        if (edit) return plainWorkspaceEdit(edit);
      }
      return null;
    }
    case "formatting": {
      const full = new Range(new Position(0, 0), document.positionAt(document.text.length));
      for (const provider of matching) {
        const edits = provider.provideDocumentFormattingEdits
          ? await provider.provideDocumentFormattingEdits(document, options, token)
          : await provider.provideDocumentRangeFormattingEdits(document, full, options, token);
        if (edits?.length) return edits.map(plainEdit);
      }
      return [];
    }
  }
  return null;
}

// --- Settings ----------------------------------------------------------------------------------

function nested(names) {
  const root = {};
  for (const [name, value] of names) {
    const parts = name.split(".");
    let target = root;
    for (const part of parts.slice(0, -1)) {
      if (typeof target[part] !== "object" || target[part] === null) target[part] = {};
      target = target[part];
    }
    const last = parts.at(-1);
    target[last] = value && typeof value === "object" && !Array.isArray(value) && typeof target[last] === "object" ? { ...target[last], ...value } : structuredClone(value);
  }
  return root;
}
function lookup(name, languageId) {
  const own = languageId && state.settings[`[${languageId}]`];
  if (own && name in own) return own[name];
  if (name in state.settings) return structuredClone(state.settings[name]);
  const children = Object.entries(state.settings).filter(([key]) => key.startsWith(name + "."));
  if (children.length) return nested(children.map(([key, value]) => [key.slice(name.length + 1), value]));
  // "a.b.c" can be a part of the object "a.b".
  const dot = name.lastIndexOf(".");
  const parent = dot > 0 ? lookup(name.slice(0, dot), languageId) : undefined;
  return parent && typeof parent === "object" ? parent[name.slice(dot + 1)] : undefined;
}
function getConfiguration(section, scope) {
  const languageId = scope?.languageId;
  const full = (name) => section ? (name ? `${section}.${name}` : section) : name;
  const methods = {
    get: (name, fallback) => lookup(full(name), languageId) ?? fallback,
    has: (name) => lookup(full(name), languageId) !== undefined,
    inspect: (name) => {
      const value = lookup(full(name), languageId), defaultValue = state.defaults[full(name)];
      return { key: full(name), defaultValue, globalValue: JSON.stringify(value) === JSON.stringify(defaultValue) ? undefined : value };
    },
    update: (name, value, target) => request("updateSetting", { name: full(name), value: value ?? null, target: target === true ? 1 : target === false || target == null ? 2 : target }),
  };
  const values = section ? lookup(section, languageId) : nested(Object.entries(state.settings).filter(([key]) => !key.startsWith("[")));
  return Object.freeze(Object.assign(values && typeof values === "object" && !Array.isArray(values) ? values : {}, methods));
}
export function setSettings(settings) {
  const previous = state.settings;
  state.settings = settings;
  const changed = [...new Set([...Object.keys(previous), ...Object.keys(settings)])].filter((key) => JSON.stringify(previous[key]) !== JSON.stringify(settings[key]));
  if (changed.length) fire("configuration", {
    affectsConfiguration: (section) => changed.some((key) => key === section || key.startsWith(section + ".") || section.startsWith(key + ".") || key.startsWith("[")),
  });
}

// --- Commands ----------------------------------------------------------------------------------

const commands = {
  registerCommand(id, callback, thisArg) {
    if (commandHandlers.has(id)) throw new Error(`command '${id}' already exists`);
    commandHandlers.set(id, callback.bind(thisArg));
    notify("registerCommand", { id });
    return new Disposable(() => { commandHandlers.delete(id); notify("unregisterCommand", { id }); });
  },
  registerTextEditorCommand(id, callback, thisArg) {
    return commands.registerCommand(id, (...args) => {
      if (!activeEditor) return;
      const edits = [];
      const builder = {
        replace: (where, text) => edits.push({ range: where.start ? where : new Range(where, where), newText: text }),
        insert: (position, text) => edits.push({ range: new Range(position, position), newText: text }), delete: (range) => edits.push({ range, newText: "" }),
      };
      const uri = activeEditor.document.uri.toString();
      const result = callback.call(thisArg, activeEditor, builder, ...args);
      return edits.length ? request("applyEdit", { changes: { [uri]: edits.map(plainEdit) } }) : result;
    });
  },
  async executeCommand(id, ...args) {
    if (id === "setContext") { notify("setContext", { key: args[0], value: args[1] ?? null }); return; }
    if (commandHandlers.has(id)) return await commandHandlers.get(id)(...args);
    return await request("executeCommand", { id, args: args.map((item) => item instanceof Uri ? item.toString() : item) });
  },
  getCommands: async (filterInternal) => [...await request("getCommands", {}), ...commandHandlers.keys()].filter((id) => !filterInternal || !id.startsWith("_")),
};

// --- Window ------------------------------------------------------------------------------------

const message = (level) => async (text, ...items) => {
  const options = items.length && typeof items[0] === "object" && !("title" in items[0]) ? items.shift() : {};
  items = items.flat();
  const index = await request("showMessage", { level, message: String(text), detail: options?.detail, modal: !!options?.modal, items: items.map((item) => item.title ?? item) });
  return index == null || index < 0 ? undefined : items[index];
};
let lastItem = 0;
function createStatusBarItem(...args) {
  if (typeof args[0] === "string") args.shift();
  const id = ++lastItem;
  const values = { text: "", tooltip: undefined, command: undefined, color: undefined, name: undefined, visible: false };
  let scheduled = false;
  const update = () => {
    if (scheduled) return;
    scheduled = true;
    queueMicrotask(() => {
      scheduled = false;
      notify("statusBarItem", {
        id, text: values.text, tooltip: markdown(values.tooltip), visible: values.visible, right: args[0] === 2, priority: args[1] ?? 0,
        command: typeof values.command === "string" ? values.command : values.command?.command, arguments: values.command?.arguments ?? [],
      });
    });
  };
  const item = { id: String(id), alignment: args[0] ?? 1, priority: args[1], show() { values.visible = true; update(); }, hide() { values.visible = false; update(); }, dispose() { values.visible = false; update(); } };
  for (const name of ["text", "tooltip", "command", "color", "name", "backgroundColor", "accessibilityInformation"])
    Object.defineProperty(item, name, { get: () => values[name], set: (value) => { values[name] = value; update(); } });
  return item;
}
function createOutputChannel(name, options) {
  const write = (text) => notify("output", { channel: name, text });
  const log = (level) => (text, ...rest) => write(`${new Date().toISOString().slice(11, 23)} [${level}] ${[text, ...rest].map((item) => item instanceof Error ? item.stack : typeof item === "string" ? item : JSON.stringify(item)).join(" ")}\n`);
  const channel = {
    name, append: write, appendLine: (text) => write(text + "\n"), clear: () => notify("output", { channel: name, clear: true }),
    replace: (text) => { channel.clear(); write(text); }, show: () => notify("output", { channel: name, show: true }), hide: () => {}, dispose: () => {},
  };
  if (options && typeof options === "object" && options.log)
    Object.assign(channel, { logLevel: 3, onDidChangeLogLevel: event("logLevel"), trace: () => {}, debug: () => {}, info: log("info"), warn: log("warning"), error: log("error") });
  return channel;
}
async function pick(items, options = {}) {
  items = await items;
  const index = await request("showQuickPick", {
    items: items.map((item) => typeof item === "string" ? { label: item } : { label: item.label, description: item.description, detail: item.detail, separator: item.kind === -1, picked: !!item.picked }),
    placeholder: options.placeHolder ?? options.title, many: !!options.canPickMany,
  });
  if (index == null) return undefined;
  return Array.isArray(index) ? index.map((i) => items[i]) : items[index];
}
/** The object of createQuickPick and createInputBox, on top of the simple dialogs. */
function createInput(kind) {
  const emitters = Object.fromEntries(["accept", "hide", "value", "active", "selected", "button"].map((name) => [name, new EventEmitter()]));
  const input = {
    items: [], value: "", placeholder: undefined, title: undefined, prompt: undefined, password: false, busy: false, enabled: true, buttons: [], selectedItems: [], activeItems: [],
    onDidAccept: emitters.accept.event, onDidHide: emitters.hide.event, onDidChangeValue: emitters.value.event, onDidChangeActive: emitters.active.event,
    onDidChangeSelection: emitters.selected.event, onDidTriggerButton: emitters.button.event, onDidTriggerItemButton: emitters.button.event,
    async show() {
      const result = kind === "pick" ? await pick(input.items, { placeHolder: input.placeholder ?? input.title, canPickMany: input.canSelectMany })
        : await window.showInputBox({ prompt: input.prompt ?? input.title, value: input.value, placeHolder: input.placeholder, password: input.password });
      if (result !== undefined) {
        if (kind === "pick") { input.selectedItems = input.activeItems = [result].flat(); emitters.active.fire(input.activeItems); emitters.selected.fire(input.selectedItems); }
        else { input.value = result; emitters.value.fire(result); }
        emitters.accept.fire();
      }
      emitters.hide.fire();
    },
    hide() {}, dispose() {},
  };
  return input;
}
const window = {
  get activeTextEditor() { return activeEditor; },
  get visibleTextEditors() { return activeEditor ? [activeEditor] : []; },
  get activeColorTheme() { return { kind: state.dark ? 2 : 1 }; },
  state: { focused: true, active: true }, terminals: [], activeTerminal: undefined, activeNotebookEditor: undefined, visibleNotebookEditors: [],
  tabGroups: { all: [], activeTabGroup: { tabs: [], isActive: true, viewColumn: 1, activeTab: undefined }, onDidChangeTabs: event("tabs"), onDidChangeTabGroups: event("tabGroups"), close: async () => false },
  onDidChangeActiveTextEditor: event("activeEditor"), onDidChangeVisibleTextEditors: event("visibleEditors"), onDidChangeTextEditorSelection: event("selection"),
  onDidChangeTextEditorOptions: event("editorOptions"), onDidChangeTextEditorVisibleRanges: event("visibleRanges"), onDidChangeTextEditorViewColumn: event("viewColumn"),
  onDidChangeWindowState: event("windowState"), onDidChangeActiveColorTheme: event("colorTheme"), onDidOpenTerminal: event("openTerminal"), onDidCloseTerminal: event("closeTerminal"),
  onDidChangeActiveTerminal: event("activeTerminal"), onDidChangeTerminalState: event("terminalState"), onDidChangeActiveNotebookEditor: event("activeNotebook"), onDidChangeVisibleNotebookEditors: event("visibleNotebooks"),
  showInformationMessage: message("information"), showWarningMessage: message("warning"), showErrorMessage: message("error"),
  showQuickPick: pick,
  async showInputBox(options = {}) {
    let value = options.value;
    while (true) {
      const result = await request("showInputBox", { prompt: options.prompt ?? options.title, value, placeholder: options.placeHolder, password: !!options.password });
      if (result == null) return undefined;
      const problem = await options.validateInput?.(result);
      if (!problem) return result;
      await message("warning")(typeof problem === "string" ? problem : problem.message);
      value = result;
    }
  },
  createQuickPick: () => createInput("pick"), createInputBox: () => createInput("input"),
  async showOpenDialog(options = {}) {
    const paths = await request("showOpenDialog", { folders: !!options.canSelectFolders, many: !!options.canSelectMany, title: options.title, filters: options.filters ?? {}, directory: options.defaultUri?.fsPath });
    return paths?.map((path) => Uri.file(path));
  },
  async showSaveDialog(options = {}) {
    const path = await request("showSaveDialog", { title: options.title, filters: options.filters ?? {}, path: options.defaultUri?.fsPath });
    return path ? Uri.file(path) : undefined;
  },
  showWorkspaceFolderPick: async () => (await pick(state.folders.map((folder) => ({ label: folder.name, folder }))))?.folder,
  createStatusBarItem, createOutputChannel,
  setStatusBarMessage(text, hide) {
    notify("statusMessage", { text });
    const clear = () => notify("statusMessage", { text: "" });
    if (typeof hide === "number") setTimeout(clear, hide); else hide?.then?.(clear, clear);
    return new Disposable(clear);
  },
  async withProgress(options, task) {
    const source = new CancellationTokenSource();
    const show = (text) => notify("statusMessage", { text });
    show(options.title ?? "");
    try { return await task({ report: ({ message: text }) => text && show([options.title, text].filter(Boolean).join(": ")) }, source.token); } finally { show(""); }
  },
  withScmProgress: (task) => task({ report() {} }),
  async showTextDocument(target, options) {
    const uri = target instanceof TextDocument ? target.uri : target;
    const selection = options?.selection;
    const shown = await request("showDocument", { uri: uri.toString(), selection: selection && plainRange(selection) });
    openDocument(shown);
    setActiveEditor(shown.uri, selection && [{ anchor: selection.start, active: selection.end }]);
    return activeEditor;
  },
  createTextEditorDecorationType: () => ({ key: `decoration${++lastItem}`, dispose() {} }),
  createTreeView(id, options) {
    const registration = registerTreeDataProvider(id, options.treeDataProvider);
    const tree = treeProviders.get(lastTreeProvider);
    tree.visibility = new EventEmitter();
    tree.selectionEmitter = new EventEmitter();
    return {
      get visible() { return tree.visible; }, get selection() { return tree.selection; },
      reveal: async () => {}, onDidChangeSelection: tree.selectionEmitter.event, onDidChangeVisibility: tree.visibility.event,
      onDidExpandElement: event("tree"), onDidCollapseElement: event("tree"), onDidChangeCheckboxState: event("tree"),
      dispose: () => registration.dispose(),
    };
  },
  registerTreeDataProvider,
  registerWebviewViewProvider: nothing("window.registerWebviewViewProvider"),
  registerWebviewPanelSerializer: nothing("window.registerWebviewPanelSerializer"), registerCustomEditorProvider: nothing("window.registerCustomEditorProvider"),
  registerUriHandler: nothing("window.registerUriHandler"), registerFileDecorationProvider: nothing("window.registerFileDecorationProvider"),
  registerTerminalLinkProvider: nothing("window.registerTerminalLinkProvider"), registerTerminalProfileProvider: nothing("window.registerTerminalProfileProvider"),
  createWebviewPanel() { throw new Error("Soulmate does not support webviews, because it has no HTML user interface."); },
  createTerminal() { throw new Error("Soulmate has no integrated terminal yet."); },
};

// --- Workspace ---------------------------------------------------------------------------------

const wrap = (uri) => (error) => {
  const code = { ENOENT: "FileNotFound", EEXIST: "FileExists", EISDIR: "FileIsADirectory", ENOTDIR: "FileNotADirectory", EACCES: "NoPermissions", EPERM: "NoPermissions" }[error.code];
  throw code ? types.FileSystemError[code](uri.toString()) : error;
};
const fileSystem = {
  readFile: (uri) => fs.readFile(uri.fsPath).then((data) => new Uint8Array(data), wrap(uri)),
  writeFile: (uri, content) => fs.mkdir(nodePath.dirname(uri.fsPath), { recursive: true }).then(() => fs.writeFile(uri.fsPath, content)).catch(wrap(uri)),
  stat: (uri) => fs.stat(uri.fsPath).then((info) => ({ type: info.isDirectory() ? FileType.Directory : FileType.File, ctime: info.ctimeMs, mtime: info.mtimeMs, size: info.size }), wrap(uri)),
  readDirectory: (uri) => fs.readdir(uri.fsPath, { withFileTypes: true }).then((items) => items.map((item) => [item.name, item.isDirectory() ? FileType.Directory : FileType.File]), wrap(uri)),
  createDirectory: (uri) => fs.mkdir(uri.fsPath, { recursive: true }).then(() => {}, wrap(uri)),
  delete: (uri, options) => fs.rm(uri.fsPath, { recursive: !!options?.recursive }).catch(wrap(uri)),
  rename: async (from, to, options) => {
    if (!options?.overwrite && await fs.stat(to.fsPath).then(() => true, () => false)) throw types.FileSystemError.FileExists(to.toString());
    await fs.rename(from.fsPath, to.fsPath).catch(wrap(from));
  },
  copy: (from, to, options) => fs.cp(from.fsPath, to.fsPath, { recursive: true, force: !!options?.overwrite, errorOnExist: !options?.overwrite }).catch(wrap(from)),
  isWritableFileSystem: (scheme) => scheme === "file" ? true : undefined,
};
const inside = (folder, path) => {
  const base = unix(folder).toLowerCase(), full = unix(path).toLowerCase();
  return full === base || full.startsWith(base.endsWith("/") ? base : base + "/");
};
const workspace = {
  get workspaceFolders() { return state.folders.length ? state.folders : undefined; },
  get rootPath() { return state.folders[0]?.uri.fsPath; },
  get name() { return state.workspaceName; },
  get workspaceFile() { return state.workspaceFile && Uri.file(state.workspaceFile); },
  get textDocuments() { return [...documents.values()]; },
  notebookDocuments: [], isTrusted: true, fs: fileSystem, getConfiguration,
  onDidOpenTextDocument: event("open"), onDidChangeTextDocument: event("change"), onDidCloseTextDocument: event("close"), onDidSaveTextDocument: event("save"),
  onWillSaveTextDocument: event("willSave"), onDidChangeConfiguration: event("configuration"), onDidChangeWorkspaceFolders: event("folders"),
  onDidCreateFiles: event("createFiles"), onDidDeleteFiles: event("deleteFiles"), onDidRenameFiles: event("renameFiles"), onWillCreateFiles: event("willCreateFiles"),
  onWillDeleteFiles: event("willDeleteFiles"), onWillRenameFiles: event("willRenameFiles"), onDidGrantWorkspaceTrust: event("trust"),
  onDidOpenNotebookDocument: event("openNotebook"), onDidCloseNotebookDocument: event("closeNotebook"), onDidChangeNotebookDocument: event("changeNotebook"), onDidSaveNotebookDocument: event("saveNotebook"),
  getWorkspaceFolder: (uri) => state.folders.filter((folder) => inside(folder.uri.fsPath, uri.fsPath)).sort((a, b) => b.uri.path.length - a.uri.path.length)[0],
  asRelativePath(target, includeFolder = state.folders.length > 1) {
    const path = typeof target === "string" ? target : target.fsPath;
    const folder = state.folders.find((item) => inside(item.uri.fsPath, path));
    if (!folder) return unix(path);
    const relative = unix(nodePath.relative(folder.uri.fsPath, path));
    return includeFolder ? `${folder.name}/${relative}` : relative;
  },
  async openTextDocument(target) {
    if (target === undefined || (typeof target === "object" && !(target instanceof Uri)))
      return openDocument(await request("newDocument", { languageId: target?.language ?? "plaintext", text: target?.content ?? "" }));
    const uri = typeof target === "string" ? Uri.file(target) : target;
    return documents.get(uri.toString()) ?? openDocument(await request("readDocument", { uri: uri.toString() }));
  },
  async applyEdit(edit) {
    for (const { kind, uri, newUri, options } of edit.fileOperations) {
      if (kind === "create") { if (options?.overwrite || !await fs.stat(uri.fsPath).then(() => true, () => false)) await fileSystem.writeFile(uri, options?.contents ?? new Uint8Array(0)); }
      else if (kind === "delete") await fileSystem.delete(uri, options);
      else await fileSystem.rename(uri, newUri, options);
    }
    return edit.entries().length === 0 || await request("applyEdit", plainWorkspaceEdit(edit));
  },
  findFiles: async (include, exclude, maximum) => {
    const plain = (pattern) => pattern == null ? pattern : typeof pattern === "string" ? { pattern } : { pattern: pattern.pattern, base: pattern.base };
    return (await request("findFiles", { include: plain(include), exclude: plain(exclude), maximum })).map((path) => Uri.file(path));
  },
  saveAll: () => request("saveAll", {}),
  updateWorkspaceFolders: () => { unsupported("workspace.updateWorkspaceFolders"); return false; },
  createFileSystemWatcher(pattern, ignoreCreate, ignoreChange, ignoreDelete) {
    const [created, changed, deleted] = [new EventEmitter(), new EventEmitter(), new EventEmitter()];
    const subscription = event("files")(({ uri, type }) => {
      if (!matchesGlob(pattern, uri)) return;
      if (type === "created" && !ignoreCreate) created.fire(uri);
      if (type === "changed" && !ignoreChange) changed.fire(uri);
      if (type === "deleted" && !ignoreDelete) deleted.fire(uri);
    });
    return { onDidCreate: created.event, onDidChange: changed.event, onDidDelete: deleted.event, dispose: () => subscription.dispose() };
  },
  registerTextDocumentContentProvider: nothing("workspace.registerTextDocumentContentProvider"), registerFileSystemProvider: nothing("workspace.registerFileSystemProvider"),
  registerTaskProvider: nothing("workspace.registerTaskProvider"), registerNotebookSerializer: nothing("workspace.registerNotebookSerializer"),
};

// --- Languages ---------------------------------------------------------------------------------

function createDiagnosticCollection(name = `diagnostics${++lastItem}`) {
  const values = new Map();
  const send = (uri) => {
    notify("diagnostics", {
      owner: name, uri: uri.toString(), items: (values.get(uri.toString())?.[1] ?? []).map((item) => ({
        range: plainRange(item.range), severity: (item.severity ?? DiagnosticSeverity.Error) + 1, message: item.message, source: item.source ?? name,
        code: item.code == null ? undefined : String(typeof item.code === "object" ? item.code.value : item.code),
      })),
    });
    fire("diagnostics", { uris: [uri] });
  };
  const collection = {
    name,
    set(uri, items) {
      if (Array.isArray(uri)) {
        const merged = new Map();
        for (const [key, list] of uri) merged.set(key.toString(), [key, list === undefined ? [] : [...merged.get(key.toString())?.[1] ?? [], ...list]]);
        for (const [key, list] of merged.values()) collection.set(key, list);
      } else { values.set(uri.toString(), [uri, items ?? []]); send(uri); }
    },
    delete(uri) { if (values.delete(uri.toString())) send(uri); },
    clear() { for (const [uri] of [...values.values()]) collection.delete(uri); },
    get: (uri) => values.get(uri.toString())?.[1], has: (uri) => values.has(uri.toString()),
    forEach: (callback, thisArg) => values.forEach(([uri, items]) => callback.call(thisArg, uri, items, collection)),
    [Symbol.iterator]: () => values.values(), dispose() { collection.clear(); collections.delete(collection); },
  };
  collections.add(collection);
  return collection;
}
const collections = new Set();
const languages = {
  registerCompletionItemProvider: register("completion"), registerHoverProvider: register("hover"), registerDefinitionProvider: register("definition"),
  registerReferenceProvider: register("references"), registerDocumentSymbolProvider: register("symbols"), registerRenameProvider: register("rename"),
  registerDocumentFormattingEditProvider: register("formatting"), registerDocumentRangeFormattingEditProvider: register("formatting"),
  createDiagnosticCollection, match: (selector, document) => score(selector, document),
  getDiagnostics(uri) {
    if (uri) return [...collections].flatMap((collection) => collection.get(uri) ?? []);
    return [...collections].flatMap((collection) => [...collection]);
  },
  onDidChangeDiagnostics: event("diagnostics"), getLanguages: () => request("getLanguages", {}),
  setTextDocumentLanguage: async (document, languageId) => { await request("setLanguage", { uri: document.uri.toString(), languageId }); document.languageId = languageId; return document; },
  setLanguageConfiguration: () => new Disposable(() => {}),
  createLanguageStatusItem: (id) => ({ id, text: "", severity: 0, busy: false, dispose() {} }),
};
for (const name of ["CodeActions", "CodeLens", "DocumentHighlight", "DocumentLink", "FoldingRange", "SelectionRange", "SignatureHelp", "Implementation", "TypeDefinition", "Declaration", "WorkspaceSymbol",
  "OnTypeFormattingEdit", "Color", "InlayHints", "InlineValues", "InlineCompletionItem", "DocumentSemanticTokens", "DocumentRangeSemanticTokens", "CallHierarchy", "TypeHierarchy", "LinkedEditingRange", "EvaluatableExpression", "DocumentDropEdit", "DocumentPasteEdit"])
  languages[`register${name}Provider`] = nothing(`languages.register${name}Provider`);

// --- The rest ----------------------------------------------------------------------------------

const env = {
  appName: "Soulmate", appHost: "desktop", uriScheme: "soulmate", machineId: "soulmate", sessionId: crypto.randomUUID(), isNewAppInstall: false, isTelemetryEnabled: false,
  uiKind: 1, shell: "powershell.exe", remoteName: undefined, logLevel: 3, onDidChangeTelemetryEnabled: event("telemetry"), onDidChangeShell: event("shell"), onDidChangeLogLevel: event("logLevel"),
  get appRoot() { return state.appRoot; }, get language() { return state.language; },
  clipboard: { readText: () => request("readClipboard", {}), writeText: (text) => request("writeClipboard", { text }) },
  openExternal: (uri) => request("openExternal", { uri: uri.toString() }), asExternalUri: async (uri) => uri,
  // Nothing is sent anywhere.
  createTelemetryLogger: () => ({ logUsage() {}, logError() {}, dispose() {}, onDidChangeEnableStates: event("telemetry"), isUsageEnabled: false, isErrorsEnabled: false }),
};
const extensions = {
  get all() { return [...state.extensions.values()].map((item) => item.api); },
  getExtension: (id) => state.extensions.get(id.toLowerCase())?.api, onDidChange: event("extensions"),
};
const format = (text, args) => text.replace(/\{(\w+)\}/g, (all, key) => args[key] ?? all);
const l10n = {
  bundle: undefined, uri: undefined,
  t: (text, ...args) => typeof text === "string" ? format(text, args.length === 1 && typeof args[0] === "object" ? args[0] : args) : format([text.message].flat().join(""), text.args ?? {}),
};
const debug = {
  activeDebugSession: undefined, activeDebugConsole: { append: (text) => notify("output", { channel: "Debug", text }), appendLine: (text) => notify("output", { channel: "Debug", text: text + "\n" }) },
  breakpoints: [], activeStackItem: undefined, onDidStartDebugSession: event("debugStart"), onDidTerminateDebugSession: event("debugEnd"), onDidChangeActiveDebugSession: event("debugActive"),
  onDidReceiveDebugSessionCustomEvent: event("debugCustom"), onDidChangeBreakpoints: event("breakpoints"), onDidChangeActiveStackItem: event("debugStack"),
  registerDebugConfigurationProvider: nothing("debug.registerDebugConfigurationProvider"), registerDebugAdapterDescriptorFactory: nothing("debug.registerDebugAdapterDescriptorFactory"),
  registerDebugAdapterTrackerFactory: nothing("debug.registerDebugAdapterTrackerFactory"), startDebugging: async () => { unsupported("debug.startDebugging"); return false; }, stopDebugging: async () => {}, addBreakpoints() {}, removeBreakpoints() {},
};
const tasks = {
  taskExecutions: [], registerTaskProvider: nothing("tasks.registerTaskProvider"), fetchTasks: async () => [], executeTask: async () => { throw new Error("Soulmate cannot run the tasks of extensions yet."); },
  onDidStartTask: event("taskStart"), onDidEndTask: event("taskEnd"), onDidStartTaskProcess: event("taskProcessStart"), onDidEndTaskProcess: event("taskProcessEnd"),
};
const { enums, toUri: _, ...classes } = types;
/** Reports what an extension looks for and does not find, once for each name. */
const report = (name, target) => new Proxy(target, {
  get(object, key) {
    if (!(key in object) && typeof key === "string" && key !== "then" && key !== "toJSON" && key !== "__esModule") unsupported(name ? `${name}.${key}` : key);
    return object[key];
  },
});
export const api = report("", {
  ...classes, ...enums, version: "1.143.0",
  commands: report("commands", commands), window: report("window", window), workspace: report("workspace", workspace), languages: report("languages", languages),
  env, extensions, l10n, debug: report("debug", debug), tasks: report("tasks", tasks),
  authentication: { getSession: async () => undefined, getAccounts: async () => [], onDidChangeSessions: event("sessions"), registerAuthenticationProvider: nothing("authentication.registerAuthenticationProvider") },
  scm: { createSourceControl() { throw new Error("Soulmate does not support source control extensions yet."); }, inputBox: { value: "" } },
  tests: { createTestController() { throw new Error("Soulmate does not support test extensions yet."); } },
  comments: { createCommentController() { throw new Error("Soulmate does not support comments yet."); } },
  notebooks: { createNotebookController() { throw new Error("Soulmate does not support notebooks."); }, registerNotebookCellStatusBarItemProvider: nothing("notebooks") },
});

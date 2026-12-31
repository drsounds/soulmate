// The extension host: runs the code of VS Code extensions in Deno, in a process of its own.
import { createRequire, Module } from "node:module";
import fs from "node:fs";
import nodePath from "node:path";
import process from "node:process";
import { pathToFileURL } from "node:url";
import { format } from "node:util";
import { listen, notify, onMessage } from "./rpc.mjs";
import * as host from "./vscode.mjs";
import { CancellationTokenSource, EventEmitter, Position, Uri } from "./types.mjs";

const { api, state, documents, commandHandlers } = host;

// The standard output belongs to the protocol.
for (const [name, level] of Object.entries({ log: "info", info: "info", debug: "info", trace: "info", warn: "warning", error: "error" }))
  console[name] = (...args) => notify("log", { level, message: format(...args) });
process.stdout.write = (text) => { notify("log", { level: "info", message: String(text) }); return true; };
globalThis.addEventListener("unhandledrejection", (event) => { event.preventDefault(); console.error(event.reason); });
globalThis.addEventListener("error", (event) => { event.preventDefault(); console.error(event.error); });
process.on("uncaughtException", (error) => console.error(error));
const end = Deno.exit.bind(Deno);
// An extension must not end the process of all extensions.
process.exit = Deno.exit = (code) => { throw new Error(`An extension tried to end the extension host (${code}).`); };

// Extensions get the module with require("vscode") or import "vscode".
globalThis.__soulmateVSCode = api;
const load = Module._load;
Module._load = function (name, ...rest) { return name === "vscode" ? api : load.call(this, name, ...rest); };

class Memento {
  #file; #values;
  constructor(file) {
    this.#file = file;
    try { this.#values = JSON.parse(fs.readFileSync(file, "utf8")); } catch { this.#values = {}; }
  }
  keys() { return Object.keys(this.#values); }
  get(key, fallback) { return this.#values[key] ?? fallback; }
  async update(key, value) {
    if (value === undefined) delete this.#values[key]; else this.#values[key] = value;
    fs.mkdirSync(nodePath.dirname(this.#file), { recursive: true });
    fs.writeFileSync(this.#file, JSON.stringify(this.#values));
  }
  setKeysForSync() {}
}

function activate(extension) {
  return extension.activation ??= (async () => {
    for (const id of extension.manifest.extensionDependencies ?? []) {
      const dependency = state.extensions.get(id.toLowerCase());
      if (dependency) await activate(dependency);
    }
    if (!extension.main) return undefined;
    const started = performance.now();
    let file = nodePath.resolve(extension.path, extension.main);
    if (!fs.existsSync(file) || fs.statSync(file).isDirectory()) file = [`${file}.js`, `${file}.cjs`, `${file}.mjs`, nodePath.join(file, "index.js")].find(fs.existsSync) ?? file;
    const storage = nodePath.join(state.storage, "globalStorage", extension.id);
    const workspaceStorage = nodePath.join(state.storage, "workspaceStorage", state.workspaceKey, extension.id);
    const logs = nodePath.join(state.storage, "logs", extension.id);
    // Secrets are only kept until the application closes, instead of unprotected on the disk.
    const secrets = new Map(), secretChanged = new EventEmitter();
    const context = {
      subscriptions: [], extension: extension.api, extensionPath: extension.path, extensionUri: Uri.file(extension.path), extensionMode: 1,
      asAbsolutePath: (path) => nodePath.join(extension.path, path),
      globalState: new Memento(nodePath.join(storage, "state.json")), workspaceState: new Memento(nodePath.join(workspaceStorage, "state.json")),
      globalStoragePath: storage, globalStorageUri: Uri.file(storage), storagePath: workspaceStorage, storageUri: Uri.file(workspaceStorage), logPath: logs, logUri: Uri.file(logs),
      secrets: {
        get: async (key) => secrets.get(key), store: async (key, value) => { secrets.set(key, value); secretChanged.fire({ key }); },
        delete: async (key) => { secrets.delete(key); secretChanged.fire({ key }); }, keys: async () => [...secrets.keys()], onDidChange: secretChanged.event,
      },
      environmentVariableCollection: { replace() {}, append() {}, prepend() {}, clear() {}, delete() {}, get() {}, forEach() {}, getScoped() { return this; }, persistent: false },
      languageModelAccessInformation: { onDidChange: new EventEmitter().event, canSendRequest: () => undefined },
    };
    fs.mkdirSync(storage, { recursive: true });
    const isModule = file.endsWith(".mjs") || (extension.manifest.type === "module" && !file.endsWith(".cjs"));
    const code = isModule ? await import(pathToFileURL(file).href) : createRequire(file)(file);
    extension.context = context;
    extension.code = code;
    const run = code.activate ?? code.default?.activate;
    extension.exports = await run?.call(code, context);
    extension.active = true;
    notify("activated", { id: extension.id, milliseconds: Math.round(performance.now() - started) });
    return extension.exports;
  })().catch((error) => {
    notify("activationFailed", { id: extension.id, message: String(error?.stack ?? error) });
    throw error;
  });
}

function matches(extension, event) {
  const events = extension.manifest.activationEvents ?? [];
  if (events.includes(event)) return true;
  if (event === "onStartupFinished") return events.includes("*");
  // Since VS Code 1.74, these need no entry in activationEvents.
  const contributes = extension.manifest.contributes ?? {};
  if (event.startsWith("onCommand:")) return [contributes.commands ?? []].flat().some((item) => `onCommand:${item.command}` === event);
  if (event.startsWith("onLanguage:")) return events.includes("onLanguage") || (contributes.languages ?? []).some((item) => `onLanguage:${item.id}` === event);
  return false;
}
const activateByEvent = (event) => Promise.allSettled([...state.extensions.values()].filter((item) => matches(item, event)).map(activate));

const cancellations = new Map();
const setFolders = (folders) => state.folders = folders.map((folder, index) => ({ uri: Uri.file(folder.path), name: folder.name, index }));

onMessage((method, params, id) => {
  switch (method) {
    case "initialize":
      Object.assign(state, { settings: params.settings, defaults: params.defaults, workspaceName: params.workspaceName, workspaceFile: params.workspaceFile, storage: params.storage, workspaceKey: params.workspaceKey, dark: params.dark, appRoot: params.appRoot });
      setFolders(params.folders);
      for (const { id, path, main, manifest } of params.extensions) {
        const extension = { id, path, main, manifest, active: false };
        extension.api = {
          id: `${manifest.publisher}.${manifest.name}`, extensionPath: path, extensionUri: Uri.file(path), extensionKind: 2, packageJSON: manifest,
          get isActive() { return extension.active; }, get exports() { return extension.exports; }, activate: () => activate(extension),
        };
        state.extensions.set(id, extension);
      }
      return { pid: Deno.pid, deno: Deno.version.deno };
    case "activate": return activateByEvent(params.event).then(() => null);
    case "workspaceContains": return Promise.allSettled([...state.extensions.values()].filter((item) => params.ids.includes(item.id)).map(activate)).then(() => null);
    case "executeCommand": return (async () => {
      if (!commandHandlers.has(params.id)) await activateByEvent(`onCommand:${params.id}`);
      const handler = commandHandlers.get(params.id);
      if (!handler) throw new Error(`command '${params.id}' not found`);
      const args = (params.args ?? []).map((item) => {
        if (typeof item?.$uri === "string") return Uri.parse(item.$uri);
        if (item?.$treeItem) return host.resolveTreeItem(item.$treeItem);
        return item;
      });
      const result = await handler(...args);
      // Many commands return objects of their own, which cannot be sent.
      try { return JSON.parse(JSON.stringify(result ?? null)); } catch { return null; }
    })();
    case "open": host.openDocument(params); return activateByEvent(`onLanguage:${params.languageId}`).then(() => null);
    case "change": return host.changeDocument(params);
    case "saved": { const document = documents.get(params.uri); if (document) { document.isDirty = false; host.fire("save", document); } return null; }
    case "close": return host.closeDocument(params);
    case "activeEditor": return host.setActiveEditor(params.uri, params.selections, params.options);
    case "settings": return host.setSettings(params.settings);
    case "theme": state.dark = params.dark; host.fire("colorTheme", api.window.activeColorTheme); return null;
    case "file": return host.fire("files", { uri: Uri.parse(params.uri), type: params.type });
    case "folders": {
      const before = state.folders;
      setFolders(params.folders);
      const missing = (from, other) => from.filter((item) => !other.some((entry) => entry.uri.path === item.uri.path));
      host.fire("folders", { added: missing(state.folders, before), removed: missing(before, state.folders) });
      return null;
    }
    case "provide": {
      const source = new CancellationTokenSource();
      cancellations.set(id, source);
      if (params.position) params.position = new Position(params.position.line, params.position.character);
      return host.provide(params, source.token).finally(() => cancellations.delete(id));
    }
    case "treeChildren": return host.getTreeChildren(params);
    case "treeViewVisibility": return host.setTreeViewVisibility(params);
    case "treeViewSelection": return host.setTreeViewSelection(params);
    case "$/cancelRequest": cancellations.get(params.id)?.cancel(); return null;
    case "deactivate": return Promise.allSettled([...state.extensions.values()].filter((item) => item.active).map(async (item) => {
      try { await item.code.deactivate?.(); } finally { item.context.subscriptions.forEach((entry) => { try { entry.dispose?.(); } catch { /* It is ending anyway. */ } }); }
    })).then(() => null);
  }
  throw new Error(`Unknown method ${method}`);
});

await listen();
// Timers and servers of extensions would keep the process alive.
end(0);

# Extensions

The Extensions pane searches and installs from [Open VSX](https://open-vsx.org), the registry of VSCodium. *Install from VSIX*
installs a file.

![The Extensions pane](extensions.png)

Color themes, grammars, languages, and snippets need no code, and work without the extension host.

## Extensions with code

Extensions run in a process of [Deno](https://deno.com), with a `vscode` module that has a part of the API of VS Code:

- commands, with keys and menus from `package.json`
- completion, hover, definitions, references, formatting, renaming, symbols, and diagnostics
- text documents and editors, edits, and file watching
- tree data providers, shown as primary side-bar panels with item commands and contributed menus
- messages, input boxes, quick picks, output channels, and status bar items
- settings, storage, and secrets of extensions

Webviews, custom editors, notebooks, debug adapters, test and comment controllers, and source control are missing. An
extension that uses them still starts, and the Output pane says what was missing.

## Security

Extensions can by default do everything that you can do, as in VS Code. Only install those that you trust.
`soulmate.extensionHost.permissions` in the settings of the user limits them, for example `["--allow-read", "--allow-env"]`, but
many extensions then stop working.

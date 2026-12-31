# Settings

Settings have the names of VS Code. Those of the user are in *Tools > Settings*, those of a workspace in the `.code-workspace`
file, and those of a folder in `.vscode/settings.json`. The later ones win. Comments and trailing commas are allowed.

## Settings of VS Code

| Area | Settings |
| --- | --- |
| Editor | `editor.fontFamily`, `fontSize`, `tabSize`, `insertSpaces`, `detectIndentation`, `wordWrap`, `lineNumbers`, `renderWhitespace`, `renderLineHighlight`, `rulers`, `folding`, `guides.indentation`, `cursorWidth`, `autoIndent`, `autoClosingBrackets`, `quickSuggestions`, `hover.enabled`, `formatOnSave`, `tokenColorCustomizations` |
| Files | `files.associations`, `autoSave`, `autoSaveDelay`, `encoding`, `eol`, `exclude`, `insertFinalNewline`, `trimTrailingWhitespace` |
| Search | `search.exclude` |
| Workbench | `workbench.colorTheme`, `workbench.colorCustomizations`, `workbench.sideBar.location` |

Blocks for a language, such as `"[python]": { ... }`, work too. The `when` conditions in `files.exclude` do not.

## Settings of Soulmate

| Setting | Meaning |
| --- | --- |
| `soulmate.officeTheme` | The Office theme of the toolbars, as in *View > Theme*. |
| `soulmate.tintToolbars` | Whether the color theme tints the toolbars and borders. |
| `soulmate.themedFrame` | Whether the border of the window has the Office theme. |
| `soulmate.useVSCodiumExtensions` | Whether themes and grammars are also taken from an installed VSCodium. |
| `soulmate.extensionHost.enabled` | Whether extensions run. |
| `soulmate.extensionHost.permissions` * | The [permissions of Deno](https://docs.deno.com/runtime/fundamentals/security/) for extensions. |
| `soulmate.languageServers` * | More language servers, see below. |
| `soulmate.registry` * | The address of the extension registry. |
| `soulmate.nuget.source` * | The NuGet server, or a folder with packages, for plugins and updates of Soulmate. |
| `update.mode` * | `none` or `manual` turns off the search for updates when Soulmate starts. |
| `soulmate.deno.path` * | Another Deno. |
| `soulmate.vscodium.path` * | Another folder with the built-in extensions. |

The settings with * only count in the settings of the user, so that a folder from somebody else cannot start programs with them.

## Language servers

Any server that speaks the Language Server Protocol over its standard input and output can be used:

```json
"soulmate.languageServers": {
  "rust": { "command": "rust-analyzer", "args": [], "languages": ["rust"] }
}
```

It replaces the included server for the same languages.

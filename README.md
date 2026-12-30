# Soulmate

A code editor for Windows in the manner of VS Code, with the toolbars, menus, and blue theme of Office 2003. It is a native
Windows Forms application for .NET 10, made with [DrSounds.WFC](https://github.com/drsounds/WFC). Its user interface contains no
web technology.

![Soulmate with the blue Office theme](docs/office-blue.png)

## What it does

- Opens files, folders, and `.code-workspace` files of VS Code, and saves workspaces in the same format.
- Reads `.vscode/settings.json`, `tasks.json`, `launch.json`, `extensions.json`, and snippets.
- Colors code with the grammars and color themes of VS Code. A theme can also tint the toolbars and borders.
- Completes, explains, formats, and renames code with language servers. Those for TypeScript, JavaScript, JSON, CSS, and HTML are
  included, and others can be [configured](docs/settings.md#language-servers).
- Has the quick menu of VS Code: <kbd>Ctrl</kbd>+<kbd>P</kbd> for files and <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>P</kbd> for commands.
- Has real toolbars, which can be moved and customized, and panes that can be docked.
- Runs a [part of the extensions](docs/extensions.md) for VS Code in Deno, and installs them from [Open VSX](https://open-vsx.org).

![The Monokai theme](docs/monokai.png)

## What it does not do yet

- Step through programs. *Run* starts the configurations of `launch.json` without a debugger.
- Show extensions that draw with webviews, custom editors, tree views, or notebooks.
- Run an interactive terminal in the window. Tasks write to the Output pane, and a command opens an external terminal.
- Replace text across files, or read `.editorconfig`.

## Install

Download `Soulmate-<version>-setup.exe` from the [releases](https://github.com/drsounds/soulmate/releases) and start it. It installs
for the current user, without administrator rights, and brings everything that Soulmate needs. 64-bit Windows 10 or later is required.
The installer is not signed, so Windows may ask whether to run it. `/S` installs without questions, and `/D=C:\folder` as the last
argument sets the folder. Uninstalling keeps the settings and extensions in `%APPDATA%\Soulmate`.

```
Soulmate.exe [folder | file | workspace] [-n] [-g file:line:column] [--user-data-dir folder] [--extensions-dir folder]
```

## Build

The [.NET 10 SDK](https://dotnet.microsoft.com/download) is needed. The first script downloads Deno, the
built-in extensions of VSCodium, and NSIS to `tools`, and verifies their checksums.

```powershell
./build/get-tools.ps1
dotnet run --project src/Soulmate
```

`dotnet test Soulmate.slnx` runs the tests. Those of the windows open Soulmate almost transparently behind the other windows, and
save screenshots to `artifacts/screens`. `./build/publish.ps1` makes the installer.

| Folder | Contents |
| --- | --- |
| `src/Soulmate.Core` | Workspaces, settings, themes, grammars, language servers, tasks, and extensions, without a user interface. |
| `src/Soulmate` | The application, and the `vscode` module for extensions in `ExtensionHost`. |

## Releases

A push to `main` makes a GitHub release with the installer if the version in `Directory.Build.props` does not have one yet.

## License

[LGPL 2.1](LICENSE). The licenses of the other parts are in the [third-party notices](THIRD-PARTY-NOTICES.md). Soulmate is based on
the open source parts of [VSCodium](https://vscodium.com), contains nothing of the VS Code distribution of Microsoft, and is not
connected with either project.

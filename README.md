# Soulmate

[![CI](https://github.com/drsounds/soulmate/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/drsounds/soulmate/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/drsounds/soulmate)](https://github.com/drsounds/soulmate/releases)
[![License: LGPL 2.1](https://img.shields.io/github/license/drsounds/soulmate)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/download)
[![Platform: Windows](https://img.shields.io/badge/platform-Windows%2010%2B-0078D4)](#install)
[![Extensions: Open VSX](https://img.shields.io/badge/extensions-Open%20VSX-a60ee5)](https://open-vsx.org)

**A friendlier code editor.** Soulmate works with the workspaces, themes, and extensions of VS Code, and has the toolbars, menus,
and blue theme of Office 2003. It is a native Windows Forms application for .NET 10, made with
[DrSounds.WFC](https://github.com/drsounds/WFC). Its user interface contains no web technology.

![Soulmate with the blue Office theme, a TypeScript file, and a type error in the Problems pane](docs/office-blue.png)

[Features](#features) · [Screenshots](#screenshots) · [Install](#install) · [Keyboard shortcuts](#keyboard-shortcuts) ·
[Settings](#settings) · [Extensions](#extensions) · [Build](#build) · [License](#license)

## Features

- **Workspaces of VS Code.** Opens files, folders, and `.code-workspace` files, and saves workspaces in the same format. Reads
  `settings.json`, `tasks.json`, `launch.json`, `extensions.json`, and snippets from `.vscode`.
- **Projects and files.** *File > New* offers project and file templates. A project is a folder with a `.vscode` directory.
- **Knows your code.** Completes, explains, formats, and renames with language servers, and goes to definitions and references.
  Those for TypeScript, JavaScript, JSON, CSS, and HTML are included, and others can be
  [configured](docs/settings.md#language-servers).
- **Colors.** Uses the grammars and color themes of VS Code. *View > Theme > Appearance* selects, imports and edits color schemes
  and styles, and can tint the toolbars and borders.
- **Quick menu.** <kbd>Ctrl</kbd>+<kbd>P</kbd> finds files by a few letters, and <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>P</kbd> finds
  every command.
- **Real toolbars.** Toolbars can be moved and customized. There are eleven looks in
  *View > Theme*, from Office 2003 and Visual Studio 2005 to Office 2010 and Windows 7.
- **Docking.** Files and panels are the same kind of tab. Each can be dragged into any group, to any side, beside another tab, or
  into a window of its own. The two side bars can be hidden and flipped as in VS Code.
- **Tasks.** Runs the tasks of `tasks.json` and the scripts of `package.json`, and lists the errors of TypeScript, MSBuild, GCC,
  ESLint, Rust, and Go in the Problems pane.
- **Search.** Finds text in all files, with regular expressions, and leaves out what `.gitignore` names.
- **Extensions.** Runs a [part of the extensions](docs/extensions.md) for VS Code in Deno, and installs them from
  [Open VSX](https://open-vsx.org).
- **Plugins.** [Plugins for .NET](docs/plugins.md) from [NuGet](https://www.nuget.org) add panels, commands, and toolbars to the window.
- **Updates.** Finds new versions of itself and of the plugins on NuGet, and installs them.

### What it does not do yet

- Step through programs. *Run* starts the configurations of `launch.json` without a debugger.
- Show extensions that draw with webviews, custom editors, tree views, or notebooks.
- Run an interactive terminal in the window. Tasks write to the Output pane, and a command opens an external terminal.
- Replace text across files, or read `.editorconfig`.

## Screenshots

| A color theme that tints the window | Extensions from Open VSX |
| --- | --- |
| ![The Monokai theme](docs/monokai.png) | ![The Extensions pane with the results for prettier](docs/extensions.png) |
| **Search in all files** | **Find and replace** |
| ![The Search pane with four results](docs/search.png) | ![The bar for finding and replacing above a file](docs/replace.png) |

The command palette, here with the Monokai theme:

![The command palette with its keyboard shortcuts](docs/palette.png)

## Install

Download `Soulmate-<version>-setup.exe` from the [releases](https://github.com/drsounds/soulmate/releases) and start it. It installs
for the current user, without administrator rights, and brings everything that Soulmate needs. 64-bit Windows 10 or later is required.
The installer is not signed, so Windows may ask whether to run it. `/S` installs without questions, and `/D=C:\folder` as the last
argument sets the folder. Uninstalling keeps the settings and extensions.

When a new version is there, Soulmate offers to install it and to start again. *Help > Check for Updates* looks for one at any time, and
`"update.mode": "none"` turns the search at the start off.

### Command line

```
Soulmate.exe [folder | file | workspace] [-n] [-g file:line:column] [--user-data-dir folder] [--extensions-dir folder]
```

| Option | Meaning |
| --- | --- |
| `-n`, `--new-window` | Starts without the folder and files of the last time. |
| `-g`, `--goto` | Opens a file at a line and column, such as `src/main.ts:12:5`. |
| `--user-data-dir` | Another folder for settings and state, instead of `%APPDATA%\Soulmate`. |
| `--extensions-dir` | Another folder for extensions, instead of `%USERPROFILE%\.soulmate\extensions`. |

## Keyboard shortcuts

The shortcuts are those of VS Code. The most useful ones:

| Keys | Command |
| --- | --- |
| <kbd>Ctrl</kbd>+<kbd>P</kbd> | Go to a file |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>P</kbd> or <kbd>F1</kbd> | Command palette |
| <kbd>Ctrl</kbd>+<kbd>K</kbd> <kbd>Ctrl</kbd>+<kbd>O</kbd> | Open a folder |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>F</kbd> | Find in files |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>O</kbd> | Go to a symbol in the file |
| <kbd>Ctrl</kbd>+<kbd>Space</kbd> | Complete |
| <kbd>F12</kbd> / <kbd>Shift</kbd>+<kbd>F12</kbd> | Go to the definition / find all references |
| <kbd>F2</kbd> | Rename a symbol |
| <kbd>Shift</kbd>+<kbd>Alt</kbd>+<kbd>F</kbd> | Format the document |
| <kbd>F8</kbd> | Next problem |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>B</kbd> | Run the build task |
| <kbd>Ctrl</kbd>+<kbd>F5</kbd> | Run without debugging |
| <kbd>Ctrl</kbd>+<kbd>K</kbd> <kbd>Ctrl</kbd>+<kbd>T</kbd> | Choose a color theme |
| <kbd>Ctrl</kbd>+<kbd>B</kbd> / <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>B</kbd> | Show or hide the primary / secondary side bar |
| <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>Right</kbd> / <kbd>Left</kbd> | Move the tab into the next / previous group, or a new one |

*Tools > Keyboard Shortcuts* opens `keybindings.json`, which has the format of VS Code.

## Settings

*Tools > User Settings* and *Project Settings* offer dialogs for the settings; the JSON files remain available from the Tools menu.
Settings have the names of VS Code, and those of Soulmate begin with `soulmate.`:

```json
{
  "editor.fontSize": 14,
  "editor.formatOnSave": true,
  "workbench.colorTheme": "Monokai",
  "soulmate.officeTheme": "Office 2003 Silver",
  "soulmate.tintToolbars": true
}
```

[Settings](docs/settings.md) lists all of them, and explains how to add language servers.

## Extensions

*Tools > Manage Extensions and Plugins* manages both kinds of add-on. *View > Extensions* searches Open VSX, and
*Tools > Install from VSIX* installs a file. Extensions can by default do everything that you
can do, so only install those that you trust. [Extensions](docs/extensions.md) explains which parts of the API of VS Code work, and
how to limit what extensions may do.

## Tabs and side bars

The primary side bar has the Explorer, Search, and Extensions, and the secondary one the Outline of the file.

- *View > Flip Left and Right Side Bars* swaps them with everything in them. It changes `workbench.sideBar.location`.
- Drag the tab of any file or panel to the middle of a group to add it there, or near an edge of the group to split it. The outer edge
  of the window docks at that side, and outside of the window the tab gets a window of its own. <kbd>Ctrl</kbd> does that
  everywhere, and <kbd>Esc</kbd> cancels. The empty space beside the tabs drags the whole group.
- *View > Move Tab* does the same without the mouse, and so does a right click on a tab. *Reset Layout* puts everything back.

![A file in the side bar, and the outline beside the files](docs/docking.png)

## Plugins

*Tools > Plugins* finds plugins on NuGet, and installs, updates, and removes them. *Tools > Preferences* turns them on and off. They run
with your rights, so only use those that you trust. [Plugins](docs/plugins.md) explains how to write and publish one.

## Build

Windows and the [.NET 10 SDK](https://dotnet.microsoft.com/download) are needed. The first script downloads Deno, the
built-in extensions of VSCodium, and NSIS to `tools`, and verifies their checksums.

```powershell
git clone https://github.com/drsounds/soulmate.git
cd soulmate
./build/get-tools.ps1
dotnet run --project src/Soulmate
```

`dotnet test Soulmate.slnx` runs the tests. Those of the windows open Soulmate almost transparently behind the other windows, and
save screenshots to `artifacts/screens`. `./build/publish.ps1` makes the installer and the package for NuGet.

| Folder | Contents |
| --- | --- |
| `src/Soulmate.Core` | Workspaces, settings, themes, grammars, language servers, tasks, and extensions, without a user interface. |
| `src/Soulmate` | The application, and the `vscode` module for extensions in `ExtensionHost`. |
| `samples` | An example of a plugin. |
| `tests` | The tests of the core and of the windows. |
| `build` | The scripts that get the tools and make the installer. |
| `docs` | More documentation, and the screenshots. |

### Releases

A push to `main` makes a GitHub release with the installer if the version in `Directory.Build.props` does not have one yet.
It also publishes the installer as `DrSounds.Soulmate.Internal.App` on nuget.org, where Soulmate looks for updates. That needs a
[trusted publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing) policy there for this repository, the workflow
`ci.yml`, and the environment `production`, and the secret `NUGET_USER` with the name of the account, which has to be `drsounds`.

## Contributing

Bugs and ideas are welcome in the [issues](https://github.com/drsounds/soulmate/issues). For a pull request, please run
`dotnet test Soulmate.slnx` first.

## License

Soulmate is free software under the [GNU Lesser General Public License 2.1](LICENSE). The licenses of the other parts are in the
[third-party notices](THIRD-PARTY-NOTICES.md).

Soulmate is based on the open source parts of [VSCodium](https://vscodium.com), contains nothing of the VS Code distribution of
Microsoft, and is not connected with either project.

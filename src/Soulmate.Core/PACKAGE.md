# DrSounds.Soulmate.Core

The parts of [Soulmate](https://github.com/drsounds/soulmate), a code editor for Windows, that need no user interface:

- `.code-workspace` files, `settings.json` with its scopes, `tasks.json`, and `launch.json`
- color themes and TextMate grammars of VS Code
- clients for language servers and the TypeScript server
- extension registry, VSIX installation, and the client of the extension host

The extension host needs Deno and the scripts of the application, which are not in this package.

# Atoll IDE

A fast, light IDE for Windows in the "islands" style inspired by JetBrains Fleet: panels are rounded islands with gaps between them, and the theme is tuned with sliders.

Status: **preview**. What is done and what is left: [docs/ROADMAP.md](docs/ROADMAP.md).

**Download:** [Releases](https://github.com/atoll-ide/atoll/releases) — the installer `Atoll-<version>-Setup-x64.exe` (or `-arm64`; "Open in Atoll" in Explorer, the `atoll` command) or a portable `.zip`. .NET is inside, nothing else to install. Plugins (languages, sync, AI agents, the Russian UI) come from the [plugin catalog](https://github.com/atoll-ide/plugins) inside the IDE.

## Goals

1. Design and easy customization of the look.
2. Low load on the computer, fast start and fast file opening.
3. The standard feature set of a full IDE.

## The idea

A small, fast core — editor, files, search, command palette, themes, terminal — and everything specific comes as plugins: languages, Git, SFTP/FTPS sync, AI agents. You install only what your work needs; a disabled plugin is not loaded at all. Plugins are downloaded from the signed catalog [atoll-ide/plugins](https://github.com/atoll-ide/plugins).

- Languages through standards: LSP for code intelligence, TextMate grammars for highlighting; data from the VS Code ecosystem (themes, snippets, grammars) is read directly.
- Extensions in any language as separate processes over JSON-RPC.
- Server sync over SFTP/FTPS: only changed files, both ways, with a preview.
- AI agents over ACP (Codex and others from the ACP registry), Claude Code in a terminal tab.
- C/C++ with a free compiler (llvm-mingw) or MSVC without installing Visual Studio.
- WordPress: hints for its functions and hooks, the WordPress Coding Standards with fixes, WP-CLI, every hook of the folder in one tab.

How the project is built: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md). Writing extensions: [docs/extensions.md](docs/extensions.md). Security: [docs/SECURITY.md](docs/SECURITY.md).

## Building

C# + Avalonia, .NET 10.

- Run: `dotnet run --project src/Atoll.App -c Release` (a development build with all plugins).
- Tests: `dotnet test Atoll.slnx`.
- The user build (core + Git + Markdown preview, everything else from the catalog; .NET inside, ReadyToRun): `dotnet publish src/Atoll.App -c Release -p:IdeUserBuild=true -o <folder>`.
- A release (x64 and ARM64 `.zip` + `SHA256SUMS.txt`): `powershell -ExecutionPolicy Bypass -File tools/release.ps1` (`-Publish` creates the GitHub release).

## License

[MIT](LICENSE).

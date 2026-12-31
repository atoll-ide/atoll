<div align="center">

<img src="docs/atoll-icon.png" width="96" alt="Atoll icon">

# Atoll IDE

**A fast, light IDE for Windows, built from islands.**
A small core that starts in half a second, and only the plugins your work needs.

[![Release](https://img.shields.io/github/v/release/atoll-ide/atoll?include_prereleases&label=release)](https://github.com/atoll-ide/atoll/releases)
[![Build and test](https://github.com/atoll-ide/atoll/actions/workflows/ci.yml/badge.svg)](https://github.com/atoll-ide/atoll/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
![Windows x64 | ARM64](https://img.shields.io/badge/Windows-x64%20%7C%20ARM64-informational)

[**Download**](https://github.com/atoll-ide/atoll/releases) · [**Guide**](docs/guide/index.md) · [Plugin catalog](https://github.com/atoll-ide/plugins) · [Roadmap](docs/ROADMAP.md) · [Writing extensions](docs/extensions.md)

</div>

<picture>
  <source media="(prefers-color-scheme: light)" srcset="docs/images/hero-light.png">
  <img src="docs/images/hero-dark.png" alt="Atoll IDE: the file tree with Git status, a TypeScript file with the minimap, and a terminal">
</picture>

> **Status: preview.** Atoll is young: expect rough edges. What is done and what is left: [docs/ROADMAP.md](docs/ROADMAP.md).

## Why Atoll

- **Islands.** Panels are rounded islands with gaps between them, in the spirit of JetBrains Fleet. Calm by default, yours in a minute.
- **Fast and small.** The window opens in about half a second; a file opens in milliseconds; a 50 MB file scrolls smoothly.
- **Only what you need.** Languages, Git, server sync and AI agents are plugins. A disabled plugin is not loaded at all: no memory, no startup time.
- **Built on standards.** LSP for code intelligence, TextMate grammars for highlighting, themes, snippets and grammars from the VS Code ecosystem read as they are.
- **Nothing installed behind your back.** Every download says what it is and how big it is, and is checked against its SHA-256. A folder you have not trusted runs nothing of its own.

## Make it yours

<img src="docs/images/appearance.png" alt="Appearance settings: dark and light themes, sliders for background hue, accent hue, saturation and contrast, and the WCAG grade of the text">

Pick a theme, then move a few sliders: background hue, accent, saturation, contrast, corner radius, gaps between islands, density. The whole palette is derived in OKLCH, so every hue looks balanced, and the text contrast is graded against WCAG as you go.

<table>
  <tr>
    <td width="33%"><img src="docs/images/hero-dark.png" alt="Dark theme"></td>
    <td width="33%"><img src="docs/images/hero-light.png" alt="Light theme"></td>
    <td width="33%"><img src="docs/images/theme-custom.png" alt="A custom warm theme made with the sliders"></td>
  </tr>
  <tr>
    <td align="center">Dark</td>
    <td align="center">Light</td>
    <td align="center">Your own, from the sliders</td>
  </tr>
</table>

VS Code themes can be imported too.

## Fast by design

| | |
|---|---|
| Window open | **≈ 0.5 s** (release build) |
| Memory without a project | **≈ 140 MB** with software rendering; GPU rendering adds the graphics driver's own memory |
| Opening a file | **a few milliseconds**; a 50 MB file opens and scrolls; files over 10 MB skip highlighting |
| Plugins you do not use | **0 MB, 0 ms**: they are not loaded |

Language servers and other heavy tools run as separate processes, start when they are needed and stop when idle.

## Choose what you work on

<img src="docs/images/bundles.png" alt="The first-run screen: bundles for Web, PHP and WordPress, C# and .NET, C and C++, Python, Unity and Unreal Engine, each with its download size">

On first start, pick bundles: Web, PHP and WordPress, C# and .NET, C and C++, Python, Unity, Unreal. Each one says what it brings and how much it downloads. Plugins come from a [signed catalog](https://github.com/atoll-ide/plugins) on GitHub; programs a language needs (Node.js, PHP, Python, a C++ compiler) go into the IDE's own folder and leave the system alone.

<img src="docs/images/plugins.png" alt="The Plugins page: installed plugins with switches on the left, Server Sync with a screenshot and a description on the right">

Every plugin has a page with a description, screenshots and what is new; a switch turns it off, and then it is not loaded.

## Git, built in

<table>
  <tr>
    <td width="50%"><img src="docs/images/git-changes.png" alt="Git: staged and changed files, and the difference of one file with added and removed lines"></td>
    <td width="50%"><img src="docs/images/git-history.png" alt="Git: the history with the branch graph and the files of a commit"></td>
  </tr>
  <tr>
    <td align="center">Changes, staging and differences</td>
    <td align="center">The history with a graph of branches</td>
  </tr>
</table>

Changes and staging, commit, branches, pull and push, stash, cherry-pick, blame, the history with a branch graph, branch comparison, merges and rebases with conflicts — with a clear bar that says what is going on and what to do next.

## Debug

<img src="docs/images/debug.png" alt="A Python program paused at a breakpoint: variables, watch, call stack and breakpoints on the left, the stepping buttons at the top">

<kbd>F5</kbd> debugs Python, C#, C and C++, JavaScript and TypeScript (Node.js, Chrome and Edge), PHP and PowerShell: breakpoints with conditions, stepping, variables, watch, the call stack and a console. Debuggers come with the language plugins and speak the Debug Adapter Protocol; `.ide/launch.json` has the format of VS Code.

## Your site and the server, in sync

<img src="docs/images/server-sync.png" alt="The plan of a sync: a conflict, files to upload, to download and to delete, and the Run button">

Edit here, send only what changed, over SFTP or FTPS. The plan comes first: what goes up, what comes down, what is in conflict. Nothing changes before you press Run, and deletions need a check box of their own.

## Never lose your work

<img src="docs/images/local-history.png" alt="The history of a file: its earlier versions on the left, the difference with the current text and the button that brings a version back on the right">

Atoll keeps earlier versions of the files you edit, on your computer only, so a text comes back without Git: saved versions, edits you threw away, deleted files. Unsaved edits are backed up and return after a crash.

## Find anything

<table>
  <tr>
    <td width="50%"><img src="docs/images/command-palette.png" alt="The command palette filtered by 'git', with shortcuts"></td>
    <td width="50%"><img src="docs/images/search.png" alt="Search across the project with matches grouped by file"></td>
  </tr>
  <tr>
    <td align="center"><kbd>Ctrl</kbd>+<kbd>P</kbd>: files, and commands after <code>&gt;</code></td>
    <td align="center">Search and replace across the project, with regular expressions</td>
  </tr>
</table>

## And more

- **Languages:** C#, C/C++, Python, TypeScript/JavaScript, PHP, HTML/CSS, JSON, YAML, TOML, XML, Markdown, PowerShell, shaders — highlighting, completion, hints, go to definition, errors.
- **Run with ▶ / F5:** files and project configurations (`.ide/run.json`, `package.json` scripts, CMake, solutions); C/C++ with a free compiler (llvm-mingw) or MSVC without installing Visual Studio.
- **Terminal:** PowerShell, cmd, Git Bash, WSL, with completion of commands, paths and branch names.
- **AI agents:** Codex in the chat panel through the Agent Client Protocol, other agents from the ACP registry, Claude Code in a terminal tab. Every edit an agent makes can be reviewed and rolled back.
- **WordPress:** hints for WordPress functions and hooks, the WordPress Coding Standards with fixes, WP-CLI, every hook of the folder in one tab.
- **A proxy for the IDE (Xray plugin):** paste a subscription address or a vless, vmess, trojan or ss link and connect; the IDE's downloads, git over https, npm, agents and new terminals go through it, the rest of the computer does not. An ordinary http proxy: Settings → Tools.
- **Editor:** multiple cursors, folding, minimap, breadcrumbs, split view, snippets, encodings and line endings, Markdown preview, CSV as a table, images.
- **Files from the tree:** create, rename, move by dragging, delete into the Recycle Bin; in TypeScript and JavaScript the imports follow.
- **Several windows,** each with a project of its own; tabs come back with the project.
- **`.editorconfig`** is followed: indentation, line endings, encoding.
- **From the keyboard:** <kbd>F6</kbd> goes around the parts of the window, shortcuts can be changed; names for screen readers, Windows contrast themes.
- **Updates itself,** at your click, and only with a build signed by the project.
- **Extensions** in any language, as separate processes over JSON-RPC: [docs/extensions.md](docs/extensions.md).
- **English by default**, other UI languages as plugins (Russian is available).

## Download

[Releases](https://github.com/atoll-ide/atoll/releases): the installer `Atoll-<version>-Setup-x64.exe` (or `-arm64`; adds "Open in Atoll" to Explorer and the `atoll` command) or a portable `.zip`. .NET is inside, nothing else to install. SHA-256 sums are on the release page. The builds are not signed yet: [Code signing policy](docs/CODE-SIGNING.md).

No telemetry and no account. What goes over the network, and when: [Privacy](docs/PRIVACY.md).

## Building

C# + [Avalonia](https://avaloniaui.net), .NET 10.

- Run: `dotnet run --project src/Atoll.App -c Release` (a development build with all plugins).
- Tests: `dotnet test Atoll.slnx`.
- The user build (core + Git + Markdown preview, everything else from the catalog; .NET inside, ReadyToRun): `dotnet publish src/Atoll.App -c Release -p:IdeUserBuild=true -o <folder>`.
- A release (x64 and ARM64 `.zip` + `SHA256SUMS.txt`): `powershell -ExecutionPolicy Bypass -File tools/release.ps1` (`-Publish` creates the GitHub release). On GitHub the same script runs in the [Release workflow](.github/workflows/release.yml).

The user guide is in [docs/guide](docs/guide/index.md); `dotnet run --project tools/Site -- <folder>` makes its site and checks its links.

How to help, and how to write a plugin: [CONTRIBUTING.md](CONTRIBUTING.md). How the project is built: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md). What plugins may rely on: [docs/plugin-api.md](docs/plugin-api.md). Security model and findings: [docs/SECURITY.md](docs/SECURITY.md).

## License

[MIT](LICENSE).

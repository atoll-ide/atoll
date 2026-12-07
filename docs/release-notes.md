The first preview of Atoll IDE: a fast, light IDE for Windows in the "islands" style. A small core — editor, files, search, command palette, themes, terminal — and everything else as plugins from the [plugin catalog](https://github.com/atoll-ide/plugins).

**This is a preview**: things change and break between versions. Please report problems in [Issues](https://github.com/atoll-ide/atoll/issues), and security problems privately (Security → Report a vulnerability).

## Install

1. Download `Atoll-0.1.0-win-x64.zip` (or `-win-arm64` for ARM laptops).
2. Unpack it anywhere and run `Atoll.exe`. Nothing else is needed: .NET is inside, no administrator rights.
3. On the first start, "What do you work on?" offers plugin bundles (web, PHP/WordPress, C#, C/C++, Python, Unity, Unreal) — pick yours, or skip and enable plugins later in Settings → Plugins.

Windows SmartScreen may warn about an unrecognized app (the build is not signed yet): "More info" → "Run anyway". Check the download against `SHA256SUMS.txt` if you like.

**Language:** English by default. Russian: Settings → Plugins → install "Russian Language Pack", then Settings → Appearance → Language → Русский, restart. On a Russian Windows the IDE offers the pack by itself.

## What is inside

- Editor with multiple cursors, folding, find and replace across the project, two editor halves, recovery of unsaved edits after a crash.
- Languages through LSP: TypeScript/JavaScript, HTML/CSS, JSON, YAML, XML, PHP, Python, C#, C/C++, PowerShell, shaders, Markdown — servers are installed on first use, with your consent.
- Git: staging, commit, diff, branches, push/pull, history graph, blame, merge conflicts.
- Terminal (PowerShell, cmd, Git Bash, WSL), Run (F5) with `.ide/run.json`, CMake, a free C/C++ compiler or MSVC.
- Server sync over SFTP/FTPS, AI agents (Codex; Claude Code in a terminal tab), themes with sliders and VS Code theme import.
- Folder trust: a folder from elsewhere does not run its own code until you trust it.

Source code: MIT. Plugin authors: [docs/extensions.md](https://github.com/atoll-ide/atoll/blob/main/docs/extensions.md).

A preview of Atoll IDE: a fast, light IDE for Windows in the "islands" style. A small core — editor, files, search, command palette, themes, terminal — and everything else as plugins from the [plugin catalog](https://github.com/atoll-ide/plugins).

**This is a preview**: things change and break between versions. Please report problems with Settings → About → "Report a Problem…" (or in [Issues](https://github.com/atoll-ide/atoll/issues)); security problems privately (Security → Report a vulnerability).

## Install

- **Installer (recommended):** `Atoll-0.2.2-Setup-x64.exe` (`-arm64` for ARM laptops). For you only — no administrator rights — or for all users. Options: a desktop shortcut, "Open in Atoll" in the Explorer context menu for files and folders, Atoll in "Open with" for code files, and the `atoll` command in terminals (`atoll .` opens the current folder).
- **Portable:** `Atoll-0.2.2-win-x64.zip` — unpack anywhere and run `Atoll.exe`.

.NET is inside; nothing else is needed. Windows SmartScreen may warn about an unrecognized app (the build is not signed yet): "More info" → "Run anyway". Check downloads against `SHA256SUMS.txt` if you like. On Windows 11 the Explorer items are under "Show more options" (Shift+right click).

On the first start, "What do you work on?" offers plugin bundles (web, PHP/WordPress, C#, C/C++, Python, Unity, Unreal) — pick yours, or skip and enable plugins later in Settings → Plugins.

**Language:** English by default. Russian: Settings → Plugins → install "Russian Language Pack", then Settings → Appearance → Language → Русский, restart. On a Russian Windows the IDE offers the pack by itself.

## New in 0.2.2

- Git stash: "Stash ▾" in the Git tab puts your changes aside (new files too) and brings them back later; see what a stash holds before you apply it.
- Compare branches: right click a branch → "Compare with the Current Branch" — the commits on each side and the files that differ, with diffs.
- Cherry-pick: right click a commit in the history or in a comparison → "Cherry-pick into the Current Branch"; on a conflict, resolve it or undo the cherry-pick.
- Very long lines (minified JSON or JS) no longer freeze the editor or eat gigabytes: only the first 10,000 characters of a line are drawn, the rest stays in the file.
- CSV tables: columns fit dates and numbers; the minimap no longer covers the table or the Markdown preview.
- TOML files: highlighting and the taplo language server (the "lang-toml" plugin in the catalog).

## New in 0.2.1

- Minimap: a colored picture of the file next to the code; click or drag to scroll (Settings → Editor to turn it off).
- CSV and TSV files as a table: "Code / Side by Side / Table", a header that stays on top, the delimiter (comma, semicolon or tab) found by itself; a double click shows the row in the code.
- Settings → Appearance → Rendering: the processor instead of the graphics card takes about 80 MB less memory.

## New in 0.2.0

- The installer, "Open in Atoll" in Explorer, the `atoll` command; one window — a file opened from Explorer or a terminal goes to the running Atoll.
- Update check: once a day Atoll looks for a newer release on GitHub and offers it (Settings → About to turn it off).
- Settings → About: version, "Report a Problem…" (a GitHub issue with the version and Windows filled in), the logs folder.
- Pictures open in a viewer instead of as text; files and folders dragged from Explorer open.
- The Problems panel: errors and warnings of the open files (Ctrl+Shift+M, or click the counter in the status bar).
- A Terminal button in the status bar.

## What is inside

- Editor with multiple cursors, folding, find and replace across the project, two editor halves, recovery of unsaved edits after a crash.
- Languages through LSP: TypeScript/JavaScript, HTML/CSS, JSON, YAML, XML, PHP, Python, C#, C/C++, PowerShell, shaders, Markdown — servers are installed on first use, with your consent.
- Git: staging, commit, diff, branches, push/pull, history graph, blame, merge conflicts.
- Terminal (PowerShell, cmd, Git Bash, WSL), Run (F5) with `.ide/run.json`, CMake, a free C/C++ compiler or MSVC.
- Server sync over SFTP/FTPS, AI agents (Codex; Claude Code in a terminal tab), themes with sliders and VS Code theme import.
- Folder trust: a folder from elsewhere does not run its own code until you trust it.

Source code: MIT. Plugin authors: [docs/extensions.md](https://github.com/atoll-ide/atoll/blob/main/docs/extensions.md).

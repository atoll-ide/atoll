# Atoll IDE roadmap

What is done, what is left, and what is missing before the IDE can be used comfortably every day and developed further by others. Security: `docs/SECURITY.md`.

## Where we are

Stages 1–6 of the plan are done (editor and languages, Git, terminal, SFTP/FTPS, themes, extensions, toolchain and run, AI agents). About 950 tests, the build has no warnings. Before the first release: the speed budget, English UI with localization plugins, release builds.

### What is already there

- **Shell:** islands, a top bar (project and recent folders, search/palette, Run, Settings), side panels on the left and right, a first-run screen with plugin bundles.
- **Editor (AvaloniaEdit):** files up to 50 MB (larger ones open without highlighting), encodings and line endings, tabs (reopen closed, drag and drop), two editor halves, multiple cursors, folding, breadcrumbs, find and replace in a file and across the project, go to file and symbol, editable key bindings, auto save (off by default), recovery of unsaved edits after a crash.
- **Languages (`lang-*` plugins):** TextMate highlighting, snippets, LSP — completion, hover, go to definition, references, rename, formatting, quick fixes, diagnostics. TS/JS, HTML/CSS, JSON, YAML, XML, PHP, Python, C#, C/C++, PowerShell, shaders, Markdown.
- **Toolchain and run:** discovery of Visual Studio / Build Tools / SDKs, installing programs declared by plugins (with SHA-256), C++ with a free compiler (llvm-mingw) or MSVC, `.ide/run.json`, Run and F5, CMake.
- **Git (plugin):** status, staging, commit, diff, branches, push/pull, history graph, blame, merge conflicts, marks in the file tree.
- **Terminal:** ConPTY, tabs, PowerShell/cmd/Git Bash/WSL, completion of paths and branches.
- **SFTP/FTPS (plugin):** three-way sync, preview, server fingerprints, passwords in Windows Credential Manager, ssh-agent, upload on save.
- **Themes:** palette generation, thumbnails, custom themes, VS Code theme import, density.
- **Plugins:** the Plugins page, a signed catalog on GitHub (`atoll-ide/plugins`), install from `.zip`, extensions as separate processes (protocol v1).
- **AI agents (plugin):** Codex through ACP — chat, Markdown, agent steps, permissions, attachments, remaining limits, review of each turn's changes with undo; Claude Code in a terminal tab.
- **Security:** folder trust (restricted mode), signed plugin catalog, see `docs/SECURITY.md`.

## Order of work

First everything 1.0 needs, then the new features. The details of many items are in the sections below. Since 29.12.2026 version 1.0 comes with the full set: 1.4 is done before the beta.

### Block 1 — up to 1.0

**1.1 Never lose work, open any project**
- [x] Claude Code opens again after its terminal tab is closed.
- [ ] Manual checks: go through the open ones in the checklist, SFTP/FTPS first (a mistake there can delete files on a server; tested against OpenSSH, ProFTPD and SFTPGo, the ways to lose a file that were found are fixed; a real hosting only once there is one for tests).
- [x] Local file history: bring back an earlier version or a deleted file without Git.
- [x] `.editorconfig`: indentation at once, trailing spaces and the last line break on a normal save, encoding and line endings of new files; other line endings of an existing file are offered in the status bar.
- [x] Files from the tree: new file and folder, rename, delete into the Recycle Bin, Save As; open tabs, unsaved edits and breakpoints follow a renamed file. A right-click menu in the code.
- [x] Moving and copying files in the tree (cut, copy, paste, drag and drop); imports updated by the language server after a move or a rename (TypeScript and JavaScript; basedpyright says it can, but gave no edits when tried). "Open With…" in the tree, Atoll in "Open with" of Explorer.
- [x] Several windows: a project each, tabs remembered by project; settings changed in one apply in all; after a restart, an update or a crash all windows come back.

**1.2 A plugin API that stays**
- [x] A version of `Atoll.Sdk`, rules of what may change, compatibility tests (`docs/plugin-api.md`). Checked against block 2: every plugin now has its own libraries, native ones too (databases need them), and a plugin for a newer IDE says so whatever is in its `plugin.json`. The API is frozen with 1.0.
- [x] A contributor guide (`CONTRIBUTING.md`).

**1.3 For everyone**
- [ ] Accessibility: the whole IDE from the keyboard, names for screen readers, high contrast. Done: F6 / Shift+F6 between the parts of the window, names (kept by a test), Windows contrast themes, the current line of code for a screen reader, tabs of the editor and the terminal, menus from the keyboard, the lists of the Git panel, the output of the terminal for a screen reader. Left: a check with a real one.
- [x] Documentation for users: first steps, languages, keys, common questions ([docs/guide](guide/index.md)); a small site, published with a release.

**1.4 The full set**, in this order
- [x] Several language servers for one file: a main one and additional ones, started only in projects that have their config.
- [x] ESLint, formatting with Prettier or Biome by the project's rules, Emmet (the `web-tools` plugin).
- [x] Scripts from `package.json` in Run and on F5.
- [x] Inlay hints and semantic highlighting from the language server (TypeScript, Python, C#, C++; Intelephense has no semantic tokens and sells its hints).

**1.5 Release**
- [ ] Updating from the IDE: download, check, restart (today the banner opens the release page).
- [ ] Releases built on GitHub (`.github/workflows/release.yml`): written, to be tried there; then `release.ps1 -Publish` from a computer is no longer used.
- [x] Privacy page and code signing policy (`docs/PRIVACY.md`, `docs/CODE-SIGNING.md`).
- [ ] Signed builds (Authenticode): good to have, 1.0 does not wait for them. Apply to SignPath Foundation during the beta (free for open source; it wants a project people already know); otherwise a Certum open source certificate.
- [ ] Beta: no new features; clean Windows 10 and 11, ARM64, a slow laptop, large projects, 10–20 testers.
- [ ] 1.0 after two weeks of beta without lost data or crashes.

### Block 2 — after 1.0: new features
1. [ ] Plugins page. Done before 1.0, so that the new fields of plugin.json are there when the API is frozen: a list with icons and summaries, the details next to it, what is new in an update, a README of every plugin; screenshots; the Tools page looks the same. Left: tags.
2. [ ] The browser that opens links.
3. [ ] Help with commands in the terminal.
4. [ ] Full-stack Node.js (its own section below), with the plugin for testing HTTP requests.

### Block 3 — after 1.0: planned before
- [ ] From other IDEs: several folders in one project, GitHub pull requests, terminals side by side, moving settings to another computer.
- [ ] WordPress: WooCommerce, ACF and other stubs, a local site with a database.
- [ ] Xray: editing and checking configs, SFTP through the proxy.
- [ ] Xdebug for PHP 8.6, when there is a Windows build.
- [ ] Unity, then Unreal, as separate plugins.
- [ ] tree-sitter, if it proves necessary; Linux and macOS.

## Left from the plan

### AI agents
- [x] Drag and drop of files from Explorer into the chat input.
- [x] MCP servers for the agent (the user's `mcp.json`, the project's `.mcp.json` / `.vscode/mcp.json` after approval); past conversations (the agent's `session/list` or the IDE's own list, opened with replay).
- [x] Claude Code in a terminal tab: continue the last conversation or choose one, the user's MCP servers (`--mcp-config`).
- [x] Other agents from the ACP registry (Gemini CLI, GitHub Copilot, Grok, Qwen Code, OpenCode, goose and others): a list with makers and licenses, installed into the IDE's folder (npm at the registry's version or an archive checked against its SHA-256).

### WordPress plugin
- [x] PHP server with WordPress stubs, snippets, PHPCS with WordPress standards (check on open and save, fix with phpcbf), WP-CLI commands, the Hooks tab. Found by WordPress's own files: a site, its wp-content, a theme or a plugin.
- [ ] WooCommerce, ACF and other stubs; a local site with a database.

### Proxy
- [x] An http proxy for the IDE and what it starts (Settings → Tools), and the Xray plugin: subscriptions, vless, vmess, trojan and ss links or a client config through Xray-core.
- [ ] Editing and checking Xray configs, SFTP through the proxy.

### Debugging, Unity, Unreal
- [x] Debugging through DAP: the shared client and its UI are part of the language engine, each language plugin declares its debugger — Python (debugpy), C# (netcoredbg), C/C++ (lldb-dap from the free compiler), JavaScript/TypeScript in Node.js and in Chrome/Edge (js-debug), PHP (php-debug with Xdebug). Breakpoints with conditions and logpoints, exceptions, the Debug panel, values on hover, `.ide/launch.json`.
- [ ] Debugging: Xdebug for the IDE's PHP 8.6 (no Windows build yet).
- [ ] Unity and Unreal as separate plugins.

### Full-stack Node.js
In the suggested order. "Testing HTTP requests" and the terminal's help with commands (P1 below) belong here too.
- [x] Scripts from `package.json` (npm, pnpm, yarn) in Run, with debugging on F5; the packages of a monorepo too.
- [ ] One start for a dev server and its page: the script and the browser, both under the debugger.
- [x] Several language servers for one file: needed for ESLint and Tailwind next to TypeScript, and for ruff in Python.
- [x] ESLint and Biome: the project's rules, problems and fixes.
- [x] Formatting by the project's config: Prettier, Biome.
- [x] Emmet in HTML, CSS and JSX.
- [ ] Tailwind CSS: class completion.
- [ ] Tests: Vitest, Jest, Playwright — run and debug one test, a list of the failed ones.
- [ ] Databases: PostgreSQL, MySQL, SQLite — tables and queries, as a plugin.
- [ ] Vue, Svelte, Astro — a plugin each.
- [ ] Prisma, GraphQL, `.env` files.
- [ ] Docker: Dockerfile and Compose.

## Missing before "comfortable to use"

### P0 — needed before handing it to people
- [x] **English UI and localization plugins:** English by default, other languages as language-pack plugins (`plugins/locale-ru` — Russian); plugin.json texts are translated by keys built from the manifest. Writing a pack: `docs/extensions.md`.
- [x] **Releases and updates:** an installer and a portable archive, SHA-256 on the release page, an update check in the IDE; the IDE downloads and installs its own updates.
- [ ] **Signed builds** (Authenticode).
- [x] **Speed budget:** window in ≤ 0.8 s and ≤ 150 MB working set without a project, not counting the graphics driver. The user build opens the window in 0.51–0.54 s; 138 MB with software rendering, 225 MB with the GPU, of which ~85 MB is the graphics driver (Intel). The GPU stays the default for smooth scrolling (about 2.5 times less CPU); "Appearance → Rendering → Processor" is there for those who prefer memory.
- [ ] **Security leftovers:** signed builds (S12). Pinned npm dependencies (S6) are done.
- [x] **Signed plugin catalog on GitHub** (`atoll-ide/plugins`).
- [x] **Folder trust, safe Git, own TypeScript server** (`docs/SECURITY.md`, S1–S3).
- [x] **Never lose unsaved edits:** background copies and recovery after a crash.

### P1 — standard IDE features not there yet
- [x] Minimap.
- [x] CSV/TSV as a table, image viewer, TOML (highlighting and the taplo language server).
- [x] Very large files: no highlighting above 10 MB, checked up to 300 MB; very long lines are drawn up to 10,000 characters.
- [ ] tree-sitter (faster highlighting and structure than TextMate) — postponed, decide whether it is needed.
- [x] A "Problems" panel with the errors and warnings of the open files.
- [x] Git: stash, cherry-pick, branch comparison.
- [x] Git: merge and rebase with conflicts.
- [x] Drag and drop of files from Explorer into the editor.
- [x] Bug: after its terminal tab was closed, Claude Code did not open again until the IDE restarted.
- [ ] Plugins page: an icon and tags for every plugin, filtering by tag, and a page with the details (description, screenshots, version history) kept in the plugin's folder on GitHub.
- [ ] Testing HTTP requests (like Postman), as a plugin.
- [ ] A setting for the browser that opens links: the system default or one of the installed browsers.
- [ ] Terminal: help with commands — names of programs and shell commands (system ones too), subcommands and options with short descriptions (git, npm and other common tools), values from the project such as `package.json` scripts after `npm run`.

### P2 — so that others can develop it
- [x] CI (GitHub Actions: build and tests).
- [x] CI: plugin packaging (the catalog as a build artifact), dependency license check (`tools/check_licenses.py`: NuGet and the npm locks, exceptions with reasons in `tools/license-exceptions.json`).
- [x] A contributor guide: how to build, how plugins work, how to write a language plugin and an extension, code and commit rules (`CONTRIBUTING.md`).
- [x] A stable plugin API: an `Atoll.Sdk` version, a list of what can change without breaking plugins, compatibility tests.
- [ ] Accessibility: names for all icon buttons for screen readers, keyboard navigation between panels.
- [ ] Linux and macOS — later.

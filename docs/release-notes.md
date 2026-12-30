A preview of Atoll IDE: a fast, light IDE for Windows in the "islands" style. A small core — editor, files, search, command palette, themes, terminal — and everything else as plugins from the [plugin catalog](https://github.com/atoll-ide/plugins).

**This is a preview**: things change and break between versions. Please report problems with Settings → About → "Report a Problem…" (or in [Issues](https://github.com/atoll-ide/atoll/issues)); security problems privately (Security → Report a vulnerability).

## Install

- **Installer (recommended):** `Atoll-0.12.0-Setup-x64.exe` (`-arm64` for ARM laptops). For you only — no administrator rights — or for all users. Options: a desktop shortcut, "Open in Atoll" in the Explorer context menu for files and folders, Atoll in "Open with" for code files, and the `atoll` command in terminals (`atoll .` opens the current folder).
- **Portable:** `Atoll-0.12.0-win-x64.zip` — unpack anywhere and run `Atoll.exe`.

.NET is inside; nothing else is needed. Windows SmartScreen may warn about an unrecognized app (the build is not signed yet): "More info" → "Run anyway". Check downloads against `SHA256SUMS.txt` if you like. On Windows 11 the Explorer items are under "Show more options" (Shift+right click).

On the first start, "What do you work on?" offers plugin bundles (web, PHP/WordPress, C#, C/C++, Python, Unity, Unreal) — pick yours, or skip and enable plugins later in Settings → Plugins.

**Language:** English by default. Russian: Settings → Plugins → install "Russian Language Pack", then Settings → Appearance → Language → Русский, restart. On a Russian Windows the IDE offers the pack by itself.

## New in 0.12.0

- **ESLint, Prettier, Biome and Emmet:** the new **Web Tools** plugin, by the rules of the open project and with the versions it uses. Problems as you type, fixes on Ctrl+., "Fix All Linter Problems in the File", Shift+Alt+F formats by the project's config; `ul>li*3` in HTML, `m10` in CSS and abbreviations between JSX tags. Fixing and formatting on save are off until you turn them on. ESLint and Prettier run the project's code, so only in a trusted folder.
- **Scripts from `package.json`** in the list next to ▶, from the packages of a monorepo too: Ctrl+F5 runs the chosen one in the terminal, F5 debugs it, with breakpoints in the programs it starts (F5 needs the TypeScript and JavaScript plugin). If the dependencies are not installed, Atoll offers to install them with the project's package manager.
- **Colors from the language server:** types, functions and constants keep their color wherever they are used (TypeScript, JavaScript, Python, C#, C and C++). Unused code is faded, deprecated names are crossed out. A VS Code theme imported earlier has to be imported again to bring its own colors for this.
- **Hints inside the lines:** names of parameters before plain values, `resize(width: 100)`; for every argument, and types that are not written out, if you turn them on. They are not part of the file. Settings → Editor.
- **Git from the keyboard:** in the lists of the Git tab Enter opens, Space stages and unstages, Shift+F10 opens the menu. Ctrl+Shift+G goes to the changes, Ctrl+Shift+E to the project files.
- **Screen readers** read what a command printed in the terminal.
- **A guide:** first steps, languages, shortcuts, common questions — [atoll-ide.github.io/atoll](https://atoll-ide.github.io/atoll/), also from Settings → About.
- Debugging a program of several processes: "Continue" goes to the process that stopped.
- For plugin authors: plugin API 10 — language servers for projects that name a package in `package.json`, servers that are asked for problems, abbreviations, "fix all".
- Plugins for this version: Web Tools 1.0.0, TypeScript and JavaScript 1.5.0, C# 1.6.0, Russian Language Pack 1.12.0. Web Tools and the language pack need 0.12.0.

## New in 0.11.0

- **FTPS sync: update the Server Sync plugin to 1.4.1.** A folder the server refused to show (no rights, or not there) was taken for an empty one, and "Compare" could offer to delete its files on your computer; now it is an error that names the folder. When the server runs out of ports in a long sync, the files wait instead of failing. The new version works in 0.10.0 too.
- **Files from the tree.** Create, rename, delete into the Recycle Bin, cut, copy, paste and drag onto a folder; "Save As" (Ctrl+Shift+S); "Open With…". Open tabs, unsaved edits and breakpoints follow a file that moved, and in TypeScript and JavaScript the imports are updated, unsaved until you save them.
- **A menu in the code** on right click or Shift+F10.
- **Atoll from the keyboard.** F6 and Shift+F6 go around the parts of the window, Esc goes back to the code; Ctrl+Tab and Ctrl+Shift+W work in the terminal tabs. Enter opens a file or a folder in the tree and a place in the search results; after a rename or a deletion the keyboard stays in the tree; after the start you can type at once.
- **Screen readers and contrast themes:** buttons, fields and tabs have names, the code is read line by line, Windows contrast themes are followed.
- **The taskbar:** a window minimized by a click on its icon opens at the next click; 0.10.0 needed two.
- **A new icon,** drawn again: even islands, sharp at every size.
- Atoll is in "Open with" of the Explorer menu for code files.
- The titles of the "File History" and "Deleted Files" tabs are in line with the list.
- For plugin authors: plugin API 9 — the promised part of the API is [written down](https://github.com/atoll-ide/atoll/blob/main/docs/plugin-api.md) and kept by tests, every plugin has its own versions of libraries, several language servers can work on one file.
- Plugins for this version: Server Sync 1.4.1, WordPress 1.0.1, Russian Language Pack 1.11.0. The language pack needs 0.11.0.

## New in 0.10.0

- **Several windows.** Each window has a project of its own: open a folder in a new window from the project menu (Ctrl+click or the icon on the right), an empty window with Ctrl+Shift+N. A folder that is open already comes to the front, a file goes to the window of its project. Settings, theme, shortcuts, trust and plugins change in all windows at once. After an update, a restart or a crash all windows come back.
- **Tabs by project.** Another folder in the same window closes the tabs of the old project, after asking about unsaved edits, and brings back the tabs the new one had.
- **`.editorconfig`.** Indentation follows the project's rules at once; spaces at line ends and the last line break are put right on a normal save, not on auto save; encoding and line endings apply to new files. A file with other line endings is not changed silently: the status bar offers it ("CRLF → LF").
- **Project menu:** one line per folder with a colored tile; a folder can be taken off the list with ✕ or Delete, the folder itself stays.
- **A faster start** on processors with fast and efficient cores, where Windows often started Atoll on the efficient ones: 0.66 s instead of 0.95 s on our computer.
- For plugin authors: plugin API 8 — `SharedJson` and `SharedLock` for files that several windows write.
- Plugins for this version: AI Agents 0.7.0, Server Sync 1.4.0, Xray 1.1.0, Russian Language Pack 1.10.0. They need 0.10.0; an older IDE keeps the versions it has.

## New in 0.9.0

- **Local history of files.** Atoll keeps earlier versions of the text files you open in it, so a text can be brought back without Git: right click a tab or a file → "File History", compare, "Bring This Version Back". Edits you threw away and files that were deleted come back too ("Deleted Files" in the command palette). Kept on this computer only, for 30 days and at most 200 MB; files with keys and passwords are left out. Settings → Editor.
- **Atoll updates itself.** Settings → About finds a new version, downloads it and installs it after a restart, each step at a click. An update is installed only if it is signed by the project. This one still has to be installed by hand, the next ones do not.
- **Plugins page:** the list on the left, the chosen plugin on the right, with icons, a description, screenshots and what is new in an update. The Tools page looks the same.
- **Settings in one look:** every page is built the same way. Keyboard shortcuts are in groups; click a shortcut to change it.
- Git: added and removed lines of a difference are green and red in every theme.
- A minimized window comes back from the taskbar at the first click; sometimes it took two.
- "Check for updates" no longer says "you have the latest version" when GitHub did not answer.
- Plugins for this version: Russian Language Pack 1.9.0.

## New in 0.8.0

- **Server sync no longer loses files (update the Server Sync plugin to 1.3.0).** A file somebody changed on the server while your preview was open was overwritten or deleted by "Run"; now it becomes a conflict, and you choose. Also: when a server refuses to replace a file, the old one stays; a server profile pointed at another folder no longer offers to delete the files that are not there; a local folder that became a link or cannot be read is left alone on the server; server names that differ only in case are skipped with a note.
- Server sync: a wrong FTPS password is reported at once, not after a minute.
- Claude Code opens again after its terminal tab is closed; before, only after restarting the IDE. The temporary file with your MCP servers, which can hold keys, is removed when the tab is closed or the IDE exits.
- The window adapts to its size: the side islands get narrower, then fold, and come back when there is room; it works from 720×480. The size and place of the window are remembered. The whole gap between islands can be dragged.
- Settings → Plugins: a search field, "Installed" and "Catalog" tabs, updates on top, switches to turn plugins on and off. A plugin update that waits for a restart says so and has a "Restart Atoll" button.
- The icon of a closed side panel is no longer lit.
- No telemetry, now in writing: [what goes over the network, and when](https://github.com/atoll-ide/atoll/blob/main/docs/PRIVACY.md).
- This release is built on GitHub from the public source ([how](https://github.com/atoll-ide/atoll/blob/main/.github/workflows/release.yml)).
- Plugins for this version: Server Sync 1.3.0, AI Agents 0.6.1, Russian Language Pack 1.8.0. They work in 0.7.0 too.

## New in 0.7.0

- A proxy for the IDE: the new **Xray** plugin (Settings → Plugins). Paste the subscription address your provider gave you, a vless, vmess, trojan or ss link, or an Xray client config, choose a server and connect. The IDE's downloads, git over https, npm, the agents of the Agents panel and terminals opened after connecting go through it; the rest of the computer does not, and no system setting is changed. Xray-core (MPL-2.0, about 16 MB) is installed into the IDE's folder after you agree.
- The panel shows the country sites see you in (one request to cloudflare.com when you connect or press "Check"). When the connection breaks, nothing silently goes around the proxy: the IDE asks whether to reconnect or work without it.
- Links and subscription addresses are kept encrypted, the key is in Windows Credential Manager; the proxy listens only on this computer.
- Not through the proxy: SSH and SFTP, the web commands of Windows PowerShell 5.1, and programs that ignore `HTTP_PROXY`. Terminals already open keep the old connection: open new ones, for Claude Code too.
- An ordinary http proxy can be set without the plugin: Settings → Tools → "Proxy server".
- An agent that was running when the proxy came or went starts again with the next question; the conversation goes on.
- For plugin authors: plugin API 7 — `IIdeHost.UseProxy` and `ProxyChanged`.
- Plugins for this version: Xray 1.0.0, AI Agents 0.6.0, Russian Language Pack 1.7.0. They need 0.7.0; an older IDE keeps the versions it has.

## New in 0.6.0

- Debugging web pages in Chrome and Edge, with the same js-debug as Node.js (nothing new to download): F5 on an `.html` file opens it in Chrome, or in Edge when there is no Chrome, and stops at breakpoints in its scripts and in `<script>` blocks. Breakpoints can be set in `.js`, `.ts`, `.jsx` and `.tsx` files; a React or Vite app is opened by a configuration with its address ("Chrome: Open Address" in "Edit Debug Configurations"), or attached to a browser started with a debugging port. Ctrl+F5 on a page opens it without debugging.
- The browser gets its own profile in the IDE's folder, never yours, and keeps it between sessions, so a login to a local site stays.
- F5 on a file whose debugger comes with a plugin that is off or not installed offers that plugin.
- The ▶ button offers debugging, and the Debug panel is there, as soon as a language plugin with a debugger is on — not only after the first F5.
- Language servers and the Codex and Claude agents are installed from lock files the plugins ship: every package of the tree has a fixed version and is checked by its SHA-512, so a changed or newer package on npm is never picked up. Servers installed by an earlier version are installed again once, the next time they are needed.
- Fixed: a debugging session went on for a few seconds after the program or the browser was gone; launch configurations of VS Code with `"type": "chrome"` or `"node"` made js-debug fail; a debugger's error filled the status bar with its stack trace.
- Plugins for this version: TypeScript and JavaScript 1.4.0 (browser debugging), CSS and HTML 1.3.0, JSON and YAML 1.2.0, PHP and Python 1.7.0, AI Agents 0.5.1, Russian Language Pack 1.6.0. In 0.5.0 they keep working; the browser profile, Edge and the lock files need 0.6.0.

## New in 0.5.0

- Debugging (F5) for Python, C#, C and C++, JavaScript and TypeScript (Node.js), PHP and PowerShell — through the Debug Adapter Protocol, with the debugger each language plugin brings: breakpoints in the margin (F9; conditions and logpoints from the right click), stepping (F10, F11, Shift+F11), the Debug panel with variables, watch, call stack, breakpoints and a console to evaluate expressions, values on hover, exception switches. Ctrl+F5 runs without debugging, Ctrl+Shift+F5 restarts.
- Debuggers: debugpy (Python, needs Python on the computer), netcoredbg (C#; builds the project first), lldb-dap from the free compiler (C and C++; a file is compiled with debug info first), js-debug (Node.js, on the IDE's Node.js), php-debug with Xdebug (PHP, see below), PowerShell Editor Services (PowerShell; the same server as the hints, nothing more to download). Each is installed into the IDE's folder on the first F5, after you see what is downloaded. Microsoft's own debuggers (vsdbg) are not used: their license allows them only in Microsoft's products.
- `.ide/launch.json` in the format of VS Code's `launch.json`: your configurations appear in the ▶ list, "Edit Debug Configurations" creates the file with the language's ready-made ones (e.g. attach to a running Python or Node.js program, listen for Xdebug); a C or C++ program built your way (CMake, make) is debugged by its path in `program`.
- The program runs in a terminal tab "🐞 file", so it can read the keyboard; the tab stays after it ends, with the exit code.
- PHP: debugging needs a PHP with Xdebug — XAMPP, Laragon, Local and the like have it. The PHP the IDE installs (8.6) has none yet (Xdebug for PHP 8.6 on Windows is not out), and the IDE says so instead of running without stopping. "PHP: Listen for Xdebug" waits for a web page with Xdebug, e.g. a WordPress site on a local server.
- Debugging runs the project's code: only in a trusted folder, as running does.
- Fixed: the IDE's PHP set `PHPRC` for every process the IDE started, so another PHP (with Xdebug) read the IDE's settings.
- Plugins for this version: C/C++ 1.6.0, C# 1.5.0, PHP 1.6.0, PowerShell 1.3.0, Python 1.6.0, TypeScript and JavaScript 1.3.0, Russian Language Pack 1.5.0. They work in 0.4.0 too, without debugging.

## New in 0.4.0

- Files changed on disk by someone else — Claude Code or another agent in a terminal, a script, another editor — show up in their tabs by themselves: a tab without unsaved edits takes the new text (Ctrl+Z brings the previous one back), a tab with unsaved edits asks whether to load the file or keep yours. A later save no longer overwrites what was written meanwhile.
- Claude Code in a terminal tab: "New Conversation", "Continue the Last Conversation" or "Choose a Conversation…" (the agent menu and the command palette); your MCP servers from "⋯ → MCP Servers" go to Claude Code too.
- Other AI agents from the ACP registry: agent menu → "Other Agents (ACP Registry)…" — Gemini CLI, GitHub Copilot, Grok, Qwen Code, OpenCode, goose and more, each with its maker, license and the models it works with (OpenCode, Cline and Qwen Code also work with OpenRouter and local models through Ollama or LM Studio). An agent is installed into the IDE's folder after you see what is downloaded: an npm package at the registry's version, or an archive checked against the registry's SHA-256.
- WordPress plugin (in the catalog and in the "PHP and WordPress" bundle): in a WordPress site, theme or plugin folder — hints for WordPress functions, classes and hooks, `wp-` snippets, a check against the WordPress Coding Standards on open and save with "Fix the File" (phpcbf), WP-CLI commands, and the Hooks tab with every action and filter of the folder. PHP_CodeSniffer and WP-CLI run only in a trusted folder.
- Fixed: updating a plugin whose code is loaded started a second copy of it (two agent panels); now the update waits for a restart.
- Plugins for this version: WordPress 1.0.0 and Russian Language Pack 1.4.0 need Atoll 0.4.0; AI Agents 0.5.0 and PHP 1.5.0 work in 0.3.0 too.

## New in 0.3.0

- A stricter look: drawn line icons instead of font symbols everywhere (Git, file tree, tabs, problems, agents, server sync), one row of tools in the Git tab, quieter strips above the editor, calmer corners (6 px by default; the slider in Appearance still goes up).
- One set of font sizes across the IDE: lists, menus, popups, tooltips and buttons no longer stand out, and titles follow the density setting.
- Menus and fields in the theme's colors: thin separators, check boxes with a visible check, fields that keep their color when focused.
- Git: merge and rebase from the branch list (right click a branch). When git stops on conflicts — a merge, rebase, cherry-pick or revert — a strip above the changes shows where it is, with Continue, Skip and Undo; uncommitted changes are put aside for the time of it and come back after.
- AI agents: MCP servers — your own list (`mcp.json`, from "⋯ → MCP Servers") and the project's `.mcp.json` / `.vscode/mcp.json` (only in a trusted folder, after you approve exactly what runs). Past conversations of the folder: "⋯ → Past Conversations…" opens one to go on with it. Files dragged from Explorer onto the chat go along with the message.
- Fixed: a vertical line at column 80 in the editor while the ruler was off.
- Plugins for this version need Atoll 0.3.0: Git 1.3.0, AI Agents 0.4.0, Server Sync 1.2.0, Russian Language Pack 1.3.0 (Atoll 0.2.x keeps the versions it has).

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

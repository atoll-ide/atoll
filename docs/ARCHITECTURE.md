# How Atoll IDE works

A map of the project: what the IDE is made of, what it is built on and why, and how the main actions travel through the code.
Read it top to bottom; a glossary is at the end. Paths are relative to the repository root.

## 1. In short

Atoll is a desktop application in **C#** (.NET 10) with a UI built on **Avalonia**. It has:

- **a small core** — the window, editor, files, search, command palette, themes, terminal;
- **plugins** — everything else: Git, languages, server sync, AI agents. A disabled plugin is not loaded at all;
- **external programs** — heavy work (language servers, agents) runs in separate processes; the IDE talks to them with messages.

```
┌──────────────────────────── Atoll.exe (one process) ──────────────────────────────┐
│                                                                                   │
│  Atoll.App  — window, editor, tabs, file tree, terminal, theme, plugin loading    │
│      │ implements                                                                 │
│      ▼                                                                            │
│  Atoll.Sdk  — what the IDE promises plugins (IIdeHost, IEditorService, plugin.json)│
│      ▲ used by                                                                    │
│  plugins with code: Git, MarkdownPreview, Sftp, Agents, WordPress (in-process)    │
│                                                                                   │
│  Atoll.Languages — shared language engine (LSP client, server installation)       │
│  Atoll.Core      — everything without a window: files, search, settings, JSON-RPC │
└───────────────┬──────────────────────────┬────────────────────────────────────────┘
                │ stdio, JSON-RPC          │ ConPTY
   ┌────────────┴───────────┐   ┌──────────┴──────────┐
   │ language servers (LSP) │   │ PowerShell, cmd,    │
   │ agents (ACP: Codex)    │   │ Git Bash, Claude    │
   │ extensions (Todo)      │   │ Code (terminal)     │
   └────────────────────────┘   └─────────────────────┘
```

## 2. Technologies and why

| What | With | Why |
|---|---|---|
| Language and platform | C#, .NET 10 (LTS) | Fast, garbage-collected, good tooling; one program for Windows now, Linux/macOS later. |
| UI | Avalonia 12 | Draws its own controls (instead of using the OS ones), so the "islands" look can be exactly what we want; runs on every OS. Confirmed by a prototype in November 2026. |
| Text editor | AvaloniaEdit | A ready code editor for Avalonia (a descendant of SharpDevelop's editor). A 50 MB file opens and scrolls — this was checked first. |
| Highlighting | TextMate grammars (TextMateSharp) | The same format as VS Code: language grammars can be taken as they are. |
| Language smarts | LSP — Language Server Protocol | A standard: one server (TypeScript, Python, C#…) works in any editor, so we don't write language analysis ourselves. |
| AI agents | ACP — Agent Client Protocol | The same idea for agents: Codex connects through the `codex-acp` adapter. |
| Talking to processes | JSON-RPC 2.0 over stdin/stdout | LSP, ACP and our own extensions are all built on it — one implementation for everything (`src/Atoll.Core/Rpc`). |
| Terminal | ConPTY (Porta.Pty) + a terminal control (SvcSystems.UI.Terminal) | ConPTY is the Windows mechanism for a "real" terminal: colors, cursor, full-screen programs. |
| Theme colors | OKLCH | A color space where lightness matches what the eye sees: the whole palette can be derived from three colors equally well for any hue. |
| Markdown | Markdig | Markdown parsing for the preview. |
| SFTP / FTPS | SSH.NET, FluentFTP | Proven protocol libraries. |
| Tests | xUnit | The .NET standard. About 950 tests: `dotnet test Atoll.slnx`. |

Why not Electron (like VS Code): it brings a whole browser — more memory and a slower start, while speed and lightness are priority #2 for this project.

## 3. Projects and the dependency rule

```
Atoll.Core  ←  Atoll.Sdk  ←  Atoll.Languages  ←  Atoll.App
     ↑             ↑                                  │
     └─────────────┴──── plugins (plugins/*) ─────────┘ (App only loads them)
```

"←" means "depends on". The main rule: **the lower the layer, the less it knows.**

- **`src/Atoll.Core`** — no window, no Avalonia. Files and encodings (`Files/`), search (`Search/`), settings and session (`Settings/`), editing rules (`Editing/`), JSON-RPC (`Rpc/`), language registry (`Languages/`), compiler discovery (`Toolchain/`), plugin catalog (`Plugins/`), secret storage (`Security/`). Everything here can be tested without opening a window, so logic goes here whenever possible.
- **`src/Atoll.Sdk`** — the contract between the IDE and plugins: `IIdePlugin` (what a plugin does: `Activate`, `Deactivate`), `IIdeHost` (what the IDE gives a plugin: panels, commands, banners, tabs, terminal, folder trust), `IEditorService` (open documents, changes, completion, diagnostics), `IdeApi` (its version). Plugins use this and the types marked `[PluginApi]` in Atoll.Core and Atoll.Languages, so everything else can be rebuilt without breaking them: [plugin-api.md](plugin-api.md).
- **`src/Atoll.Languages`** — the engine shared by all language plugins: the LSP client, starting and installing servers, snippets, word completion.
- **`src/Atoll.App`** — the application itself: the window and everything on screen.
- **`plugins/`** — plugins. With code: `Git`, `MarkdownPreview`, `Sftp`, `Agents`, `WordPress`, `Todo` (an example of an extension in a separate process). Data only: `lang-*` (languages).
- **`tests/`** — tests per project. A good way to understand a class is to open its test: it shows how the class is meant to be used.

## 4. How the IDE starts

Every window is a process of its own with one project. Which windows are open is in the data folder (`Atoll.Core/Windows/OpenWindows`), and they talk over named pipes (`src/Atoll.App/WindowLink.cs`). A new start first decides (`StartPlan`): become a window, or hand its folder or file to a window that is open. Files that belong to all windows are written through `SharedJson` (only one's own changes, merged into the file as it is now) or under a `SharedLock`; code that keeps such a file in memory and writes it whole would lose what another window has changed.

1. **`src/Atoll.App/Program.cs` → `Main`.** Makes the IDE's own folder the process's current folder (security: otherwise Windows would run `git.exe` from a foreign project's folder), puts the IDE's programs on its own process's `PATH` and starts Avalonia.
2. **`App.axaml(.cs)`** — the Avalonia application: shared styles, creates the main window.
3. **`MainWindow.axaml.cs`, constructor** — calls `InitFind()`, `InitTerminal()`, `InitPlugins()`, `InitBackups()`… in turn. Each `Init…` lives in its own `MainWindow.<Area>.cs` file.
4. **The `Opened` event** (the window is shown) → `RestoreSessionAsync()` (last time's folder and tabs) → `RestoreBackupsAsync()` (unsaved edits after a crash) → the status line "Ready · started in N ms".

**Why `MainWindow` is split into 35 files.** It is one class (`partial class` — C# lets a class span several files), just a very large one. Each file is one area: `MainWindow.Files.cs` — tabs and saving, `MainWindow.Terminal.cs` — the terminal, `MainWindow.Plugins.cs` — plugins and the `IIdeHost` implementation, `MainWindow.Theme.cs` — the theme, and so on. Looking for where the window does something? Start with the file names.

**The UI thread.** Everything that touches the screen must run on one thread — the UI thread (almost every UI library works this way). Long work (reading a file, searching, snapshotting a folder) runs in the background with `Task.Run`, and the result comes back to the UI thread with `await` or `Dispatcher.UIThread.Post`. If the window freezes, almost always something does long work on the UI thread.

## 5. How the main actions travel

### Opening a file

1. A click in the tree (`Workspace/FileTree.cs`) or Ctrl+P → `MainWindow.Files.cs: OpenFileAsync(path)`.
2. In the background, `Core/Files/TextFile.Read` detects the encoding (UTF-8/UTF-16, BOM) and line endings, so the file can later be saved **exactly as it was**.
3. On the UI thread: a `TextDocument` (AvaloniaEdit's document), a tab `Editor/EditorTab.cs` (`EditorTab.ForFile`), and a wrapper for plugins `Editor/EditorDocument.cs`.
4. `SyntaxHighlighter.Detect` picks a grammar by extension; files over 10 MB get no highlighting.
5. `AddTab` → `Activate` (the document goes into the editor) → `_editorService.NotifyOpened` — plugins and the language engine learn about the file.

### Typing

1. AvaloniaEdit changes the `TextDocument` → `TextChanged` event.
2. `SetDirty` (`MainWindow.EditorGroups.cs`) — the "unsaved" dot on the tab; `OnDirtyChanged` (`MainWindow.Backups.cs`) also schedules a background copy of the edits.
3. `EditorService` reports the change → `LanguageHost` → the language server gets `textDocument/didChange` and soon sends diagnostics (squiggles, `Editor/DiagnosticsView.cs`).
4. TextMate highlighting recolors only the changed lines.
5. Completion while typing — `Editor/CodeCompletionController.cs`: collects items from the server, snippets and the file's words, and ranks them (`Core/Editing/CodeCompletion.cs`).

### Saving (Ctrl+S)

`MainWindow.Files.cs: SaveAsync` → formatting, if enabled → in the background `TextFile.Save` in the original encoding → `UndoStack.MarkAsOriginalFile()` (the "unsaved" dot goes out) → the `FileSaved` event → plugins react (Git updates the changed-line marks).

### Loading a plugin

1. At startup `Plugins/PluginManager.cs` reads `plugin.json` in every `plugins\*` folder next to the IDE and in `%APPDATA%\Atoll\plugins\` (downloaded plugins win over built-in ones).
2. A plugin with code: its `.dll` is loaded into the process, into a context of its own (`Core/Plugins/PluginLoadContext`: the IDE's assemblies and Avalonia are shared, other libraries come from the plugin's folder), the class from `entryType` is created and `Activate(IIdeHost host)` is called.
3. In `Activate` the plugin registers what it does: `host.AddSidePanel(...)` (an icon and a panel), `host.AddCommand(...)` (a palette command), event subscriptions. Everything that returned an `IDisposable` is disposed in `Deactivate`.
4. A data-only plugin (`lang-*`) runs nothing: `Core/Languages/LanguageRegistry` reads its `contributes` (languages, grammars, snippets, servers).
5. `apiVersion` in `plugin.json` protects against an older IDE: a plugin written for API 3 is not loaded by an IDE with API 2; it shows "needs a newer IDE" instead. The rules are in [plugin-api.md](plugin-api.md).

The simplest example is `plugins/MarkdownPreview`. The "separate process" example is `plugins/Todo` (a plain .exe that talks to the IDE over JSON-RPC; the protocol is in `docs/extensions.md`).

### Language server (LSP)

1. A language plugin declares a server in `plugin.json` (for example, `typescript-language-server` from npm).
2. On the first file of the language, `Languages/Lsp/ServerInstaller.cs` installs it — only with the user's consent — into `%APPDATA%\Atoll\packages`, using the IDE's own Node.js (`NodeRuntime.cs`).
3. `LanguageServerManager` starts the process; `LspClient` talks to it through `Core/Rpc/RpcConnection` (messages with a `Content-Length` header).
4. An idle server is stopped. While a folder is not trusted, servers do not start (`MainWindow.Trust.cs`).

### AI agent (Codex)

1. The "Agents" panel (`plugins/Agents/Chat/ChatPanel.cs`) → `ChatController` → `Setup/AgentConnection` starts the `codex-acp` adapter (with the IDE's Node.js) and the user's own `codex.exe` (`Setup/CodexLocator.cs`).
2. `Acp/AcpClient.cs` — the ACP protocol on top of the same `RpcConnection`, one message per line.
3. The agent streams updates (text, commands, a plan) → `Acp/Transcript.cs` builds the conversation → the panel draws it.
4. Before and after each turn `Review/TurnReview.cs` snapshots the folder (`SnapshotStore`: sizes, times, copies of text files in "packs") → a "N files changed" card with undo.
5. Claude Code is not used through the chat but as the official program in a terminal tab (`ClaudeCodeTerminal.cs`): Anthropic's terms do not allow third-party products to use a Claude subscription sign-in.

### Terminal

`MainWindow.Terminal.cs` → `Core/Terminal/ShellDetector` finds PowerShell, cmd, Git Bash, WSL → `Terminals/TerminalSession.cs` starts the shell through ConPTY (Porta.Pty) and shows it in the terminal control. `Core/Terminal/ShellIntegration` adds marks to the shell (OSC 133/633 codes), so the IDE knows where the prompt and the current folder are — terminal completion is built on this.

### Theme

`Theme/ThemeColors.cs` — three base colors (background, text, accent), syntax colors and shape (corner radius, gap, density) → `Theme/ThemeEngine.cs` derives the whole palette in OKLCH → puts the colors into the window's resources named `Ide.*` (`Ide.Accent`, `Ide.Border`…) → controls use them as `DynamicResource` and recolor themselves when the theme changes. Want to change the color of something? Look for its `Ide.…` resource.

## 6. Where user data lives

`%APPDATA%\Atoll\` (for testing it is replaced with the `ATOLL_DATA_DIR` environment variable — a separate test profile):

- `settings.json` — settings, and the state of the window closed last; `theme.json`, `keybindings.json`;
- `sessions\` — tabs, panels and window size by project; `windows\` — which windows are open now;
- `plugins\` — downloaded plugins, `packages\` and `runtime\node\` — language servers and Node.js;
- `extensions\<id>\` — plugin data (agent snapshots, agent choice);
- `backups\` — copies of unsaved edits;
- `logs\errors.log` — internal errors (the IDE logs them and keeps going).

## 7. Finding your way in the code

- **By file name.** `MainWindow.<Area>.cs`, the `Editor/`, `Terminals/`, `Theme/` folders — the names say what is inside.
- **By on-screen text.** See a label in the IDE — search for it across the project (Ctrl+Shift+F); it leads straight to the place that shows it.
- **Through tests.** `tests/<Project>.Tests/<Class>Tests.cs` — how a class is meant to work, on short examples.
- **Through comments.** Classes and important methods have `/// <summary>`: what it is for and why it is done this way.
- **Go to definition** (F12 in VS Code / Visual Studio / Rider) and **Find all references** (Shift+F12) — the main way to walk through unfamiliar code.

## 8. Glossary

| Term | Meaning |
|---|---|
| **partial class** | A C# class written across several files (this is how `MainWindow` is made). |
| **async / await, Task** | A way to wait for long work without freezing the window. `Task.Run` — do it in the background. |
| **UI thread, Dispatcher** | The only thread allowed to touch the window's controls; `Dispatcher.UIThread.Post` — "run this there". |
| **XAML / .axaml** | Avalonia's UI markup (like HTML for a window); `.axaml.cs` is the code behind it. Part of the UI is built directly in C# (plugin panels). |
| **Resource, DynamicResource** | A named value (a color, a size) in the window; controls follow it and change with the theme. |
| **Event** | "Subscribe and you'll be told": `document.TextChanged += ...`. |
| **IDisposable** | Something that must be closed: a file, a process, a command registration. `using` closes it automatically. |
| **Assembly (.dll), AssemblyLoadContext** | Compiled code; a plugin with code is a .dll the IDE loads. |
| **JSON-RPC** | Messages like "call method X with parameters Y" / "here is the answer", in JSON. |
| **stdio** | A process's standard input and output — the IDE "talks" to servers and agents through them. |
| **LSP** | The editor ↔ language server protocol: completion, diagnostics, go to definition. |
| **ACP** | The editor ↔ AI agent protocol. |
| **TextMate grammar** | Highlighting rules made of regular expressions (a format from the TextMate editor, used by VS Code). |
| **ConPTY** | The Windows mechanism through which a program sees a "real" terminal. |
| **OKLCH** | A color space: lightness (L), chroma (C), hue (H) — the way the eye sees them. |
| **npm, Node.js** | The JavaScript package manager and runtime — many language servers and adapters are written in JS. |

## 9. Where to go next

- Step through one path from section 5 in a debugger (opening a file is a good start): a breakpoint in `OpenFileAsync`, then step by step.
- Read a small plugin end to end: `plugins/MarkdownPreview`.
- Writing a plugin or an extension: `docs/extensions.md`.

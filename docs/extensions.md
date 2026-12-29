# Extensions as separate programs

An extension is an ordinary program in any language. The IDE starts it when it is needed and talks to it over stdin/stdout with JSON-RPC 2.0. An extension describes its tabs as data, and the IDE draws them with its own controls: the style and theme are the same everywhere, there are no web pages.

How the protocol and `plugin.json` may change: [plugin-api.md](plugin-api.md).

Example: [`plugins/Todo`](../plugins/Todo) — a "TODO" tab in C# (~300 lines).

## Package

A folder (or a `.zip` of it) with `plugin.json` at the root and the program next to it:

```json
{
  "id": "todo",
  "name": "TODO",
  "summary": "One line for the list of plugins",
  "description": "What it does, in a sentence or two; shown when the plugin is chosen on the Plugins page.",
  "icon": "M 4 6.5 L 20 6.5 …",
  "changes": "What is new in this version; shown to those who are offered the update.",
  "version": "1.0.0",
  "apiVersion": 2,
  "process": {
    "command": "TodoExtension.exe",
    "args": [],
    "keepAlive": false
  },
  "activation": [],
  "contributes": {
    "commands": [ { "id": "todo.refresh", "title": "TODO: Refresh", "key": "Ctrl+Alt+T" } ],
    "views": [ { "id": "todo.list", "title": "TODO", "toolTip": "…", "location": "side", "icon": "M 4 6.5 L 20 6.5 …" } ]
  }
}
```

`summary` (up to about 60 characters), `icon` and `changes` are optional. The `icon` is a line drawing — SVG path data in a 24×24 box, in the theme's color, like the icon of a tab — or up to three characters (`"C#"`). An older IDE ignores them.

Put a `README.md` next to `plugin.json`: the Plugins page shows it when the plugin is chosen, and the catalog carries it, so it is read before an install too. Headings, lists, **bold**, *italic*, `code`, code blocks and `https` links work; pictures, tables and HTML do not, and only the first 32 KB are read. What to write: what it does, how to start, what is downloaded, limits. The files, servers, debuggers, programs and commands of the plugin are listed below it by themselves. A language pack translates it with `readme/<plugin id>.md`.

`screenshots` (up to 6) are shown above it: `[ { "file": "panel.webp", "caption": "What it shows" } ]`. They are for the catalog only and are not put into the package: `python -I tools/pack_plugins.py --out <folder> --screenshots <pictures>` takes them from `<pictures>/<plugin id>/`, writes their SHA-256 into `index.json` and copies them to `<folder>/screenshots/`, to be published next to it. PNG or WebP, at most 1 MB and 4096 pixels a side; lossless WebP of a window of about 1240×760 takes 25–55 KB. The IDE fetches a picture when the plugin's page is opened.

- `id` — lowercase Latin letters, digits, dot, hyphen.
- `apiVersion` — 2 (with it an older IDE says "needs a newer IDE" instead of ignoring the extension).
- `process.command` — a file in the plugin folder (`bin/tool.exe`), or, if there is no such file, a command from PATH (`node`, `python`). `args` — arguments; the working folder is the plugin folder, so `"command": "node", "args": ["main.js"]` works.
- `process.keepAlive` — do not stop when idle (the extension watches something by itself).
- `activation` — when to start without being called: `onStartup` (right after the IDE starts), `onLanguage:<id>` (a file of this language is opened; ids as in VS Code: `python`, `typescript`). Commands and tabs start the process without this.
- `contributes.commands` — commands in the palette (Ctrl+Shift+P); `key` — an optional key binding.
- `contributes.views` — tabs: `location` `side` (a side island panel, the default: an icon in the column at the window edge; the user can move it to the right island) or `editor` (a tab next to the files, opened by a command with its title). `icon` — the panel icon: SVG path data in a 24×24 box, drawn as a line in the theme color (without an icon — the first letter of the title).

Commands and tabs are visible as soon as the plugin is enabled; the process does not start then.

### Running a file (`contributes.runners`)

How Run (F5) runs a file of the plugin's language. The command runs in its own terminal tab (keyboard input works), with the same environment as the IDE's terminal.

```json
"contributes": {
  "runners": [
    { "language": "python", "name": "Python", "command": "python", "args": [ "${file}" ] },
    { "language": "c", "name": "C", "command": "${fileDirname}/${fileBasenameNoExtension}.exe",
      "build": { "command": "clang", "args": [ "${file}", "-o", "${fileDirname}/${fileBasenameNoExtension}.exe" ] } }
  ]
}
```

- `language` — a language id from `contributes.languages`. If two plugins describe one language, the first one is used.
- `compilers` — instead of `build`, when building depends on the C/C++ compiler: `{ "llvm-mingw": { "command": "clang++", "args": [ … ] }, "msvc": { "command": "cl", "args": [ … ] } }`. The IDE takes the step for the default compiler (Settings → Tools → C++), and for MSVC first sets up its environment (`vcvarsall.bat`).
- `build` — a step before running (compiling): the run starts only if it succeeded.
- `cwd` — the working folder (the file's folder by default).
- Variables: `${file}`, `${fileDirname}`, `${fileBasename}`, `${fileBasenameNoExtension}`, `${fileExtname}`, `${relativeFile}`, `${workspaceFolder}`, `${env:NAME}`. An unknown variable is an error, not an empty string.

Some configurations the IDE finds in the project by itself: `CMakeLists.txt` → "CMake: configure" and "CMake: build" (Ninja, Debug, `compile_commands.json`, the default compiler, the `build` folder); presets from `CMakePresets.json` → "CMake (name): configure / build"; `.sln`/`.slnx` with C++ projects → "MSBuild: build …" in the MSVC environment, without them → "dotnet: build …"; `package.json` → its scripts, "npm: dev" (npm, pnpm, yarn or bun: `packageManager`, else the lock file), with the packages of `workspaces` and `pnpm-workspace.yaml` in submenus. F5 debugs a script with the enabled debugger that answers to the type `node`: it gets VS Code's `runtimeExecutable`, `runtimeArgs` and `cwd`. After a failed run, F8 / Shift+F8 go through the error locations in the output (clang/gcc, MSVC, the C# compiler, Python, PHP, Node).

The user writes the project's own configurations in `.ide/run.json`: `name`, `command`, `args`, `cwd` (the project folder by default), `env`, `before` (the name of a configuration that runs first: a build). Comments and trailing commas are allowed.

### Programs a language needs (`contributes.tools`)

Any plugin (usually a language plugin) can declare programs without which the language cannot run: PHP, Python, CMake… The IDE first looks for the program on the computer (PATH and copies inside Visual Studio). If it is not there or older than `minVersion`, the IDE offers to download a portable archive. Nothing is downloaded without the user's consent.

```json
"contributes": {
  "tools": [
    {
      "id": "php", "name": "PHP", "version": "8.4.14",
      "executable": "php.exe",
      "minVersion": "8.1",
      "path": [ "." ],
      "description": "Runs PHP files. Shown on the Tools page.",
      "license": "https://www.php.net/license/",
      "notice": "Needs the Visual C++ Redistributable.",
      "downloads": { "win-x64": { "url": "https://…/php-8.4.14-Win32-vs17-x64.zip", "sha256": "…", "size": 32000000 } }
    }
  ]
}
```

- `id` and `version` become the folder name `%APPDATA%\Atoll\tools\<id>@<version>\`: Latin letters, digits, `-`, `_`, `.`, `+` are allowed.
- `executable` — the main program inside the unpacked archive (`bin/cmake.exe`). It is used to check that the installation succeeded and to look for a copy on the computer (other names can be given in `systemNames`). The IDE learns the version by running it with `versionArgs` (`--version` by default).
- `downloads` — an archive for each platform (`win-x64`, `win-arm64`…): `.zip`, `.tar.gz` or the program itself. If the archive has one common top folder, it is stripped. `exclude` — paths inside the archive that are not unpacked.
- `path` — folders that go on PATH (by default the folder of `executable`). `env` — environment variables; `${toolDir}` is replaced with the program's folder. Set them only when the program cannot work without them: every process the IDE starts gets them, other copies of the program included (a `PHPRC` made a PHP from XAMPP read the IDE's `php.ini`).
- `files` — files that are not in the archive: `{ "path": "php.ini", "lines": [ "extension_dir = \"${toolDir}\\ext\"", … ] }`. They are written after unpacking and only if the file does not exist yet, so the user's edits survive.
- `launchers` — short commands: `{ "name": "composer", "command": "php", "args": [ "${toolDir}/composer.phar" ] }` becomes `composer.cmd` (for cmd and PowerShell) and `composer` (for Git Bash) in the program's folder.
- `requires` — ids of programs this one cannot work without (Composer → PHP). They are declared in the same plugin and installed first, on one consent.
- `releases` — instead of `downloads`, when the program is released often: `{ "kind": "dotnet-sdk", "channel": "10.0", "size": 303618098 }`. The IDE finds the channel's latest release at install time from the official metadata (for .NET — `builds.dotnet.microsoft.com/dotnet/release-metadata/<channel>/releases.json`: the link and the archive's SHA-512). `version` is then the channel name, `size` — an approximate size for the consent prompt. Supported: `dotnet-sdk` and `python` (the index used by the Python install manager: `www.python.org/ftp/python/index-windows.json`; the latest stable release of the `channel` branch, the full `.zip` build, SHA-256).
- `parts` — more archives unpacked into subfolders after the main one, each checked by its own SHA-256: `{ "path": "standards/wpcs", "url": "https://…/3.4.1.zip", "sha256": "…", "size": 338052 }`. For a program and what only works together with it (PHP_CodeSniffer and the WordPress standards): they are installed and removed as one program, after one consent, and the size shown is the sum.
- `beforeRemove` — arguments the program is run with before its folder is removed, to stop whatever holds its files. For .NET it is `[ "build-server", "shutdown" ]`.
- After installation the `.exe` is run with `versionArgs`. If the program does not start (for example, the Visual C++ Redistributable is missing), the user sees this at once, together with the `notice` text.
- The IDE's programs are visible only to the IDE's own processes: terminals, language servers, extensions, runs. The system PATH is not changed.
- If two plugins declare the same program, the first description is used. An installed program stays when its plugin is disabled; it is removed on the Tools page.

A plugin with code (API version 6) gets at the IDE's programs through the host: `IIdeHost.FindTool(id)` gives the folder of the IDE's copy (or null), `IIdeHost.EnsureToolAsync(id, reason)` asks with the strip above the editor when it is missing and gives the folder after installing (null if the user said no).

### Debugging (`contributes.debuggers`)

A language plugin declares its debugger: a program that speaks the Debug Adapter Protocol (DAP). The IDE has one DAP client and one UI for all languages — breakpoints, the Debug panel (variables, watch, call stack, breakpoints, exceptions, console), stepping, values on hover. F5 debugs the current file when its language has a debugger, Ctrl+F5 runs it without debugging, Shift+F5 stops, F9 sets a breakpoint, F10/F11/Shift+F11 step. Debugging starts only in a trusted folder.

```json
"contributes": {
  "debuggers": [
    {
      "type": "debugpy", "aliases": [ "python" ], "label": "Python (debugpy)",
      "languages": [ "python" ],
      "command": "python", "args": [ "-m", "debugpy.adapter" ],
      "env": { "PYTHONPATH": "${toolDir:debugpy}" },
      "tools": [ "debugpy" ],
      "initialConfigurations": [
        { "name": "Python: Current File", "type": "debugpy", "request": "launch", "program": "${file}", "console": "integratedTerminal" }
      ]
    }
  ]
}
```

- `type` — the `type` of launch configurations, as in VS Code (`debugpy`, `coreclr`, `lldb-dap`, `pwa-node`, `pwa-chrome`, `php`); `aliases` — other types that mean the same debugger (the adapter gets `type`). `label` — what the IDE shows.
- `languages` — language ids whose files F5 debugs with it; such files get the breakpoint column.
- `breakpointLanguages` — languages whose files only take breakpoints: a `.tsx` file is part of a page and is debugged through a configuration that opens the page.
- `preferredIf` — files of which one must exist for F5 to choose this debugger when several debug the language (`${env:ProgramFiles}\\Google\\Chrome\\Application\\chrome.exe`); without a match the first one is used.
- `defaults` — values for keys a configuration does not have. `${dataDir}` is a folder of the IDE kept between sessions (a browser's profile), for `launch` only. A value with `${workspaceFolder}` is left out when no folder is open.
- `command`, `args`, `env` — how to start the adapter. Variables: `${pluginDir}`, `${toolDir:<tool id>}` (the IDE's copy of a program from `contributes.tools`), `${node}` (the IDE's Node.js, else the one on PATH; if there is none, the IDE offers to download it), `${port}` (with `server`), `${pipe}` (with `console`), `${serverDir}`, `${serverData}`, `${serverHost}` (with `languageServer`).
- `tools` — programs from `contributes.tools` that must be installed first; the IDE asks with the strip above the editor on the first F5.
- `initialConfigurations` — configurations in the format of VS Code's `launch.json`. F5 on a file uses the first `launch` one; "Edit Debug Configurations" writes them all into the project's `.ide/launch.json` to start from. In a configuration, the run variables (`${file}`, `${workspaceFolder}`…) are filled in; any other `${…}` is left for the adapter.
- `server` — the adapter is a TCP server (js-debug): the IDE picks a free port, starts it with `${port}` and connects once it listens. Child sessions the adapter asks for (`startDebugging`) get their own connection to the same port.
- `console` — the adapter is the program's console (PowerShell Editor Services with `-EnableConsoleRepl`): the IDE starts it in the terminal tab "🐞 file", where the program's output and input are, and talks to it over the named pipe `${pipe}`. The adapter is stopped when the session ends; the tab stays. `consoleKeyEvent` — the adapter's event that asks for a key press in that console (`powerShell/sendKeyPress`): the IDE types one character, which the adapter discards.
- `languageServer` — the id of a language server of the same plugin whose files the adapter runs from (PowerShell Editor Services is both): nothing is downloaded twice, a missing server is offered with the usual strip. `${serverDir}` is the server's files, `${serverData}` a folder for the adapter's data, `${serverHost}` the program the server runs in (its `host` list, e.g. pwsh).
- `connectOnAttach` — an `attach` configuration with `connect` or `host`/`port` connects to an adapter that runs inside the program (debugpy `--listen`); nothing is started.
- `prepare` — commands before a file is debugged (compiling): `{ "languages": [ "cpp" ], "command": "clang++", "args": [ "-g", "-O0", "${file}", "-o", "…" ] }`; `preparedProgram` — the program they make, `${prepared}` in a configuration. Debugging starts only if every step succeeded.
- `checks` — what the machine must have before the adapter starts: `{ "id": "xdebug", "when": "program", "command": "${config:runtimeExecutable:php}", "args": [ "${config:runtimeArgs}", "-m" ], "expect": "Xdebug", "message": "this PHP has no Xdebug…" }`. The command runs with the configuration's `env`; if its output lacks `expect`, debugging does not start and a strip shows `message` with "Edit Debug Configurations". `${config:key:fallback}` is a value of the configuration; an argument that is just an array value becomes all its items. `when` — only for configurations that have this key. Ctrl+F5 skips the checks.
- `hiddenExceptionFilters` — exception filters of the adapter not to offer (lldb-dap's Objective-C ones). `exceptionFilterLabels` — labels by filter id where the adapter's own are bare ids (netcoredbg: `{ "all": "All Exceptions" }`), translated by `plugin.<id>.debugger.<type>.exceptionFilter.<filter>`. `startTimeout` — seconds to wait for the adapter (30 by default).
- The adapter runs in the IDE's folder, never the project's. A check's message is translated by the key `plugin.<id>.debugger.<type>.check.<check id>.message`.

The user's own configurations live in `.ide/launch.json` — the format of VS Code's `launch.json` (comments and trailing commas allowed), so examples from a debugger's documentation can be pasted as they are. They show up in the list next to ▶ under "Debug:"; F5 debugs the chosen one.

Pages (the TypeScript and JavaScript plugin): F5 on an `.html` file opens it in Chrome, or in Edge when there is no Chrome, with a browser profile of the IDE. For a site or a dev server (Vite, WordPress) use a configuration with its address: `{ "name": "My site", "type": "chrome", "request": "launch", "url": "http://localhost:5173" }`; `webRoot` is the folder the site's files come from (the project folder by default). To attach, start the browser with `--remote-debugging-port=9222` and its own `--user-data-dir`.

### Settings for another plugin's language server

A plugin with code can lay settings over a language server of a language plugin (API version 6): `IIdeHost.AddLanguageServerSettings("php", settings)`. Objects are merged key by key, arrays are joined without repeats, other values are replaced; a running server gets `workspace/didChangeConfiguration`. Disposing the result takes the settings back. This is how the WordPress plugin adds `"intelephense": { "stubs": [ "wordpress" ] }` in a WordPress folder: the PHP plugin lists Intelephense's default stubs in its own settings, so the WordPress stubs come on top of them instead of replacing them.

### A proxy for the IDE

A plugin with code can send the IDE's traffic through a local http proxy (API version 7): `IIdeHost.UseProxy(new Uri("http://127.0.0.1:8080"))`. The IDE's own downloads follow it at once; processes started from then on get `HTTP_PROXY`, `HTTPS_PROXY`, `NO_PROXY` (this computer, `.local`, `.test`, `.localhost` and what the user already had) and `NODE_USE_ENV_PROXY=1`. Processes already running keep their environment: `IIdeHost.ProxyChanged` tells a plugin to start its own again (the Agents plugin does). It wins over the user's proxy in Settings → Tools; disposing the result takes it back. The Xray plugin works this way.

### UI languages (`contributes.localizations`)

The IDE's own language is English. Other UI languages come as language-pack plugins, shaped like VS Code language packs (`plugins/locale-ru` is the Russian one):

```json
{
  "id": "locale-de", "name": "Deutsch", "version": "1.0.0", "apiVersion": 4,
  "contributes": {
    "localizations": [ {
      "languageId": "de", "languageName": "German", "localizedLanguageName": "Deutsch",
      "translations": [ { "id": "atoll", "path": "translations/atoll.json" } ]
    } ]
  }
}
```

A translation file maps keys to texts. A text that depends on a number gives the plural forms its language needs (Unicode CLDR categories `one`, `few`, `many`, `other`):

```json
{
  "settings.title": "Einstellungen",
  "files.count": { "one": "{0} Datei", "other": "{0} Dateien" }
}
```

- Placeholders `{0}`, `{1}`… must be the same as in the English text; a broken translation shows the English text instead.
- A key without a translation shows the English text, so a pack can be partial.
- The user picks the language in Settings → Appearance; it applies at the next start. "Automatic" uses the language of Windows if an enabled pack speaks it.
- `tests/Atoll.Languages.Tests/UiLanguagePackTests` checks every `plugins/locale-*` against the texts in the code: all translated, nothing stale, placeholders match.

A plugin with code takes its texts from `Atoll.Core.Localization.L`: `L.T("myplugin.done", "Done: {0}", name)` and `L.Plural("myplugin.files", n, "{0} file", "{0} files")`. Keys start with the plugin id; the English text must be a string literal. The plugin can bring translations of its own texts in its own `contributes.localizations`.

## Process lifetime

- Starts on the first command, on opening a tab, or by `activation`.
- Stops after 10 minutes without open tabs and calls (`shutdown`, then `exit`) — unless `keepAlive`.
- Disabled, removed or updated plugin — the process ends at once.
- Crashed — the Plugins page shows "Stopped: error" and the last lines of stderr; on the next call it starts again. Three crashes in a row within the first minute of work — it is not started again until the plugin is disabled and enabled.
- The process dies with the IDE, even if the IDE crashed (a Windows job object).
- stdout carries only protocol messages. Debug output goes to stderr or through the `log` method.
- The extension's own place for files is `dataFolder` from `initialize` (`%APPDATA%\Atoll\extensions\<id>`).

The `IDE_LSP_LOG=<file>` environment variable writes every message between the IDE and extensions (and language servers) to a file. The file includes the text of open files — use it only for debugging.

## Transport

As in LSP: each message is a `Content-Length: <bytes>\r\n\r\n` header followed by JSON in UTF-8. Requests with an `id` wait for an answer (`result` or `error`); notifications have no `id`. A request cancelled by the IDE arrives as `$/cancelRequest` (it can be ignored).

## IDE → extension

| Method | Kind | Parameters | Answer |
|---|---|---|---|
| `initialize` | request | `apiVersion`, `ide {name, version}`, `extension {id, version}`, `rootFolder` (or null), `dataFolder`, `theme` (`dark`/`light`) | `{ "subscriptions": [...] }` — events to subscribe to (optional) |
| `initialized` | notification | — | — |
| `shutdown` | request | — | null; `exit` follows |
| `exit` | notification | — | exit |
| `command/execute` | request | `command` (an id from the manifest) | anything (not used) |
| `view/open` | request | `view` | the tab description |
| `view/close` | notification | `view` | — (the tab was closed or hidden) |
| `view/event` | request | `view`, `element`, `kind`, `value` | null or `{ "content": <description> }` — the new tab at once |

Events (only to subscribers and only while running — they do not start the process):

| Event | Parameters |
|---|---|
| `file/saved` | `path` |
| `workspace/folderChanged` | `rootFolder` |
| `editor/activeFileChanged` | `path` (or null) |
| `window/themeChanged` | `theme` |

## Extension → IDE

| Method | Kind | Parameters | Answer |
|---|---|---|---|
| `view/update` | notification | `view`, `content` | — |
| `window/status` | notification | `text` — to the status bar | — |
| `window/message` | request | `kind` (`info`, `warning`, `error`, `question`), `text`, `buttons` (optional) | `{ "button": "<label of the pressed one>" }` or null. Without buttons, `info` goes to the status bar, the rest — to a window |
| `window/input` | request | `title`, `prompt`, `value` | `{ "value": "<text>" }` or null (cancelled) |
| `editor/openFile` | request | `path`, `line`, `character` (zero-based) | null |
| `editor/openDiff` | notification | `title`, `path`, `diff` (unified diff) | — |
| `editor/activeFile` | request | — | `{ "path": … }` |
| `log` | notification | `text` — to `%APPDATA%\Atoll\logs\extensions.log` | — |

An unknown method is error `-32601`, a missing required parameter is `-32602`.

## Tab

A description is a JSON element with a `type` (a string is a `text`, an array is a `stack`). An error in a description does not crash the IDE: red text appears instead of the element.

| `type` | Fields | Events (`kind`, `value`) |
|---|---|---|
| `stack` | `children`, `direction` (`vertical` by default / `horizontal`) | — |
| `text` | `text`, `style` (`normal`, `title`, `caption`, `error`, `code`) | — |
| `button` | `id`, `label`, `primary`, `enabled` | `click` |
| `input` | `id`, `placeholder`, `value`, `submitLabel` (a button next to it) | `submit`, the text |
| `checkbox` | `id`, `label`, `checked` | `toggle`, true/false |
| `list` | `id`, `items` | `select` (row id), `action` ({ `row`, `action` }) |
| `tree` | `id`, `nodes` (rows with `children`) | `select`, `action`, `expand` (row id) |
| `separator` | — | — |
| `progress` | `value` (0..1, or none — "busy"), `label` | — |

A list/tree row: `id`, `label`, `description` (dimmed text after it), `badge` (a short mark before it, for example `TODO`), `tooltip`, `actions` ([{ `id`, `label` }] — buttons on the right); in a tree also `children`, `expanded` (expand on first show), `hasChildren` (expandable, but the children are not there yet — an `expand` event comes; answer with a new description).

- A list or tree that is last in a vertical `stack` (or the whole tab) takes the remaining space and scrolls by itself — fast even with thousands of rows. At most 5000 rows per tab, nesting up to 32.
- After `view/update` the IDE keeps expanded nodes, the selection, the scroll position and text typed but not submitted. To replace a field's text, send a different `value`.

## Testing

- `tests/TodoExtension.Tests` runs the real program through the IDE's `ExtensionSession` — your own extension can be tested the same way.
- Packing into a catalog: `python -I tools/pack_plugins.py --out <folder>` takes the extension from the IDE build (plugins with `process` or `assembly`).

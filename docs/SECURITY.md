# Atoll IDE security

A review of the code (November 2026): what can go wrong, how dangerous it is and how it is closed. Items marked `[x]` are fixed.

To report a vulnerability, please open a private security advisory on GitHub (Security → Report a vulnerability) instead of a public issue.

## What we protect against

1. **A foreign project folder.** The user opens a downloaded archive or someone else's repository. Opening a folder and its files must not run code from that folder by itself.
2. **Tampering with what the IDE downloads:** the plugin catalog, plugins, language servers, Node.js, programs.
3. **Theft of secrets:** SFTP passwords and keys, AI agent sign-ins, the user's files (`~/.ssh`, `~/.codex/auth.json`).
4. **An AI agent misled by text in the project** (prompt injection): it may try to read or write outside the project.

Plugins with code run inside the IDE process with the user's rights. This is a deliberate design decision, so the protection against a harmful plugin lies in where it comes from: a signed catalog and a warning.

## What is already done well

- Unpacking archives never lets files escape their folder: `PluginPackage`, `VerifiedDownload.Inside`. The unpacked size of plugins is limited too.
- Programs and archived servers are downloaded over `https` and checked against the SHA-256 in `plugin.json`; Node.js against `SHASUMS256.txt` from nodejs.org.
- Only `http`, `https` and `mailto` links are passed to the system; local paths are never handed to the shell: `MarkdownView`, the Markdown preview, the Tools page.
- SFTP: the server key fingerprint is confirmed before the password is sent; FTPS accepts an untrusted certificate only after confirmation. Passwords live in Windows Credential Manager, never in `profiles.json`.
- AI agent: permissions are asked from the user; stopping a turn answers "denied". A file written through the IDE goes into a tab without being saved to disk. The IDE neither sees nor stores the Codex sign-in.
- Installing a plugin from a `.zip` warns about program code.
- clangd runs without `--query-driver`, so it does not execute compilers named in `compile_commands.json`.

## Findings

### High: code from a foreign folder runs when the folder is opened

- [x] **S1. Git runs a foreign repository's settings.** *Fixed: `-c core.fsmonitor=false` on every run, `--no-ext-diff --no-textconv` for diff/show/log; a test reproduces the attack with a marker file. Hooks and filters are behind folder trust (S3).* `plugins/Git/Core/GitClient.cs` ran `git` in the project folder without limits, and `git status` runs as soon as a folder is opened. A `.git/config` from a downloaded archive can set `core.fsmonitor = <program>`, and Git runs it. There are other such settings: `diff.external`, filters, `core.sshCommand` on fetch/push. This is a known class of vulnerabilities; VS Code had CVEs of this kind.

- [x] **S2. The TypeScript server took TypeScript from the project's `node_modules`.** *Fixed: our TypeScript is in `path` (the order was checked in typescript-language-server 6.1.0's code); a test keeps `fallbackPath` out of every language plugin.* `plugins/lang-typescript/plugin.json` listed our TypeScript as `fallbackPath`, i.e. as a fallback: the server looked in the project first. A planted `node_modules/typescript/lib/tsserver.js` would run when any `.ts` file is opened.

- [x] **S3. No folder trust (restricted mode).** *Fixed: `AppSettings.TrustedFolders` (a folder and its subfolders), `IIdeHost.IsTrusted/TrustChanged/TrustRootFolder`, a banner and a "Restricted mode" label, palette commands. Without trust, Git (and branch names in the terminal), language servers (even the offer to install one), Run/F5 and the AI agent do not start; revoking trust stops them at once.* Besides S1–S2, language servers started automatically when a folder or file was opened, and some of them run project code (Roslyn evaluates MSBuild projects; a Python server may start the interpreter from the project's `.venv`). Now it works as in VS Code: on first opening a folder, a banner asks "Trust this folder?"; without trust, Git, language servers, Run, tasks and the AI agent are off, while highlighting, editing and search work.

### High: tampering with plugins

- [x] **S4. The plugin catalog was unsigned and allowed `http`.** *Fixed: https only, a remote catalog cannot point at local files, replacing a built-in plugin comes with a warning; the catalog is signed (`index.json.sig`, `Core/Plugins/CatalogSignature`): a remote catalog without a valid signature by a trusted key is rejected; a folder on disk may be unsigned (for development), but a wrong signature is rejected there too. The algorithm is ECDSA P-256 / SHA-256 rather than Ed25519: .NET 10 has no Ed25519, and third-party cryptography is not needed. The key tool is `tools/CatalogSigner`.* `src/Atoll.Core/Plugins/PluginCatalog.cs` took a package's SHA-256 from the same `index.json` as the package links. Whoever replaced the catalog (a hacked repository, an `http` address on the way) could slip in any plugin with code. A downloaded plugin also wins over a built-in one with the same id, so Git itself could be replaced.

### Medium

- [x] **S5. The AI agent could read and write any file through the IDE.** *Fixed: only the project folder, writing into `.git` is refused, links and junctions pointing outside do not count; checked on a real junction.* `fs/read_text_file` and `fs/write_text_file` in `plugins/Agents/Chat/ChatController.cs` only checked that the path was absolute. A misled agent could read `~/.ssh/id_ed25519` or write outside the project. (Codex in "Full access" mode reads anything without the IDE anyway, see S10.)

- [x] **S6. Language server npm packages were not fully pinned.** *Fixed: every npm server of our plugins (and the Codex and Claude ACP agents) ships a `package-lock.json` (`npm.lock` in `plugin.json`, made by `tools/lock_servers.py`); the IDE installs it with `npm ci`, which takes exactly the locked tree and checks each package's SHA-512. Before installing, the IDE checks the lock: its top-level packages are the server's, every package comes from registry.npmjs.org with a hash, no links. Install scripts stay off (`--ignore-scripts`); the tests list the packages that have one and fail on a new one until it is checked (now: core-js and protobufjs — banners, fsevents — macOS only). A new lock installs into a new store folder, so existing unpinned copies are replaced once. Left: agents from the ACP registry are installed at the registry's version without a lock (there is nothing to lock in advance) — still exact top-level version and no scripts.* Second-level dependencies used to be resolved by npm at install time.

- [x] **S7. Markdown export to HTML let raw HTML through.** *Fixed: a Content-Security-Policy with no scripts, forms or frames comes before the file's content.* `plugins/MarkdownPreview/Core/HtmlExport.cs`: a `<script>` from someone else's `.md` would end up in the page and run in the browser.

- [x] **S8. A "data-only" plugin was called harmless although it can declare programs.** *Fixed: the install warning lists the servers and programs a plugin declares and where they are downloaded from.* `plugin.json` can declare a language server or a program, and the IDE later downloads and runs it, albeit with consent.

- [x] **S9. Programs were started by name** (`git`, `python` and others). *Fixed: the IDE's current folder is its own install folder; the Codex lookup skips relative PATH entries. Terminals are not affected.* Windows looks for such a program in the IDE's folder and the process's current folder before PATH. If the IDE was started from a project folder, the project's `git.exe` would run instead of the real one.

- [x] **S10. The agent's "Full access" mode.** *Fixed: it can only be chosen through a banner with a warning.* In this mode Codex runs commands anywhere without asking, so it can read Windows Credential Manager and keys.

- [x] **S14. MCP servers from a project's files.** `.mcp.json` and `.vscode/mcp.json` in someone else's folder can name a program that the agent would start. *Done:* a project's server is passed to the agent only in a trusted folder and only after the user approved it in a dialog that shows the file, the program, its arguments and the names (not the values) of its environment variables or headers; the approval is bound to all of these (`McpServer.Fingerprint`), so a changed file asks again. The user's own `%APPDATA%\Atoll\mcp.json` is theirs and needs no approval. Secrets can come from environment variables (`${env:NAME}`) instead of the file. `plugins/Agents/Mcp/`, tests in `McpTests`.

- [x] **S15. PHP_CodeSniffer and WP-CLI run a project's code.** A ruleset (`phpcs.xml` and the like) can load PHP files of the folder (`<autoload>`, custom sniffs), the project's own PHP_CodeSniffer from `vendor/` is the project's code, and WP-CLI loads `wp-config.php`, the plugins and the theme. *Done:* the WordPress plugin runs neither of them in a folder the user has not trusted (S3); reading the hooks is plain text reading and works everywhere. The IDE's own copy of PHP_CodeSniffer and the standards come as archives checked by SHA-256 (`parts` of a program). `plugins/WordPress/`.

- [x] **S16. The Xray plugin: server keys and an open proxy.** A link or a config is a secret, and a pasted config can open ports to the network. *Done:* profiles are encrypted (AES-256-GCM) with a key kept in Windows Credential Manager (S13 applies); Xray gets its config through its input, never through a file or the command line, and secrets are hidden in the log shown. A subscription address is encrypted the same way and read over https only, when the user adds or refreshes it. Of a pasted config only the outbound side is used: the one thing that listens is an http proxy on 127.0.0.1. When Xray ends by itself, the proxy stays set, so traffic does not silently go around it, until the user chooses. The plugin never takes a config from the open folder by itself. Xray-core is the official build checked by SHA-256. To check a connection the IDE asks cloudflare.com, through the proxy, for the country it sees. Left: while connected, any program on this computer can use the proxy port (it has no password). `plugins/Xray/`, `src/Atoll.Core/Network/`.

- [x] **S17. ESLint, Prettier and Biome run the project's code.** The project's own copy of the tool from `node_modules`, its config (`eslint.config.js`, `prettier.config.js`) and its plugins are programs of the folder. That is the point of these tools: the result has to be the same as in the terminal and in CI. *Done:* like every language server they are not started, or even offered, in a folder the user has not trusted (S3), and only where the project uses them. Our scripts look for a copy of Prettier and Biome from the file's folder up to the opened one, never above it; the server of ESLint uses Node.js's own search, which also looks in the folders above. The IDE's copies are installed from lock files (S6). `plugins/web-tools/`.

- [x] **S18. Scripts of `package.json` in Run.** A script is a command line of the project, and an install runs the scripts of its dependencies. *Done:* listing the scripts only reads files, never outside the opened folder except the monorepo it belongs to; running, debugging and installing need a trusted folder (S3). The IDE never installs by itself: the strip names the command and where it runs, and the button starts it. Only npm, pnpm, yarn and bun become a command, whatever `packageManager` says; it is started by its full path from PATH, so a program of that name in the project is not picked up (S9).

### Low

- [x] **S11. `IDE_LSP_LOG` writes all traffic with servers and agents** (file contents included) to a plain file. It is only enabled by hand with an environment variable; the log starts with a warning line.
- [ ] **S12. No updates and no signed builds.** Security fixes would not reach users, and an unsigned `Atoll.exe` is easy to replace when redistributed. *To fix:* signed releases and an update check (see `docs/ROADMAP.md`, P0). *Partly done:* the IDE installs its own updates (Settings → About). The list of checksums of a release is signed with the plugin catalog's key, which is not on GitHub; the IDE checks the signature, that the list names the installer of the new version, and the installer's SHA-256, again right before it starts (`Core/Updates/IdeUpdater`, `tools/sign_release.ps1`). Left: the programs themselves are not code-signed.
- [x] **S13. Any program of the user can read SFTP passwords.** This is how Windows Credential Manager works, and it is normal for a user program. *Fixed:* the password window's "Remember" checkbox says so in its tooltip; the password can be kept for the session only.

Each fix comes with a test of the case itself, for example: Git with `core.fsmonitor` in a foreign folder's `.git/config` does not run the program.

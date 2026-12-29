# Contributing to Atoll IDE

Bug reports, plugins and code are welcome. For anything larger than a fix, open an [issue](https://github.com/atoll-ide/atoll/issues) first: what is planned, and in what order, is in the [roadmap](docs/ROADMAP.md). Report a security problem as [SECURITY.md](docs/SECURITY.md) describes, not in a public issue.

## Build and run

You need Windows 10 or 11, Git and the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```
git clone https://github.com/atoll-ide/atoll
cd atoll
dotnet run --project src/Atoll.App -c Release
```

This is the development build with all plugins. Set `ATOLL_DATA_DIR` to an empty folder to run it with settings of its own, next to an Atoll you work in.

Tests: `dotnet test Atoll.slnx`. A few need something outside (a real server, Xray) and are skipped without it.

Where things are: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md). In short, logic without a window goes to `src/Atoll.Core`, what plugins see to `src/Atoll.Sdk`, the window to `src/Atoll.App`.

## Write a plugin

Choose the simplest kind that does the job.

### A language: only data

A folder `plugins/lang-<id>` with a `plugin.json`, no code. The `contributes` section has the shape of a VS Code extension, so grammars, snippets and language configurations can be taken from there if their license allows it.

```json
{
  "id": "lang-toml",
  "name": "TOML",
  "summary": "Completion, validation by schemas, formatting",
  "version": "1.0.0",
  "contributes": {
    "languages": [ { "id": "toml", "aliases": [ "TOML" ], "extensions": [ ".toml" ], "configuration": "language-configuration.json" } ],
    "grammars": [ { "language": "toml", "scopeName": "source.toml", "path": "syntaxes/toml.tmLanguage.json" } ],
    "snippets": [ { "language": "toml", "path": "snippets/toml.json" } ]
  }
}
```

Language servers (`languageServers`) come from npm, NuGet or a ready archive; see the plugins we have: `lang-css` (npm), `lang-toml` (archive), `lang-csharp` (.NET tool). Servers from npm need a lock file made by `tools/lock_servers.py`, archives a SHA-256. A language has one main server; a linter or formatter next to it has `"additional": true`, `"whenFiles"` with the names of its config files (it starts only in projects that have one) (or `"whenPackages"`, what its `package.json` names) and `"formats": true` if it formats instead of the main one. A tool without a language server gets a script of the plugin (`"npm": { "script": … }`); see `web-tools`. Programs, ▶ and debuggers: [docs/extensions.md](docs/extensions.md). `tests/Atoll.Languages.Tests` checks every `lang-*` folder by itself.

### An extension: a separate program

Any programming language, JSON-RPC over stdin/stdout; the IDE draws the tabs. The protocol is in [docs/extensions.md](docs/extensions.md), an example in [`plugins/Todo`](plugins/Todo). **Recommended for plugins outside this repository.**

### An assembly inside the IDE

For what the protocol cannot do. Start from [`plugins/MarkdownPreview`](plugins/MarkdownPreview), the smallest one:

- the `.csproj` refers to `Atoll.Sdk` and `Atoll.Core` with `Private="false"` and to Avalonia with `ExcludeAssets="runtime"`: the IDE has them;
- `plugin.json` names the `assembly`, the `entryType` (your `IIdePlugin`) and the `apiVersion`;
- `Activate` adds panels, commands and events through `IIdeHost`; `Deactivate` takes all of it back.

What you may use and what stays: [docs/plugin-api.md](docs/plugin-api.md).

### Try it and share it

`python -I tools/pack_plugins.py --out <folder>` packs the plugins of this repository into `.zip` files. For your own, zip the folder with `plugin.json` at the root. Then Settings → Plugins → "Install from File…". To get a plugin into the [catalog](https://github.com/atoll-ide/plugins), open an issue there.

## Code

- **English** in code, comments, commits and documents. Comments say *why*, not what the line does.
- **Texts of the interface** go through `L.T("key", "English text")`, with the Russian translation in `plugins/locale-ru` in the same change; a test checks this. If you do not know Russian, say so in the pull request and we will add it.
- **Tests** for new logic. If something can be tested without a window, it belongs in `Atoll.Core`.
- **Speed is a requirement.** For anything that touches startup, the editor or files, measure before and after and write the numbers in the pull request.
- **Nothing is installed or run silently.** Say what is downloaded and how big it is, check its SHA-256, and run nothing of a folder the user has not trusted.
- **A new dependency** needs a license that fits MIT; `python -I tools/check_licenses.py` checks it. Do not use Microsoft's own VS Code extensions (C/C++, C# Dev Kit, vsdbg) or their files: their license allows them only in Microsoft's products.
- **The network:** an `HttpClient` is made with `IdeProxy.CreateHandler()`, or it goes past the user's proxy.

## Commits and pull requests

Small commits with one purpose each, a message that says what changed for the user or the code. One pull request, one subject. The build has no warnings, and CI has to be green: build, tests, licenses, packing the plugins. By contributing you agree that your work is under the [MIT license](LICENSE).

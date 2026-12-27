# The plugin API

What a plugin may rely on, how it changes, and how we check that it does not break. How to write a plugin: [CONTRIBUTING.md](../CONTRIBUTING.md); extensions as separate programs and everything in `plugin.json`: [extensions.md](extensions.md).

> **Until 1.0** the rules below are already followed and checked, but a mistake in the API may still be corrected. From 1.0 on the API is frozen: it only grows.

## Three kinds of plugins

| | What it depends on | How long it works |
|---|---|---|
| **Data** (languages, snippets, UI languages) | the fields of `plugin.json` | fields are only added |
| **A separate process** (`process`) | the JSON-RPC protocol, [extensions.md](extensions.md) | messages and fields are only added |
| **An assembly inside the IDE** (`assembly`) | the .NET API below, Avalonia and .NET | until a new major version of Avalonia or an `IdeApi.Oldest` above its `apiVersion` |

**For a plugin of your own, take data or a separate process if it can be done that way.** An assembly can do more — any control, the editor's documents — but it is compiled against the Avalonia the IDE uses. We do not control Avalonia: its next major version may break such a plugin, and we cannot promise otherwise.

## What is promised to an assembly

- Every public type of **`Atoll.Sdk`**.
- In **`Atoll.Core`** and **`Atoll.Languages`** only what is marked `[PluginApi]`: on a type — all its public members, on a member — only that one. The rest is public for the IDE's own use and may change in any version.

The full list is a file: [`tests/PluginApi.Tests/api/`](../tests/PluginApi.Tests/api), one per API version. The parts used most:

| For | Use |
|---|---|
| Panels, tabs, commands, banners, the terminal, folder trust | `IIdeHost` |
| Open files, their changes, completion, hover, problems, line marks | `IIdeHost.Editor` (`IEditorService`) |
| Dialogs, icons, Markdown | `Atoll.Sdk.UI` |
| Texts in the UI language | `L.T`, `L.Plural` |
| Passwords and keys | `WindowsSecretStore` (`ISecretStore`) |
| Files in the user's data folder | `SettingsStore.Folder`; `SharedJson` when several windows write one file |
| The network | `new HttpClient(IdeProxy.CreateHandler())` — any other client goes past the user's proxy |
| A process that talks JSON-RPC, a process that ends with the IDE | `RpcConnection`, `ChildProcessJob` |

**Libraries.** Every plugin with an assembly has its own load context. The IDE's assemblies, Avalonia (with SkiaSharp, HarfBuzzSharp, MicroCom) and .NET (`System.*`) are the IDE's copies; any other library comes from the plugin's folder, native ones too, so two plugins can use different versions of the same library. Do not put `Atoll.*` or Avalonia into the package.

**Folder trust.** Run nothing the open folder could control before `IIdeHost.IsTrusted` says yes ([SECURITY.md](SECURITY.md), S3).

## Versions

`apiVersion` in `plugin.json` is the newest API the plugin uses; what came with each version is in [`IdeApi`](../src/Atoll.Sdk/IdeApi.cs).

- **`apiVersion` above the IDE's** — the plugin needs a newer IDE; it is not loaded and the user is told so. This is looked at before anything else in `plugin.json`.
- **`apiVersion` below `IdeApi.Oldest`** — the plugin needs an update. This concerns assemblies only. The same plugin built into the IDE, if there is one, is used instead.
- Fields of `plugin.json` that the IDE does not know are passed over.

## What may change

**Allowed**, with a new `IdeApi.Version`:

- a new type, or a new member of a class;
- a new member of an interface only the IDE implements: `IIdeHost`, `IEditorService`, `IEditorDocument`, `IEditorPane`, `ISidePanel`, `ITerminalTab`;
- a new member **with a body** of an interface plugins implement (`IIdePlugin`, `ILanguageFeatures`, `ICodeCompletionProvider`…).

**Not allowed:**

- removing or renaming anything, changing parameters or a return type — a new optional parameter too: the compiled plugin looks for the old method. Add an overload;
- a new parameter of a positional record: it changes the constructor. Add an `init` property;
- a new member without a body in an interface plugins implement;
- a new `required` property in an existing type;
- other values for existing members of an enum: they are copied into the plugin.

**Removing something after all:** mark it `[Obsolete]` with what to use instead, and leave it for at least two releases of the IDE. Then remove it and raise `IdeApi.Oldest` to the first version that has the replacement. This is a last resort: every plugin with a lower `apiVersion` stops loading.

## How it is checked

`tests/PluginApi.Tests` runs with all tests. It reads the metadata of the assemblies through [`tools/PluginApi`](../tools/PluginApi):

- the API is exactly as written in `api/<version>.txt`, so every change of it is visible in the pull request;
- nothing that a version from `IdeApi.Oldest` on promised is gone (from version 9, the first one written down);
- a released version's file is not rewritten (`api/released.txt` has the hashes);
- everything the published packages refer to (`published/*.txt`) still exists;
- our own plugins use only what is promised, and load with their libraries;
- the API names no type that is not part of it.

This checks that names and signatures are there. That a method still *does* the same is up to the ordinary tests and review.

### When the tests fail

`<ide>` is a folder with the built IDE, such as `src/Atoll.App/bin/Debug/net10.0`.

- **"If this is meant, write the file again"** — you changed the API of a version not released yet:
  `dotnet run --project tools/PluginApi -- snapshot <ide> tests/PluginApi.Tests/api <version>`
- **"API … is released: raise IdeApi.Version"** — raise it, say in `IdeApi` what is new, then write the new file as above.
- **"Plugins for API … would break"** or **a published plugin does not fit** — bring back what is gone, next to the new.
- **"Not part of the plugin API"** — a plugin of ours uses something not promised: do without it, or mark it `[PluginApi]` if we are ready to keep it.

### At a release

- An IDE with a new API version: `dotnet run --project tools/PluginApi -- seal tests/PluginApi.Tests/api <version>`.
- New plugin packages: `dotnet run --project tools/PluginApi -- record <folder with the zips> tests/PluginApi.Tests/published`.

Authors can check their own package against an installed IDE: `dotnet run --project tools/PluginApi -- check <ide> <plugin.dll or .zip>`.

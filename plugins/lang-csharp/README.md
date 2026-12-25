# C#

C# with Roslyn, Microsoft's own language server.

## What it does

- **Hints:** completion, parameters, documentation on hover, errors as you type.
- **Navigation:** go to definition, references, symbols.
- **Projects** (`.sln`, `.slnx`, `.csproj`) are found by themselves.
- **Run and debug:** `F5` builds the project and stops at breakpoints, `Ctrl+F5` runs it. A single `.cs` file runs too.
- **Snippets:** `cw`, `prop`, `class`, `foreach`, `for`, `try`.

## Getting started

You need the .NET SDK 10 or newer. If it is not there, Settings → Tools installs it into the IDE's folder. Then open a `.cs` file and agree to install the server.

## What is downloaded

- The Roslyn language server, a .NET tool.
- The .NET SDK, about 290 MB, only if you ask for it.
- The debugger netcoredbg, 3.4 MB, on the first `F5` (x64 only).

## Good to know

- The server's telemetry is off.
- There are no visual designers for WinForms and WPF.

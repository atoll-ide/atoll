# C# and .NET

Choose the **C# and .NET** bundle on the first start. You need the .NET SDK 10 or newer: check its box in the bundle, or install it later in Settings → Tools (about 290 MB). Visual Studio is not needed.

## Projects

Open the folder with your `.sln`, `.slnx` or `.csproj`. The project is found by itself; hints appear when Roslyn, the language server, has read it. For a large solution that takes a while after opening.

## Run and debug

- `Ctrl+F5` builds and runs, `F5` builds and stops at breakpoints.
- "dotnet: build" in the list next to ▶ builds the solution. `F8` goes to the next error in the output.
- A single `.cs` file runs too, without a project.

The debugger, netcoredbg (3.4 MB), is downloaded on the first `F5`. It exists for x64 only.

## What is not here

There are no visual designers for WinForms and WPF. Unity projects open as C# projects; debugging inside Unity is not there yet.

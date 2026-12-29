# C and C++

Choose the **C and C++** bundle on the first start. Hints come from clangd.

## A compiler

- **The free one** (LLVM/Clang and MinGW, 182 MB) is in the bundle and in Settings → Tools. It needs no administrator rights and no Visual Studio.
- **Microsoft's (MSVC)** is needed for Visual Studio projects, Unreal, and libraries built with it. If Visual Studio or its Build Tools are installed, Atoll finds them. If not, Settings → Tools opens Microsoft's own installer. It needs a valid Visual Studio license; the page explains who may use it for free.

The default compiler is chosen in Settings → Tools. A project that needs a particular one gets it anyway.

## One file

Open a `.c` or `.cpp` file. `Ctrl+F5` builds and runs it, `F5` stops at breakpoints.

## CMake

Open the folder with `CMakeLists.txt`. The list next to ▶ gets "CMake: configure" and "CMake: build", and a pair for each preset. Run them once: clangd then knows where the headers are.

To debug the result, choose "Edit Debug Configurations…" and add:

```json
{
  "name": "Debug my program",
  "type": "lldb-dap",
  "request": "launch",
  "program": "${workspaceFolder}/build/my_program.exe",
  "cwd": "${workspaceFolder}"
}
```

## Visual Studio solutions

A `.sln` with C++ projects gets "MSBuild: build" in the list next to ▶.

## Headers are not found

clangd reads `compile_commands.json`, which CMake makes for it. For other build systems put a `compile_flags.txt` in the root of the project, one option on a line:

```
-std=c++20
-Iinclude
```

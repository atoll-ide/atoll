# C/C++

C and C++ with the clangd server and a free compiler.

## What it does

- **Hints:** completion, parameters, documentation on hover, errors as you type.
- **Navigation:** go to definition, references, symbols of the file.
- **Run and debug:** `Ctrl+F5` builds and runs the open file, `F5` stops at breakpoints.
- **CMake projects:** a build appears in the list next to ▶.
- **Snippets:** `main`, `inc`, `for`, `class`, `struct` and others.

## Getting started

Open a `.c` or `.cpp` file and agree to install clangd. If there is no compiler, install the free one in Settings → Tools: no administrator rights needed.

## What is downloaded

- clangd: 28 MB, on the first C or C++ file.
- The free compiler (LLVM/Clang + MinGW): 182 MB. It has its own clangd and the debugger.
- CMake (54 MB) and Ninja (0.3 MB), only for CMake projects.

## Good to know

- A project with a build needs `compile_commands.json` (CMake makes it, the IDE turns that on) or `compile_flags.txt` in the root: from it clangd knows where the headers are.
- To debug a CMake or other project, add a configuration of type `lldb-dap` to `.ide/launch.json` with the path to the program.
- The Microsoft compiler works too: Settings → Tools → C++.

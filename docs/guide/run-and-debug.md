# Run and debug

The list next to ▶ says what will run: the open file, a script or a build found in the project, or a configuration of your own.

| | |
|---|---|
| `F5` | Debug, or continue after a stop |
| `Ctrl+F5` | Run without debugging |
| `Shift+F5` | Stop |
| `F9` | Put or remove a breakpoint |
| `F10`, `F11`, `Shift+F11` | Step over, into, out |
| `F8` | The next error in the output |

![A Python program stopped at a breakpoint: variables, watch, the call stack](../images/debug.png)

While the program is stopped, hold the mouse over a variable to see its value. A right click on a breakpoint adds a condition.

## A command of your own

"Edit Configurations…" in the list opens `.ide/run.json`:

```json
{
  "configurations": [
    {
      "name": "Build",
      "command": "npm",
      "args": [ "run", "build" ],
      "cwd": "${workspaceFolder}"
    },
    {
      "name": "Preview",
      "command": "npm",
      "args": [ "run", "preview" ],
      "cwd": "${workspaceFolder}",
      "env": { "PORT": "8080" },
      "before": "Build"
    }
  ]
}
```

`before` names a configuration to run first; this one starts only if that one succeeded.

## Debugging settings

"Edit Debug Configurations…" opens `.ide/launch.json`. It has the format of `launch.json` in VS Code, so examples from the documentation of a debugger can be pasted as they are.

| Language | `type` |
|---|---|
| JavaScript, TypeScript | `node` |
| A page in Chrome | `chrome` |
| Python | `debugpy` |
| PHP | `php` |
| C# | `coreclr` |
| C, C++ | `lldb-dap` |
| PowerShell | `PowerShell` |

In both files you can use `${file}`, `${fileDirname}`, `${fileBasename}`, `${fileBasenameNoExtension}`, `${workspaceFolder}` and `${env:NAME}`.

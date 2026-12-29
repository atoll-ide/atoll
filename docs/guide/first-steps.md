# First steps

## Install

Download the installer from the [releases page](https://github.com/atoll-ide/atoll/releases): `Setup-x64` for most computers, `Setup-arm64` for ARM laptops. It can install for you only, without administrator rights. There is also a portable `.zip`: unpack it anywhere and run `Atoll.exe`.

Windows may warn about an unrecognized app, because the builds are not signed yet. Choose "More info", then "Run anyway". The checksums are in `SHA256SUMS.txt` on the same page.

## Choose what you work on

On the first start Atoll asks "What do you work on?". Choose one or more bundles and press Install.

![The first-run screen with bundles: Web, PHP and WordPress, C#, C and C++, Python, Unity, Unreal Engine](../images/bundles.png)

- Each bundle says which plugins it brings and how much it downloads.
- Programs a language needs, such as Python or a C++ compiler, have check boxes of their own. If the program is already on the computer, Atoll uses it.
- You can skip this. Later it is in Settings → Plugins, or in the command palette: "Plugins: Bundles — What Do You Work On?"

## Open a folder

Press `Ctrl+O` and choose the folder of your project. If you agreed to it in the installer, "Open in Atoll" is in the Explorer menu, and `atoll .` in a terminal opens the current folder.

### Trust

A folder opened for the first time starts in restricted mode. You can read, edit and search, and the terminal works. Git, language servers, Run and the AI agents are off, because a folder from elsewhere can make them run its own code.

If you know where the folder comes from, press "I Trust This Folder" in the strip above the editor. It covers all subfolders too. To take it back, use "Revoke Trust in the Open Folder" in the command palette.

## The window

- **Left:** the files, search, Git and the panels of other plugins, one icon each.
- **Right:** panels such as the server and the agents.
- **Top:** the project and recent projects on the left, search in the middle, ▶ and the settings on the right.
- **Bottom:** the terminal, `` Ctrl+` ``.

Two shortcuts lead to everything else:

- `Ctrl+P` goes to a file by a part of its name.
- `Ctrl+Shift+P` finds any command and shows its shortcut.

In the same box `@` goes to a symbol of the file, `#` to a symbol of the project and `:` to a line.

## Hints and errors in the code

When you open a file of a language you have a plugin for, a strip above the editor offers its language server and says how big it is. Agree once, and completion, errors and "go to definition" work in every project.

If there is no plugin for the file yet, Atoll offers it in the same place.

## Make it yours

Settings open with `Ctrl+,`.

- **Appearance:** a theme, then sliders for colors, corners, gaps and density. "Import…" takes VS Code themes (`*-color-theme.json`).
- **Editor:** the font, indentation, word wrap, auto save, small hints inside the code.
- **Keyboard:** any shortcut can be changed.
- **Plugins:** a switch for each. A plugin that is off is not loaded at all.
- **Tools:** compilers, SDKs and programs, and a proxy server.

## Git

If the folder is a Git repository, `Ctrl+Shift+G` shows its changes. Press `+` next to a file to stage it, write a message and press `Ctrl+Enter`. A click on a file shows what changed. Branches are behind the name of the current one; the history with a graph is behind the clock icon.

[Git for Windows](https://git-scm.com) has to be installed.

## If you lose a text

- Edits you did not save come back after a crash or a restart.
- "File History" in the menu of a tab brings back an earlier version, without Git.
- "Deleted Files" in the command palette brings back a file that was deleted, if you had opened it in Atoll.

# Web

HTML, CSS, SCSS, Less, JavaScript, TypeScript and React. Choose the **Web** bundle on the first start, or turn on the plugins HTML, CSS, TypeScript and JavaScript, JSON and Web Tools.

Node.js comes with the first language server, into the IDE's own folder. New terminals of the IDE have `node` and `npm` too.

## Scripts of the project

Scripts from `package.json` are in the list next to ▶, also from the packages of a monorepo.

- `Ctrl+F5` runs the chosen script in the terminal.
- `F5` runs it under the debugger: breakpoints work in the programs it starts.

If the dependencies are not installed, Atoll offers to install them with the package manager the project uses.

## Debug

- **A `.js` or `.ts` file:** open it and press `F5`.
- **A page:** press `F5` on an `.html` file. It opens in Chrome or Edge with a separate profile and stops at breakpoints in its scripts.
- **A React or Vite app:** start its dev server, then add a configuration with the address. Choose "Edit Debug Configurations…" in the list next to ▶ and add to `configurations`:

```json
{
  "name": "App in Chrome",
  "type": "chrome",
  "request": "launch",
  "url": "http://localhost:5173",
  "webRoot": "${workspaceFolder}"
}
```

Put breakpoints in `.jsx` and `.tsx` files as usual.

## ESLint, Prettier, Biome

A tool is offered when the project has its config or names it in `package.json`. Atoll uses the version of the project, so the result is the same as in the terminal.

- Problems are underlined as you type; `Ctrl+.` offers fixes.
- "Fix All Linter Problems in the File" is in the command palette.
- `Shift+Alt+F` formats the file. In a project with both Prettier and Biome, Biome does it.
- "Format on Save" and "Fix Linter Problems on Save" are off. Turn them on in the command palette.

ESLint has to be installed in the project (`npm install`).

## Emmet

Type `ul>li*3` in HTML or `m10` in CSS and press `Enter`. In `.jsx` and `.tsx` it works between tags.

## Rename and move

`F2` renames a symbol in the whole project. When you rename or move a `.js` or `.ts` file in the tree, the imports are updated; the changed files stay unsaved until you look at them and save.

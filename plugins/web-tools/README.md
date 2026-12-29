# ESLint, Prettier, Biome, Emmet

The tools of web projects, with the rules of the project you have open.

## What it does

- **ESLint and Biome:** problems as you type, quick fixes on `Ctrl+.`, "Fix All Linter Problems in the File" in the command palette.
- **Prettier and Biome:** `Shift+Alt+F` formats by the project's config. In a project with both, Biome does.
- **Emmet:** type `ul>li*3` in HTML, or `m10` in CSS, and press `Enter`. In `.jsx` and `.tsx` it works between tags.

## Getting started

Open a file of the project. A tool is offered when the project has its config or names it in `package.json`; Emmet is offered for any HTML, CSS or JSX file.

ESLint and Prettier run code of the project, so nothing starts until you trust the folder.

## What is downloaded

npm packages, into the IDE's folder: the server of ESLint, Biome, Prettier, the server of Emmet. Only those you agree to.

## Good to know

- **The project's own version is used**, so the result is the same as in the terminal and in CI. Prettier and Biome also work without a copy in the project; ESLint needs `npm install`.
- Fixing and formatting on save are off. Turn them on in the command palette: "Fix Linter Problems on Save" and "Format on Save".
- Line breaks of a file stay as they are, whatever `endOfLine` says.

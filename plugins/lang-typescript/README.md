# TypeScript and JavaScript

JavaScript, TypeScript and React, with debugging in Node.js and in the browser.

## What it does

- **Hints:** completion, parameters, types on hover, errors as you type.
- **Navigation and changes:** go to definition, references, rename, quick fixes and refactorings.
- **Node.js:** `Ctrl+F5` runs the file, `F5` debugs it.
- **Browser:** `F5` on an `.html` file opens it in Chrome or Edge and stops at breakpoints in the scripts.
- **Snippets:** `log`, `fn`, `af`, `imp`, `forof`, `interface` and others.

## Getting started

Open a `.js` or `.ts` file and agree to install the server. Node.js comes with it, into the IDE's folder; new terminals of the IDE get `node` and `npm` too.

## What is downloaded

- typescript-language-server and TypeScript, npm packages.
- The debugger js-debug: 1.2 MB, on the first `F5`.

## Good to know

- A React or Vite app is debugged by its address: add a Chrome configuration with it to `.ide/launch.json` and put breakpoints in `.jsx` and `.tsx`.
- The browser gets a profile of its own, yours is not touched.

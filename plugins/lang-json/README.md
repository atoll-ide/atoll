# JSON

JSON that knows what belongs in the file.

## What it does

- Hints and checks by schemas: `package.json`, `tsconfig.json`, `composer.json`, `appsettings.json` and many more. The schema is found by the file name.
- Completion of keys and values, descriptions on hover.
- Errors of syntax. Comments are allowed where they are usual, as in `tsconfig.json`.

## Getting started

Open a `.json` file and agree to install the server: a small npm package on the IDE's own Node.js.

## Good to know

Schemas come from [schemastore.org](https://www.schemastore.org), so the first hints need the internet.

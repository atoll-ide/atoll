# Third-party files

`language-configuration.json` and `snippets/markdown.json` (VS Code's `snippets/markdown.code-snippets`)
are taken unchanged from Visual Studio Code 1.95.0 (`extensions/markdown-basics/`),
https://github.com/microsoft/vscode, MIT license — see `LICENSE-vscode.txt`.

The language server, marksman (https://github.com/artempyanykh/marksman, MIT license), is not part
of this package: it is downloaded from the marksman GitHub releases on the user's consent and
checked against the SHA-256 in `plugin.json`.

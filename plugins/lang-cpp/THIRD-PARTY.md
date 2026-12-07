# Third-party files

`language-configuration.json` is taken unchanged from Visual Studio Code 1.95.0
(`extensions/cpp/language-configuration.json`), https://github.com/microsoft/vscode,
MIT license — see `LICENSE-vscode.txt`.

The `#region` / `#endregion` snippets follow VS Code's `extensions/cpp/snippets`; the other snippets are our own.

The language server, clangd (https://github.com/clangd/clangd, Apache License 2.0 with LLVM
exceptions), is not part of this package: it is downloaded from the clangd GitHub releases on the
user's consent and checked against the SHA-256 in `plugin.json`.

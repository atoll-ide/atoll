# Third-party files

`syntaxes/toml.tmLanguage.json` and `language-configuration.json` are taken unchanged from the "Even Better TOML"
VS Code extension in the taplo repository (`editors/vscode`, commit 08f343be02ce1b20296470396a42f0fa47820449),
https://github.com/tamasfe/taplo, MIT license — see `LICENSE-taplo.txt`.

The language server, taplo (https://github.com/tamasfe/taplo, MIT license), is not part of this package: its
Windows build 0.10.0 (`taplo-windows-x86_64.zip` / `taplo-windows-aarch64.zip` from the GitHub releases) is
downloaded on the user's consent and checked against the SHA-256 in `plugin.json` (computed from the downloaded
archives; the release does not publish digests).

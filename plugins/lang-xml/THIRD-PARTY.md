# Third-party files

`language-configuration.json` is VS Code's `extensions/xml/xml.language-configuration.json`, taken unchanged
from Visual Studio Code 1.95.0, https://github.com/microsoft/vscode, MIT license — see `LICENSE-vscode.txt`.
The list of file extensions in `plugin.json` follows VS Code's `extensions/xml/package.json`.

`snippets/xml.json` is written for this project.

The language server, Eclipse LemMinX (https://github.com/eclipse-lemminx/lemminx, Eclipse Public License 2.0),
is not part of this package: its native Windows build (`lemminx-win32.zip` from
https://github.com/redhat-developer/vscode-xml/releases) is downloaded on the user's consent and checked against
the SHA-256 in `plugin.json`. The executable inside matches the SHA-256 published by Red Hat next to the archive
(`lemminx-win32.sha256`: 25f571c0f07d0ad76be60a86c1b864d46cf7bf94773dc21e5d5da646478aac79).

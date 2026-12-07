# Third-party files

`language-configuration.json` is VS Code's `extensions/powershell/language-configuration.json`, taken unchanged
from Visual Studio Code 1.95.0, https://github.com/microsoft/vscode, MIT license — see `LICENSE-vscode.txt`.

`snippets/powershell.json` is written for this project.

The language server, PowerShell Editor Services (https://github.com/PowerShell/PowerShellEditorServices, MIT
license, with the bundled PSReadLine and PSScriptAnalyzer modules under their own licenses), is not part of this
package: `PowerShellEditorServices.zip` from its GitHub releases is downloaded on the user's consent and checked
against the SHA-256 in `plugin.json` (the same digest GitHub publishes for the release asset). The optional
PSScriptAnalyzer compatibility profiles are not unpacked.

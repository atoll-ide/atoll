# Privacy

Atoll IDE has no account, no telemetry, no analytics and no advertising. The project runs no server: nothing about you or your code is sent to its authors.

As on any connection, a service the IDE contacts sees your IP address. This page lists when that happens.

## What the IDE does by itself

| When | Where | What is sent |
|---|---|---|
| Once a day, a few seconds after the start | `api.github.com` | A request for the list of Atoll releases, with the program name `Atoll-IDE`. **Turn it off in Settings → About.** |
| When you open Settings → Plugins (if the list is older than an hour), and on the first-run screen | `raw.githubusercontent.com` | A request for the plugin catalog |
| When you open the page of a plugin that has screenshots, once per picture | `raw.githubusercontent.com` | A request for the picture. It is kept on the computer after that |

## What happens after you ask for it

- **Updating Atoll** (Settings → About) downloads the installer of the new version from the project's releases on GitHub. Nothing is downloaded or installed until you click.
- **Installing** a plugin, a language server or a program downloads it from its publisher: GitHub, npm, nodejs.org, python.org, Microsoft and others. The IDE shows what is downloaded and how big it is, and asks first.
- **Language servers** are programs of other authors that run on your computer and read your project there. Some fetch data themselves: the JSON and YAML servers, for example, download public schemas for well-known files. Where a server has a telemetry setting, the IDE turns it off if it can. The .NET SDK has telemetry of its own, which Microsoft describes.
- **Git and server sync (SFTP/FTPS)** connect to the servers you set up.
- **AI agents** send your messages, and the parts of the project they work with, to the company behind the agent you chose. Its privacy policy applies.
- **The Xray plugin** connects to the proxy server you gave it, and asks `cloudflare.com` which country sites see you in when you connect or press "Check".
- **Your project's own programs** — what you run, debug or start in the terminal — do what they were written to do.

## What stays on your computer

Settings, sessions, copies of unsaved edits and the error log are in `%APPDATA%\Atoll`. Passwords for server sync are in Windows Credential Manager. "Report a Problem…" opens a form on GitHub in your browser: you see the text and decide whether to send it.

Uninstalling Atoll leaves `%APPDATA%\Atoll` in place, so that your settings survive a reinstall. Delete the folder to remove them.

Other programs and plugins that are not made by this project have their own policies.

Questions: [open an issue](https://github.com/atoll-ide/atoll/issues).

## Earlier versions of your files

Atoll keeps earlier versions of the text files you open in it, so that a text can be brought back without Git (Settings → Editor → File History; on by default). They stay on this computer, in `%APPDATA%\Atoll\history`, and are never sent anywhere. They are kept for 30 days (7 or 90 if you choose so) and take at most 200 MB. Files that usually hold passwords and keys are left out: `.env`, `.pem`, `.key`, `.pfx`, `.ppk`, `id_rsa` and the like. "Clear the History" deletes all of it.

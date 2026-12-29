# Common questions

## Is it free?

Yes, for any use. Atoll is open source under the MIT license. Some programs it can install have terms of their own, for example Intelephense or Microsoft's compiler; you see them before the download.

## Does it work on macOS or Linux?

Not yet. Windows 10 and 11 come first.

## Can I use VS Code extensions?

Not the extensions themselves. Themes can be imported in Settings → Appearance. Snippets, grammars and `launch.json` have the same format.

## What does it send over the network?

There is no account and no telemetry. Once a day Atoll asks GitHub whether there is a new version; Settings → About turns that off. The rest is in [Privacy](../PRIVACY.md).

## There are no hints or errors in my file

1. Does the bottom bar say "Restricted Mode"? Then language servers are off. Click it to trust the folder, if you know where it comes from.
2. Settings → Plugins: is the plugin of the language installed and on?
3. The bottom bar also says whether the language server runs, and why it does not.
4. Hints and highlighting are off in very large files, so that they still scroll smoothly.

## Git does nothing

[Git for Windows](https://git-scm.com) has to be installed, and the folder trusted.

## How do I change the language of the IDE?

Settings → Plugins: install a language pack, for example Russian. Then choose the language in Settings → Appearance and restart Atoll.

## It uses too much memory

- Settings → Appearance → Rendering → "Processor" saves about 80 MB. On a large screen scrolling may be less smooth.
- Turn off the plugins you do not use.
- Language servers are separate programs and the largest part. They stop when they are not needed for a while.

## Downloads do not work here

Settings → Tools → "Proxy Server" takes an http proxy for the IDE and what it starts. If you have a subscription or a link for Xray, there is a plugin for it.

## Can I use my Claude or ChatGPT subscription?

- **ChatGPT:** yes. Install the AI Agents plugin, choose Codex and sign in.
- **Claude:** yes, in a terminal tab, where the plugin runs the official Claude Code. In the chat panel Claude works only with an API key.

## Where are my settings?

In `%APPDATA%\Atoll`. The folder stays when you uninstall Atoll. Settings of a project are in its `.ide` folder.

## Something broke

Settings → About → "Create an Issue…" opens a form on GitHub with the version filled in. A screenshot and `errors.log` from the logs folder help. For a security problem, please write [privately](https://github.com/atoll-ide/atoll/security/advisories/new).

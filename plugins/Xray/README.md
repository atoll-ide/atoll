# Xray

A proxy for the IDE through [Xray-core](https://github.com/XTLS/Xray-core): when plugins, language servers or agents cannot be reached directly.

## What it does

- Takes a subscription address, `vless`, `vmess`, `trojan` and `ss` links, or a client config of Xray.
- Sends through the server the IDE's downloads and what the IDE starts: terminals, git over https, npm, agents.
- Shows the country sites see you in, and how fast the server answers.
- Can connect when the IDE starts.

## Getting started

1. Open the Xray panel and add what your provider gave you.
2. Agree to the download of Xray-core (about 16 MB).
3. Choose a server and connect. Open new terminals: the old ones keep the old connection.

## Good to know

- The rest of the computer is not touched, no system setting is changed.
- If the connection breaks, nothing silently goes around the proxy: the IDE asks what to do.
- Links are kept encrypted, the key is in Windows Credential Manager.
- Not through the proxy: SSH and SFTP, the web commands of Windows PowerShell 5.1.

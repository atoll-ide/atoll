# Server Sync

Keeps a project folder and a folder on a server the same, over SFTP or FTPS. Made for sites on ordinary hosting: edit here, send only what changed.

## What it does

- **Compares three states:** your files, the files on the server and what they were after the last sync. So it knows who changed what.
- **Shows a plan first:** what goes up, what comes down, what is in conflict. Nothing changes before you press Run.
- **Deletes only with your permission,** a separate check box.
- **Conflicts:** look at both versions side by side and choose.
- **Upload on save,** if you turn it on and the file on the server has not changed.
- **Exclusions** as in `.gitignore`, with a ready set for WordPress: uploads, cache, backups.

## Getting started

1. Open the Server panel and add a server: the address, the user, a password, an SSH key or ssh-agent.
2. At the first connection compare the fingerprint with the one your hosting shows.
3. Choose the folder on the server and compare.

## Good to know

- Plain FTP without encryption is not supported: the password would travel in the open.
- Passwords are kept in Windows Credential Manager, encrypted for your Windows account.
- Have a backup of the site before the first sync.

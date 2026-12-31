# PHP and WordPress

Choose the **PHP and WordPress** bundle on the first start. It brings PHP, WordPress, the web languages and Server Sync.

PHP itself, Composer and WP-CLI have check boxes there, and are in Settings → Tools later. They go into the IDE's folder; the system does not change.

## PHP

- Completion, documentation, errors and navigation come from Intelephense. Its free part is used; renaming a symbol needs its paid key.
- `Ctrl+F5` runs the open script.

### Debug a script

`F5` debugs with Xdebug, which has to be in the PHP you use. XAMPP, Laragon and Local have it. The PHP 8.6 that Atoll installs does not yet: Xdebug has no Windows build for it.

To use another PHP, choose "Edit Debug Configurations…" next to ▶ and add its path to the configuration:

```json
"runtimeExecutable": "C:\\xampp\\php\\php.exe"
```

### Debug a site

1. Choose "PHP: Listen for Xdebug" in the list next to ▶ and press `F5`.
2. Turn on Xdebug in the PHP of the site: in `php.ini`, `xdebug.mode=debug` and `xdebug.start_with_request=yes`. The port is 9003, the default of Xdebug 3.
3. Put a breakpoint and open the page in the browser.

## WordPress

Open a site, its `wp-content`, a theme or a plugin. Atoll sees by itself that it is WordPress.

- Functions, classes and hooks of WordPress are in the completion.
- Snippets start with `wp-`: a plugin header, a post type, a shortcode, a REST route.
- Files are checked against the WordPress Coding Standards when you open and save them. Many problems are fixed by one command.
- The **Hooks** panel lists every action and filter of the folder.
- WP-CLI is in the command palette. Commands that change the site ask first.

## Sync with a hosting

The **Server** panel keeps the folder on your computer and the folder on the server the same, over SFTP or FTPS.

![The plan of a sync: a conflict, files to upload, to download and to delete](../images/server-sync.png)

1. Make a backup of the site.
2. Add a server: the address, the user, and a password, an SSH key or ssh-agent.
3. At the first connection compare the fingerprint with the one your hosting shows.
4. Choose the folder on the server and press "Compare".
5. Read the plan. Nothing changes before you press "Run", and deletions need a check box of their own.

For WordPress, uploads, the cache and backups are left out from the start. You can change that in the settings of the server.

Uploading a file when it is saved is off until you turn it on in the settings of the server. A file that has changed on the server is not overwritten.

Plain FTP without encryption is not supported: the password would travel in the open.

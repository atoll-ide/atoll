# PHP

PHP with the Intelephense server, running and debugging with Xdebug.

## What it does

- **Hints:** completion, parameters, documentation on hover, errors as you type.
- **Navigation:** go to definition, references, symbols.
- **Mixed files:** outside `<?php ?>` the rules of HTML apply.
- **Run and debug:** `Ctrl+F5` runs the file, `F5` debugs it with Xdebug.
- **Snippets:** `func`, `foreach`, `class`, `try`, `addaction` and others.

## Getting started

Open a `.php` file and agree to install the server. If there is no PHP on the computer, Settings → Tools installs PHP 8.6 and Composer into the IDE's folder: only the IDE's terminals and runs see them.

## What is downloaded

- Intelephense, an npm package on the IDE's own Node.js.
- PHP (38 MB) and Composer (3.6 MB), x64, only if you ask for them.
- php-debug: 1.7 MB, on the first `F5`.

## Good to know

- Intelephense is not open source. The free part is here; rename and a few other features need its paid key.
- Debugging needs a PHP with Xdebug: XAMPP, Laragon and Local have it. For PHP 8.6 there is no Xdebug on Windows yet.
- For a site in the browser there is a configuration that listens for Xdebug.
- For WordPress there is a separate plugin.

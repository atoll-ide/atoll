# WordPress

For those who write themes, plugins and whole sites on WordPress.

## What it does

- **Hints** for WordPress functions, classes and hooks.
- **Snippets** that start with `wp-`: a plugin and theme header, a post type, a shortcode, a REST route, AJAX, a nonce and more.
- **Coding standards:** files are checked on open and save (PHP_CodeSniffer with WordPress Coding Standards), many problems are fixed by one command.
- **The Hooks panel:** every action and filter of the folder, a click opens the place.
- **WP-CLI** from the palette: caches, permalinks, lists of plugins and themes, updates, any command of your own.

## Getting started

Open a site, its `wp-content`, a theme or a plugin: the plugin finds out by itself that it is WordPress. In other folders it does nothing.

## What is downloaded

PHP_CodeSniffer with the standards (2.3 MB) and WP-CLI (5.6 MB), each when first needed and after you agree. They need PHP: the PHP plugin can install it.

## Good to know

- The PHP plugin has to be on: it brings the language itself.
- Checks and WP-CLI run code of the folder, so only in one you trust.
- Commands that change the site ask first. Make a backup before updates.

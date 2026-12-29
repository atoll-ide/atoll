'use strict';
// The project's own copy of a tool. It is looked for from the file's folder up to the project's folder and not
// above it: the user trusts that folder, nothing is known about the ones around it.
const fs = require('fs');
const path = require('path');

/** The folder of the package `name` for a file or folder inside `root`, or null when the project has none. */
function projectCopy(name, from, root) {
  const top = path.resolve(root);
  let folder = path.resolve(from);
  if (folder !== top && !folder.toLowerCase().startsWith(top.toLowerCase().replace(/[\\/]+$/, '') + path.sep)) {
    return null;
  }

  for (;;) {
    const candidate = path.join(folder, 'node_modules', ...name.split('/'));
    if (fs.existsSync(path.join(candidate, 'package.json'))) {
      return candidate;
    }

    if (folder.toLowerCase() === top.toLowerCase() || path.dirname(folder) === folder) {
      return null;
    }

    folder = path.dirname(folder);
  }
}

module.exports = { projectCopy };

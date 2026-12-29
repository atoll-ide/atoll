'use strict';
// Starts Biome's own language server: the project's copy, so that the result is the same as of its command and CI;
// without one, the IDE's. Arguments: the folder with the IDE's packages.
const path = require('path');
const { projectCopy } = require('./project-copy');

const own = path.join(process.argv[2], 'node_modules', '@biomejs', 'biome');
const biome = projectCopy('@biomejs/biome', process.cwd(), process.cwd()) || own;

process.argv = [process.argv[0], path.join(biome, 'bin', 'biome'), 'lsp-proxy'];
require(process.argv[1]);

'use strict';
// A small language server over Prettier, which has none of its own: formatting of a document and of a range.
// The project's Prettier with its config, plugins and .prettierignore; without a copy in the project, the IDE's.
// Arguments: the folder with the IDE's packages. The current folder is the project's.
const fs = require('fs');
const path = require('path');
const { fileURLToPath } = require('url');
const { lineEdits } = require('./line-edits');
const { projectCopy } = require('./project-copy');

const root = process.cwd();
const own = path.join(process.argv[2], 'node_modules', 'prettier');
const documents = new Map();

// Prettier and its plugins may print; stdout is the protocol's.
console.log = console.info = console.debug = console.error;

// ---------- Protocol ----------

function send(message) {
  const body = JSON.stringify({ jsonrpc: '2.0', ...message });
  process.stdout.write(`Content-Length: ${Buffer.byteLength(body)}\r\n\r\n${body}`);
}

let received = Buffer.alloc(0);
process.stdin.on('data', (chunk) => {
  received = Buffer.concat([received, chunk]);
  for (;;) {
    const header = received.indexOf('\r\n\r\n');
    if (header < 0) return;
    const length = /content-length: *(\d+)/i.exec(received.toString('ascii', 0, header));
    const start = header + 4;
    if (!length || received.length < start + Number(length[1])) return;
    const end = start + Number(length[1]);
    const message = JSON.parse(received.toString('utf8', start, end));
    received = received.subarray(end);
    handle(message);
  }
});
process.stdin.on('end', () => process.exit(0));

async function handle({ id, method, params }) {
  if (id === undefined) {
    notified(method, params);
    return;
  }

  try {
    send({ id, result: (await answer(method, params)) ?? null });
  } catch (error) {
    // A syntax error comes with a picture of the code after the first line.
    send({ id, error: { code: -32803, message: String((error && error.message) || error).split('\n')[0] } });
  }
}

function notified(method, params) {
  switch (method) {
    case 'textDocument/didOpen':
      documents.set(params.textDocument.uri, params.textDocument.text);
      break;
    case 'textDocument/didChange':
      documents.set(params.textDocument.uri, params.contentChanges[params.contentChanges.length - 1].text);
      break;
    case 'textDocument/didClose':
      documents.delete(params.textDocument.uri);
      break;
    case 'exit':
      process.exit(0);
  }
}

function answer(method, params) {
  switch (method) {
    case 'initialize':
      return {
        capabilities: { textDocumentSync: 1, documentFormattingProvider: true, documentRangeFormattingProvider: true },
        serverInfo: { name: 'prettier' },
      };
    case 'textDocument/formatting':
      return format(params.textDocument.uri);
    case 'textDocument/rangeFormatting':
      return format(params.textDocument.uri, params.range);
    default:
      return null;
  }
}

// ---------- Formatting ----------

async function format(uri, range) {
  const source = documents.get(uri);
  if (source === undefined) return null;
  const file = fileURLToPath(uri);
  const prettier = require(projectCopy('prettier', path.dirname(file), root) || own);

  // Read again every time: the config may have changed.
  await prettier.clearConfigCache();
  const options = (await prettier.resolveConfig(file, { editorconfig: true })) || {};
  for (const ignorePath of ignoreFiles(file)) {
    if ((await prettier.getFileInfo(file, { ignorePath })).ignored) return [];
  }

  if (!options.parser) {
    const info = await prettier.getFileInfo(file, { plugins: options.plugins });
    if (!info.inferredParser) return null; // not a file for Prettier: another formatter may take it
  }

  // The editor keeps the line breaks of the file; Prettier would answer with its own.
  const text = source.replace(/\r\n?/g, '\n');
  const settings = { ...options, filepath: file, endOfLine: 'lf' };
  if (range) {
    settings.rangeStart = offsetOf(text, range.start);
    settings.rangeEnd = offsetOf(text, range.end);
  }

  const formatted = await prettier.format(text, settings);
  const newLine = source.includes('\r\n') ? '\r\n' : '\n';
  const edits = lineEdits(text, formatted);
  return newLine === '\n' ? edits : edits.map((e) => ({ ...e, newText: e.newText.replace(/\n/g, newLine) }));
}

/** .prettierignore of the folders from the file's up to the project's, and the project's .gitignore, as the command does. */
function ignoreFiles(file) {
  const found = [];
  const top = path.resolve(root).toLowerCase();
  for (let folder = path.dirname(file); ; folder = path.dirname(folder)) {
    const candidate = path.join(folder, '.prettierignore');
    if (fs.existsSync(candidate)) found.push(candidate);
    if (folder.toLowerCase() === top || path.dirname(folder) === folder) break;
  }

  const git = path.join(root, '.gitignore');
  if (fs.existsSync(git)) found.push(git);
  return found;
}

function offsetOf(text, position) {
  let offset = 0;
  for (let line = 0; line < position.line; line++) {
    const next = text.indexOf('\n', offset);
    if (next < 0) return text.length;
    offset = next + 1;
  }

  return Math.min(offset + position.character, text.length);
}

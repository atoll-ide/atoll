# Test files

Files for checking the IDE by hand. Open the `samples` folder with "Open Folder" (Ctrl+O).

Do not edit these files in other editors: some of them deliberately have an unusual encoding or line endings. Git does not touch them (`samples/** -text` in `.gitattributes`). The Cyrillic text in them is intentional — it is what the encoding checks need.

## languages/ — syntax highlighting

Open each file. The status bar on the right should show the language name, and the code should have separate colors for:

- keywords (`class`, `public`, `return`, `if`, HTML tags);
- strings (`"..."`, `'...'`, template strings);
- comments (italic);
- numbers and constants (`42`, `0x1F`, `true`, `null`);
- functions and methods (`IncrementAsync`, `render`, `useState`);
- types (`Counter`, `List`, `Promise`, HTML attributes).

Operators and brackets use the plain text color.

| File | What to check |
|---|---|
| `Sample.cs` | C#: generics, an attribute, record, enum, string interpolation |
| `sample.ts`, `App.tsx` | TypeScript and TSX: interfaces, JSX tags and attributes |
| `sample.js` | a regular expression, the private field `#items` |
| `sample.php` | PHP mixed with HTML, as in WordPress themes |
| `sample.py` | a decorator, an f-string, a docstring, async |
| `sample.cpp`, `sample.h` | the `#include` and `#define` preprocessor, templates, a lambda |
| `index.html` | HTML with embedded CSS and JavaScript |
| `styles.css`, `styles.scss` | selectors, properties, units, variables |
| `sample.json`, `sample.yaml`, `sample.xml` | data and configs |
| `sample.md` | headings, bold, italic, code, a link |
| `sample.sql`, `sample.ps1` | an SQL query, a PowerShell script |
| `shader.hlsl`, `Island.shader`, `sample.vert`, `sample.wgsl` | shaders: HLSL, Unity ShaderLab, GLSL, WGSL |
| `plain.txt` | no highlighting, language "Plain Text" |

Also: in Appearance, change the syntax colors and the themes — the code should recolor at once.

## encodings/ — encodings

The text should read normally (Cyrillic letters, «quotes», ё, №), and the status bar should show the encoding:

| File | Expected in the status bar |
|---|---|
| `utf8.txt` | UTF-8 |
| `utf8-bom.txt` | UTF-8 BOM |
| `utf16-le.txt` | UTF-16 LE, CRLF |
| `utf16-be.txt` | UTF-16 BE, CRLF |
| `windows-1251.php` | Windows-1251, CRLF |

Saving: add a line, Ctrl+S, close and reopen the file — the encoding in the status bar is the same and the text is intact. Afterwards, restore the files with `git checkout -- samples`.

## line-endings/ — line endings

| File | Expected |
|---|---|
| `crlf.txt` | CRLF |
| `lf.txt` | LF |
| `cr.txt` | CR |
| `mixed.txt` | Mixed |
| `no-newline.txt` | — |

## A large file

A 50 MB file is not kept in the repository; make one yourself, for example by repeating any source file up to the size (`$t = Get-Content src\Atoll.App\MainWindow.Files.cs -Raw; Set-Content $env:TEMP\big-50mb.cs ($t * [math]::Ceiling(50MB / $t.Length))`). Open it in the IDE with "Open File": highlighting should be off, and the status bar should show a message about a large file.

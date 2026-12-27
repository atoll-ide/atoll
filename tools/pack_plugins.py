"""Packs plugins into a catalog: one <id>-<version>.zip per plugin and index.json with sizes and SHA-256.

Data plugins (plugins/lang-*) are taken from the sources; plugins with code from the build output, so build first:
    dotnet build src/Atoll.App -c Release
    python -I tools/pack_plugins.py --out artifacts/catalog
    python -I tools/pack_plugins.py --out dist --base-url https://github.com/atoll-ide/plugins/releases/download/<tag>/
    dotnet run --project tools/CatalogSigner -- sign dist/index.json

Without --base-url the zips are named relative to index.json: the folder works as a catalog on disk
(«Адрес каталога…» on the plugins page). With it, the links point to where the zips will be uploaded.
--screenshots <folder> adds the pictures of plugin.json's "screenshots": they are copied to <out>/screenshots/ and
have to be published next to index.json, in the repository of the catalog.
A catalog the IDE fetches over https must be signed (index.json.sig, docs/SECURITY.md S4): sign after packing,
and do not change index.json afterwards. The example extension "todo" is left out unless named in --only.
"""
import argparse
import hashlib
import json
import os
import shutil
import sys
import zipfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SKIP_FILES = {'.pdb'}  # debugging symbols: not for users
MAX_SCREENSHOT = 1 << 20  # Atoll.Core PluginScreenshots.MaxBytes
NOT_IN_CATALOG = {'todo'}  # the example extension: for plugin authors, not for users


def strip_jsonc(text):
    """JSON with // and /* */ comments and trailing commas (the IDE accepts them) -> plain JSON."""
    out = []
    i, n = 0, len(text)
    in_string = False
    while i < n:
        c = text[i]
        if in_string:
            out.append(c)
            if c == '\\' and i + 1 < n:
                out.append(text[i + 1])
                i += 2
                continue
            if c == '"':
                in_string = False
            i += 1
        elif c == '"':
            in_string = True
            out.append(c)
            i += 1
        elif text.startswith('//', i):
            while i < n and text[i] not in '\r\n':
                i += 1
        elif text.startswith('/*', i):
            end = text.find('*/', i + 2)
            i = n if end < 0 else end + 2
        else:
            out.append(c)
            i += 1
    plain = ''.join(out)
    # Trailing commas: a comma followed only by whitespace before } or ].
    result = []
    in_string = False
    for j, c in enumerate(plain):
        if in_string:
            result.append(c)
            if c == '"' and plain[j - 1] != '\\':
                in_string = False
            continue
        if c == '"':
            in_string = True
        elif c == ',':
            rest = plain[j + 1:].lstrip()
            if rest[:1] in ('}', ']'):
                continue
        result.append(c)
    return ''.join(result)


def read_manifest(folder):
    with open(os.path.join(folder, 'plugin.json'), encoding='utf-8-sig') as f:
        return json.loads(strip_jsonc(f.read()))


def plugin_folders(config):
    """(source folder, kind) of every plugin: data ones from plugins/, ones with code from the build."""
    built = os.path.join(ROOT, 'src', 'Atoll.App', 'bin', config, 'net10.0', 'plugins')
    for name in sorted(os.listdir(os.path.join(ROOT, 'plugins'))):
        source = os.path.join(ROOT, 'plugins', name)
        if not os.path.isfile(os.path.join(source, 'plugin.json')):
            continue
        manifest = read_manifest(source)
        if manifest.get('assembly') or manifest.get('process'):
            # The build puts it under the project name (e.g. plugins/Sftp -> SftpPlugin): find it by id.
            match = None
            if os.path.isdir(built):
                for candidate in os.listdir(built):
                    path = os.path.join(built, candidate)
                    if os.path.isfile(os.path.join(path, 'plugin.json')) and read_manifest(path).get('id') == manifest['id']:
                        match = path
            if match is None:
                sys.exit(f'{name}: no build output in {built} — run "dotnet build src/Atoll.App -c {config}" first')
            yield match, manifest
        else:
            yield source, manifest


def tool_entries(manifest):
    """Programs of contributes.tools with their download size per platform, for the first-run screen."""
    result = []
    for tool in manifest.get('contributes', {}).get('tools') or []:
        sizes = {platform: d.get('size', 0) for platform, d in (tool.get('downloads') or {}).items() if d.get('size')}
        releases = tool.get('releases') or {}
        if not sizes and releases.get('size'):
            # Found at install time (the latest release); the size is the plugin's estimate.
            sizes = {'win-x64': releases['size'], 'win-arm64': releases['size']}
        result.append({'id': tool['id'], 'name': tool.get('name') or tool['id'], 'sizes': sizes})
    return result


def read_bundles():
    """plugins/bundles.json: sets of plugins for the first-run screen."""
    path = os.path.join(ROOT, 'plugins', 'bundles.json')
    if not os.path.isfile(path):
        return []
    with open(path, encoding='utf-8-sig') as f:
        return json.loads(strip_jsonc(f.read()))


def readme(folder):
    """README.md for the plugins page: in the index it can be read before the plugin is installed."""
    path = os.path.join(folder, 'README.md')
    if not os.path.isfile(path):
        return ''
    with open(path, encoding='utf-8-sig') as f:
        return f.read()


def screenshots(manifest, source, out):
    """Copies the pictures of "screenshots" to out/screenshots/<id>/ and returns their entries for the index."""
    result = []
    for shot in manifest.get('screenshots') or []:
        path = os.path.join(source, manifest['id'], shot['file'])
        if not os.path.isfile(path):
            sys.exit(f"{manifest['id']}: no screenshot {path}")
        if os.path.getsize(path) > MAX_SCREENSHOT:
            sys.exit(f'{path}: larger than {MAX_SCREENSHOT // 1024} KB, the IDE would not show it')
        file = f"screenshots/{manifest['id']}/{shot['file']}"
        target = os.path.join(out, file)
        os.makedirs(os.path.dirname(target), exist_ok=True)
        if os.path.abspath(path) != os.path.abspath(target):
            shutil.copyfile(path, target)
        result.append({'file': file, 'sha256': sha256(path), 'caption': shot.get('caption', '')})
    return result


def pack(folder, target):
    with zipfile.ZipFile(target, 'w', zipfile.ZIP_DEFLATED) as z:
        for root, dirs, files in os.walk(folder):
            dirs.sort()
            for name in sorted(files):
                if os.path.splitext(name)[1].lower() in SKIP_FILES:
                    continue
                full = os.path.join(root, name)
                z.write(full, os.path.relpath(full, folder).replace(os.sep, '/'))


def sha256(path):
    h = hashlib.sha256()
    with open(path, 'rb') as f:
        for chunk in iter(lambda: f.read(1 << 20), b''):
            h.update(chunk)
    return h.hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('--out', required=True, help='folder for the zips and index.json')
    parser.add_argument('--config', default='Release', help='build configuration of plugins with code (Release)')
    parser.add_argument('--base-url', default='', help='where the zips will be downloaded from (ends with /)')
    parser.add_argument('--screenshots', help='folder with <plugin id>/<file> of the pictures; without it the catalog has none')
    parser.add_argument('--only', nargs='*', help='plugin ids to pack (default: all)')
    args = parser.parse_args()

    out = os.path.abspath(args.out)
    os.makedirs(out, exist_ok=True)
    entries = []
    for folder, manifest in plugin_folders(args.config):
        plugin_id = manifest['id']
        if args.only and plugin_id not in args.only:
            continue
        if not args.only and plugin_id in NOT_IN_CATALOG:
            continue
        version = manifest.get('version') or '0.0.0'
        file_name = f'{plugin_id}-{version}.zip'
        target = os.path.join(out, file_name)
        pack(folder, target)
        languages = manifest.get('contributes', {}).get('languages') or []
        is_language = bool(languages)
        is_locale = not is_language and bool(manifest.get('contributes', {}).get('localizations'))
        # Files the plugin is for, so the IDE can offer it when such a file is opened.
        extensions = []
        for language in languages:
            for item in (language.get('extensions') or []) + (language.get('filenames') or []):
                value = item.strip().lower()
                if value and value not in extensions:
                    extensions.append(value)
        # Languages its debuggers start, so F5 can offer the plugin.
        debugs = []
        for debugger in manifest.get('contributes', {}).get('debuggers') or []:
            debugs += [l for l in debugger.get('languages') or [] if l not in debugs]
        entries.append({
            'id': plugin_id,
            'name': manifest.get('name') or plugin_id,
            **({'summary': manifest['summary']} if manifest.get('summary') else {}),
            'description': manifest.get('description', ''),
            **({'icon': manifest['icon']} if manifest.get('icon') else {}),
            **({'changes': manifest['changes']} if manifest.get('changes') else {}),
            'version': version,
            **({'readme': text} if (text := readme(folder)) else {}),
            'apiVersion': manifest.get('apiVersion', 1),
            # Runs inside the IDE: such a plugin depends on the oldest API an IDE works with.
            **({'code': 'ide' if manifest.get('assembly') else 'process'} if manifest.get('assembly') or manifest.get('process') else {}),
            'kind': 'language' if is_language else 'locale' if is_locale else 'feature',
            **({'screenshots': shots} if args.screenshots and (shots := screenshots(manifest, args.screenshots, out)) else {}),
            'url': args.base_url + file_name,
            'sha256': sha256(target),
            'size': os.path.getsize(target),
            **({'extensions': extensions} if extensions else {}),
            **({'debugs': debugs} if debugs else {}),
            **({'tools': tools} if (tools := tool_entries(manifest)) else {}),
        })
        print(f'{file_name:40} {os.path.getsize(target) / 1024:9.0f} KB')

    index = {'format': 1, 'plugins': entries, 'bundles': read_bundles()}
    with open(os.path.join(out, 'index.json'), 'w', encoding='utf-8', newline='\n') as f:
        json.dump(index, f, ensure_ascii=False, indent=2)
        f.write('\n')
    print(f'{len(entries)} plugins, index: {os.path.join(out, "index.json")}')


if __name__ == '__main__':
    main()

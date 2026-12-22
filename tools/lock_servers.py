"""Makes the package-lock.json files the IDE installs npm servers from (docs/SECURITY.md, S6).

A lock pins the whole tree: every package's version, download address and SHA-512. The IDE installs a server
that has one with "npm ci", which installs exactly that tree or fails.

    python -I tools/lock_servers.py                  # every lock named in plugins/*/plugin.json, from its packages
    python -I tools/lock_servers.py --refresh        # also every other lock (the Agents plugin), from its own packages
    python -I tools/lock_servers.py <lock.json> <package@version>...   # one lock for these packages

Run it after changing a server's version (the tests fail while a lock and its packages differ) and now and then
to take fixes in the second-level packages. Needs npm on PATH. Nothing is installed: npm only resolves the tree
(--package-lock-only, --ignore-scripts).
"""
import argparse
import glob
import json
import os
import shutil
import subprocess
import sys
import tempfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
LOCK_NAME = 'atoll-server'


def split_package(spec):
    at = spec.rfind('@')
    return (spec[:at], spec[at + 1:]) if at > 0 else (spec, '')


def strip_jsonc(text):
    """plugin.json may have // comments; the language plugins have none, so plain JSON is tried first."""
    try:
        return json.loads(text)
    except json.JSONDecodeError:
        sys.path.insert(0, os.path.join(ROOT, 'tools'))
        from pack_plugins import strip_jsonc as strip
        return json.loads(strip(text))


def make_lock(lock_path, packages):
    dependencies = {}
    for spec in packages:
        name, version = split_package(spec)
        if not version:
            sys.exit(f'{spec}: give an exact version (name@1.2.3)')
        dependencies[name] = version

    with tempfile.TemporaryDirectory() as folder:
        with open(os.path.join(folder, 'package.json'), 'w', encoding='utf-8') as f:
            json.dump({'name': LOCK_NAME, 'private': True, 'dependencies': dependencies}, f, indent=2)
        npm = shutil.which('npm')
        if npm is None:
            sys.exit('npm was not found on PATH')
        subprocess.run([npm, 'install', '--package-lock-only', '--ignore-scripts', '--no-audit', '--no-fund',
                        '--loglevel=error'], cwd=folder, check=True)
        os.makedirs(os.path.dirname(lock_path), exist_ok=True)
        with open(os.path.join(folder, 'package-lock.json'), encoding='utf-8') as f:
            text = f.read()
        with open(lock_path, 'w', encoding='utf-8', newline='\n') as f:
            f.write(text)

    with open(lock_path, encoding='utf-8') as f:
        tree = json.load(f)['packages']
    print(f'{os.path.relpath(lock_path, ROOT)}: {" ".join(packages)}, {len(tree) - 1} packages')


def plugin_locks():
    """(lock path, packages) of every npm server with a lock in the plugins' manifests."""
    for manifest in sorted(glob.glob(os.path.join(ROOT, 'plugins', '*', 'plugin.json'))):
        with open(manifest, encoding='utf-8') as f:
            data = strip_jsonc(f.read())
        for server in data.get('contributes', {}).get('languageServers', []):
            npm = server.get('npm') or {}
            if npm.get('lock'):
                yield os.path.normpath(os.path.join(os.path.dirname(manifest), npm['lock'])), npm.get('packages', [])


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('--refresh', action='store_true', help='also re-make every other lock from its own packages')
    parser.add_argument('lock', nargs='?', help='the lock file to make')
    parser.add_argument('packages', nargs='*', help='its packages, name@version')
    args = parser.parse_args()

    if args.lock:
        if not args.packages:
            sys.exit('name the packages: lock_servers.py <lock.json> <package@version>...')
        make_lock(os.path.abspath(args.lock), args.packages)
        return

    done = {}
    for lock, packages in plugin_locks():
        key = lock
        if key in done:
            if done[key] != sorted(packages):
                sys.exit(f'{lock} is named by two servers with different packages')
            continue
        same = next((path for path, made in done.items() if made == sorted(packages)), None)
        if same is not None:
            # The same packages in another plugin: one resolution, so that both share one installed copy.
            os.makedirs(os.path.dirname(lock), exist_ok=True)
            shutil.copyfile(same, lock)
            print(f'{os.path.relpath(lock, ROOT)}: same as {os.path.relpath(same, ROOT)}')
        else:
            make_lock(lock, packages)
        done[key] = sorted(packages)

    if args.refresh:
        for lock in sorted(glob.glob(os.path.join(ROOT, 'plugins', '*', 'npm-locks', '*.json'))):
            if lock in done:
                continue
            with open(lock, encoding='utf-8') as f:
                root = json.load(f)['packages']['']
            make_lock(lock, [f'{n}@{v}' for n, v in root.get('dependencies', {}).items()])


if __name__ == '__main__':
    main()

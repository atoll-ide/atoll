"""Checks the licenses of the project's dependencies: fails on any license not known to be compatible with MIT.

    dotnet build Atoll.slnx           # restore first: the NuGet packages must be in the local cache
    python -I tools/check_licenses.py

NuGet: every package of every project, transitive ones included ("dotnet list package --include-transitive"),
license from the package's .nuspec. npm: every package in the locks the plugins ship (plugins/*/npm-locks/*.json),
license from the lock. Those are not shipped with the IDE (it downloads them when the user agrees), but they run
on the user's machine, so they are checked too.

A dependency with another license, or none, goes into tools/license-exceptions.json with the reason it is fine;
until then the check fails. Exit code 0: all known; 1: something to look at.
"""
import fnmatch
import glob
import json
import os
import re
import subprocess
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))

# SPDX ids that can be used in (or by) an MIT project.
ALLOWED = {
    'MIT', 'MIT-0', 'Apache-2.0', 'BSD-2-Clause', 'BSD-3-Clause', '0BSD', 'ISC', 'Unlicense', 'CC0-1.0',
    'BlueOak-1.0.0', 'Zlib', 'Python-2.0', 'MS-PL', 'BSL-1.0', 'PSF-2.0', 'CC-BY-4.0', 'WTFPL',
}


def allowed(expression):
    """An SPDX expression: "A OR B" needs one of them allowed, "A AND B" both. Brackets are flattened."""
    text = expression.replace('(', ' ').replace(')', ' ').strip()
    if not text:
        return False
    return any(all(part.strip() in ALLOWED for part in alternative.split(' AND '))
               for alternative in re.split(r'\s+OR\s+', text))


def nuget_packages():
    """(id, version) of every package of the solution, transitive ones included."""
    out = subprocess.run(['dotnet', 'list', os.path.join(ROOT, 'Atoll.slnx'), 'package', '--include-transitive',
                          '--format', 'json'], capture_output=True, text=True, check=True).stdout
    found = set()
    for project in json.loads(out).get('projects', []):
        for framework in project.get('frameworks', []):
            for kind in ('topLevelPackages', 'transitivePackages'):
                for package in framework.get(kind, []):
                    found.add((package['id'], package['resolvedVersion']))
    return sorted(found)


def nuget_license(package_id, version):
    folder = os.environ.get('NUGET_PACKAGES') or os.path.join(os.path.expanduser('~'), '.nuget', 'packages')
    nuspec = os.path.join(folder, package_id.lower(), version.lower(), package_id.lower() + '.nuspec')
    if not os.path.exists(nuspec):
        return None
    with open(nuspec, encoding='utf-8-sig') as f:
        text = f.read()
    match = re.search(r'<license\s+type="expression"[^>]*>([^<]+)</license>', text)
    if match:
        return match.group(1).strip()
    match = re.search(r'<license\s+type="file"[^>]*>([^<]+)</license>', text)
    if match:
        return 'file:' + match.group(1).strip()
    match = re.search(r'<licenseUrl>([^<]+)</licenseUrl>', text)
    return 'url:' + match.group(1).strip() if match else None


def npm_packages():
    """(name, version, license, lock) of every package in the shipped locks."""
    for lock in sorted(glob.glob(os.path.join(ROOT, 'plugins', '*', 'npm-locks', '*.json'))):
        with open(lock, encoding='utf-8') as f:
            packages = json.load(f).get('packages', {})
        for path, entry in packages.items():
            if path:
                name = path[path.rfind('node_modules/') + len('node_modules/'):]
                yield name, entry.get('version', ''), entry.get('license'), os.path.relpath(lock, ROOT)


def main():
    with open(os.path.join(ROOT, 'tools', 'license-exceptions.json'), encoding='utf-8') as f:
        exceptions = json.load(f)

    def excepted(kind, name):
        return any(fnmatch.fnmatchcase(name, pattern) for pattern in exceptions.get(kind, {}))

    problems = []
    used = {'nuget': set(), 'npm': set()}
    count = 0
    for package_id, version in nuget_packages():
        count += 1
        license_ = nuget_license(package_id, version)
        if license_ is None and not excepted('nuget', package_id):
            problems.append(f'NuGet {package_id} {version}: not in the local cache or no license (restore first)')
        elif not (license_ and allowed(license_)) and not excepted('nuget', package_id):
            problems.append(f'NuGet {package_id} {version}: {license_ or "no license"}')
        used['nuget'].update(p for p in exceptions.get('nuget', {}) if fnmatch.fnmatchcase(package_id, p))

    for name, version, license_, lock in npm_packages():
        count += 1
        if not (isinstance(license_, str) and allowed(license_)) and not excepted('npm', name):
            problems.append(f'npm {name} {version} ({lock}): {license_ or "no license"}')
        used['npm'].update(p for p in exceptions.get('npm', {}) if fnmatch.fnmatchcase(name, p))

    stale = [f'{kind}: {p}' for kind in ('nuget', 'npm') for p in exceptions.get(kind, {}) if p not in used[kind]]
    for line in problems:
        print('license: ' + line)
    for line in stale:
        print('license: an exception matches no dependency any more, remove it: ' + line)
    if problems or stale:
        print(f'{len(problems)} dependencies to check; add the fine ones with a reason to tools/license-exceptions.json')
        return 1
    print(f'{count} dependencies, all licenses known')
    return 0


if __name__ == '__main__':
    sys.exit(main())

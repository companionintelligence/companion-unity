#!/usr/bin/env python3
"""Compare the Unity assets and ARM64 libraries in a Compass Aura APK and Play bundle."""
import argparse
import hashlib
from pathlib import Path
import subprocess
import tempfile
from zipfile import ZipFile

GAME = 'lib/arm64-v8a/libgame.so'
PROFILES = 'BUNDLE-METADATA/com.android.tools.build.profiles/'
REQUIRED = {GAME, 'lib/arm64-v8a/libUnityOpenXR.so', 'lib/arm64-v8a/libil2cpp.so'}


def payload_path(name, bundle):
    if bundle:
        if name in (PROFILES + 'baseline.prof', PROFILES + 'baseline.profm'):
            return 'assets/dexopt/' + name[len(PROFILES):]
        if not name.startswith('base/'):
            return None
        name = name[5:]
    if name.startswith(('lib/', 'assets/')) and not name.endswith('/'):
        return name
    return None


def payload(path, objcopy):
    result = {}
    with ZipFile(path) as archive:
        for entry in archive.infolist():
            item = payload_path(entry.filename, path.suffix == '.aab')
            if item is None:
                continue
            if item in result:
                raise ValueError(f'Duplicate payload entry in {path.name}: {item}')
            data = archive.read(entry)
            if item == GAME:
                # Gradle relinks GameActivity in the new build directory. Ignore
                # only its linker build ID, preserving code, data and other notes.
                with tempfile.TemporaryDirectory() as tmp:
                    source, target = Path(tmp) / 'libgame.so', Path(tmp) / 'compare.so'
                    source.write_bytes(data)
                    subprocess.run([objcopy, '--remove-section', '.note.gnu.build-id',
                                    source, target], check=True)
                    data = target.read_bytes()
            result[item] = hashlib.sha256(data).digest()
    return result


def check(expected, actual):
    missing = REQUIRED.difference(expected)
    if missing or not any(k.startswith('assets/bin/Data/') for k in expected):
        raise ValueError('The reference APK is missing Unity data or required XR libraries')
    changed = sorted(k for k in expected.keys() | actual.keys() if expected.get(k) != actual.get(k))
    if changed:
        raise ValueError('Changed, added or missing payload entries: ' + ', '.join(changed))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('aura_apk', type=Path)
    parser.add_argument('play_builds', nargs='+', type=Path)
    parser.add_argument('--objcopy', default='llvm-objcopy')
    args = parser.parse_args()
    original = payload(args.aura_apk, args.objcopy)
    for build in args.play_builds:
        check(original, payload(build, args.objcopy))
        print(f'{build.name} matches all {len(original)} reference assets and libraries')

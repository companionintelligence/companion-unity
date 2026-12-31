#!/usr/bin/env python3
"""Check a signed Compass APK for PICO Store upload without installing or uploading it."""
import argparse
import hashlib
import json
import re
import shutil
import subprocess
from pathlib import Path

PACKAGE = 'com.companionintelligence.compass.unity'


def require(condition, message):
    if not condition:
        raise ValueError(message)


def check_record(record):
    require(record.get('route') == 'PicoIntegration',
            'The Khronos build is for local testing. Rebuild with COMPANION_PICO_ROUTE=integration.')
    for key, expected in {
        'product': 'compass', 'device': 'pico4pro', 'applicationId': PACKAGE,
        'development': False, 'result': 'Succeeded', 'errorCount': 0,
        'manifestProblems': [], 'overridesInPackage': False, 'xrOperator': 'absent',
        'scenes': ['Assets/Apps/Compass/Scenes/Compass.unity'],
    }.items():
        require(record.get(key) == expected, f'Unexpected {key} in build record')


def check_apk(badging, manifest, signer, certificate):
    require(f"package: name='{PACKAGE}'" in badging, 'Wrong application ID')
    require('application-debuggable' not in badging, 'Debuggable APK')
    require("native-code: 'arm64-v8a'" in badging, 'Expected ARM64 APK')
    require('android.intent.category.LAUNCHER' in manifest and 'pvr.app.type' in manifest,
            'PICO launcher or app type missing')
    require(re.search(r'"(?:pvr\.sdk\.version|pxr\.sdk\.version_code)"', manifest),
            'PICO SDK version missing')
    require('android.permission.WRITE_SETTINGS' not in manifest and
            'android.permission.RECORD_AUDIO' not in manifest, 'Unexpected permissions')
    fingerprints = re.findall(r'^Signer #\d+ certificate SHA-256 digest: ([0-9a-fA-F]{64})$', signer, re.M)
    require(len(fingerprints) == 1 and fingerprints[0].lower() == certificate.replace(':', '').lower(),
            'APK must have exactly one signer matching the publisher certificate')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('apk', type=Path)
    parser.add_argument('--certificate-sha256', required=True)
    args = parser.parse_args()
    record = json.loads(args.apk.with_suffix('.build.json').read_text(encoding='utf-8'))
    check_record(record)
    require(hashlib.sha256(args.apk.read_bytes()).hexdigest() == record['sha256'].lower(),
            'Signed APK differs from build record')

    def run(tool, *options):
        # The whole path: on Windows apksigner is a .bat file, which subprocess does not find by its name alone.
        path = shutil.which(tool)
        require(path, f'Add the Android SDK build-tools directory to PATH for {tool}')
        return subprocess.check_output([path, *options, str(args.apk)], text=True)

    check_apk(run('aapt2', 'dump', 'badging'),
              run('aapt2', 'dump', 'xmltree', '--file', 'AndroidManifest.xml'),
              run('apksigner', 'verify', '--print-certs'), args.certificate_sha256)
    run('zipalign', '-c', '-P', '16', '4')
    print('PICO release package checks passed')


if __name__ == '__main__':
    try:
        main()
    except (ValueError, KeyError, OSError, subprocess.CalledProcessError) as error:
        raise SystemExit(str(error)) from error

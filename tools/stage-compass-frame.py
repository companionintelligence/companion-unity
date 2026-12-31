#!/usr/bin/env python3
"""Prepare a local, APK-only Steam Frame depot. Never installs or uploads."""
import argparse
import hashlib
import json
import re
import shutil
import subprocess
import zipfile
from pathlib import Path


def require(condition, reason):
    if not condition:
        raise SystemExit(reason)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("build", type=Path, help="Output directory from tools/build.sh compass steamframe")
    parser.add_argument("depot", type=Path, help="New directory for this build only")
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--preview", action="store_true", help="Allow a debug signer for local hardware checks")
    mode.add_argument("--certificate-sha256", help="Expected release certificate fingerprint from the publisher")
    args = parser.parse_args()
    stem = args.build / "companion-compass-steamframe"
    record = json.loads(stem.with_suffix(".build.json").read_text(encoding="utf-8"))
    apk = stem.with_suffix(".apk")
    expected = {
        "product": "compass", "device": "steamframe", "route": "KhronosOpenXR",
        "applicationId": "com.companionintelligence.compass.unity", "buildTarget": "Android",
        "result": "Succeeded", "errorCount": 0, "manifestProblems": [], "minSdk": 29,
        "overridesInPackage": False, "xrOperator": "absent", "keystorePlugin": "bundled",
    }
    for key, value in expected.items():
        require(record.get(key) == value, f"Unexpected {key} in the build record")
    require("COMPANION_DEVICE_STEAMFRAME" in record["defines"], "Missing Steam Frame device define")
    digest = hashlib.sha256(apk.read_bytes()).hexdigest()
    require(digest == record["sha256"].lower(), "APK does not match the Unity build record")
    with zipfile.ZipFile(apk) as package:
        files = set(package.namelist())
        require("assets/Valve-OpenXR-LICENSE.txt" in files, "Missing Valve OpenXR notice")
        require({p.split("/")[1] for p in files if p.startswith("lib/") and p.endswith(".so")}
                == {"arm64-v8a"}, "Expected ARM64 libraries only")
        require("lib/arm64-v8a/libil2cpp.so" in files, "Missing IL2CPP runtime")

    # Verify the signed APK itself as well as the accompanying build record.
    # By their whole paths: on Windows apksigner is a .bat file, which subprocess does not find by its name alone.
    aapt2, apksigner = shutil.which("aapt2"), shutil.which("apksigner")
    require(aapt2 and apksigner, "Add the Android SDK build-tools directory to PATH for aapt2 and apksigner")
    badging = subprocess.check_output([aapt2, "dump", "badging", apk], text=True)
    require("package: name='" + expected["applicationId"] + "'" in badging, "Wrong package")
    require("minSdkVersion:'29'" in badging or "sdkVersion:'29'" in badging, "Wrong min SDK")
    certs = subprocess.check_output([apksigner, "verify", "--print-certs", apk], text=True)
    debug = "android debug" in certs.lower()
    if not args.preview:
        require(record["development"] is False and "application-debuggable" not in badging,
                "Development APK requires --preview")
        require(not debug, "Android Debug signer requires --preview")
        fingerprint = args.certificate_sha256.replace(":", "").lower()
        found = re.findall(r"^signer #\d+ certificate sha-256 digest: ([a-f0-9]{64})$", certs.lower(), re.M)
        require(found == [fingerprint], "Release signer mismatch")

    # Refuse to mix builds or copy logs and records into SteamPipe content.
    args.depot.mkdir(parents=True, exist_ok=False)
    target = args.depot / apk.name
    shutil.copyfile(apk, target)
    require(hashlib.sha256(target.read_bytes()).hexdigest() == digest, "Staged APK checksum mismatch")
    print("Local preview" if args.preview else "Publisher certificate matched")
    if debug:
        print("Android Debug signer. Keep this preview out of release depots.")
    print(f"{digest}  {target}")


if __name__ == "__main__":
    main()

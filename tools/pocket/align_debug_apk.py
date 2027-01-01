#!/usr/bin/env python3
"""Produce a separate mmap-eligible Pocket APK with the existing Android debug identity."""
import argparse
import copy
import hashlib
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import zipfile

from check_apk import verify


SIGNATURE = re.compile(r'META-INF/(?:MANIFEST\.MF|[^/]+\.(?:SF|RSA|DSA|EC))')
STARTUP = re.compile(r'assets/bin/Data/(?:Resources/(?:unity default resources|unity_builtin_extra)'
                     r'|globalgamemanagers(?:\.assets\.split[0-9]+)?|level[0-2]'
                     r'|sharedassets[01]\.assets(?:\.split[0-9]+)?)')


def store_startup(source, output):
    """Remove compression only for the staged player's early Unity resources."""
    with zipfile.ZipFile(source) as package, zipfile.ZipFile(output, "x") as target:
        for item in package.infolist():
            if SIGNATURE.fullmatch(item.filename):
                continue
            entry = copy.copy(item)
            if STARTUP.fullmatch(entry.filename):
                entry.compress_type = zipfile.ZIP_STORED
            with package.open(item) as src, target.open(entry, "w") as dst:
                shutil.copyfileobj(src, dst, length=1024 * 1024)


def payloads(apk):
    """Compare uncompressed content and compression modes, ignoring only v1 signing files."""
    with zipfile.ZipFile(apk) as package:
        result = {}
        for entry in package.infolist():
            if SIGNATURE.fullmatch(entry.filename):
                continue
            if entry.filename in result:
                raise ValueError("Duplicate APK entry")
            digest = hashlib.sha256()
            with package.open(entry) as f:
                for block in iter(lambda: f.read(1024 * 1024), b""):
                    digest.update(block)
            result[entry.filename] = entry.compress_type, digest.digest()
        return result


def debug_signer(signer, apk):
    info = subprocess.check_output([signer, "verify", "--print-certs", apk], text=True)
    certs = re.findall(r"^Signer #\d+ certificate SHA-256 digest: ([0-9a-f]{64})$", info, re.M)
    if len(certs) != 1 or "Signer #1 certificate DN: CN=Android Debug," not in info:
        raise ValueError("Expected one Android debug signer. Do not use for distribution.")
    return certs[0]


def align(source, output, tools, keystore, *, store_initial=False):
    if source.suffix != ".apk" or output.suffix != ".apk" or output.exists():
        raise ValueError("Provide a source APK and a new output APK path")
    zipalign = shutil.which("zipalign")
    signer = shutil.which("apksigner")
    keytool = shutil.which("keytool")
    if not (zipalign and signer and keytool):
        raise ValueError("Put the JDK and Android SDK build-tools on PATH")
    # Only accept the standard local Android debug key, never production credentials.
    fingerprint = debug_signer(signer, source)
    local = subprocess.check_output([keytool, "-exportcert", "-alias", "androiddebugkey",
                                     "-keystore", keystore, "-storepass", "android"])
    if fingerprint != hashlib.sha256(local).hexdigest():
        raise ValueError("Source APK does not use the local Android debug key")
    with zipfile.ZipFile(source) as z:
        ears = "lib/arm64-v8a/libpocket_ears.so" in z.namelist()
    verify(source, tools, ears)
    with tempfile.TemporaryDirectory(dir=output.parent) as work:
        unsigned = Path(work) / "aligned.apk"
        signed = Path(work) / "signed.apk"
        to_align = source
        expected = payloads(source)
        if store_initial:
            to_align = Path(work) / "stored.apk"
            store_startup(source, to_align)
            for name, (_, digest) in expected.items():
                if STARTUP.fullmatch(name):
                    expected[name] = zipfile.ZIP_STORED, digest
        subprocess.run([zipalign, "-P", "16", "64", to_align, unsigned], check=True)
        # By default recent apksigner versions undo the 64-byte alignment.
        subprocess.run([signer, "sign", "--alignment-preserved", "true",
                        "--ks", keystore, "--ks-key-alias", "androiddebugkey",
                        "--ks-pass", "pass:android", "--out", signed, unsigned], check=True)
        if debug_signer(signer, signed) != fingerprint:
            raise ValueError("Signer changed")
        subprocess.run([zipalign, "-c", "-P", "16", "64", signed], check=True)
        result = verify(signed, tools, ears, require_mmap=True)
        if payloads(signed) != expected:
            raise ValueError("APK payload changed")
        # Both paths are on the same volume. Never replace a concurrent build.
        os.link(signed, output)
        return result["gguf_offset"]


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--store-startup", action="store_true",
                        help="Store early Unity assets without compression for cold launch QA")
    args = parser.parse_args()
    ndk = Path(os.environ["ANDROID_NDK_HOME"])
    tools = next((ndk / "toolchains/llvm/prebuilt").glob("*/bin"))
    debug = Path.home() / ".android/debug.keystore"
    offset = align(args.source, args.output, tools, debug, store_initial=args.store_startup)
    print(f"Private QA only. Signed GGUF offset {offset}, aligned to 64 bytes.")

#!/usr/bin/env python3
"""Verify that a Unity Pocket QA APK can start from the package without a GGUF copy."""
import argparse
import base64
import hashlib
import json
import os
from pathlib import Path
import struct
import subprocess
import tempfile
import zipfile

from stage import SHA, SIZE, check_recognition_payload, recognition_pack


def mapped_model_offset(apk, model, require_mmap=False):
    # ZIP alignment applies to the payload, not the local header. The signing
    # step can rewrite the extra field independently of the central directory.
    with apk.open("rb") as f:
        f.seek(model.header_offset)
        header = f.read(30)
        if len(header) != 30 or header[:4] != b"PK\x03\x04":
            raise ValueError("Missing model local header")
        offset = model.header_offset + 30 + sum(struct.unpack_from("<HH", header, 26))
        f.seek(offset)
        if f.read(4) != b"GGUF":
            raise ValueError("Model header not found at APK offset")
    if require_mmap and offset % 64:
        raise ValueError(f"GGUF at byte {offset} requires buffered loading. "
                         "Align the APK with zipalign -P 16 64 and preserve alignment during signing.")
    return offset


def check_compiled_guide(package, provenance):
    for key, name in (("launch_sha256", "assets/Pocket/launch.txt"),
                      ("binary_sha256", "lib/arm64-v8a/libpocket_native.so")):
        if hashlib.sha256(package.read(name)).hexdigest() != provenance.get(key):
            raise ValueError(f"Compiled guide provenance mismatch for {name}")
    if provenance.get("model_sha256") != SHA:
        raise ValueError("Compiled guide expects a different model")


def verify(apk, tools, ears, require_mmap=False, provenance=None):
    with zipfile.ZipFile(apk) as package, tempfile.TemporaryDirectory() as directory:
        entries = package.namelist()
        if len(entries) != len(set(entries)):
            raise ValueError("Duplicate APK entries")
        if provenance is not None:
            check_compiled_guide(package, provenance)
        prompts = package.read("assets/Pocket/launch.txt").splitlines()
        if not prompts:
            raise ValueError("Missing Pocket launch prompts")
        for index, line in enumerate(prompts):
            prefix = base64.b64decode(line, validate=True)
            if not 0 < len(prefix) <= 4096 or "\0" in prefix.decode("utf-8"):
                raise ValueError(f"Invalid Pocket launch prompt {index}")
        for name in ("FLITE-LICENSE.txt", "FLITE-ACKNOWLEDGEMENTS.txt",
                     "LIQUID-LICENSE.txt", "LLAMA-CPP-LICENSE.txt"):
            if not package.getinfo("assets/Pocket/" + name).file_size:
                raise ValueError(f"Empty notice {name}")
        metadata = package.getinfo("assets/bin/Data/Managed/Metadata/global-metadata.dat")
        if not metadata.file_size or metadata.compress_type != zipfile.ZIP_STORED:
            raise ValueError("Missing or compressed IL2CPP metadata")
        model = package.getinfo("assets/Pocket/model.gguf")
        if model.file_size != SIZE or model.compress_type != zipfile.ZIP_STORED:
            raise ValueError("Model size or compression would prevent the fast path")
        offset = mapped_model_offset(apk, model, require_mmap)
        digest = hashlib.sha256()
        with package.open(model) as stream:
            for block in iter(lambda: stream.read(1024 * 1024), b""):
                digest.update(block)
        if digest.hexdigest() != SHA:
            raise ValueError("Model hash mismatch")
        libraries = {
            "pocket_native": ["pocket_open", "pocket_prepare", "pocket_begin", "pocket_next",
                              "pocket_reset", "pocket_close"],
            "pocket_launch": ["pocket_launch_take", "Java_computer_ci_avatar_PocketDevice_preloadGuide"],
            "pocket_speech": ["pocket_unity_speak", "pocket_unity_free"]
        }
        if ears:
            prefix = "assets/PocketEars/"
            pack = recognition_pack({key[len(prefix):] for key in entries if key.startswith(prefix)})
            for name in ("VOSK-LICENSE", "VOSK-NOTICE", pack):
                if not package.getinfo(prefix + name).file_size:
                    raise ValueError(f"Empty recognition asset {name}")
            if pack == "en.voskpack":
                if package.getinfo(prefix + pack).compress_type != zipfile.ZIP_STORED:
                    raise ValueError("Android compressed en.voskpack")
                with package.open(prefix + pack) as payload:
                    check_recognition_payload(payload)
            libraries.update({"pocket_ears": [], "vosk": []})
        for name, expected in libraries.items():
            library = Path(directory) / ("lib" + name + ".so")
            library.write_bytes(package.read("lib/arm64-v8a/" + library.name))
            segments = subprocess.check_output([tools / "llvm-readelf", "-W", "-l", library], text=True)
            alignments = [int(row.split()[-1], 16) for row in segments.splitlines()
                          if row.strip().startswith("LOAD ")]
            if not alignments or min(alignments) < 16384:
                raise ValueError(f"Bad ELF alignment for {library.name}")
            symbols = subprocess.check_output([tools / "llvm-nm", "-D", "--defined-only", library], text=True)
            exports = {line.split()[-1] for line in symbols.splitlines() if line.strip()}
            missing = set(expected) - exports
            if missing:
                raise ValueError(f"{library.name} missing {missing}")
        return {"launch_prompts": len(prompts), "il2cpp_metadata_bytes": metadata.file_size,
                "gguf_offset": offset, "gguf_bytes": model.file_size, "gguf_mmap_eligible": offset % 64 == 0,
                "sha256": digest.hexdigest(), "verified_arm64": list(libraries)}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("apk", type=Path)
    parser.add_argument("--ears", action="store_true")
    parser.add_argument("--require-mmap", action="store_true",
                        help="Reject a signed APK if its GGUF would use the buffered loader")
    parser.add_argument("--guide", type=Path, help="Check the signed payload against compile_guide provenance")
    args = parser.parse_args()
    ndk = Path(os.environ["ANDROID_NDK_HOME"])
    tools = next((ndk / "toolchains/llvm/prebuilt").glob("*/bin"))
    record = None
    if args.guide is not None:
        record = json.loads(args.guide.read_text())
        if not isinstance(record, dict):
            raise ValueError("Expected a guide provenance object")
    print(json.dumps(verify(args.apk, tools, args.ears, args.require_mmap, record), indent=2))

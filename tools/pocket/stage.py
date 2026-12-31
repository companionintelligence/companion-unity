#!/usr/bin/env python3
"""Stage the optional offline Pocket pack in a dedicated Avatar Unity build checkout."""
import argparse
import hashlib
import io
import json
import re
import shutil
import subprocess
import tempfile
import zipfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
SHA = "1093f1331319199bbcacdbd7ecc9aa6e5678db6b55073948d0f508be90c8ab68"
SIZE = 229313568
PLUGIN = "Assets/Apps/Avatar/Plugins"
DATA = "Assets/Apps/Avatar/Resources/PocketData"
ROOT = "Assets/StreamingAssets/Pocket"


def android(args, dest):
    plugin = dest / "Android"
    plugin.mkdir(parents=True)
    with tempfile.TemporaryDirectory() as temporary:
        classes = Path(temporary)
        subprocess.run([args.javac, "-source", "8", "-target", "8", "-Xlint:-options",
                        "-cp", args.android_jar, "-d", classes, HERE / "PocketDevice.java"], check=True)
        jar = io.BytesIO()
        with zipfile.ZipFile(jar, "w") as code:
            for file in classes.rglob("*.class"):
                code.write(file, file.relative_to(classes))
        with zipfile.ZipFile(plugin / "PocketDevice.aar", "w", zipfile.ZIP_DEFLATED) as archive:
            archive.writestr("classes.jar", jar.getvalue())
            archive.writestr("AndroidManifest.xml", """<manifest xmlns:android="http://schemas.android.com/apk/res/android" package="computer.ci.avatar.pocket">
  <uses-sdk android:minSdkVersion="26" />
  <queries><intent><action android:name="android.intent.action.TTS_SERVICE" /></intent></queries>
</manifest>""")
            archive.writestr("proguard.txt", "-keep class computer.ci.avatar.PocketDevice { public *; }\n")
            archive.write(args.library, "jni/arm64-v8a/libpocket_native.so")
    importer(plugin / "PocketDevice.aar", "a105c221ef3c4a5db458b6b9f205cec6", "Android: Android")


def ios(args, dest):
    plugin = dest / "iOS"
    plugin.mkdir(parents=True)
    shutil.copyfile(args.library, plugin / "libpocket_native.a")
    shutil.copyfile(HERE / "PocketVoice.mm", plugin / "PocketVoice.mm")
    importer(plugin / "libpocket_native.a", "efa3fb65cdce4cec93ae45748048eac7", "iPhone: iOS")
    importer(plugin / "PocketVoice.mm", "29c43990bd9d43e785e83492c6da002d", "iPhone: iOS", True)


def importer(file, guid, platform, voice=False):
    # These plugins sit under the Avatar product, outside the project-wide
    # Assets/Plugins/iOS folder used for automatic import defaults.
    settings = """\n        AddToEmbeddedBinaries: false
        CPU: AnyCPU
        CompileFlags: -fobjc-arc
        FrameworkDependencies: AVFoundation;""" if voice else " {}"
    file.with_name(file.name + ".meta").write_text(f"""fileFormatVersion: 2
guid: {guid}
PluginImporter:
  externalObjects: {{}}
  serializedVersion: 2
  iconMap: {{}}
  executionOrder: {{}}
  defineConstraints:
  - COMPANION_PRODUCT_AVATAR
  isPreloaded: 0
  isOverridable: 0
  isExplicitlyReferenced: 0
  validateReferences: 1
  platformData:
  - first:
      Any:
    second:
      enabled: 0
      settings: {{}}
  - first:
      Editor: Editor
    second:
      enabled: 0
      settings:
        DefaultValueInitialized: true
  - first:
      {platform}
    second:
      enabled: 1
      settings:{settings}
""")


def stage(args):
    if args.model.stat().st_size != SIZE:
        raise ValueError("Unexpected GGUF size")
    digest = hashlib.sha256()
    with args.model.open("rb") as f:
        for block in iter(lambda: f.read(1024 * 1024), b""):
            digest.update(block)
    if digest.hexdigest() != SHA:
        raise ValueError("Unexpected GGUF digest")
    source = json.loads((args.catalog / "characters.json").read_text())
    if not source or any(not re.fullmatch(r"[a-z0-9_-]+", key) for key in source):
        raise ValueError("Invalid Pocket catalog")
    with tempfile.TemporaryDirectory(dir=args.project) as temporary:
        tmp = Path(temporary)
        data, root, plugin = tmp / DATA, tmp / ROOT, tmp / PLUGIN
        destinations = [Path(DATA), Path(ROOT), Path(PLUGIN) / ("Android" if args.android_jar else "iOS")]
        for relative in destinations + [Path(PLUGIN) / ("iOS" if args.android_jar else "Android")]:
            if (args.project / relative).exists():
                raise ValueError(f"{relative} already exists. Use a fresh dedicated Avatar build checkout.")
        data.mkdir(parents=True)
        root.mkdir(parents=True)
        if args.android_jar:
            android(args, plugin)
        else:
            ios(args, plugin)
        # Use packaged TextAssets. Avoid re-encoding the original credited previews.
        catalog = []
        for key, item in source.items():
            catalog.append({"id": key, "name": item["name"], "voice": "device"})
            shutil.copyfile(args.catalog / "people" / f"{key}.jpg", data / f"{key}.bytes")
        (data / "catalog.json").write_text(json.dumps({"characters": catalog}, ensure_ascii=False))
        for filename in ["CREDIT.md", "LICENSE", "NOTICE", "MODEL-LICENSE.md", "THIRD_PARTY.md"]:
            shutil.copyfile(args.catalog / filename, root / filename)
        shutil.copyfile(args.license, root / "LIQUID-LICENSE.txt")
        shutil.copyfile(args.llama_license, root / "LLAMA-CPP-LICENSE.txt")
        shutil.copyfile(args.model, root / "model.gguf")
        for relative in destinations:
            target = args.project / relative
            target.parent.mkdir(parents=True, exist_ok=True)
            (tmp / relative).rename(target)
        print(f"Staged {len(catalog)} Pocket portraits and {SIZE} verified GGUF bytes in {args.project}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--project", type=Path, required=True)
    parser.add_argument("--catalog", type=Path, required=True)
    parser.add_argument("--model", type=Path, required=True)
    parser.add_argument("--library", type=Path, required=True)
    parser.add_argument("--license", type=Path, required=True)
    parser.add_argument("--llama-license", type=Path, required=True)
    parser.add_argument("--javac", default="javac")
    platform = parser.add_mutually_exclusive_group(required=True)
    platform.add_argument("--android-jar", type=Path)
    platform.add_argument("--ios", action="store_true")
    stage(parser.parse_args())

#!/usr/bin/env python3
"""Reads <out>/companion-*-*.build.json and the packaged artifacts, writes <out>/matrix.md and <out>/matrix.json."""
import hashlib
import json
import os
import sys

PRODUCTS = ["scan", "avatar", "compass"]
DEVICES = ["quest3", "pico4pro", "aura", "android", "ios", "macos"]


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


def packaged(out, record):
    """The installable file: the APK or app bundle the build made, the .ipa xcodebuild made, or the zipped .app."""
    stem = "companion-%s-%s" % (record["product"], record["device"])
    built = os.path.basename(record.get("artifact") or "")
    # An Android build's own file first: an older APK may sit beside a newer app bundle.
    names = [built] if built.endswith((".apk", ".aab")) else [stem + ".apk", stem + ".ipa", stem + ".app.zip"]
    for name in names:
        path = os.path.join(out, name)
        if os.path.isfile(path):
            return path
    return None


def main(out):
    rows = []
    for product in PRODUCTS:
        for device in DEVICES:
            path = os.path.join(out, "companion-%s-%s.build.json" % (product, device))
            if not os.path.exists(path):
                rows.append({"product": product, "device": device, "result": "NotRun"})
                continue
            with open(path) as f:
                record = json.load(f)
            artifact = packaged(out, record) if record.get("result") == "Succeeded" else None
            if artifact:
                record["package"] = os.path.basename(artifact)
                record["packageBytes"] = os.path.getsize(artifact)
                record["packageSha256"] = sha256(artifact)
            rows.append(record)

    with open(os.path.join(out, "matrix.json"), "w") as f:
        json.dump(rows, f, indent=2)

    lines = ["| Product | Device | Route | Result | Artifact | Size | sha256 | Seconds |",
             "| --- | --- | --- | --- | --- | --- | --- | --- |"]
    for r in rows:
        size = r.get("packageBytes") or r.get("sizeBytes") or 0
        lines.append("| %s | %s | %s | %s | %s | %s | %s | %s |" % (
            r["product"], r["device"], r.get("route", ""), r.get("result", ""),
            "`%s`" % (r.get("package") or os.path.basename(r.get("artifact") or "") or "-"),
            ("%.1f MiB" % (size / 1048576.0)) if size else "-",
            ("`%s`" % (r.get("packageSha256") or r.get("sha256"))) if (r.get("packageSha256") or r.get("sha256")) else "-",
            r.get("seconds", "")))
    with open(os.path.join(out, "matrix.md"), "w") as f:
        f.write("\n".join(lines) + "\n")
    print("\n".join(lines))


if __name__ == "__main__":
    main(sys.argv[1] if len(sys.argv) > 1 else "Builds/matrix")

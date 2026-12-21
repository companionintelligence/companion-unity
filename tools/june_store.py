"""Verify a completed Unity CLI store build before copying only its signed payload to private staging."""
import hashlib
import json
import os
from pathlib import Path
import re
import struct
import subprocess
import sys
from zipfile import ZipFile

ROUTES = {"quest3": "MetaOpenXR", "aura": "AndroidXR", "steamframe": "KhronosOpenXR", "pico4pro": "KhronosOpenXR"}
PLAY = "com.companionintelligence.avatar"
ADDRESS = re.compile(rb"https://[a-f0-9]{32}@o[0-9]+\.ingest(?:\.(?:us|de))?\.sentry\.io/[1-9][0-9]*")


def require(ok, message):
    if not ok:
        raise ValueError(message)


def verify_inputs(device, code, fingerprint, address):
    require(device in ROUTES, "Unknown release target")
    require(re.fullmatch("[1-9][0-9]{0,9}", code) and int(code) <= 2100000000, "Invalid store code")
    require(re.fullmatch("[a-f0-9]{64}", fingerprint), "Expected store signer SHA-256")
    require(not address or (len(address) <= 200 and ADDRESS.fullmatch(address)), "Invalid public diagnostics address")


def check_receipt(receipt, device, code):
    expected = dict(product="avatar", device=device, route=ROUTES[device], buildTarget="Android",
                    productName="Companion Avatar", applicationId=PLAY if device == "aura" else PLAY+".unity",
                    result="Succeeded", development=False, errorCount=0, errors=[], overrides=[],
                    overridesInPackage=False, xrOperator="absent", keystorePlugin="bundled", manifestProblems=[], version="1.2", buildNumber=code,
                    scenes=["Assets/Apps/Avatar/Scenes/NightShift.unity"])
    for field, value in expected.items():
        require(receipt.get(field) == value, "Unexpected receipt field " + field)
    require(receipt.get("defines") == ["COMPANION_PRODUCT_AVATAR", "COMPANION_DEVICE_" + device.upper()],
            "Unexpected product, headset or preview defines")
    require({"android.permission.RECORD_AUDIO", "android.permission.INTERNET"} <= set(receipt["permissions"]),
            "Missing store permissions")
    if device == "aura":
        require("android.software.xr.api.openxr" in receipt["requiredFeatures"], "Missing Play OpenXR feature")


def check_native(archive, prefix):
    """Check the IL2CPP build inside each APK or bundle, before it enters staging."""
    paths = {name for name in archive.namelist() if name.endswith(".so") and "/lib/" in "/" + name}
    arm = prefix + "lib/arm64-v8a/"
    require({arm + name for name in ("libil2cpp.so", "libunity.so", "libUnityOpenXR.so")} <= paths,
            "Missing Unity ARM64 or OpenXR libraries")
    for path in paths:
        require(path.startswith(arm), "Unexpected native ABI or module")
        with archive.open(path) as library:
            header = library.read(64)
            require(len(header) == 64 and header[:6] == b"\x7fELF\x02\x01" and
                    struct.unpack_from("<HH", header, 16) == (3, 183), "Expected ARM64 shared library")
            offset = struct.unpack_from("<Q", header, 32)[0]
            stride, count = struct.unpack_from("<HH", header, 54)
            require(stride == 56 and 0 < count < 65535 and 64 <= offset and
                    offset + stride * count <= archive.getinfo(path).file_size, "Malformed ELF program table")
            library.seek(offset)
            loads = 0
            for _ in range(count):
                kind, _, start, vaddr, _, _, _, align = struct.unpack("<IIQQQQQQ", library.read(stride))
                if kind == 1:  # PT_LOAD
                    loads += 1
                    require(align >= 16384 and not (align & (align - 1)) and (start - vaddr) % 16384 == 0,
                            "Native segments must support 16 KiB pages")
            require(loads, "No loadable native segments")


def check_scene(package, address):
    prefix = "base/" if package.suffix == ".aab" else ""
    with ZipFile(package) as archive:
        require(len(set(archive.namelist())) == len(archive.namelist()), "Duplicate archive entry")
        scene = archive.read(prefix + "assets/bin/Data/level0")
        require(scene and ADDRESS.findall(scene) == ([address] if address else []),
                "Packaged diagnostics destination differs from build input")
        check_native(archive, prefix)


def check_signature(package, fingerprint):
    if package.suffix == ".aab":
        subprocess.run(["java", str(Path(__file__).with_name("JuneBundleSigner.java")), str(package), fingerprint], check=True)
    else:
        result = subprocess.run([os.environ.get("APKSIGNER", "apksigner"), "verify", "--print-certs", str(package)],
                                check=True, text=True, capture_output=True)
        signers = re.findall(r"^Signer #\d+ certificate SHA-256 digest: ([0-9a-f]{64})$", result.stdout, re.M)
        require(signers == [fingerprint] and "android debug" not in result.stdout.lower(), "Unexpected APK signer")


def stage(root, device, code, fingerprint, address):
    suffix = ".aab" if device == "aura" else ".apk"
    package = root / ("companion-avatar-" + device + suffix)
    receipt = json.loads((root / f"companion-avatar-{device}.build.json").read_text())
    check_receipt(receipt, device, code)
    data = package.read_bytes()
    digest = hashlib.sha256(data).hexdigest()
    require(digest == receipt["sha256"] and len(data) == receipt["sizeBytes"], "Package changed after build")
    check_scene(package, address)
    check_signature(package, fingerprint)
    output = root / "verified"
    output.mkdir(mode=0o700)
    (output / package.name).write_bytes(data)
    (output / "SHA256SUMS").write_text(f"{digest}  {package.name}\n")
    (output / "receipt.json").write_text(json.dumps(dict(device=device, file=package.name, sha256=digest,
        package=receipt["applicationId"], code=code, version=receipt["version"], signer=fingerprint,
        diagnostics="opt-in" if address else "omitted", submitted=False), indent=2)+"\n")


if __name__ == "__main__":
    device, code = sys.argv[1:3]
    fingerprint = os.environ["JUNE_CERT_SHA256"].replace(":", "").lower()
    address = os.environ.get("AVATAR_SENTRY_DSN", "").encode()
    verify_inputs(device, code, fingerprint, address)
    if len(sys.argv) == 4:
        stage(Path(sys.argv[3]), device, code, fingerprint, address)
    elif len(sys.argv) != 3:
        sys.exit("Use device code [output-dir]")

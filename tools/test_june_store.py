"""Offline channel tests. Signature fixtures never use the owner's keystore."""
import hashlib
import json
import struct
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
from zipfile import ZipFile

import june_store as gate


def receipt(device):
    return dict(product="avatar", device=device, route=gate.ROUTES[device], buildTarget="Android",
                productName="Companion Avatar", applicationId=gate.PLAY if device == "aura" else gate.PLAY+".unity",
                result="Succeeded", development=False, errorCount=0, errors=[], overrides=[],
                overridesInPackage=False, manifestProblems=[], version="1.2", buildNumber="100",
                defines=["COMPANION_PRODUCT_AVATAR", "COMPANION_DEVICE_" + device.upper()],
                scenes=["Assets/Apps/Avatar/Scenes/NightShift.unity"],
                permissions=["android.permission.RECORD_AUDIO", "android.permission.INTERNET"],
                requiredFeatures=["android.software.xr.api.openxr"], xrOperator="absent", keystorePlugin="bundled")


def shared_library(machine=183, alignment=16384, virtual=0, kind=1):
    header = bytearray(64)
    header[:6] = b"\x7fELF\x02\x01"
    struct.pack_into("<HH", header, 16, 3, machine)
    struct.pack_into("<Q", header, 32, 64)
    struct.pack_into("<HH", header, 54, 56, 1)
    return header + struct.pack("<IIQQQQQQ", kind, 5, 0, virtual, 0, 120, 120, alignment)


def add_libraries(archive, prefix, library):
    for name in ("libil2cpp.so", "libunity.so", "libUnityOpenXR.so"):
        archive.writestr(prefix + "lib/arm64-v8a/" + name, library)


class JuneStore(unittest.TestCase):
    address = b"https://" + b"a"*32 + b"@o1.ingest.de.sentry.io/123"
    fp = "1"*64

    def test_all_targets(self):
        for device in gate.ROUTES:
            gate.verify_inputs(device, "100", self.fp, self.address)
            gate.verify_inputs(device, "100", self.fp, b"")
            gate.check_receipt(receipt(device), device, "100")

    def test_invalid_inputs(self):
        for args in [("phone", "100", self.fp, b""), ("quest3", "100", "bad", b""),
                     ("aura", "100", self.fp, self.address + b"?foo"), ("aura", "100", self.fp, b"bad")]:
            with self.assertRaises(ValueError):
                gate.verify_inputs(*args)
        for value in ["0", "0100", "-1", "1\n", "1.0", "2100000001", "100;echo hi"]:
            with self.assertRaises(ValueError):
                gate.verify_inputs("quest3", value, self.fp, b"")

    def test_reject_incorrect_or_private_packages(self):
        for device in gate.ROUTES:
            for field, value in dict(development=True, device="phone", route="ARCore", errorCount=1,
                    overrides=["local"], overridesInPackage=True, manifestProblems=["feature"],
                    scenes=["Fixtures.unity"], permissions=[], applicationId=gate.PLAY+".unity.june12qa",
                    buildNumber="90", defines=["COMPANION_JUNE_PREVIEW"], version="0.2",
                    xrOperator="bundled", keystorePlugin="absent").items():
                with self.subTest(device=device, field=field), self.assertRaises(ValueError):
                    gate.check_receipt({**receipt(device),field:value}, device, "100")
        with self.assertRaises(ValueError):
            gate.check_receipt({**receipt("aura"),"requiredFeatures":[]}, "aura", "100")
        with self.assertRaises(ValueError):
            gate.check_receipt({**receipt("aura"), "defines": receipt("quest3")["defines"]}, "aura", "100")

    def test_reject_wrong_or_missing_native_libraries(self):
        for prefix in ["", "base/"]:
            for lib in [None, b"bad", shared_library(machine=62), shared_library(alignment=4096),
                        shared_library(virtual=100), shared_library(kind=4), shared_library()[:70]]:
                with tempfile.TemporaryFile() as data:
                    with ZipFile(data, "w") as archive:
                        if lib is not None:
                            add_libraries(archive, prefix, lib)
                    with ZipFile(data) as archive, self.assertRaises(ValueError):
                        gate.check_native(archive, prefix)

    @patch("june_store.check_signature")
    def test_only_validated_payload_and_summary_leave_build_area(self, signature):
        for device in gate.ROUTES:
            with tempfile.TemporaryDirectory() as folder:
                root = Path(folder)
                aab = device == "aura"
                stem = "companion-avatar-" + device
                package = root / (stem + (".aab" if aab else ".apk"))
                with ZipFile(package, "w") as z:
                    z.writestr(("base/" if aab else "") + "assets/bin/Data/level0", b"test"+self.address+b"\x00")
                    add_libraries(z, "base/" if aab else "", shared_library())
                data = package.read_bytes()
                result = dict(receipt(device), sha256=hashlib.sha256(data).hexdigest(), sizeBytes=len(data))
                (root / (stem+".build.json")).write_text(json.dumps(result))
                (root / "private.log").write_bytes(self.address)
                for wrong in [b"", self.address+b"4"]:
                    with self.assertRaises(ValueError):
                        gate.stage(root, device, "100", self.fp, wrong)
                self.assertFalse((root/"verified").exists())
                gate.stage(root, device, "100", self.fp, self.address)
                signature.assert_called_with(package, self.fp)
                output = root / "verified"
                self.assertEqual({p.name for p in output.iterdir()}, {"SHA256SUMS","receipt.json",package.name})
                self.assertNotIn(self.address, (output/"receipt.json").read_bytes())
                self.assertEqual(data, (output/package.name).read_bytes())
                package.write_bytes(data+b"modified")
                with self.assertRaises(ValueError):
                    gate.stage(root, device, "100", self.fp, self.address)

    @patch("june_store.subprocess.run")
    def test_single_apk_signer(self, run):
        signer = "Signer #1 certificate SHA-256 digest: " + self.fp
        for text in ["", signer+"\n"+signer, signer+"\nCN=Android Debug", signer+"a"]:
            run.return_value.stdout = text
            with self.assertRaises(ValueError):
                gate.check_signature(Path("app.apk"), self.fp)
        run.return_value.stdout = signer
        gate.check_signature(Path("app.apk"), self.fp)


if __name__ == "__main__":
    unittest.main()

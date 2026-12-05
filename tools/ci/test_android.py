#!/usr/bin/env python3
"""python3 -I -B -m unittest discover -s tools/ci -p 'test_*.py'"""
import base64
import contextlib
import hashlib
import io
import json
import os
import shutil
import struct
import sys
import tempfile
import unittest
import zipfile
from unittest import mock

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import android_check  # noqa: E402
import android_sign  # noqa: E402
import ci_support  # noqa: E402
import stubs  # noqa: E402

BADGING = """package: name='com.companionintelligence.scan.unity' versionCode='7' versionName='0.1.0'
sdkVersion:'32'
targetSdkVersion:'34'
uses-permission: name='android.permission.CAMERA'
uses-permission: name='android.permission.INTERNET'
"""
MANIFEST = """<manifest xmlns:android="http://schemas.android.com/apk/res/android" android:versionCode="7">
  <uses-sdk android:minSdkVersion="26" android:targetSdkVersion="36"/>
  <uses-permission android:name="android.permission.CAMERA"/>
  <application android:label="Companion Scan"/>
</manifest>"""
CONFIG = {"optimizations": {"uncompressNativeLibraries": {"alignment": "PAGE_ALIGNMENT_16K"}}}
SECRETS = {"KEYSTORE_BASE64": base64.b64encode(b"keystore").decode(), "KEYSTORE_PASSWORD": "store-pass",
           "KEY_ALIAS": "janes-upload-key", "KEY_PASSWORD": "key-pass"}
BURST = "lib/arm64-v8a/lib_burst_generated.so"


def elf(align=0x4000, relro=None, sections=()):
    """A little-endian ELF64 with one PT_LOAD at 0, and optionally a PT_GNU_RELRO and some section headers."""
    segments = [struct.pack("<IIQQQQQQ", 1, 5, 0, 0, 0, 0x8000, 0x8000, align)]
    if relro:
        start, end = relro
        segments.append(struct.pack("<IIQQQQQQ", 0x6474E552, 4, start, start, start, end - start, end - start, 1))
    phoff = 64
    shoff = phoff + 56 * len(segments)
    header = b"\x7fELF\x02\x01\x01" + bytes(9) + struct.pack("<HHIQQQIHHHHHH", 3, 183, 1, 0, phoff, shoff, 0, 64, 56,
                                                              len(segments), 64, len(sections), 0)
    table = b"".join(struct.pack("<IIQQQQIIQQ", 0, 1, 2, addr, 0, size, 0, 0, 1, 0) for addr, size in sections)
    return header + b"".join(segments) + table


def player(name):
    """The libraries of a Unity player in an APK, or in an app bundle's base module."""
    base = "base/" if name.endswith(".aab") else ""
    return {base + "lib/arm64-v8a/libil2cpp.so": elf(), base + BURST: elf()}


def read(path):
    if not os.path.exists(path):
        return ""
    with open(path, encoding="utf-8") as f:
        return f.read()


def sha256(path):
    with open(path, "rb") as f:
        return hashlib.sha256(f.read()).hexdigest()


def record_of(target):
    """Where the signing script records the package it wrote."""
    return os.path.splitext(target)[0] + ".json"


def package(folder, name, libraries):
    path = os.path.join(folder, name)
    with zipfile.ZipFile(path, "w") as z:
        z.writestr("AndroidManifest.xml", "x")
        z.writestr("META-INF/OLD.SF", "debug signature")
        z.writestr("META-INF/OLD.RSA", "debug signature")
        z.writestr("META-INF/MANIFEST.MF", "debug manifest")
        z.writestr("META-INF/services/keep", "kept")
        for entry, data in libraries.items():
            z.writestr(entry, data)
    return path


class Tools(unittest.TestCase):
    """Runs with the stub tools on PATH, in a temporary folder."""

    config = {}

    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.dir = self.tmp.name
        self.stub(dict(self.config))

    def stub(self, config):
        self.env = stubs.install(os.path.join(self.dir, "bin"), config)
        patcher = mock.patch.dict(os.environ, dict(self.env, BUNDLETOOL="bundletool.jar", RUNNER_TEMP=self.dir,
                                                   GITHUB_OUTPUT=os.path.join(self.dir, "output"),
                                                   GITHUB_STEP_SUMMARY=os.path.join(self.dir, "summary")))
        patcher.start()
        self.addCleanup(patcher.stop)

    def quiet(self, function, *args):
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            result = function(*args)
        return result, out.getvalue()


class Elf(unittest.TestCase):
    def test_alignment(self):
        self.assertEqual(0x4000, android_check.elf_alignment(elf())[0])
        self.assertEqual(0x1000, android_check.elf_alignment(elf(0x1000))[0])

    def test_not_a_64_bit_library(self):
        with self.assertRaises(ValueError):
            android_check.elf_alignment(b"\x7fELF\x01\x01" + bytes(60))

    def test_relro_inside_a_page_is_remarked(self):
        sections = ((0x1000, 0x1000), (0x4000, 0x1000))
        self.assertEqual([], android_check.elf_alignment(elf(relro=(0, 0x4000), sections=sections))[1])
        remarks = android_check.elf_alignment(elf(relro=(0, 0x2000), sections=sections))[1]
        self.assertEqual(["RELRO ends inside a 16 KB page (0x2000)"], remarks)


class Libraries(Tools):
    def check(self, libraries):
        report = android_check.Report()
        path = package(self.dir, "p.apk", libraries)
        self.quiet(android_check.check_libraries, path, report)
        return report

    def test_aligned(self):
        report = self.check({"lib/arm64-v8a/libil2cpp.so": elf(), "lib/armeabi-v7a/libold.so": b"not checked"})
        self.assertEqual(0, report.failures, report.lines)

    def test_bundle_paths(self):
        report = self.check({"base/lib/arm64-v8a/libil2cpp.so": elf(0x1000)})
        self.assertEqual(1, report.failures)
        self.assertIn("libil2cpp.so (0x1000)", "\n".join(report.lines))

    def test_no_library(self):
        self.assertEqual(1, self.check({"classes.dex": b""}).failures)


class Burst(Tools):
    """Unity's Burst compiler does not support Android from a Linux editor, and such a build goes ahead without it."""

    def check(self, libraries, release, name="p.apk"):
        report = android_check.Report()
        output = os.path.join(self.dir, "output")
        if os.path.exists(output):
            os.remove(output)
        path = package(self.dir, name, libraries)
        _, said = self.quiet(android_check.check_burst, path, release, report)
        return report, said, read(output)

    def test_with_burst(self):
        for name in ("p.apk", "p.aab"):
            report, _, output = self.check(player(name), release=True, name=name)
            self.assertEqual((0, "burst=true\n"), (report.failures, output), report.lines)

    def test_unsigned_without_burst_is_marked(self):
        report, said, output = self.check({"lib/arm64-v8a/libil2cpp.so": elf()}, release=False)
        self.assertEqual((0, "burst=false\n"), (report.failures, output), report.lines)
        self.assertIn("built without Burst", "\n".join(report.lines))
        self.assertIn("::warning::", said)

    def test_signed_without_burst_fails(self):
        report, said, output = self.check({"base/lib/arm64-v8a/libil2cpp.so": elf()}, release=True, name="p.aab")
        self.assertEqual((1, "burst=false\n"), (report.failures, output), report.lines)
        self.assertIn("built without Burst", said)

    def test_only_the_arm64_library_counts(self):
        libraries = {"lib/arm64-v8a/libil2cpp.so": elf(), "lib/armeabi-v7a/lib_burst_generated.so": elf(),
                     "assets/lib_burst_generated.so": elf()}
        self.assertEqual(1, self.check(libraries, release=True)[0].failures)


class Manifest(Tools):
    config = {"badging": BADGING, "bundle_manifest": MANIFEST, "bundle_config": CONFIG}

    def judge(self, manifest, product="scan", device="quest3", number="7"):
        report = android_check.Report()
        self.quiet(android_check.check_manifest, manifest, product, device, number, report)
        return report

    def test_apk(self):
        manifest = android_check.apk_manifest("p.apk")
        self.assertEqual(("7", 34, 32), (manifest["versionCode"], manifest["targetSdk"], manifest["minSdk"]))
        self.assertEqual(0, self.judge(manifest).failures)

    def test_bundle(self):
        manifest = android_check.bundle_manifest("p.aab")
        self.assertEqual(("7", 36, 26, False), (manifest["versionCode"], manifest["targetSdk"], manifest["minSdk"],
                                                 manifest["debuggable"]))
        self.assertEqual(0, self.judge(manifest, device="android").failures)

    def test_targets(self):
        base = {"versionCode": "7", "permissions": ["android.permission.CAMERA"]}
        for device, target, passes in (("quest3", 34, True), ("quest3", 35, False), ("aura", 33, False),
                                       ("aura", 36, True), ("android", 35, False), ("android", 36, True),
                                       ("pico4pro", 32, True)):
            failures = self.judge(dict(base, targetSdk=target), device=device).failures
            self.assertEqual(passes, failures == 0, (device, target))

    def test_version_code_debuggable_and_permissions(self):
        manifest = {"versionCode": "1", "targetSdk": 34, "debuggable": True,
                    "permissions": ["android.permission.ACCESS_FINE_LOCATION"]}
        report = self.judge(manifest)
        self.assertEqual(3, report.failures, report.lines)
        compass = dict(manifest, versionCode="7", debuggable=False,
                       permissions=["android.permission.ACCESS_FINE_LOCATION", "android.permission.ACCESS_COARSE_LOCATION"])
        self.assertEqual(0, self.judge(compass, product="compass").failures)

    def test_bundle_config(self):
        report = android_check.Report()
        self.quiet(android_check.check_bundle_config, "p.aab", report)
        self.assertEqual(0, report.failures)
        self.stub({"bundle_config": {"optimizations": {"uncompressNativeLibraries": {"enabled": True,
                                                                                     "alignment": "PAGE_ALIGNMENT_4K"}}}})
        report = android_check.Report()
        self.quiet(android_check.check_bundle_config, "p.aab", report)
        self.assertEqual(1, report.failures)


class Signing(Tools):
    def signed(self, name="p.apk", config=None, secrets=None, libraries=None):
        if config is not None:
            self.stub(config)
        source = package(self.dir, name, player(name) if libraries is None else libraries)
        target = os.path.join(self.dir, "signed" + os.path.splitext(name)[1])
        with mock.patch.dict(os.environ, SECRETS if secrets is None else secrets):
            code, out = self.quiet(android_sign.main, ["android_sign.py", source, target])
        return code, out, target

    def test_apk(self):
        code, out, target = self.signed()
        self.assertEqual(0, code, out)
        self.assertEqual(stubs.DIGEST, stubs.signer(target))
        self.assertTrue(out.startswith("::add-mask::janes-upload-key"), out)
        self.assertNotIn("Jane Holder", out)
        calls = stubs.calls(self.env)
        for call in calls:
            self.assertFalse(set(call["env"]) & {"KEYSTORE_BASE64", "KEYSTORE_PASSWORD", "KEY_ALIAS", "KEY_PASSWORD"}, call)
        align = next(c for c in calls if c["tool"] == "zipalign")
        self.assertEqual((["-P", "16", "-f", "4"], []), (align["args"][:4], align["env"]))
        signing = next(c for c in calls if c["tool"] == "apksigner" and c["args"][0] == "sign")
        self.assertEqual({"KS_PASS", "KEY_PASS"}, set(signing["env"]))

    def test_bundle(self):
        code, out, target = self.signed("p.aab")
        self.assertEqual(0, code, out)
        with zipfile.ZipFile(target) as z:
            names = z.namelist()
        self.assertNotIn("META-INF/OLD.SF", names)
        self.assertNotIn("META-INF/MANIFEST.MF", names)
        self.assertIn("META-INF/services/keep", names)

    def test_bundle_with_the_real_zip(self):
        # Info-ZIP reads options from the variable ZIP, which here names the tool to run.
        real = shutil.which("zip", path="/usr/bin:/bin")
        if not real:
            self.skipTest("no zip")
        with mock.patch.dict(os.environ, {"ZIP": real}):
            code, out, target = self.signed("p.aab")
        self.assertEqual(0, code, out)
        with zipfile.ZipFile(target) as z:
            self.assertNotIn("META-INF/OLD.SF", z.namelist())

    def test_records_the_signed_package(self):
        for name in ("p.apk", "p.aab"):
            code, out, target = self.signed(name)
            self.assertEqual(0, code, out)
            record = json.loads(read(record_of(target)) or "null")
            self.assertEqual({"artifact": os.path.basename(target), "sizeBytes": os.path.getsize(target),
                              "sha256": sha256(target), "certificateSha256": stubs.DIGEST,
                              "signedFrom": {"artifact": name, "sha256": sha256(os.path.join(self.dir, name))}}, record)
            summary = read(os.path.join(self.dir, "summary"))
            self.assertIn(sha256(target), summary)
            self.assertIn("%d bytes" % os.path.getsize(target), summary)

    def test_no_signed_package_without_its_record(self):
        os.makedirs(os.path.join(self.dir, "signed.json"))
        code, out, target = self.signed()
        self.assertEqual(1, code, out)
        self.assertFalse(os.path.exists(target))

    def test_wrong_password_leaves_nothing(self):
        code, out, target = self.signed(secrets=dict(SECRETS, KEYSTORE_PASSWORD="wrong"))
        self.assertEqual(1, code)
        self.assertFalse(os.path.exists(target))
        self.assertFalse(os.path.exists(record_of(target)))
        self.assertIn("Signing failed", out)

    def test_other_signer_leaves_nothing(self):
        code, _, target = self.signed(config={"signed_with": "ab" * 32})
        self.assertEqual(1, code)
        self.assertFalse(os.path.exists(target))
        self.assertFalse(os.path.exists(record_of(target)))

    def test_missing_secret(self):
        code, out, target = self.signed(secrets=dict(SECRETS, KEY_PASSWORD=""))
        self.assertEqual(1, code)
        self.assertIn("KEY_PASSWORD", out)
        self.assertEqual([], stubs.calls(self.env))

    def test_refuses_a_package_without_burst(self):
        for name in ("p.apk", "p.aab"):
            base = "base/" if name.endswith(".aab") else ""
            code, out, target = self.signed(name, libraries={base + "lib/arm64-v8a/libil2cpp.so": elf()})
            self.assertEqual(1, code, out)
            self.assertIn("built without Burst", out)
            self.assertFalse(os.path.exists(target))
            self.assertIn("burst=false", read(os.path.join(self.dir, "output")))
            # No tool is started, so the store key is written nowhere.
            self.assertEqual([], stubs.calls(self.env))


class Signature(Tools):
    def packaged(self, name, digest=stubs.DIGEST):
        path = package(self.dir, name, {})
        if digest:
            stubs.add_entry(path, stubs.SIGNATURE, digest)
        return path

    def judge(self, path, device="quest3", release=False, signer=None):
        report = android_check.Report()
        self.quiet(android_check.check_signature, path, device, release, signer, report)
        return report

    def test_release(self):
        for name in ("p.apk", "p.aab"):
            report = self.judge(self.packaged(name), release=True,
                                signer=android_sign.colons(stubs.DIGEST))
            self.assertEqual(0, report.failures, report.lines)
            self.assertNotIn("Jane", "\n".join(report.lines))

    def test_unsigned(self):
        for name in ("p.apk", "p.aab"):
            self.assertEqual(1, self.judge(self.packaged(name, digest=None)).failures)

    def test_debug_key(self):
        self.stub({"dn": "C=US, O=Android, CN=Android Debug"})
        self.assertEqual(0, self.judge(self.packaged("p.apk")).failures)
        self.assertEqual(1, self.judge(self.packaged("p.aab"), release=True).failures)

    def test_v1_only_and_wrong_signer(self):
        self.stub({"v1_only": True})
        self.assertEqual(1, self.judge(self.packaged("p.apk")).failures)
        self.assertEqual(1, self.judge(self.packaged("p.aab"), signer="cd" * 32).failures)


class WholeCheck(Tools):
    config = {"badging": BADGING, "bundle_manifest": MANIFEST, "bundle_config": CONFIG}

    def run_main(self, name, device, extra=(), libraries=None):
        path = package(self.dir, name, player(name) if libraries is None else libraries)
        stubs.add_entry(path, stubs.SIGNATURE, stubs.DIGEST)
        summary = os.path.join(self.dir, "summary")
        with mock.patch.dict(os.environ, {"GITHUB_STEP_SUMMARY": summary}):
            code, out = self.quiet(android_check.main, ["android_check.py", path, "--product", "scan", "--device", device,
                                                        "--build-number", "7"] + list(extra))
        return code, out

    def test_apk_passes(self):
        code, out = self.run_main("p.apk", "quest3", ["--release"])
        self.assertEqual(0, code, out)
        self.assertIn("zipalign -c -P 16 -v 4 passes", out)

    def test_misaligned_apk_fails(self):
        self.stub(dict(self.config, misaligned=True))
        code, out = self.run_main("p.apk", "quest3")
        self.assertEqual(1, code)
        self.assertIn("(BAD", out)

    def test_bundle_passes(self):
        code, out = self.run_main("p.aab", "android")
        self.assertEqual(0, code, out)
        self.assertIn("PAGE_ALIGNMENT_16K", out)

    def test_without_burst(self):
        bare = {"lib/arm64-v8a/libil2cpp.so": elf()}
        code, out = self.run_main("p.apk", "quest3", libraries=bare)
        self.assertEqual(0, code, out)
        self.assertIn("built without Burst", out)
        code, out = self.run_main("p.apk", "quest3", ["--release"], libraries=bare)
        self.assertEqual(1, code, out)
        self.assertIn("FAILED: built without Burst", out)

    def test_without_bundletool(self):
        with mock.patch.dict(os.environ, {"BUNDLETOOL": ""}):
            code, out = self.run_main("p.aab", "android")
        self.assertEqual(1, code)
        self.assertIn("BUNDLETOOL", out)


class Support(unittest.TestCase):
    def test_mask_and_scrub(self):
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            ci_support.mask("a%b\nc")
        self.assertEqual("::add-mask::a%25b\n::add-mask::c\n", out.getvalue())
        self.assertEqual("kept", ci_support.scrub("Owner: CN=Jane\nkept\nDeveloper ID Application: Jane"))

    def test_decode(self):
        self.assertEqual(b"keystore", ci_support.decode("X", "a2V5c3Rv\ncmU=\n"))
        for bad in ("not base64!", ""):
            with self.assertRaises(ci_support.Failure):
                ci_support.decode("X", bad)

    def test_take_removes(self):
        with mock.patch.dict(os.environ, {"SOME_SECRET": "v"}):
            self.assertEqual({"SOME_SECRET": "v", "ABSENT": ""}, ci_support.take(("SOME_SECRET", "ABSENT")))
            self.assertNotIn("SOME_SECRET", os.environ)


if __name__ == "__main__":
    unittest.main()

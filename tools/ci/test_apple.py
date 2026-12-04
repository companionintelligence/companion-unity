#!/usr/bin/env python3
"""python3 -I -B -m unittest discover -s tools/ci -p 'test_*.py'"""
import base64
import contextlib
import datetime
import hashlib
import io
import os
import plistlib
import sys
import tempfile
import unittest
import zipfile
from unittest import mock

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import apple_signing  # noqa: E402
import ios_package  # noqa: E402
import mac_package  # noqa: E402
import stubs  # noqa: E402

TEAM = "ABCDE12345"
APP_ID = "com.companionintelligence.scan.unity"
CERTIFICATE = b"distribution certificate"
SHA1 = hashlib.sha1(CERTIFICATE).hexdigest().upper()
THIN = b"\xcf\xfa\xed\xfe" + b"\x0c\x00\x00\x01" + bytes(4)
EXECUTABLE = THIN + (2).to_bytes(4, "little")
LIBRARY = THIN + (6).to_bytes(4, "little")
INFO = {"CFBundleIdentifier": APP_ID, "CFBundleVersion": "7", "CFBundleShortVersionString": "0.1.0",
        "MinimumOSVersion": "17.0", "DTSDKName": "iphoneos26.5", "UILaunchStoryboardName": "LaunchScreen-iPhone",
        "UIApplicationSceneManifest": {}, "ITSAppUsesNonExemptEncryption": False}
IOS_SECRETS = {"IOS_DIST_CERT_P12_BASE64": base64.b64encode(b"p12").decode(), "IOS_DIST_CERT_PASSWORD": "p12-pass",
               "APPLE_TEAM_ID": TEAM, "IOS_PROVISIONING_PROFILE_BASE64": base64.b64encode(b"profile").decode()}
PEM = "-----BEGIN PRIVATE KEY-----\nc3R1Yg==\n-----END PRIVATE KEY-----"
MAC_SECRETS = {"APPLE_CERTIFICATE": base64.b64encode(b"p12").decode(), "APPLE_CERTIFICATE_PASSWORD": "p12-pass",
               "APPSTORE_ISSUER_ID": "issuer-uuid", "APPSTORE_KEY_ID": "KEYID12345", "APPSTORE_PRIVATE_KEY": PEM}


def profile(**changes):
    entitlements = {"application-identifier": TEAM + "." + APP_ID, "get-task-allow": False}
    entitlements.update(changes.pop("entitlements", {}))
    value = {"Name": "Jane Holder Profile", "UUID": "0000-uuid", "TeamName": "Jane Holder LLC", "TeamIdentifier": [TEAM],
             "Entitlements": entitlements, "ExpirationDate": datetime.datetime(2099, 1, 1),
             "DeveloperCertificates": [CERTIFICATE]}
    value.update(changes)
    return value


def write(path, data=b""):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "wb") as f:
        f.write(data)


class Tools(unittest.TestCase):
    """Runs with the stub tools on PATH, a temporary HOME and temporary job files."""

    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.dir = self.tmp.name
        self.work = os.path.join(self.dir, "runner-temp")
        os.makedirs(self.work)
        self.out = os.path.join(self.dir, "out")

    def stub(self, config):
        self.env = stubs.install(os.path.join(self.dir, "bin"), config)
        values = dict(self.env, RUNNER_TEMP=self.work, HOME=os.path.join(self.dir, "home"),
                      GITHUB_STEP_SUMMARY=os.path.join(self.dir, "summary"),
                      GITHUB_OUTPUT=os.path.join(self.dir, "output"))
        patcher = mock.patch.dict(os.environ, values)
        patcher.start()
        self.addCleanup(patcher.stop)

    def run_main(self, module, args, secrets):
        out = io.StringIO()
        with mock.patch.dict(os.environ, secrets), contextlib.redirect_stdout(out), contextlib.redirect_stderr(out):
            code = module.main(args)
        return code, out.getvalue()

    def calls(self, tool=None):
        return [c for c in stubs.calls(self.env) if tool is None or c["tool"] == tool]

    def assert_hidden(self, text, *words):
        for line in text.splitlines():
            if not line.startswith("::add-mask::"):
                for word in words:
                    self.assertNotIn(word, line)

    def assert_no_secrets_in_tools(self):
        for call in self.calls():
            self.assertEqual([], call["env"], call)

    def assert_keychain_removed(self):
        security = [c["args"] for c in self.calls("security")]
        self.assertTrue(any(a[0] == "delete-keychain" for a in security), security)
        searches = [a for a in security if a[0] == "list-keychains" and "-s" in a]
        self.assertEqual(["/Users/runner/Library/Keychains/login.keychain-db"], searches[-1][4:])
        self.assertEqual([], os.listdir(self.work))


class Ios(Tools):
    def setUp(self):
        super().setUp()
        self.project = os.path.join(self.dir, "companion-scan-ios")
        os.makedirs(os.path.join(self.project, "Unity-iPhone.xcodeproj"))
        write(os.path.join(self.project, "Classes", "run.sh"), b"#!/bin/sh\n")

    def package(self, sign, config=None, secrets=None, **profile_changes):
        path = os.path.join(self.dir, "profile.plist")
        with open(path, "wb") as f:
            plistlib.dump(profile(**profile_changes), f)
        base = {"info": INFO, "profile": path, "identities": [[SHA1, "Apple Distribution: Jane Holder (%s)" % TEAM]]}
        base.update(config or {})
        self.stub(base)
        args = ["ios_package.py", "--project", self.project, "--out", self.out, "--product", "scan",
                "--build-number", "7"] + (["--sign"] if sign else [])
        return self.run_main(ios_package, args, (IOS_SECRETS if secrets is None else secrets) if sign else {})

    def ipa(self, kind):
        return os.path.join(self.out, "companion-scan-ios-%s.ipa" % kind)

    def test_unsigned(self):
        code, out = self.package(False)
        self.assertEqual(0, code, out)
        with zipfile.ZipFile(self.ipa("unsigned")) as z:
            self.assertIn("Payload/companion.app/Info.plist", z.namelist())
        self.assertTrue(os.path.exists(os.path.join(self.out, "companion-scan-ios.xcodebuild.log")))
        self.assertEqual([], self.calls("security"))
        archive = self.calls("xcodebuild")[0]["args"]
        self.assertIn("CODE_SIGNING_ALLOWED=NO", archive)
        self.assertIn("unsigned: it cannot be installed", out)
        self.assertIn("April 2027", out)
        self.assertTrue(os.access(os.path.join(self.project, "Classes", "run.sh"), os.X_OK))
        self.assertEqual([], os.listdir(self.work))

    def test_signed(self):
        code, out = self.package(True)
        self.assertEqual(0, code, out)
        self.assertTrue(os.path.exists(self.ipa("signed")))
        self.assertEqual(["companion-scan-ios-signed.ipa"], os.listdir(self.out))
        self.assert_hidden(out, "Jane", TEAM)
        self.assert_no_secrets_in_tools()
        self.assert_keychain_removed()
        archive = self.calls("xcodebuild")[0]["args"]
        for setting in ("CODE_SIGN_STYLE=Manual", "CODE_SIGN_IDENTITY=" + SHA1, "DEVELOPMENT_TEAM=" + TEAM,
                        "PROVISIONING_PROFILE_SPECIFIER_APP=Jane Holder Profile"):
            self.assertIn(setting, archive)
        self.assertTrue(any("-exportArchive" in c["args"] for c in self.calls("xcodebuild")))
        installed = os.path.join(self.dir, "home", "Library", "MobileDevice", "Provisioning Profiles")
        self.assertEqual([], os.listdir(installed))

    def test_checks_fail_but_keep_the_package(self):
        code, out = self.package(False, {"info": dict(INFO, MinimumOSVersion="14.0", CFBundleVersion="1")})
        self.assertEqual(1, code, out)
        self.assertTrue(os.path.exists(self.ipa("unsigned")))
        self.assertIn("MinimumOSVersion 14.0", out)
        self.assertIn("not the build number 7", out)

    def test_wrong_profile_stops_before_the_keychain(self):
        code, out = self.package(True, entitlements={"get-task-allow": True})
        self.assertEqual(1, code)
        self.assertIn("not an App Store profile", out)
        self.assertFalse([c for c in self.calls("security") if c["args"][0] == "create-keychain"])
        self.assertFalse(os.path.exists(self.ipa("signed")))

    def test_failures_remove_the_keychain(self):
        for config, secrets in (({"identities": [[SHA1, "Apple Development: Jane Holder (%s)" % TEAM]]}, None),
                                ({}, dict(IOS_SECRETS, IOS_DIST_CERT_PASSWORD="wrong")),
                                ({"archive_fails": True}, None),
                                ({"export_fails": True}, None)):
            code, out = self.package(True, config, secrets)
            self.assertEqual(1, code, out)
            self.assertFalse(os.path.exists(self.ipa("signed")))
            self.assert_hidden(out, "Jane", TEAM)
            self.assert_keychain_removed()
            os.remove(self.env["STUB_LOG"])

    def test_missing_secret(self):
        code, out = self.package(True, secrets=dict(IOS_SECRETS, APPLE_TEAM_ID=""))
        self.assertEqual(1, code)
        self.assertIn("APPLE_TEAM_ID", out)
        self.assertEqual([], self.calls())


class Profiles(unittest.TestCase):
    NOW = datetime.datetime(2026, 12, 4)

    def problems(self, **changes):
        return ios_package.profile_problems(profile(**changes), TEAM, APP_ID, self.NOW)

    def test_app_store_profile(self):
        self.assertEqual([], self.problems())
        self.assertEqual([], self.problems(entitlements={"application-identifier": TEAM + ".*"}))

    def test_refused(self):
        for changes in ({"TeamIdentifier": ["OTHER00000"]}, {"ProvisionedDevices": []}, {"ProvisionsAllDevices": True},
                        {"entitlements": {"application-identifier": TEAM + ".com.other"}},
                        {"ExpirationDate": datetime.datetime(2026, 1, 1)}, {"Name": ""}):
            self.assertEqual(1, len(self.problems(**changes)), changes)


class MachO(unittest.TestCase):
    def test_kinds(self):
        self.assertTrue(apple_signing.is_macho(LIBRARY))
        self.assertTrue(apple_signing.is_macho(b"\xca\xfe\xba\xbe\x00\x00\x00\x02" + bytes(8)))
        java_class = b"\xca\xfe\xba\xbe\x00\x00\x00\x41" + bytes(8)
        self.assertFalse(apple_signing.is_macho(java_class))
        self.assertFalse(apple_signing.is_macho(b"#!/bin/sh"))

    def test_executables_become_runnable(self):
        with tempfile.TemporaryDirectory() as tmp:
            files = {"tool": EXECUTABLE, "run.sh": b"#!/bin/sh\n", "lib.a": LIBRARY, "data": b"data"}
            for name, data in files.items():
                write(os.path.join(tmp, name), data)
                os.chmod(os.path.join(tmp, name), 0o644)
            self.assertEqual(2, ios_package.make_executable(tmp))
            self.assertEqual({"tool", "run.sh"}, {n for n in files if os.access(os.path.join(tmp, n), os.X_OK)})

    def test_major(self):
        for version, expected in (("17.0", 17), ("15", 15), ("1.2.3", 1), ("", 0), (None, 0), ("x", 0)):
            self.assertEqual(expected, ios_package.major(version), version)


class Mac(Tools):
    def setUp(self):
        super().setUp()
        self.app = os.path.join(self.dir, "companion-scan-macos.app")
        contents = os.path.join(self.app, "Contents")
        info = {"CFBundleIdentifier": APP_ID, "CFBundleVersion": "7", "CFBundleExecutable": "Companion Scan",
                "CFBundleShortVersionString": "0.1.0", "LSMinimumSystemVersion": "12.0",
                "NSCameraUsageDescription": "camera"}
        write(os.path.join(contents, "Info.plist"), plistlib.dumps(info))
        write(os.path.join(contents, "MacOS", "Companion Scan"), EXECUTABLE)
        write(os.path.join(contents, "Frameworks", "libA.dylib"), LIBRARY)
        write(os.path.join(contents, "PlugIns", "lib_burst_generated.bundle"), LIBRARY)
        write(os.path.join(contents, "PlugIns", "Real.bundle", "Contents", "MacOS", "Real"), LIBRARY)
        write(os.path.join(contents, "Resources", "Data", "level0"), b"data")

    def package(self, sign, config=None, secrets=None):
        base = {"identities": [[SHA1, "Developer ID Application: Jane Holder (%s)" % TEAM]]}
        base.update(config or {})
        self.stub(base)
        args = ["mac_package.py", "--app", self.app, "--out", self.out, "--product", "scan", "--build-number", "7"]
        return self.run_main(mac_package, args + (["--sign"] if sign else []),
                             (MAC_SECRETS if secrets is None else secrets) if sign else {})

    def zip(self, kind):
        return os.path.join(self.out, "companion-scan-macos-%s.zip" % kind)

    def signing_calls(self):
        return [c["args"] for c in self.calls("codesign") if "--sign" in c["args"]]

    def test_inside_out(self):
        executable = os.path.join(self.app, "Contents", "MacOS", "Companion Scan")
        order = [os.path.relpath(p, self.app) for p in mac_package.nested_code(self.app, executable)]
        self.assertEqual(["Contents/PlugIns/Real.bundle/Contents/MacOS/Real", "Contents/Frameworks/libA.dylib",
                          "Contents/PlugIns/lib_burst_generated.bundle", "Contents/PlugIns/Real.bundle"], order)

    def test_ad_hoc(self):
        code, out = self.package(False)
        self.assertEqual(0, code, out)
        with zipfile.ZipFile(self.zip("adhoc")) as z:
            self.assertIn("companion-scan-macos.app/Contents/Info.plist", z.namelist())
        signed = self.signing_calls()
        self.assertEqual(5, len(signed))
        self.assertEqual({"-"}, {a[a.index("--sign") + 1] for a in signed})
        self.assertEqual(self.app, signed[-1][-1])
        self.assertEqual([], self.calls("security") + self.calls("xcrun"))
        self.assertTrue(os.access(os.path.join(self.app, "Contents", "MacOS", "Companion Scan"), os.X_OK))

    def test_notarized(self):
        code, out = self.package(True)
        self.assertEqual(0, code, out)
        self.assertEqual(["companion-scan-macos-notarized.zip"], os.listdir(self.out))
        self.assert_hidden(out, "Jane", TEAM)
        self.assert_no_secrets_in_tools()
        self.assert_keychain_removed()
        self.assertNotIn("old authority", out)
        signed = self.signing_calls()
        self.assertTrue(all("--timestamp" in a and "runtime" in a for a in signed))
        self.assertEqual(["--entitlements"], [x for a in signed for x in a if x == "--entitlements"])
        self.assertIn("--entitlements", signed[-1])
        with open(os.path.join(self.dir, "bin", "entitlements.plist"), "rb") as f:
            self.assertEqual({"com.apple.security.cs.disable-library-validation",
                              "com.apple.security.cs.disable-executable-page-protection",
                              "com.apple.security.device.camera"}, set(plistlib.load(f)))
        xcrun = [c["args"][:2] for c in self.calls("xcrun")]
        self.assertEqual([["notarytool", "submit"], ["stapler", "staple"], ["stapler", "validate"]], xcrun)

    def test_old_authority_warns(self):
        code, out = self.package(True, {"issuer": "issuer= /CN=Developer ID Certification Authority"
                                                  "/OU=Apple Certification Authority/O=Apple Inc./C=US"},
                                 dict(MAC_SECRETS, APPSTORE_PRIVATE_KEY=base64.b64encode(PEM.encode()).decode()))
        self.assertEqual(0, code, out)
        self.assertIn("::warning::", out)
        self.assertIn("2027-02-01", out)

    def test_refused_notarization(self):
        code, out = self.package(True, {"notary": "Invalid"})
        self.assertEqual(1, code)
        self.assertIn("secure timestamp", out)
        self.assertFalse(os.path.exists(self.zip("notarized")))
        self.assert_keychain_removed()

    def test_wrong_architecture(self):
        code, out = self.package(True, {"archs": "x86_64"})
        self.assertEqual(1, code)
        self.assertIn("without arm64", out)
        self.assertEqual([], self.calls("security"))
        code, out = self.package(False, {"archs": "x86_64"})
        self.assertEqual(1, code)
        self.assertTrue(os.path.exists(self.zip("adhoc")))

    def test_bad_key(self):
        code, out = self.package(True, secrets=dict(MAC_SECRETS, APPSTORE_PRIVATE_KEY=base64.b64encode(b"no").decode()))
        self.assertEqual(1, code)
        self.assertIn("not a .p8 key", out)
        self.assert_keychain_removed()


if __name__ == "__main__":
    unittest.main()

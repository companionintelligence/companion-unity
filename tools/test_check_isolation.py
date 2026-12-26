#!/usr/bin/env python3
"""Tests of tools/check-isolation.py's iOS checks, on Xcode projects made up in a temporary folder:

    python3 tools/test_check_isolation.py

Only Scan's Xcode project may name the capture plug-in (CompanionCapture.mm), and Scan's must: without it Scan's player
does not link, and in another product it is code that product never calls (review 2026-12-02). Every product's must name
core's Keychain plug-in (CompanionKeychain.mm), where the sign-in tokens are kept on an iPhone, and its UnityFramework
privacy manifest must declare the plug-in's read of NSUserDefaults (UserDefaults, CA92.1), or App Store Connect refuses
the upload (U-05).

Every product's Info.plist has the camera text and a real version and build number, only Scan's asks for arkit, every
target builds for iOS 17.0 or later, the project names ARKit's plug-in, and a release build does not allow plain http
everywhere: the iPhone builds of 2026-12-02 said iOS 16.0, build 0, no arkit, and had no ARKit plug-in (review U-16).
"""
import contextlib
import importlib.util
import hashlib
import io
import json
import os
import plistlib
import re
import sys
import tempfile
import unittest

sys.dont_write_bytecode = True  # no __pycache__ beside the tools
_spec = importlib.util.spec_from_file_location(
    "check_isolation", os.path.join(os.path.dirname(os.path.abspath(__file__)), "check-isolation.py"))
check_isolation = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(check_isolation)

CAPTURE_LINE = ("3B9E0C1A7F264D58A1C0E2F4 /* CompanionCapture.mm in Sources */ = {isa = PBXBuildFile; "
                "fileRef = 6E1D4A2C9B8F4E07B3A5C6D8 /* CompanionCapture.mm */; };")
GEO_LINE = ("6C2251639E86A3BD78FFE210 /* CompanionGeoLocation.mm in Sources */ = {isa = PBXBuildFile; "
            "fileRef = 90E7A0BE0F8000EC471D5D5D /* CompanionGeoLocation.mm */; };")
CORE_LOCATION_LINE = "5D7F19380E184069C583310F /* CoreLocation.framework in Frameworks */ = {isa = PBXBuildFile; };"
# What IL2CPP writes for the capture assemblies: no plug-in.
IL2CPP_LINE = "1A2B3C4D5E6F708192A3B4C5 /* Companion.Capture.Runtime.cpp in Sources */ = {isa = PBXBuildFile; };"
# Core's Keychain plug-in, which every product's Xcode project carries, and the reasons UnityFramework's privacy manifest
# gives: Unity's own (file timestamps), and the plug-in's, which Unity merges in from CompanionKeychain.xcprivacy.
KEYCHAIN_LINE = ("2F0C6B1E8D4A4F7B9E3A5C17 /* CompanionKeychain.mm in Sources */ = {isa = PBXBuildFile; "
                 "fileRef = 7A1E3C5B9D2F4E6A8B0C1D2E /* CompanionKeychain.mm */; };")
KEYCHAIN = ("com.companionintelligence.core", "CompanionKeychain.mm")
UNITY_REASONS = {"NSPrivacyAccessedAPICategoryFileTimestamp": ["0A2A.1", "C617.1"]}
KEYCHAIN_REASONS = {"NSPrivacyAccessedAPICategoryUserDefaults": ["CA92.1"]}
KEYCHAIN_MANIFEST = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "Packages", "com.companionintelligence.core",
                                 "Plugins", "iOS", "CompanionKeychain.xcprivacy")
ARKIT_PLUGIN_LINE = ("4C1A2B3D5E6F708192A3B4C5 /* libUnityARKit.a in Frameworks */ = {isa = PBXBuildFile; "
                     "fileRef = 5D2B3C4E6F708192A3B4C5D6 /* libUnityARKit.a */; };")
# IL2CPP's compile step in the project's build script, as IosProjectPatcher leaves it, and as Unity writes it.
IL2CPP_STEP = 'shellScript = "ARGS=(\\n    --compile-cpp\\n    --compiler-flags=\\"-mios-version-min=17.0\\"\\n    --platform=iOS\\n    )\\n";'
IL2CPP_STEP_UNPATCHED = 'shellScript = "ARGS=(\\n    --compile-cpp\\n    --platform=iOS\\n    )\\n";'
# What every builder's Xcode project has: ARKit's plug-in, its targets (the app's, GameAssembly's) at iOS 17.0, and
# IL2CPP told the same.
BUILDER_LINES = [ARKIT_PLUGIN_LINE, "IPHONEOS_DEPLOYMENT_TARGET = 17.0;", "IPHONEOS_DEPLOYMENT_TARGET = 17.0;", IL2CPP_STEP]
# As Unity wrote them on 2026-12-02: the app at the builder's 16.0, GameAssembly at 15.0, IL2CPP at its own 11.0, no
# ARKit plug-in.
OLD_LINES = ["IPHONEOS_DEPLOYMENT_TARGET = 16.0;", "IPHONEOS_DEPLOYMENT_TARGET = 15.0;", IL2CPP_STEP_UNPATCHED]
CAMERA_TEXT = "Companion Scan uses the camera to capture the room you scan and send it to your Scan server."



class IsolationEvidenceTests(unittest.TestCase):
    stem = "companion-scan-quest3"

    def check(self, changes=None, *, write=True, extra=None, package=b"candidate"):
        with tempfile.TemporaryDirectory() as out:
            if write:
                record = dict(product="scan", device="quest3", buildTarget="Android", result="Succeeded",
                              sizeBytes=9, sha256=hashlib.sha256(b"candidate").hexdigest(),
                              permissions=["android.permission.INTERNET"])
                record.update(changes or {})
                with open(os.path.join(out, self.stem + ".build.json"), "w") as f:
                    json.dump(record, f)
                if package is not None:
                    with open(os.path.join(out, self.stem + ".apk"), "wb") as f:
                        f.write(package)
            with contextlib.redirect_stdout(io.StringIO()):
                return check_isolation.main(["check", out, self.stem] + ([extra] if extra else []))

    def test_missing_or_skipped_build_fails(self):
        self.assertEqual(1, self.check(write=False))
        self.assertEqual(1, self.check({"result": "Failed"}))
        self.assertEqual(1, self.check(extra="companion-scan-android"))

    def test_detached_or_substituted_artifact_fails(self):
        self.assertEqual(1, self.check(package=None))
        self.assertEqual(1, self.check(package=b"wrong apk"))
        self.assertEqual(1, self.check({"sha256": ""}))

    def test_wrong_product_or_target_fails(self):
        for changes in ({"product": "avatar"}, {"device": "pico4pro"}, {"buildTarget": "iOS"}):
            with self.subTest(changes=changes):
                self.assertEqual(1, self.check(changes))

    def test_absent_malformed_or_inappropriate_permissions_fail(self):
        for permissions in (None, [], "not a list", [42], ["android.permission.RECORD_AUDIO"],
                            ["android.permission.ACCESS_FINE_LOCATION"]):
            with self.subTest(permissions=permissions):
                self.assertEqual(1, self.check({"permissions": permissions}))

    def test_matched_record_passes(self):
        self.assertEqual(0, self.check())


class IosIsolationTests(unittest.TestCase):
    def setUp(self):
        self._dir = tempfile.TemporaryDirectory()
        self.out = self._dir.name

    def tearDown(self):
        self._dir.cleanup()

    def project(self, product, lines, plugins=(), plist=None, builder_lines=BUILDER_LINES, development=False, keychain=True):
        """Writes companion-<product>-ios/ and its build record, as a matrix run leaves them. The Info.plist has what the
        builder writes (the camera text, version 0.1.0 build 412, arkit for Scan) with <plist> over it (None takes a key
        out), and project.pbxproj has <lines> and <builder_lines>. With <keychain> (the default), core's Keychain plug-in
        is there as Unity carries it into every product: named in the project, in Libraries/, and its reason merged into
        UnityFramework's privacy manifest."""
        stem = "companion-%s-ios" % product
        root = os.path.join(self.out, stem)
        if keychain:
            lines, plugins = list(lines) + [KEYCHAIN_LINE], list(plugins) + [KEYCHAIN]
        self.privacy_manifest(root, dict(UNITY_REASONS, **KEYCHAIN_REASONS) if keychain else UNITY_REASONS)
        os.makedirs(os.path.join(root, "Unity-iPhone.xcodeproj"))
        with open(os.path.join(root, "Unity-iPhone.xcodeproj", "project.pbxproj"), "w") as f:
            f.write("\n".join(list(lines) + list(builder_lines)) + "\n")
        info = {"CFBundleName": product, "CFBundleShortVersionString": "0.1.0", "CFBundleVersion": "412",
                "NSCameraUsageDescription": CAMERA_TEXT,
                "UIRequiredDeviceCapabilities": ["arm64", "metal"] + (["arkit"] if product == "scan" else [])}
        for key, value in (plist or {}).items():
            if value is None:
                info.pop(key, None)
            else:
                info[key] = value
        with open(os.path.join(root, "Info.plist"), "wb") as f:
            plistlib.dump(info, f)
        for package, name in plugins:
            folder = os.path.join(root, "Libraries", package, "Plugins", "iOS")
            os.makedirs(folder, exist_ok=True)
            open(os.path.join(folder, name), "w").close()
        with open(os.path.join(self.out, stem + ".build.json"), "w") as f:
            json.dump({"product": product, "device": "ios", "buildTarget": "iOS", "result": "Succeeded",
                       "development": development}, f)
        return root

    def privacy_manifest(self, root, reasons):
        """Writes <root>/UnityFramework/PrivacyInfo.xcprivacy with <reasons>, by required-reason API type."""
        os.makedirs(os.path.join(root, "UnityFramework"), exist_ok=True)
        with open(os.path.join(root, "UnityFramework", "PrivacyInfo.xcprivacy"), "wb") as f:
            plistlib.dump({"NSPrivacyAccessedAPITypes": [{"NSPrivacyAccessedAPIType": api, "NSPrivacyAccessedAPITypeReasons": why}
                                                         for api, why in reasons.items()]}, f)

    def scan(self, plist=None, builder_lines=BUILDER_LINES, development=False):
        """Scan's Xcode project with its capture plug-in, as the builder leaves it but for <plist> and <builder_lines>."""
        return self.project("scan", [CAPTURE_LINE, IL2CPP_LINE], [("com.companionintelligence.capture", "CompanionCapture.mm")],
                            plist, builder_lines, development)

    def run_check(self):
        printed = io.StringIO()
        with contextlib.redirect_stdout(printed):
            status = check_isolation.main(["check-isolation.py", self.out])
        return status, printed.getvalue()

    def test_scan_with_its_plugin_passes(self):
        self.project("scan", [CAPTURE_LINE, IL2CPP_LINE], [("com.companionintelligence.capture", "CompanionCapture.mm")])
        status, printed = self.run_check()
        self.assertEqual(0, status, printed)
        self.assertIn("CompanionCapture named on 1 lines", printed)

    def test_scan_without_its_plugin_fails(self):
        self.project("scan", [IL2CPP_LINE])
        status, printed = self.run_check()
        self.assertEqual(1, status)
        self.assertIn("its project does not name CompanionCapture.mm", printed)
        self.assertIn("Libraries/ has no CompanionCapture.mm", printed)

    def test_another_product_with_the_capture_plugin_fails(self):
        self.project("compass", [GEO_LINE, CORE_LOCATION_LINE, CAPTURE_LINE],
                     [("com.companionintelligence.geo", "CompanionGeoLocation.mm"),
                      ("com.companionintelligence.capture", "CompanionCapture.mm")],
                     {"NSLocationWhenInUseUsageDescription": "Compass shows where you are."})
        self.project("avatar", [CAPTURE_LINE])
        status, printed = self.run_check()
        self.assertEqual(1, status)
        self.assertIn("FAIL companion-compass-ios: project.pbxproj names CompanionCapture.mm on 1 lines; Libraries/ holds", printed)
        self.assertIn("FAIL companion-avatar-ios: project.pbxproj names CompanionCapture.mm on 1 lines", printed)

    def test_the_capture_assemblies_own_sources_are_not_the_plugin(self):
        self.project("avatar", [IL2CPP_LINE])
        status, printed = self.run_check()
        self.assertEqual(0, status, printed)
        self.assertIn("CompanionCapture absent", printed)

    def test_every_product_with_the_keychain_plugin_passes(self):
        self.project("scan", [CAPTURE_LINE], [("com.companionintelligence.capture", "CompanionCapture.mm")])
        self.project("compass", [GEO_LINE, CORE_LOCATION_LINE], [("com.companionintelligence.geo", "CompanionGeoLocation.mm")],
                     {"NSLocationWhenInUseUsageDescription": "Compass shows where you are."})
        self.project("avatar", [])
        status, printed = self.run_check()
        self.assertEqual(0, status, printed)
        self.assertEqual(3, printed.count("CompanionKeychain named on 1 lines, user defaults CA92.1"), printed)
        self.assertIn("isolation: 3 checked, 0 failed", printed)

    def test_a_product_without_the_keychain_plugin_fails(self):
        self.project("avatar", [IL2CPP_LINE], keychain=False)
        self.project("scan", [CAPTURE_LINE, KEYCHAIN_LINE], [("com.companionintelligence.capture", "CompanionCapture.mm")],
                     keychain=False)
        status, printed = self.run_check()
        self.assertEqual(1, status)
        self.assertIn("FAIL companion-avatar-ios: its project does not name CompanionKeychain.mm; "
                      "Libraries/ has no CompanionKeychain.mm", printed)
        self.assertIn("FAIL companion-scan-ios: Libraries/ has no CompanionKeychain.mm", printed)
        _, seen = check_isolation.check_ios(os.path.join(self.out, "companion-avatar-ios"), "avatar")
        self.assertIn("CompanionKeychain absent, user defaults undeclared", seen)

    def test_a_unity_framework_manifest_without_the_keychains_reason_fails(self):
        # As Unity wrote it for every product on 2026-12-02: its own reasons only. The plug-in's read of NSUserDefaults
        # would then be undeclared, and App Store Connect refuses such an upload (ITMS-91053).
        scan = self.project("scan", [CAPTURE_LINE], [("com.companionintelligence.capture", "CompanionCapture.mm")])
        self.privacy_manifest(scan, UNITY_REASONS)
        compass = self.project("compass", [GEO_LINE, CORE_LOCATION_LINE], [("com.companionintelligence.geo", "CompanionGeoLocation.mm")],
                               {"NSLocationWhenInUseUsageDescription": "Compass shows where you are."})
        self.privacy_manifest(compass, dict(UNITY_REASONS, NSPrivacyAccessedAPICategoryUserDefaults=["1C8F.1"]))
        avatar = self.project("avatar", [])
        os.remove(os.path.join(avatar, "UnityFramework", "PrivacyInfo.xcprivacy"))
        status, printed = self.run_check()
        self.assertEqual(1, status)
        self.assertIn("FAIL companion-scan-ios: UnityFramework/PrivacyInfo.xcprivacy does not declare "
                      "NSPrivacyAccessedAPICategoryUserDefaults with CA92.1 (CompanionKeychain.mm reads NSUserDefaults)", printed)
        self.assertIn("FAIL companion-compass-ios: UnityFramework/PrivacyInfo.xcprivacy does not declare", printed,
                      "another reason is not this one: 1C8F.1 is for an app group's defaults")
        self.assertIn("FAIL companion-avatar-ios: UnityFramework/ has no PrivacyInfo.xcprivacy", printed)
        self.assertIn("isolation: 3 checked, 3 failed", printed)

    def test_the_keychain_plugins_own_manifest_declares_what_the_check_wants(self):
        # The file Unity merges into every product's UnityFramework manifest.
        with open(KEYCHAIN_MANIFEST, "rb") as f:
            manifest = plistlib.load(f)
        self.assertEqual([check_isolation.USER_DEFAULTS_REASON], check_isolation.declared_reasons(manifest, check_isolation.USER_DEFAULTS))
        self.assertEqual(1, len(manifest["NSPrivacyAccessedAPITypes"]), "the plug-in's only required-reason API")
        self.assertIs(False, manifest["NSPrivacyTracking"])
        self.assertEqual([], manifest["NSPrivacyCollectedDataTypes"])

    def test_scan_as_the_builder_leaves_it_passes(self):
        self.scan()
        status, printed = self.run_check()
        self.assertEqual(0, status, printed)
        self.assertIn("arkit required, iOS 17.0, version 0.1.0 (412)", printed)

    def test_scan_as_built_on_2026_12_02_fails_on_each_gap(self):
        self.scan({"CFBundleVersion": "0", "UIRequiredDeviceCapabilities": ["arm64", "metal"]}, OLD_LINES)
        status, printed = self.run_check()
        self.assertEqual(1, status)
        self.assertIn("Info.plist's UIRequiredDeviceCapabilities has no arkit", printed)
        self.assertIn("Info.plist's CFBundleVersion is '0'", printed)
        self.assertIn("project.pbxproj builds for iOS 15.0, 16.0, older than 17.0", printed)
        self.assertIn("IL2CPP's compile step is not told to build for iOS 17.0", printed)
        self.assertIn("project.pbxproj does not name libUnityARKit.a", printed)

    def test_every_product_needs_the_camera_text(self):
        self.scan({"NSCameraUsageDescription": None})
        self.project("avatar", [], plist={"NSCameraUsageDescription": " "})
        status, printed = self.run_check()
        self.assertEqual(1, status)
        self.assertIn("FAIL companion-scan-ios: Info.plist has no NSCameraUsageDescription", printed)
        self.assertIn("FAIL companion-avatar-ios: Info.plist has no NSCameraUsageDescription", printed)

    def test_only_scan_asks_for_arkit(self):
        # Compass and the avatar drop to 3DoF on a phone without AR tracking, so the App Store may offer them there.
        self.project("compass", [GEO_LINE, CORE_LOCATION_LINE], [("com.companionintelligence.geo", "CompanionGeoLocation.mm")],
                     {"NSLocationWhenInUseUsageDescription": "Compass shows where you are.",
                      "UIRequiredDeviceCapabilities": ["arm64", "metal", "arkit"]})
        self.project("avatar", [])
        status, printed = self.run_check()
        self.assertEqual(1, status)
        self.assertIn("FAIL companion-compass-ios: Info.plist's UIRequiredDeviceCapabilities asks for arkit", printed)
        self.assertIn("ok   companion-avatar-ios", printed)
        self.assertIn("arkit optional", printed)

    def test_a_version_or_build_number_of_zero_or_none_fails(self):
        self.scan({"CFBundleShortVersionString": "0.0", "CFBundleVersion": None})
        status, printed = self.run_check()
        self.assertEqual(1, status)
        self.assertIn("CFBundleShortVersionString is '0.0'", printed)
        self.assertIn("CFBundleVersion is None", printed)

    def test_a_project_that_sets_no_ios_fails(self):
        self.scan(builder_lines=[ARKIT_PLUGIN_LINE])
        status, printed = self.run_check()
        self.assertEqual(1, status)
        self.assertIn("project.pbxproj sets no IPHONEOS_DEPLOYMENT_TARGET", printed)

    def test_plain_http_everywhere_fails_a_release_build_not_a_development_one(self):
        allows = {"NSAppTransportSecurity": {"NSAllowsArbitraryLoads": True}}
        self.scan(allows)
        status, printed = self.run_check()
        self.assertEqual(1, status)
        self.assertIn("allows plain http everywhere (NSAllowsArbitraryLoads) in a release build", printed)

        self._dir.cleanup()
        self._dir = tempfile.TemporaryDirectory()
        self.out = self._dir.name
        self.scan(allows, development=True)
        status, printed = self.run_check()
        self.assertEqual(0, status, printed)

    def test_the_minimum_is_the_builders(self):
        source = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "Assets", "Build", "Editor", "IosProject.cs")
        with open(source, encoding="utf-8") as f:
            found = re.search(r'public const string MinimumVersion = "([0-9.]+)";', f.read())
        self.assertIsNotNone(found, "IosProject.MinimumVersion")
        self.assertEqual(found.group(1), check_isolation.MINIMUM_IOS)

    def test_versions_compare_number_by_number(self):
        self.assertTrue(check_isolation.version_numbers("17.10") > check_isolation.version_numbers("17.4"))
        self.assertEqual(check_isolation.version_numbers("17"), check_isolation.version_numbers("17.0"))
        self.assertFalse(check_isolation.is_version("0.0.0"))
        self.assertFalse(check_isolation.is_version("1.2.3.4"))
        self.assertTrue(check_isolation.is_version("0.1.0"))


if __name__ == "__main__":
    unittest.main()

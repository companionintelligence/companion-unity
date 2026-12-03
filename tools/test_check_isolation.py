#!/usr/bin/env python3
"""Tests of tools/check-isolation.py's iOS checks, on Xcode projects made up in a temporary folder:

    python3 tools/test_check_isolation.py

Only Scan's Xcode project may name the capture plug-in (CompanionCapture.mm), and Scan's must: without it Scan's player
does not link, and in another product it is code that product never calls (review 2026-12-02). Every product's must name
core's Keychain plug-in (CompanionKeychain.mm), where the sign-in tokens are kept on an iPhone, and its UnityFramework
privacy manifest must declare the plug-in's read of NSUserDefaults (UserDefaults, CA92.1), or App Store Connect refuses
the upload (U-05).
"""
import contextlib
import importlib.util
import io
import json
import os
import plistlib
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


class IosIsolationTests(unittest.TestCase):
    def setUp(self):
        self._dir = tempfile.TemporaryDirectory()
        self.out = self._dir.name

    def tearDown(self):
        self._dir.cleanup()

    def project(self, product, lines, plugins=(), plist=None, keychain=True):
        """Writes companion-<product>-ios/ and its build record, as a matrix run leaves them. With <keychain> (the default),
        core's Keychain plug-in is there as Unity carries it into every product: named in the project, in Libraries/, and
        its reason merged into UnityFramework's privacy manifest."""
        stem = "companion-%s-ios" % product
        root = os.path.join(self.out, stem)
        if keychain:
            lines, plugins = list(lines) + [KEYCHAIN_LINE], list(plugins) + [KEYCHAIN]
        self.privacy_manifest(root, dict(UNITY_REASONS, **KEYCHAIN_REASONS) if keychain else UNITY_REASONS)
        os.makedirs(os.path.join(root, "Unity-iPhone.xcodeproj"))
        with open(os.path.join(root, "Unity-iPhone.xcodeproj", "project.pbxproj"), "w") as f:
            f.write("\n".join(lines) + "\n")
        with open(os.path.join(root, "Info.plist"), "wb") as f:
            plistlib.dump(plist or {"CFBundleName": product}, f)
        for package, name in plugins:
            folder = os.path.join(root, "Libraries", package, "Plugins", "iOS")
            os.makedirs(folder, exist_ok=True)
            open(os.path.join(folder, name), "w").close()
        with open(os.path.join(self.out, stem + ".build.json"), "w") as f:
            json.dump({"product": product, "device": "ios", "buildTarget": "iOS", "result": "Succeeded"}, f)
        return root

    def privacy_manifest(self, root, reasons):
        """Writes <root>/UnityFramework/PrivacyInfo.xcprivacy with <reasons>, by required-reason API type."""
        os.makedirs(os.path.join(root, "UnityFramework"), exist_ok=True)
        with open(os.path.join(root, "UnityFramework", "PrivacyInfo.xcprivacy"), "wb") as f:
            plistlib.dump({"NSPrivacyAccessedAPITypes": [{"NSPrivacyAccessedAPIType": api, "NSPrivacyAccessedAPITypeReasons": why}
                                                         for api, why in reasons.items()]}, f)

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


if __name__ == "__main__":
    unittest.main()

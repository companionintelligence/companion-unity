#!/usr/bin/env python3
"""Tests of tools/check-isolation.py's iOS checks, on Xcode projects made up in a temporary folder:

    python3 tools/test_check_isolation.py

Only Scan's Xcode project may name the capture plug-in (CompanionCapture.mm), and Scan's must: without it Scan's player
does not link, and in another product it is code that product never calls (review 2026-12-02).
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


class IosIsolationTests(unittest.TestCase):
    def setUp(self):
        self._dir = tempfile.TemporaryDirectory()
        self.out = self._dir.name

    def tearDown(self):
        self._dir.cleanup()

    def project(self, product, lines, plugins=(), plist=None):
        """Writes companion-<product>-ios/ and its build record, as a matrix run leaves them."""
        stem = "companion-%s-ios" % product
        root = os.path.join(self.out, stem)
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


if __name__ == "__main__":
    unittest.main()

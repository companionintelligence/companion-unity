#!/usr/bin/env python3
"""Checks that each product's builds carry only that product's code and permissions.

    tools/check-isolation.py <out-dir> [stem ...]

Reads what a matrix or gate run left in <out-dir> (only the named stems, such as companion-scan-ios, when given):

- iOS, the Xcode project Unity wrote (companion-<product>-ios/): only Compass's may name the geo plug-in
  (CompanionGeoLocation) or link CoreLocation, only Compass's Info.plist may carry a location purpose string, and
  Compass's must have all three. Only Scan's may name the capture plug-in (CompanionCapture: a scan's background time,
  camera authorization and thermal state), and Scan's must. Only the avatar's may carry a microphone purpose string.
  Every product's must name core's Keychain plug-in (CompanionKeychain: where the sign-in tokens are kept on an iPhone),
  and its UnityFramework/PrivacyInfo.xcprivacy must declare the plug-in's read of NSUserDefaults (UserDefaults, CA92.1),
  which Unity merges in from the plug-in's own CompanionKeychain.xcprivacy.
  Every product's Info.plist has a camera purpose string (ARKit runs the camera in all three) and a real version and
  build number (not 0); only Scan's asks for arkit in UIRequiredDeviceCapabilities, as only Scan cannot work without
  it. Every target builds for iOS 17.0 or later (IosProject.MinimumVersion in Assets/Build/Editor/IosProject.cs) and
  IL2CPP's compile step is told the same (IosProjectPatcher: else libc++ warns on every file), the project names ARKit's
  plug-in (libUnityARKit.a), and a release build does not allow plain http everywhere (NSAllowsArbitraryLoads).
- Android, the permissions in companion-<product>-<device>.build.json (aapt2, written by the builder): only Compass
  asks for location, and Compass asks for fine and coarse location. Only the avatar may ask for RECORD_AUDIO.

Every requested build must have matching evidence. Missing or incomplete records fail the check.
"""
import glob
import hashlib
import json
import os
import plistlib
import re
import sys

GEO_PLUGIN = "CompanionGeoLocation"
CAPTURE_PLUGIN = "CompanionCapture"
KEYCHAIN_PLUGIN = "CompanionKeychain"
# The required-reason API the Keychain plug-in uses (it lists the sessions an older build left in NSUserDefaults), and the
# reason it gives: values this app alone reads and writes.
USER_DEFAULTS = "NSPrivacyAccessedAPICategoryUserDefaults"
USER_DEFAULTS_REASON = "CA92.1"
LOCATION_KEYS = ("NSLocationWhenInUseUsageDescription", "NSLocationAlwaysAndWhenInUseUsageDescription",
                 "NSLocationAlwaysUsageDescription", "NSLocationUsageDescription")
MICROPHONE_KEY = "NSMicrophoneUsageDescription"
LOCATION_PERMISSIONS = ("android.permission.ACCESS_FINE_LOCATION", "android.permission.ACCESS_COARSE_LOCATION",
                        "android.permission.ACCESS_BACKGROUND_LOCATION")
COMPASS_PERMISSIONS = ("android.permission.ACCESS_FINE_LOCATION", "android.permission.ACCESS_COARSE_LOCATION")
RECORD_AUDIO = "android.permission.RECORD_AUDIO"
# IosProject.MinimumVersion in Assets/Build/Editor/IosProject.cs; tools/test_check_isolation.py keeps the two the same.
MINIMUM_IOS = "17.0"
CAMERA_KEY = "NSCameraUsageDescription"
ARKIT = "arkit"
# IosProject.RequiresArkit: Compass and the avatar drop to 3DoF on a phone without AR tracking.
ARKIT_PRODUCTS = ("scan",)
ARKIT_PLUGIN = "libUnityARKit.a"
DEPLOYMENT_TARGET = re.compile(r'IPHONEOS_DEPLOYMENT_TARGET = "?([0-9][0-9.]*)"?;')
# The flag IosProjectPatcher gives IL2CPP's compile step, as the project file spells it (quotes escaped in the script).
IL2CPP_MINIMUM = re.compile(r'--compiler-flags=\\"-mios-version-min=([0-9][0-9.]*)\\"')


def declared_reasons(manifest, api_type):
    """The reasons a privacy manifest (its plist, read) gives for one required-reason API type."""
    reasons = []
    for entry in (manifest or {}).get("NSPrivacyAccessedAPITypes") or []:
        if isinstance(entry, dict) and entry.get("NSPrivacyAccessedAPIType") == api_type:
            reasons += [r for r in entry.get("NSPrivacyAccessedAPITypeReasons") or [] if isinstance(r, str)]
    return reasons


def version_numbers(text):
    """A dotted version as three numbers, to compare: "17.0" -> (17, 0, 0); None when it is not one."""
    if not isinstance(text, str) or not re.match(r"^[0-9]+(\.[0-9]+){0,2}$", text.strip()):
        return None
    numbers = tuple(int(part) for part in text.strip().split("."))
    return numbers + (0,) * (3 - len(numbers))


def is_version(text):
    """A version or build number Apple takes that is not zero, such as 0.1.0 or 7 (IosProject.IsVersion)."""
    numbers = version_numbers(text)
    return numbers is not None and any(numbers)


def check_ios(project_dir, product, development=False):
    """Problems with one Xcode project, and what was seen."""
    problems = []
    pbxproj_path = os.path.join(project_dir, "Unity-iPhone.xcodeproj", "project.pbxproj")
    plist_path = os.path.join(project_dir, "Info.plist")
    if not os.path.isfile(pbxproj_path) or not os.path.isfile(plist_path):
        return ["no Unity-iPhone.xcodeproj/project.pbxproj or Info.plist"], "unreadable"
    with open(pbxproj_path, encoding="utf-8", errors="replace") as f:
        pbxproj = f.read()
    with open(plist_path, "rb") as f:
        plist = plistlib.load(f)

    geo_lines = sum(1 for line in pbxproj.splitlines() if GEO_PLUGIN in line)
    geo_files = glob.glob(os.path.join(project_dir, "Libraries", "**", GEO_PLUGIN + "*"), recursive=True)
    # The plug-in's file name: the assemblies' own generated sources are Companion.Capture*.cpp, with a dot.
    capture_lines = sum(1 for line in pbxproj.splitlines() if CAPTURE_PLUGIN + ".mm" in line)
    capture_files = glob.glob(os.path.join(project_dir, "Libraries", "**", CAPTURE_PLUGIN + ".mm"), recursive=True)
    core_location = re.search(r"\bCoreLocation\.framework\b", pbxproj) is not None
    location_keys = [k for k in LOCATION_KEYS if k in plist]
    microphone = MICROPHONE_KEY in plist
    compass = product == "compass"

    if compass:
        if geo_lines == 0:
            problems.append("its project does not name %s" % GEO_PLUGIN)
        if not geo_files:
            problems.append("Libraries/ has no %s file" % GEO_PLUGIN)
        if not core_location:
            problems.append("CoreLocation.framework is not linked")
        if "NSLocationWhenInUseUsageDescription" not in plist:
            problems.append("Info.plist has no NSLocationWhenInUseUsageDescription")
    else:
        if geo_lines:
            problems.append("project.pbxproj names %s on %d lines" % (GEO_PLUGIN, geo_lines))
        if geo_files:
            problems.append("Libraries/ holds %s" % ", ".join(os.path.relpath(p, project_dir) for p in geo_files))
        if core_location:
            problems.append("CoreLocation.framework is linked")
        if location_keys:
            problems.append("Info.plist carries %s" % ", ".join(location_keys))
    if product == "scan":
        if capture_lines == 0:
            problems.append("its project does not name %s.mm" % CAPTURE_PLUGIN)
        if not capture_files:
            problems.append("Libraries/ has no %s.mm" % CAPTURE_PLUGIN)
    else:
        if capture_lines:
            problems.append("project.pbxproj names %s.mm on %d lines" % (CAPTURE_PLUGIN, capture_lines))
        if capture_files:
            problems.append("Libraries/ holds %s" % ", ".join(os.path.relpath(p, project_dir) for p in capture_files))
    if microphone and product != "avatar":
        problems.append("Info.plist carries %s" % MICROPHONE_KEY)
    # Every product signs in, and on an iPhone keeps its tokens in the Keychain through core's plug-in.
    keychain_lines = sum(1 for line in pbxproj.splitlines() if KEYCHAIN_PLUGIN + ".mm" in line)
    keychain_files = glob.glob(os.path.join(project_dir, "Libraries", "**", KEYCHAIN_PLUGIN + ".mm"), recursive=True)
    if keychain_lines == 0:
        problems.append("its project does not name %s.mm" % KEYCHAIN_PLUGIN)
    if not keychain_files:
        problems.append("Libraries/ has no %s.mm" % KEYCHAIN_PLUGIN)
    # The plug-in reads NSUserDefaults from inside UnityFramework, whose own manifest declares only file timestamps: without
    # the plug-in's reason merged in, App Store Connect refuses the upload (ITMS-91053).
    manifest_path = os.path.join(project_dir, "UnityFramework", "PrivacyInfo.xcprivacy")
    user_defaults = []
    if not os.path.isfile(manifest_path):
        problems.append("UnityFramework/ has no PrivacyInfo.xcprivacy")
    else:
        try:
            with open(manifest_path, "rb") as f:
                user_defaults = declared_reasons(plistlib.load(f), USER_DEFAULTS)
        except Exception as e:  # a manifest Apple could not read either
            problems.append("UnityFramework/PrivacyInfo.xcprivacy is not a property list (%s)" % e)
        else:
            if USER_DEFAULTS_REASON not in user_defaults:
                problems.append("UnityFramework/PrivacyInfo.xcprivacy does not declare %s with %s (%s.mm reads NSUserDefaults)"
                                % (USER_DEFAULTS, USER_DEFAULTS_REASON, KEYCHAIN_PLUGIN))

    if not str(plist.get(CAMERA_KEY) or "").strip():
        problems.append("Info.plist has no %s" % CAMERA_KEY)
    capabilities = plist.get("UIRequiredDeviceCapabilities") or []
    arkit = ARKIT in capabilities
    if product in ARKIT_PRODUCTS and not arkit:
        problems.append("Info.plist's UIRequiredDeviceCapabilities has no %s" % ARKIT)
    elif product not in ARKIT_PRODUCTS and arkit:
        problems.append("Info.plist's UIRequiredDeviceCapabilities asks for %s" % ARKIT)
    version, build = plist.get("CFBundleShortVersionString"), plist.get("CFBundleVersion")
    if not is_version(version):
        problems.append("Info.plist's CFBundleShortVersionString is %r" % (version,))
    if not is_version(build):
        problems.append("Info.plist's CFBundleVersion is %r" % (build,))
    targets = DEPLOYMENT_TARGET.findall(pbxproj)
    old = sorted(set(t for t in targets if (version_numbers(t) or (0, 0, 0)) < version_numbers(MINIMUM_IOS)))
    if not targets:
        problems.append("project.pbxproj sets no IPHONEOS_DEPLOYMENT_TARGET")
    elif old:
        problems.append("project.pbxproj builds for iOS %s, older than %s" % (", ".join(old), MINIMUM_IOS))
    il2cpp = IL2CPP_MINIMUM.search(pbxproj)
    if not il2cpp or (version_numbers(il2cpp.group(1)) or (0, 0, 0)) < version_numbers(MINIMUM_IOS):
        problems.append("IL2CPP's compile step is not told to build for iOS %s (--compiler-flags=-mios-version-min), "
                        "so libc++ warns on every file it compiles" % MINIMUM_IOS)
    if ARKIT_PLUGIN not in pbxproj:
        problems.append("project.pbxproj does not name %s (the ARKit package's build steps did not run)" % ARKIT_PLUGIN)
    transport = plist.get("NSAppTransportSecurity") or {}
    arbitrary = transport.get("NSAllowsArbitraryLoads") is True
    if arbitrary and not development:
        problems.append("Info.plist allows plain http everywhere (NSAllowsArbitraryLoads) in a release build")

    lowest = min(targets, key=lambda t: version_numbers(t) or (0, 0, 0)) if targets else "none"
    seen = "%s %s, %s %s, CoreLocation %s, location text %s, microphone text %s, arkit %s, iOS %s, version %s (%s)" % (
        GEO_PLUGIN, "named on %d lines" % geo_lines if geo_lines else "absent",
        CAPTURE_PLUGIN, "named on %d lines" % capture_lines if capture_lines else "absent",
        "linked" if core_location else "absent",
        ", ".join(location_keys) if location_keys else "none",
        "yes" if microphone else "none",
        "required" if arkit else "optional",
        lowest, version, build)
    seen += ", %s %s, user defaults %s" % (KEYCHAIN_PLUGIN, "named on %d lines" % keychain_lines if keychain_lines else "absent",
                                           ", ".join(user_defaults) if user_defaults else "undeclared")
    return problems, seen


def check_android(record):
    """Problems with one Android build's permissions, and what was seen; None when the record has none to check."""
    permissions = record.get("permissions") or []
    if not isinstance(permissions, list) or not permissions or not all(isinstance(p, str) and p.strip() for p in permissions):
        return None, "no permissions in the record (aapt2 not found?)"
    product = record.get("product")
    problems = []
    location = [p for p in permissions if p in LOCATION_PERMISSIONS]
    if product == "compass":
        missing = [p for p in COMPASS_PERMISSIONS if p not in permissions]
        if missing:
            problems.append("does not ask for %s" % ", ".join(missing))
    elif location:
        problems.append("asks for %s" % ", ".join(location))
    if RECORD_AUDIO in permissions and product != "avatar":
        problems.append("asks for %s" % RECORD_AUDIO)
    seen = "location %s, RECORD_AUDIO %s" % (", ".join(p.rsplit(".", 1)[-1] for p in location) or "none",
                                             "yes" if RECORD_AUDIO in permissions else "no")
    return problems, seen


def check_record(out, stem, record):
    if not isinstance(record, dict) or record.get("result") != "Succeeded":
        return ["no successful build record"], ""
    product, device = record.get("product"), record.get("device")
    if product not in ("scan", "avatar", "compass") or stem != "companion-%s-%s" % (product, device):
        return ["build identity does not match file name"], ""
    target = record.get("buildTarget")
    path = os.path.join(out, stem)
    if device == "ios" and target == "iOS":
        return check_ios(path, product, bool(record.get("development")))
    if device == "macos" and target == "StandaloneOSX":
        with open(path + ".app/Contents/Info.plist", "rb") as source:
            info = plistlib.load(source)
        problems = []
        if product != "compass" and any(key.startswith("NSLocation") for key in info):
            problems.append("unexpected location purpose")
        if product != "avatar" and "NSMicrophoneUsageDescription" in info:
            problems.append("unexpected microphone purpose")
        return problems, "macOS Info.plist purpose strings"
    if device not in ("quest3", "pico4pro", "aura", "steamframe", "android") or target != "Android":
        return ["unexpected build target"], ""
    problems, seen = check_android(record)
    if problems is None:
        return [seen], ""
    # Bind the builder's aapt2 report to the APK that will actually be reviewed.
    apk = path + ".apk"
    if os.path.getsize(apk) != record.get("sizeBytes") or not record.get("sizeBytes"):
        problems.append("APK size mismatch")
    digest = hashlib.sha256()
    with open(apk, "rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(block)
    if digest.hexdigest() != record.get("sha256"):
        problems.append("APK digest mismatch")
    return problems, seen


def main(argv):
    if len(argv) < 2:
        print("usage: tools/check-isolation.py <out-dir> [stem ...]", file=sys.stderr)
        return 2
    out = argv[1]
    records = {os.path.basename(path)[:-len(".build.json")]: path
               for path in glob.glob(os.path.join(out, "companion-*-*.build.json"))}
    stems = set(argv[2:]) or set(records)
    if not stems:
        print("FAIL no build records in %s" % out)
        return 1
    failed = 0
    for stem in sorted(stems):
        if stem not in records:
            problems = ["missing build record"]
        else:
            try:
                with open(records[stem]) as f:
                    problems, seen = check_record(out, stem, json.load(f))
            except (OSError, TypeError, ValueError, plistlib.InvalidFileException) as exc:
                problems = ["unreadable build evidence (%s)" % exc]
        if problems:
            failed += 1
            print("FAIL %s: %s" % (stem, "; ".join(problems)))
        else:
            print("ok   %s: %s" % (stem, seen))
    print("isolation: %d checked, %d failed" % (len(stems), failed))
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))

#!/usr/bin/env python3
"""Archives the Xcode project Unity wrote for an iPhone build into an .ipa, on a macOS runner.

    tools/ci/ios_package.py --project <companion-<product>-ios> --out <dir> --product <product> --build-number <n> [--sign]

Without --sign: an unsigned archive packaged as <stem>-unsigned.ipa, which proves the project compiles and cannot be
installed. With --sign: IOS_DIST_CERT_P12_BASE64, IOS_DIST_CERT_PASSWORD, APPLE_TEAM_ID and
IOS_PROVISIONING_PROFILE_BASE64 (an App Store profile of this app) sign it, and it is exported for App Store Connect as
<stem>-signed.ipa. Nothing is uploaded. The secrets leave the environment first, and the team, profile and identity
names are masked. Checks the app's Info.plist against Apple's rules, and writes them to the job summary.
"""
import argparse
import datetime
import glob
import hashlib
import os
import plistlib
import re
import shutil
import subprocess
import sys
import tempfile

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import apple_signing  # noqa: E402
import ci_support  # noqa: E402

SECRETS = ("IOS_DIST_CERT_P12_BASE64", "IOS_DIST_CERT_PASSWORD", "APPLE_TEAM_ID", "IOS_PROVISIONING_PROFILE_BASE64")
PROFILE_FOLDERS = ("Library/MobileDevice/Provisioning Profiles", "Library/Developer/Xcode/UserData/Provisioning Profiles")
# Apple takes uploads built with the iOS 26 SDK or later now, and asks for the iOS 27 SDK from April 2027.
MINIMUM_SDK, APRIL_2027_SDK, MINIMUM_OS = 26, 27, 15
EXECUTABLE_TYPE = (2).to_bytes(4, "little")


def bundle_id(product):
    """BuildProfile.ApplicationId in Assets/Build/Editor/BuildProfile.cs."""
    return "com.companionintelligence.%s.unity" % product


def make_executable(project):
    """Unity on Linux writes the Xcode project's scripts and tools; make sure the ones the build runs can run."""
    changed = 0
    for base, _, files in os.walk(project):
        for name in files:
            path = os.path.join(base, name)
            if os.path.islink(path):
                continue
            head = apple_signing.head(path)
            # A script, a thin Mach-O executable, or a universal binary.
            executable = head.startswith(b"#!") or apple_signing.is_universal(head) or \
                (head[:4] in apple_signing.THIN and head[12:16] == EXECUTABLE_TYPE)
            mode = os.stat(path).st_mode
            if executable and mode & 0o111 != 0o111:
                os.chmod(path, mode | 0o755)
                changed += 1
    return changed


def profile_problems(profile, team, app_id, now):
    """Why PROFILE cannot sign APP_ID of TEAM for the App Store."""
    problems = []
    if team not in (profile.get("TeamIdentifier") or []):
        problems.append("it is not the APPLE_TEAM_ID's")
    entitlements = profile.get("Entitlements") or {}
    covers = entitlements.get("application-identifier", "")
    wanted = team + "." + app_id
    if covers != wanted and not (covers.endswith("*") and wanted.startswith(covers[:-1])):
        problems.append("it does not cover %s" % app_id)
    if profile.get("ProvisionedDevices") is not None or profile.get("ProvisionsAllDevices") \
            or entitlements.get("get-task-allow"):
        problems.append("it is not an App Store profile")
    expires = profile.get("ExpirationDate")
    if not isinstance(expires, datetime.datetime) or expires <= now:
        problems.append("it has expired")
    if not profile.get("Name") or not profile.get("UUID"):
        problems.append("it has no name or UUID")
    return problems


class Signing:
    """The keychain, the profile installed for Xcode, and the settings that sign with them."""

    def __init__(self, secrets, app_id, work):
        self.secrets, self.app_id, self.work = secrets, app_id, work
        self.installed = []

    def __enter__(self):
        ci_support.require(self.secrets)
        self.team = self.secrets["APPLE_TEAM_ID"].strip()
        ci_support.mask(self.team)
        path = os.path.join(self.work, "profile.mobileprovision")
        ci_support.write_private(path, ci_support.decode("IOS_PROVISIONING_PROFILE_BASE64",
                                                         self.secrets["IOS_PROVISIONING_PROFILE_BASE64"]))
        decoded = ci_support.run(["security", "cms", "-D", "-i", path], "reading the provisioning profile", binary=True)
        try:
            profile = plistlib.loads(decoded)
        except Exception:
            raise ci_support.Failure("the provisioning profile is not a property list")
        self.name, self.uuid = profile.get("Name", ""), profile.get("UUID", "")
        for value in (self.name, self.uuid, profile.get("TeamName", ""), profile.get("AppIDName", "")):
            ci_support.mask(value)
        now = datetime.datetime.now(datetime.timezone.utc).replace(tzinfo=None)
        problems = profile_problems(profile, self.team, self.app_id, now)
        if problems:
            raise ci_support.Failure("the provisioning profile cannot sign this app: " + "; ".join(problems))
        certificates = {hashlib.sha1(bytes(c)).hexdigest().upper() for c in profile.get("DeveloperCertificates") or []}
        self.keychain = apple_signing.Keychain(self.work)
        self.keychain.__enter__()
        try:
            self.keychain.import_p12(ci_support.decode("IOS_DIST_CERT_P12_BASE64", self.secrets["IOS_DIST_CERT_P12_BASE64"]),
                                     self.secrets["IOS_DIST_CERT_PASSWORD"])
            matching = [sha1 for sha1, name in self.keychain.identities()
                        if sha1 in certificates and name.startswith(("Apple Distribution:", "iPhone Distribution:"))]
            if not matching:
                raise ci_support.Failure("the certificate is not a distribution certificate that the profile includes")
            self.identity = matching[0]
            for folder in PROFILE_FOLDERS:
                target = os.path.join(os.path.expanduser("~"), folder, self.uuid + ".mobileprovision")
                if not os.path.exists(target):
                    os.makedirs(os.path.dirname(target), exist_ok=True)
                    shutil.copyfile(path, target)
                    self.installed.append(target)
        except BaseException:
            self.__exit__()
            raise
        return self

    def __exit__(self, *unused):
        for path in self.installed:
            if os.path.exists(path):
                os.remove(path)
        self.keychain.__exit__()

    def settings(self):
        # Unity's app target takes its profile from PROVISIONING_PROFILE_SPECIFIER_APP; its frameworks take none.
        return ["CODE_SIGN_STYLE=Manual", "DEVELOPMENT_TEAM=" + self.team, "CODE_SIGN_IDENTITY=" + self.identity,
                "PROVISIONING_PROFILE_SPECIFIER_APP=" + self.name, "OTHER_CODE_SIGN_FLAGS=--keychain " + self.keychain.path]

    def export_options(self):
        return {"method": "app-store-connect", "destination": "export", "teamID": self.team, "signingStyle": "manual",
                "signingCertificate": self.identity, "provisioningProfiles": {self.app_id: self.name},
                "uploadSymbols": True, "manageAppVersionAndBuildNumber": False}


def xcodebuild(args, log, what, show_errors):
    with open(log, "wb") as f:
        code = subprocess.call(["xcodebuild"] + args, stdout=f, stderr=subprocess.STDOUT)
    if code != 0:
        with open(log, encoding="utf-8", errors="replace") as f:
            errors = [line.rstrip() for line in f if "error:" in line]
        if show_errors:
            print("\n".join(errors[-30:]), flush=True)
        else:
            print(ci_support.scrub("\n".join(errors), 30), flush=True)
        raise ci_support.Failure("%s failed (xcodebuild exit %d)" % (what, code))


def archive_app(project, archive, work, log, settings, signed):
    args = ["-project", os.path.join(project, "Unity-iPhone.xcodeproj"), "-scheme", "Unity-iPhone",
            "-configuration", "Release", "-destination", "generic/platform=iOS",
            "-derivedDataPath", os.path.join(work, "derived"), "-archivePath", archive]
    xcodebuild(args + settings + ["archive"], log, "archiving", show_errors=not signed)
    apps = glob.glob(os.path.join(archive, "Products", "Applications", "*.app"))
    if len(apps) != 1:
        raise ci_support.Failure("the archive holds %d apps" % len(apps))
    return apps[0]


def package_unsigned(app, ipa, work):
    staging = os.path.join(work, "unsigned")
    os.makedirs(os.path.join(staging, "Payload"))
    ci_support.run(["ditto", app, os.path.join(staging, "Payload", os.path.basename(app))], "copying the app")
    ci_support.run(["ditto", "-c", "-k", "--keepParent", "Payload", ipa], "packaging the .ipa", cwd=staging)


def export_signed(archive, ipa, work, signing, log):
    options = os.path.join(work, "ExportOptions.plist")
    with open(options, "wb") as f:
        plistlib.dump(signing.export_options(), f)
    folder = os.path.join(work, "export")
    xcodebuild(["-exportArchive", "-archivePath", archive, "-exportOptionsPlist", options, "-exportPath", folder],
               log, "exporting for App Store Connect", show_errors=False)
    made = glob.glob(os.path.join(folder, "*.ipa"))
    if len(made) != 1:
        raise ci_support.Failure("the export made %d .ipa files" % len(made))
    shutil.move(made[0], ipa)
    unpacked = os.path.join(work, "verify")
    ci_support.run(["ditto", "-x", "-k", ipa, unpacked], "unpacking the .ipa")
    for app in glob.glob(os.path.join(unpacked, "Payload", "*.app")):
        ci_support.run(["codesign", "--verify", "--deep", "--strict", app], "verifying the .ipa's signature")


def major(version):
    """The first number of a version such as 15.0; 0 when it is not one."""
    match = re.match(r"([0-9]+)(\.[0-9]+)*$", str(version or "").strip())
    return int(match.group(1)) if match else 0


def app_checks(app, app_id, number):
    """(failures, warnings, facts) of the built app's Info.plist and privacy manifests."""
    with open(os.path.join(app, "Info.plist"), "rb") as f:
        info = plistlib.load(f)
    failures, warnings = [], []
    if info.get("CFBundleIdentifier") != app_id:
        failures.append("bundle id %s, not %s" % (info.get("CFBundleIdentifier"), app_id))
    if str(info.get("CFBundleVersion")) != str(number):
        failures.append("CFBundleVersion %s, not the build number %s" % (info.get("CFBundleVersion"), number))
    if not (info.get("UILaunchStoryboardName") or info.get("UILaunchScreen") is not None):
        failures.append("no launch screen key")
    if "UIApplicationSceneManifest" not in info:
        warnings.append("no UIScene manifest (UIApplicationSceneManifest), which apps built with the 27 SDKs need")
    sdk = str(info.get("DTSDKName", ""))
    sdk_major = int((re.search(r"iphoneos([0-9]+)", sdk) or [0, 0])[1])
    if sdk_major < MINIMUM_SDK:
        failures.append("built with SDK %r; Apple asks for the iOS %d SDK or later" % (sdk, MINIMUM_SDK))
    elif sdk_major < APRIL_2027_SDK:
        warnings.append("built with the iOS %d SDK; from April 2027 Apple asks for iOS %d (dispatch with a newer xcode)"
                        % (sdk_major, APRIL_2027_SDK))
    if major(info.get("MinimumOSVersion")) < MINIMUM_OS:
        failures.append("MinimumOSVersion %s is under %d" % (info.get("MinimumOSVersion"), MINIMUM_OS))
    if not os.path.isfile(os.path.join(app, "Frameworks", "UnityFramework.framework", "PrivacyInfo.xcprivacy")):
        failures.append("UnityFramework.framework has no PrivacyInfo.xcprivacy")
    if "ITSAppUsesNonExemptEncryption" not in info:
        warnings.append("no ITSAppUsesNonExemptEncryption: App Store Connect will ask the export compliance question")
    if not os.path.isfile(os.path.join(app, "PrivacyInfo.xcprivacy")):
        warnings.append("the app has no privacy manifest of its own (Unity's and its plug-ins' are in UnityFramework)")
    facts = "%s %s (%s), iOS %s and later, %s" % (info.get("CFBundleIdentifier"), info.get("CFBundleShortVersionString"),
                                                 info.get("CFBundleVersion"), info.get("MinimumOSVersion"), sdk)
    return failures, warnings, facts


def package(project, out, product, number, sign, secrets):
    stem = "companion-%s-ios" % product
    os.makedirs(out, exist_ok=True)
    work = tempfile.mkdtemp(prefix="ios-", dir=os.environ.get("RUNNER_TEMP"))
    ipa = os.path.join(out, stem + ("-signed.ipa" if sign else "-unsigned.ipa"))
    archive = os.path.join(work, stem + ".xcarchive")
    try:
        make_executable(project)
        if sign:
            with Signing(secrets, bundle_id(product), work) as signing:
                log = os.path.join(work, "archive.log")
                app = archive_app(project, archive, work, log, signing.settings(), signed=True)
                export_signed(archive, ipa, work, signing, os.path.join(work, "export.log"))
        else:
            log = os.path.join(out, stem + ".xcodebuild.log")
            app = archive_app(project, archive, work, log, ["CODE_SIGNING_ALLOWED=NO", "CODE_SIGNING_REQUIRED=NO"],
                              signed=False)
            package_unsigned(app, ipa, work)
        failures, warnings, facts = app_checks(app, bundle_id(product), number)
    except BaseException:
        if sign and os.path.exists(ipa):
            os.remove(ipa)
        raise
    finally:
        shutil.rmtree(work, ignore_errors=True)
    version = ci_support.run(["xcodebuild", "-version"], "asking for Xcode's version", check=False)[1].split("\n")[0]
    lines = ["### %s" % os.path.basename(ipa), "- %s, %s" % (version or "Xcode", facts),
             "- %s" % ("signed for App Store Connect; not uploaded" if sign else "unsigned: it cannot be installed")]
    lines += ["- FAILED: " + f for f in failures] + ["- warning: " + w for w in warnings]
    ci_support.summary("\n".join(lines))
    for f in failures:
        ci_support.error(f)
    for w in warnings:
        ci_support.warning(w)
    return 1 if failures else 0


def main(argv):
    secrets = ci_support.take(SECRETS)
    parser = argparse.ArgumentParser()
    parser.add_argument("--project", required=True)
    parser.add_argument("--out", required=True)
    parser.add_argument("--product", required=True, choices=("scan", "avatar", "compass"))
    parser.add_argument("--build-number", required=True)
    parser.add_argument("--sign", action="store_true")
    args = parser.parse_args(argv[1:])
    if not os.path.isdir(os.path.join(args.project, "Unity-iPhone.xcodeproj")):
        ci_support.error("%s holds no Unity-iPhone.xcodeproj" % args.project)
        return 1
    try:
        return package(os.path.abspath(args.project), os.path.abspath(args.out), args.product, args.build_number,
                       args.sign, secrets)
    except (ci_support.Failure, OSError) as e:
        ci_support.error("iOS packaging failed: %s" % e)
        return 1


if __name__ == "__main__":
    sys.exit(main(sys.argv))

#!/usr/bin/env python3
"""Signs the macOS player Unity built and packages it as a .zip, on a macOS runner.

    tools/ci/mac_package.py --app <companion-<product>-macos.app> --out <dir> --product <product> --build-number <n> [--sign]

Without --sign: ad hoc signed, as Apple silicon needs, into <stem>-adhoc.zip; Gatekeeper refuses it as a download.
With --sign: APPLE_CERTIFICATE (a base64 .p12 of a Developer ID Application certificate), APPLE_CERTIFICATE_PASSWORD,
APPSTORE_ISSUER_ID, APPSTORE_KEY_ID and APPSTORE_PRIVATE_KEY (an App Store Connect API key, PEM or base64) sign it with
the hardened runtime, send it to Apple's notary service, staple the ticket, and package <stem>-notarized.zip. The
certificate's issuer is printed, with a warning unless it is Apple's G2 authority, whose predecessor stops signing on
2027-02-01. The secrets leave the environment first, and identity names are masked.
"""
import argparse
import json
import os
import plistlib
import re
import shutil
import sys
import tempfile

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import apple_signing  # noqa: E402
import ci_support  # noqa: E402
from ios_package import bundle_id  # noqa: E402

SECRETS = ("APPLE_CERTIFICATE", "APPLE_CERTIFICATE_PASSWORD", "APPSTORE_ISSUER_ID", "APPSTORE_KEY_ID",
           "APPSTORE_PRIVATE_KEY")
# Unity's minimum entitlements for a player under the hardened runtime (Manual: Code sign a macOS application).
ENTITLEMENTS = ("com.apple.security.cs.disable-library-validation",
                "com.apple.security.cs.disable-executable-page-protection")
DEVICE_ENTITLEMENTS = (("NSCameraUsageDescription", "com.apple.security.device.camera"),
                       ("NSMicrophoneUsageDescription", "com.apple.security.device.audio-input"))
BUNDLE_SUFFIXES = (".app", ".framework", ".bundle", ".xpc", ".appex", ".plugin")
G2 = re.compile(r"OU\s*=\s*G2(?![A-Za-z0-9])")


def read_info(app):
    with open(os.path.join(app, "Contents", "Info.plist"), "rb") as f:
        return plistlib.load(f)


def main_executable(app, info):
    return os.path.join(app, "Contents", "MacOS", info.get("CFBundleExecutable", ""))


def nested_code(app, executable):
    """The Mach-O files and bundle folders inside APP that need their own signature, the deepest first."""
    files, folders = [], []
    for base, dirs, names in os.walk(os.path.join(app, "Contents")):
        for name in dirs:
            path = os.path.join(base, name)
            if not os.path.islink(path) and name.endswith(BUNDLE_SUFFIXES):
                folders.append(path)
        for name in names:
            path = os.path.join(base, name)
            if path != executable and not os.path.islink(path) and apple_signing.is_macho(apple_signing.head(path)):
                files.append(path)

    def depth(path):
        return (-path.count(os.sep), path)

    return sorted(files, key=depth) + sorted(folders, key=depth)


def sign_app(app, executable, identity, options, entitlements):
    """Signs APP's code inside out with IDENTITY, the entitlements on the app itself, and verifies the whole."""
    for path in nested_code(app, executable):
        ci_support.run(["codesign", "--force", "--sign", identity] + options + [path],
                       "signing " + os.path.relpath(path, app))
    extra = ["--entitlements", entitlements] if entitlements else []
    ci_support.run(["codesign", "--force", "--sign", identity] + options + extra + [app], "signing the app")
    ci_support.run(["codesign", "--verify", "--deep", "--strict", app], "verifying the app's signature")


def app_checks(app, app_id, number):
    """(failures, info) of APP before it is signed."""
    info = read_info(app)
    failures = []
    if info.get("CFBundleIdentifier") != app_id:
        failures.append("bundle id %s, not %s" % (info.get("CFBundleIdentifier"), app_id))
    if str(info.get("CFBundleVersion")) != str(number):
        failures.append("CFBundleVersion %s, not the build number %s" % (info.get("CFBundleVersion"), number))
    executable = main_executable(app, info)
    if not os.path.isfile(executable):
        failures.append("no main executable " + os.path.basename(executable))
    else:
        archs = ci_support.run(["lipo", "-archs", executable], "reading the app's architectures").split()
        if "arm64" not in archs:
            failures.append("built for %s without arm64" % (", ".join(archs) or "no architecture"))
    return failures, info


def private_key(value):
    """The .p8 key, given as PEM text or as base64 of it."""
    if "PRIVATE KEY" not in value:
        value = ci_support.decode("APPSTORE_PRIVATE_KEY", value).decode("ascii", "replace")
    if "PRIVATE KEY" not in value:
        raise ci_support.Failure("APPSTORE_PRIVATE_KEY is not a .p8 key")
    return value.strip().encode("ascii") + b"\n"


def issuer(keychain, work):
    pem = os.path.join(work, "certificate.pem")
    ci_support.write_private(pem, ci_support.run(
        ["security", "find-certificate", "-c", "Developer ID Application", "-p", keychain], "reading the certificate",
        binary=True))
    return ci_support.run(["openssl", "x509", "-in", pem, "-noout", "-issuer"], "reading the certificate's issuer").strip()


def notarize(app, work, secrets, lines):
    archive = os.path.join(work, "notarize.zip")
    ci_support.run(["ditto", "-c", "-k", "--keepParent", app, archive], "packaging for the notary service")
    key = os.path.join(work, "AuthKey.p8")
    ci_support.write_private(key, private_key(secrets["APPSTORE_PRIVATE_KEY"]))
    auth = ["--key", key, "--key-id", secrets["APPSTORE_KEY_ID"].strip(), "--issuer", secrets["APPSTORE_ISSUER_ID"].strip()]
    try:
        code, out, err = ci_support.run(["xcrun", "notarytool", "submit", archive] + auth +
                                        ["--wait", "--timeout", "30m", "--output-format", "json"], "notarytool",
                                        check=False)
        try:
            result = json.loads(out)
        except ValueError:
            result = {}
        status = result.get("status", "")
        if code != 0 or status != "Accepted":
            if result.get("id"):
                _, log, _ = ci_support.run(["xcrun", "notarytool", "log", result["id"]] + auth, "notarytool log",
                                           check=False)
                for line in notary_issues(log):
                    print(line, flush=True)
            elif err:
                print(ci_support.scrub(err), flush=True)
            raise ci_support.Failure("Apple's notary service did not accept the app (status %s)" % (status or "none"))
    finally:
        os.remove(key)
    ci_support.run(["xcrun", "stapler", "staple", app], "stapling the notary ticket")
    ci_support.run(["xcrun", "stapler", "validate", app], "validating the stapled ticket")
    lines.append("- notarized and stapled")
    code, out, err = ci_support.run(["spctl", "--assess", "--type", "execute", "--verbose=4", app], "spctl", check=False)
    source = next((l.strip() for l in (out + err).splitlines() if l.startswith("source=")), "")
    if code != 0:
        ci_support.warning("spctl did not accept the notarized app (exit %d) %s" % (code, source))
    lines.append("- Gatekeeper: %s %s" % ("accepted" if code == 0 else "refused", source))


def notary_issues(log):
    try:
        issues = json.loads(log).get("issues") or []
    except (ValueError, AttributeError):
        return []
    return ["notary %s: %s: %s" % (i.get("severity"), i.get("path"), i.get("message")) for i in issues[:30]]


def sign_and_notarize(app, executable, info, work, secrets, lines):
    ci_support.require(secrets)
    entitlements = os.path.join(work, "app.entitlements")
    wanted = list(ENTITLEMENTS) + [name for key, name in DEVICE_ENTITLEMENTS if info.get(key)]
    with open(entitlements, "wb") as f:
        plistlib.dump({name: True for name in wanted}, f)
    with apple_signing.Keychain(work) as keychain:
        keychain.import_p12(ci_support.decode("APPLE_CERTIFICATE", secrets["APPLE_CERTIFICATE"]),
                            secrets["APPLE_CERTIFICATE_PASSWORD"])
        matching = [sha1 for sha1, name in keychain.identities() if name.startswith("Developer ID Application:")]
        if not matching:
            raise ci_support.Failure("the certificate holds no Developer ID Application identity")
        authority = issuer(keychain.path, work)
        lines.append("- certificate " + authority)
        if not G2.search(authority):
            ci_support.warning("this Developer ID certificate is not from Apple's G2 authority; the old authority stops "
                               "signing on 2027-02-01: make a new Developer ID Application (G2) certificate")
        sign_app(app, executable, matching[0], ["--timestamp", "--options", "runtime", "--keychain", keychain.path],
                 entitlements)
        lines.append("- signed with the hardened runtime (%s)" % ", ".join(n.rsplit(".", 1)[1] for n in wanted))
        notarize(app, work, secrets, lines)


def package(app, out, product, number, sign, secrets):
    stem = "companion-%s-macos" % product
    os.makedirs(out, exist_ok=True)
    archive = os.path.join(out, stem + ("-notarized.zip" if sign else "-adhoc.zip"))
    # a+rX as Unity asks before signing; the player's own executable must run.
    ci_support.run(["chmod", "-R", "a+rX", app], "making the app readable")
    info = read_info(app)
    executable = main_executable(app, info)
    if os.path.isfile(executable):
        os.chmod(executable, os.stat(executable).st_mode | 0o755)
    failures, info = app_checks(app, bundle_id(product), number)
    lines = ["### %s" % os.path.basename(archive), "- %s %s (%s), macOS %s and later" % (
        info.get("CFBundleIdentifier"), info.get("CFBundleShortVersionString"), info.get("CFBundleVersion"),
        info.get("LSMinimumSystemVersion"))]
    lines += ["- FAILED: " + f for f in failures]
    for f in failures:
        ci_support.error(f)
    if sign and failures:
        ci_support.summary("\n".join(lines + ["- not signed: the checks failed"]))
        return 1
    work = tempfile.mkdtemp(prefix="mac-", dir=os.environ.get("RUNNER_TEMP"))
    try:
        if sign:
            sign_and_notarize(app, executable, info, work, secrets, lines)
        else:
            sign_app(app, executable, "-", [], None)
            lines.append("- ad hoc signed: it runs on a Mac that is told to trust it, not as a download")
        ci_support.run(["ditto", "-c", "-k", "--keepParent", app, archive], "packaging the .zip")
    except BaseException:
        if os.path.exists(archive):
            os.remove(archive)
        raise
    finally:
        shutil.rmtree(work, ignore_errors=True)
    ci_support.summary("\n".join(lines))
    return 1 if failures else 0


def main(argv):
    secrets = ci_support.take(SECRETS)
    parser = argparse.ArgumentParser()
    parser.add_argument("--app", required=True)
    parser.add_argument("--out", required=True)
    parser.add_argument("--product", required=True, choices=("scan", "avatar", "compass"))
    parser.add_argument("--build-number", required=True)
    parser.add_argument("--sign", action="store_true")
    args = parser.parse_args(argv[1:])
    if not os.path.isfile(os.path.join(args.app, "Contents", "Info.plist")):
        ci_support.error("%s is not a macOS app" % args.app)
        return 1
    try:
        return package(os.path.abspath(args.app), os.path.abspath(args.out), args.product, args.build_number, args.sign,
                       secrets)
    except (ci_support.Failure, OSError) as e:
        ci_support.error("macOS packaging failed: %s" % e)
        return 1


if __name__ == "__main__":
    sys.exit(main(sys.argv))

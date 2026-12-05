#!/usr/bin/env python3
"""Turns a dispatch of .github/workflows/unity.yml into the builds to run.

Reads INPUT_PRODUCT, INPUT_DEVICE, INPUT_ANDROID_FORMAT, INPUT_SIGN, INPUT_BUILD_NUMBER, INPUT_XCODE, and a
HAS_<SECRET> ("true" or "false") for each secret a build may need; it never sees a secret's value. Writes the matrix
and the build number to GITHUB_OUTPUT and the plan to the job summary. Exits 1 when a chosen build cannot be made, or
nothing can, or Unity cannot activate.
"""
import json
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import ci_support  # noqa: E402

PRODUCTS = ("scan", "avatar", "compass")
DEVICES = ("quest3", "pico4pro", "aura", "android", "ios", "macos")
# Which keystore signs each Android device's package: Google Play's upload key serves phones and Android XR.
KEYSTORES = {"quest3": "QUEST", "pico4pro": "PICO", "aura": "ANDROID", "android": "ANDROID"}
# What each device's store takes.
STORE_FORMATS = {"quest3": "apk", "pico4pro": "apk", "aura": "aab", "android": "aab"}
BUNDLE_DEVICES = ("aura", "android")
# Xcode releases on GitHub's hosted images (actions/runner-images), with the runner that has each.
XCODES = {
    "26.6": ("macos-26", "/Applications/Xcode_26.6.app"),
    "27.1": ("xcode-27", "/Applications/Xcode_27.1.app"),
    "27.2": ("xcode-27", "/Applications/Xcode_27.2.app"),
}
MAC_RUNNER = "macos-26"
MAC_XCODE = "/Applications/Xcode_26.6.app"
# Google Play's highest version code; App Store build numbers allow more.
MAX_BUILD_NUMBER = 2100000000
UNITY_SECRETS = ("UNITY_LICENSE", "UNITY_SERIAL", "UNITY_EMAIL", "UNITY_PASSWORD")


def signing_secrets(product, device):
    """The secrets a signed build of PRODUCT for DEVICE needs, all of them."""
    if device in KEYSTORES:
        group = KEYSTORES[device]
        return [group + suffix for suffix in ("_KEYSTORE_BASE64", "_KEYSTORE_PASSWORD", "_KEY_ALIAS", "_KEY_PASSWORD")]
    if device == "ios":
        return ["IOS_DIST_CERT_P12_BASE64", "IOS_DIST_CERT_PASSWORD", "APPLE_TEAM_ID",
                "IOS_PROVISIONING_PROFILE_%s_BASE64" % product.upper()]
    return ["APPLE_CERTIFICATE", "APPLE_CERTIFICATE_PASSWORD", "APPSTORE_ISSUER_ID", "APPSTORE_KEY_ID",
            "APPSTORE_PRIVATE_KEY"]


def all_secret_names():
    names = list(UNITY_SECRETS)
    for product in PRODUCTS:
        for device in DEVICES:
            names += [n for n in signing_secrets(product, device) if n not in names]
    return names


def refusal(device, android_format):
    """Why this device cannot be built as asked; None when it can."""
    if android_format == "aab" and device in KEYSTORES and device not in BUNDLE_DEVICES:
        return "%s builds an APK; app bundles are Google Play's format (aura, android)" % device
    return None


def signing_label(device, signed):
    if signed:
        return {"ios": "App Store signed", "macos": "Developer ID signed and notarized"}.get(
            device, "release signed (refused if built without Burst)")
    return {"ios": "unsigned (cannot be installed)",
            "macos": "ad hoc signed (Gatekeeper refuses a download)"}.get(device, "debug signed (no store takes it)")


def leg(product, device, android_format, sign, present, xcode):
    if device in KEYSTORES:
        platform = "Android"
        fmt = STORE_FORMATS[device] if android_format == "store" else android_format
        runner, app = "", ""
    elif device == "ios":
        platform, fmt = "iOS", "ipa"
        runner, app = XCODES[xcode]
    else:
        platform, fmt = "StandaloneOSX", "app"
        runner, app = MAC_RUNNER, MAC_XCODE
    missing = [n for n in signing_secrets(product, device) if not present.get(n)]
    signed = sign and not missing
    if signed:
        reason = ""
    elif not sign:
        reason = "sign is off"
    else:
        reason = "sign was asked, but these secrets are not set: " + ", ".join(missing)
    return {
        "id": "%s-%s" % (product, device), "product": product, "device": device, "platform": platform, "format": fmt,
        "sign": signed, "signing": signing_label(device, signed), "reason": reason,
        "keystore": KEYSTORES.get(device, "") if signed else "", "runner": runner, "xcode": app,
    }


def plan(inputs, present):
    """The builds to run and the ones refused, from the dispatch INPUTS and which secrets are PRESENT."""
    product = inputs.get("product", "")
    device = inputs.get("device", "")
    android_format = inputs.get("android_format") or "store"
    xcode = inputs.get("xcode") or "26.6"
    sign = inputs.get("sign") == "true"
    if product != "all" and product not in PRODUCTS:
        raise ci_support.Failure("unknown product %r" % product)
    if device != "all" and device not in DEVICES:
        raise ci_support.Failure("unknown device %r" % device)
    if android_format not in ("store", "apk", "aab"):
        raise ci_support.Failure("unknown android_format %r" % android_format)
    if xcode not in XCODES:
        raise ci_support.Failure("unknown xcode %r; one of %s" % (xcode, ", ".join(sorted(XCODES))))
    legs, refused = [], []
    for p in (PRODUCTS if product == "all" else (product,)):
        for d in (DEVICES if device == "all" else (device,)):
            why = refusal(d, android_format)
            if why:
                refused.append(("%s-%s" % (p, d), why))
            else:
                legs.append(leg(p, d, android_format, sign, present, xcode))
    chosen_one = product != "all" and device != "all"
    if refused and (chosen_one or not legs):
        raise ci_support.Failure("cannot build " + "; ".join("%s: %s" % r for r in refused))
    return legs, refused


def build_number(given, commit_count):
    """The build number: the one given, else the commit count (COMMIT_COUNT is called only then)."""
    value = (given or "").strip()
    if not value:
        value = commit_count()
    if not re.fullmatch(r"[1-9][0-9]{0,9}", value) or int(value) > MAX_BUILD_NUMBER:
        raise ci_support.Failure("the build number must be a whole number from 1 to %d, not %r" % (MAX_BUILD_NUMBER, value))
    return int(value)


def git_commit_count():
    if ci_support.run(["git", "rev-parse", "--is-shallow-repository"], "reading the checkout").strip() == "true":
        raise ci_support.Failure("the checkout is shallow, so it cannot count commits; give a build_number")
    return ci_support.run(["git", "rev-list", "--count", "HEAD"], "counting commits").strip()


def unity_can_activate(present):
    return bool((present.get("UNITY_LICENSE") or present.get("UNITY_SERIAL")) and present.get("UNITY_EMAIL")
                and present.get("UNITY_PASSWORD"))


def describe(legs, refused, number):
    lines = ["## Build plan, build number %d" % number, "", "| Build | Package | Signing | Why not signed |",
             "| --- | --- | --- | --- |"]
    for l in legs:
        lines.append("| %s | %s | %s | %s |" % (l["id"], l["format"], l["signing"], l["reason"] or "-"))
    if refused:
        lines += ["", "Not built:"] + ["- %s: %s" % r for r in refused]
    notes = ["Nothing is uploaded to a store: download the artifacts and upload them yourself."]
    if any(l["platform"] == "Android" for l in legs):
        notes.append("Android packages are built on Linux, where Unity's Burst compiler does not support Android. A "
                     "package without lib_burst_generated.so is not signed, and an unsigned one is labelled no-burst "
                     "(built without Burst). Treat none as ready for a store until a Linux-built package is shown to "
                     "carry that library.")
    play = [l["product"] for l in legs if l["device"] in BUNDLE_DEVICES]
    if len(play) != len(set(play)):
        notes.append("An app's Aura and phone packages share its package name and this build number, and one Google Play "
                     "app takes each version code once: before uploading both, build one again with its own build_number.")
    if any(l["device"] == "pico4pro" for l in legs):
        notes.append("PICO 4 Pro builds use Unity OpenXR's Khronos loader, without passthrough or a PICO controller "
                     "profile; neither of PICO's SDKs compiles on this Unity version.")
    if any(l["device"] == "ios" for l in legs):
        notes.append("iOS: Unity writes the Xcode project on Linux; Xcode archives it on %s."
                     % ", ".join(sorted({l["runner"] for l in legs if l["device"] == "ios"})))
    return "\n".join(lines + [""] + ["- " + n for n in notes])


def main(environ=None):
    environ = os.environ if environ is None else environ
    present = {name: environ.get("HAS_" + name) == "true" for name in all_secret_names()}
    inputs = {key: environ.get("INPUT_" + key.upper(), "")
              for key in ("product", "device", "android_format", "sign", "build_number", "xcode")}
    try:
        legs, refused = plan(inputs, present)
        number = build_number(inputs["build_number"], git_commit_count)
        ci_support.summary(describe(legs, refused, number))
        for item in refused:
            ci_support.warning("%s is not built: %s" % item)
        if not unity_can_activate(present):
            raise ci_support.Failure("Unity cannot activate: set the secrets UNITY_LICENSE (or UNITY_SERIAL), "
                                     "UNITY_EMAIL and UNITY_PASSWORD")
        ci_support.output("matrix", json.dumps({"include": legs}, separators=(",", ":")))
        ci_support.output("build_number", str(number))
    except ci_support.Failure as e:
        ci_support.error(str(e))
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())

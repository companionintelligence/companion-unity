#!/usr/bin/env python3
"""Checks one Android package before a pipeline hands it on.

    tools/ci/android_check.py <apk|aab> --product <scan|avatar|compass> --device <quest3|pico4pro|aura|android>
        --build-number <n> [--release] [--signer <sha256>]

16 KB pages (Google Play asks them of updates from 2027-02-01): every 64-bit native library's loadable segments are
aligned to 0x4000 or more; an APK passes zipalign -c -P 16 -v 4; an app bundle's config asks for PAGE_ALIGNMENT_16K.
The stricter literal reading of Google's page about RELRO is reported, not enforced. Store rules: the target API level
(Quest 34 exactly, Android XR at least 34, phones at least 36), the version code, no debuggable build, and with
--release a signer other than Android's debug key (an APK signed with scheme v2 or later; Quest APKs always). With
--signer the certificate must be that one. The product's permissions are checked as tools/check-isolation.py does.
Burst: with --release (a package signed for a store) one without lib/arm64-v8a/lib_burst_generated.so fails; without
--release it is noted as built without Burst. burst=true or false goes to GITHUB_OUTPUT.

Tools (paths): AAPT2, ZIPALIGN, APKSIGNER, KEYTOOL, JAVA, and BUNDLETOOL (the jar). Certificate holders are never
printed. Writes the results to the job summary; exits 1 when a check fails.
"""
import argparse
import importlib.util
import json
import os
import re
import struct
import sys
import xml.etree.ElementTree as ET
import zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import ci_support  # noqa: E402
from android_sign import APK_DIGEST, JAR_DIGEST, NO_BURST, colons, has_burst, normalize, tool  # noqa: E402

PAGE = 0x4000
LIBRARY = re.compile(r"(^|/)lib/(arm64-v8a|x86_64)/[^/]+\.so$")
PT_LOAD = 1
PT_GNU_RELRO = 0x6474E552
ANDROID = "{http://schemas.android.com/apk/res/android}"
QUEST_TARGET, XR_TARGET, PHONE_TARGET = 34, 34, 36


def isolation():
    """tools/check-isolation.py, whose file name Python cannot import by itself."""
    spec = importlib.util.spec_from_file_location("check_isolation", os.path.join(HERE, os.pardir, "check-isolation.py"))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


class Report:
    def __init__(self):
        self.lines, self.failures = [], 0

    def ok(self, text):
        self.lines.append("- ok: " + text)

    def note(self, text):
        self.lines.append("- note: " + text)

    def fail(self, text):
        self.failures += 1
        self.lines.append("- FAILED: " + text)
        ci_support.error(text)

    def check(self, passed, good, bad):
        if passed:
            self.ok(good)
        else:
            self.fail(bad)


def elf_alignment(data):
    """(the smallest PT_LOAD alignment, RELRO remarks) of a 64-bit little-endian ELF file; ValueError for another."""
    if len(data) < 64 or data[:4] != b"\x7fELF" or data[4] != 2 or data[5] != 1:
        raise ValueError("not a 64-bit little-endian ELF file")
    phoff, shoff = struct.unpack_from("<QQ", data, 32)
    phentsize, phnum, shentsize, shnum = struct.unpack_from("<HHHH", data, 54)
    headers = [struct.unpack_from("<IIQQQQQQ", data, phoff + i * phentsize) for i in range(phnum)]
    loads = sorted((h[3], h[6], h[7]) for h in headers if h[0] == PT_LOAD)  # vaddr, memsz, align
    if not loads:
        raise ValueError("no loadable segment")
    sections = [struct.unpack_from("<QQQ", data, shoff + i * shentsize + 16) for i in range(shnum)]
    sections = [(addr, size) for addr, _, size in sections]
    remarks = []
    for h in headers:
        if h[0] != PT_GNU_RELRO:
            continue
        start, end = h[3], h[3] + h[6]
        index = max((i for i, l in enumerate(loads) if l[0] <= start), default=None)
        if index is None:
            continue
        low, high = loads[index][0], loads[index][0] + loads[index][1]
        following = loads[index + 1][0] if index + 1 < len(loads) else None

        def inside(a, b):
            return [s for s in sections if a <= s[0] and s[0] + s[1] <= b]

        if following is not None and end > following:
            remarks.append("RELRO overlaps the next segment")
        elif inside(start, end) != inside(low, high) and ((start % PAGE and start != low) or (end % PAGE and end != high)):
            remarks.append("RELRO ends inside a 16 KB page (0x%x)" % end)
    return min(l[2] for l in loads), remarks


def check_libraries(package, report):
    with zipfile.ZipFile(package) as z:
        names = sorted(n for n in z.namelist() if LIBRARY.search(n))
        if not names:
            report.fail("no 64-bit native library in %s: a Unity player carries libil2cpp.so" % os.path.basename(package))
            return
        small, remarks = [], []
        for name in names:
            try:
                align, relro = elf_alignment(z.read(name))
            except (ValueError, struct.error) as e:
                small.append("%s (%s)" % (name, e))
                continue
            if align < PAGE:
                small.append("%s (0x%x)" % (name, align))
            remarks += ["%s: %s" % (name, r) for r in relro]
    report.check(not small, "all %d 64-bit libraries load at 16 KB alignment or more" % len(names),
                 "native libraries without 16 KB load alignment: " + ", ".join(small))
    for remark in remarks:
        report.note("stricter RELRO reading, not enforced: " + remark)


def check_burst(package, release, report):
    """Fails a RELEASE package built without Burst and notes any other, and tells the workflow which it is."""
    burst = has_burst(package)
    ci_support.output("burst", "true" if burst else "false")
    if burst:
        report.ok("built with Burst (lib_burst_generated.so)")
    elif release:
        report.fail(NO_BURST + "; not for a store")
    else:
        ci_support.warning("%s was %s" % (os.path.basename(package), NO_BURST))
        report.note(NO_BURST + "; not for a store")


def check_zipalign(apk, report):
    code, out, err = ci_support.run([tool("zipalign"), "-c", "-P", "16", "-v", "4", apk], "zipalign", check=False)
    bad = [line.strip() for line in (out + err).splitlines() if "(BAD" in line]
    report.check(code == 0, "zipalign -c -P 16 -v 4 passes",
                 "zipalign -c -P 16 -v 4 fails (exit %d)%s" % (code, ": " + "; ".join(bad[:5]) if bad else ""))


def bundletool(args, what):
    jar = os.environ.get("BUNDLETOOL")
    if not jar:
        raise ci_support.Failure("BUNDLETOOL does not name bundletool's jar")
    return ci_support.run([tool("java"), "-jar", jar] + args, what)


def check_bundle_config(aab, report):
    config = json.loads(bundletool(["dump", "config", "--bundle=" + aab], "bundletool dump config"))
    libraries = (config.get("optimizations") or {}).get("uncompressNativeLibraries") or {}
    alignment = libraries.get("alignment", "none")
    report.check(alignment == "PAGE_ALIGNMENT_16K", "bundle config asks for PAGE_ALIGNMENT_16K",
                 "bundle config's page alignment is %s, not PAGE_ALIGNMENT_16K" % alignment)
    report.note("native libraries are " + ("stored uncompressed" if libraries.get("enabled") else
                                           "compressed, extracted at install"))


def apk_manifest(apk):
    out = ci_support.run([tool("aapt2"), "dump", "badging", apk], "aapt2 dump badging")
    manifest = {"permissions": []}
    for line in out.splitlines():
        line = line.strip()
        if line.startswith("package:"):
            code = re.search(r"\bversionCode='([0-9]+)'", line)
            manifest["versionCode"] = code.group(1) if code else None
        elif line.startswith(("targetSdkVersion:", "minSdkVersion:", "sdkVersion:")):
            key = "targetSdk" if line.startswith("target") else "minSdk"
            manifest[key] = int(re.sub(r"[^0-9]", "", line.split(":", 1)[1]) or 0)
        elif line.startswith("uses-permission:"):
            name = re.search(r"name='([^']+)'", line)
            if name:
                manifest["permissions"].append(name.group(1))
        elif line.startswith("application-debuggable"):
            manifest["debuggable"] = True
    return manifest


def bundle_manifest(aab):
    root = ET.fromstring(bundletool(["dump", "manifest", "--bundle=" + aab], "bundletool dump manifest"))
    sdk = root.find("uses-sdk")
    application = root.find("application")

    def number(element, name):
        value = None if element is None else element.get(ANDROID + name)
        return None if value is None else int(value)

    return {
        "versionCode": root.get(ANDROID + "versionCode"),
        "targetSdk": number(sdk, "targetSdkVersion"),
        "minSdk": number(sdk, "minSdkVersion"),
        "permissions": [p.get(ANDROID + "name") for p in root.findall("uses-permission")],
        "debuggable": application is not None and application.get(ANDROID + "debuggable") == "true",
    }


def check_manifest(manifest, product, device, number, report):
    target = manifest.get("targetSdk")
    if device == "quest3":
        report.check(target == QUEST_TARGET, "targets API 34, as the Meta Horizon Store asks",
                     "targets API %s; the Meta Horizon Store asks for 34 exactly" % target)
    elif device == "aura":
        report.check((target or 0) >= XR_TARGET, "targets API %s (Android XR: 34 or later)" % target,
                     "targets API %s; Google Play asks Android XR apps for 34 or later" % target)
    elif device == "android":
        report.check((target or 0) >= PHONE_TARGET, "targets API %s (phones: 36 or later)" % target,
                     "targets API %s; Google Play asks phone apps for 36" % target)
    else:
        report.note("targets API %s" % target)
    report.check(str(manifest.get("versionCode")) == str(number), "version code %s" % number,
                 "version code %s, not the build number %s" % (manifest.get("versionCode"), number))
    report.check(not manifest.get("debuggable"), "not debuggable", "the package is debuggable")
    problems, seen = isolation().check_android({"product": product, "permissions": manifest.get("permissions")})
    if problems is None:
        report.fail("could not read the permissions: " + seen)
    else:
        report.check(not problems, "permissions fit %s (%s)" % (product, seen), "%s %s" % (product, "; ".join(problems)))


def read_signature(package):
    """(signed, debug key, APK signature v2 or later, the signers' SHA-256) of PACKAGE."""
    if package.endswith(".apk"):
        code, out, _ = ci_support.run([tool("apksigner"), "verify", "--verbose", "--print-certs", package],
                                      "apksigner verify", check=False)
        if code != 0:
            return False, False, False, []
        v2 = any(re.search(r"Verified using v(2|3|3\.1) scheme.*:\s*true", line) for line in out.splitlines())
        debug = any("certificate DN:" in line and "CN=Android Debug" in line for line in out.splitlines())
        return True, debug, v2, [normalize(d) for d in APK_DIGEST.findall(out)]
    code, out, _ = ci_support.run([tool("keytool"), "-printcert", "-jarfile", package], "keytool -printcert", check=False)
    digests = [normalize(d) for d in JAR_DIGEST.findall(out)]
    if code != 0 or not digests:
        return False, False, False, []
    debug = any(line.strip().startswith("Owner:") and "CN=Android Debug" in line for line in out.splitlines())
    return True, debug, False, digests


def check_signature(package, device, release, signer, report):
    signed, debug, v2, digests = read_signature(package)
    if not signed:
        report.fail("the package's signature is missing or does not verify")
        return
    if release:
        report.check(not debug, "signed with a key other than Android's debug key",
                     "signed with Android's debug key; no store takes it")
    else:
        report.note("signed with " + ("Android's debug key: no store takes it" if debug else "a key other than debug"))
    if package.endswith(".apk") and (release or device == "quest3"):
        report.check(v2, "APK signature scheme v2 or later", "no APK signature scheme v2 or later")
    shown = ", ".join(colons(d) for d in digests)
    if signer:
        report.check(normalize(signer) in digests, "signer certificate SHA-256 " + shown,
                     "signer certificate SHA-256 %s is not the expected %s" % (shown, colons(normalize(signer))))
    else:
        report.note("signer certificate SHA-256 " + shown)


def check(package, product, device, number, release=False, signer=None):
    report = Report()
    check_libraries(package, report)
    check_burst(package, release, report)
    if package.endswith(".apk"):
        check_zipalign(package, report)
        manifest = apk_manifest(package)
    else:
        check_bundle_config(package, report)
        manifest = bundle_manifest(package)
    check_manifest(manifest, product, device, number, report)
    check_signature(package, device, release, signer, report)
    return report


def main(argv):
    parser = argparse.ArgumentParser()
    parser.add_argument("package")
    parser.add_argument("--product", required=True, choices=("scan", "avatar", "compass"))
    parser.add_argument("--device", required=True, choices=("quest3", "pico4pro", "aura", "android"))
    parser.add_argument("--build-number", required=True)
    parser.add_argument("--release", action="store_true")
    parser.add_argument("--signer", default="")
    args = parser.parse_args(argv[1:])
    if not args.package.endswith((".apk", ".aab")):
        parser.error("expected an .apk or .aab")
    try:
        report = check(args.package, args.product, args.device, args.build_number, args.release, args.signer or None)
    except (ci_support.Failure, OSError, zipfile.BadZipFile, ET.ParseError, ValueError) as e:
        ci_support.error("Could not check %s: %s" % (os.path.basename(args.package), e))
        return 1
    ci_support.summary("### %s\n%s" % (os.path.basename(args.package), "\n".join(report.lines)))
    return 1 if report.failures else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))

#!/usr/bin/env python3
"""Signs an APK or app bundle that Unity built (debug signed) with the store key from the secrets.

    tools/ci/android_sign.py <unity package> <signed package>

KEYSTORE_BASE64, KEYSTORE_PASSWORD, KEY_ALIAS and KEY_PASSWORD are read and removed from the environment; only the
signing tool gets the passwords. An APK is aligned for 16 KB pages and signed with apksigner (scheme v2 and later). A
bundle's debug signature is removed and it is signed with jarsigner, with the upload key for Google Play. The result's
signer must be the keystore's certificate. Tools: ZIPALIGN, APKSIGNER, KEYTOOL, JARSIGNER, ZIP (paths). The key's
alias is masked, and no certificate holder's name is printed. A record beside the signed package (its name with .json
for the extension) holds its name, size and sha256, the certificate's SHA-256 and the package it was signed from:
Unity's build record describes only that one. The job summary has the size and sha256 too.

A package built without Burst (no lib/arm64-v8a/lib_burst_generated.so) is not signed: a signed package is meant for a
store. burst=false then goes to GITHUB_OUTPUT.
"""
import hashlib
import json
import os
import re
import shutil
import sys
import tempfile
import zipfile

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import ci_support  # noqa: E402

SECRETS = ("KEYSTORE_BASE64", "KEYSTORE_PASSWORD", "KEY_ALIAS", "KEY_PASSWORD")
# A jar signature's files, which jarsigner would otherwise keep beside the new one.
SIGNATURE_ENTRY = re.compile(r"^META-INF/(MANIFEST\.MF|[^/]+\.(SF|RSA|DSA|EC))$", re.IGNORECASE)
APK_DIGEST = re.compile(r"certificate SHA-256 digest:\s*([0-9a-fA-F]{64})")
JAR_DIGEST = re.compile(r"SHA256:\s*((?:[0-9A-Fa-f]{2}:){31}[0-9A-Fa-f]{2})")
# The player's jobs as Burst compiled them: under lib/ in an APK, under base/lib/ in an app bundle.
BURST_LIBRARY = re.compile(r"(^|/)lib/arm64-v8a/lib_burst_generated\.so$")
NO_BURST = ("built without Burst: no lib/arm64-v8a/lib_burst_generated.so (Unity's Burst compiler does not support "
            "Android from a Linux editor)")


def has_burst(package):
    """Whether the APK or app bundle PACKAGE carries Burst's library."""
    with zipfile.ZipFile(package) as z:
        return any(BURST_LIBRARY.search(n) for n in z.namelist())


def tool(name):
    return os.environ.get(name.upper()) or name


def colons(digest):
    return ":".join(digest[i:i + 2] for i in range(0, len(digest), 2)).upper()


def normalize(digest):
    return digest.replace(":", "").lower()


def signer_digests(package):
    """The SHA-256 fingerprints of the certificates that signed PACKAGE; empty when it is not signed."""
    if package.endswith(".apk"):
        code, out, _ = ci_support.run([tool("apksigner"), "verify", "--print-certs", package], "reading the APK's signer",
                                      check=False)
        return [normalize(d) for d in APK_DIGEST.findall(out)] if code == 0 else []
    code, out, _ = ci_support.run([tool("keytool"), "-printcert", "-jarfile", package], "reading the bundle's signer",
                                  check=False)
    return [normalize(d) for d in JAR_DIGEST.findall(out)] if code == 0 else []


def keystore_certificate(keystore, alias, env):
    der = ci_support.run([tool("keytool"), "-exportcert", "-keystore", keystore, "-storepass:env", "KS_PASS",
                          "-alias", alias], "reading the key (check the keystore, its password and the alias)",
                         env=env, binary=True)
    return hashlib.sha256(der).hexdigest()


def sign_apk(source, target, keystore, alias, env, work):
    aligned = os.path.join(work, "aligned.apk")
    ci_support.run([tool("zipalign"), "-P", "16", "-f", "4", source, aligned], "aligning the APK")
    ci_support.run([tool("apksigner"), "sign", "--ks", keystore, "--ks-key-alias", alias, "--ks-pass", "env:KS_PASS",
                    "--key-pass", "env:KEY_PASS", "--v4-signing-enabled", "false", "--out", target, aligned],
                   "signing the APK", env=env)


def sign_bundle(source, target, keystore, alias, env):
    shutil.copyfile(source, target)
    with zipfile.ZipFile(target) as z:
        old = [n for n in z.namelist() if SIGNATURE_ENTRY.match(n)]
    if old:
        # zip takes options from the variable ZIP (and ZIPOPT), and here ZIP names the zip to run.
        plain = {k: v for k, v in os.environ.items() if k not in ("ZIP", "ZIPOPT")}
        ci_support.run([tool("zip"), "-q", "-d", target] + old, "removing the debug signature", env=plain)
    ci_support.run([tool("jarsigner"), "-keystore", keystore, "-storepass:env", "KS_PASS", "-keypass:env", "KEY_PASS",
                    target, alias], "signing the app bundle", env=env)
    verified = ci_support.run([tool("jarsigner"), "-verify", target], "verifying the app bundle")
    if "jar verified" not in verified:
        raise ci_support.Failure("jarsigner does not verify the signed app bundle")


def record_path(target):
    return os.path.splitext(target)[0] + ".json"


def describe(path):
    """The name, size and sha256 of the file PATH."""
    digest, size = hashlib.sha256(), 0
    with open(path, "rb") as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            digest.update(block)
            size += len(block)
    return {"artifact": os.path.basename(path), "sizeBytes": size, "sha256": digest.hexdigest()}


def write_record(source, target, certificate):
    unity = describe(source)
    record = dict(describe(target), certificateSha256=certificate,
                  signedFrom={"artifact": unity["artifact"], "sha256": unity["sha256"]})
    with open(record_path(target), "w", encoding="utf-8") as f:
        json.dump(record, f, indent=2)
        f.write("\n")
    return record


def sign(source, target, secrets):
    if not (source.endswith(".apk") or source.endswith(".aab")) or os.path.splitext(source)[1] != os.path.splitext(target)[1]:
        raise ci_support.Failure("expected an .apk or .aab and the same kind to write")
    ci_support.require(secrets)
    ci_support.mask(secrets["KEY_ALIAS"])
    # Refused before the store key is written anywhere.
    if not has_burst(source):
        ci_support.output("burst", "false")
        raise ci_support.Failure("%s is not signed: it was %s" % (os.path.basename(source), NO_BURST))
    work = tempfile.mkdtemp(prefix="sign-", dir=os.environ.get("RUNNER_TEMP"))
    try:
        keystore = os.path.join(work, "keystore")
        ci_support.write_private(keystore, ci_support.decode("KEYSTORE_BASE64", secrets["KEYSTORE_BASE64"]))
        store_env = dict(os.environ, KS_PASS=secrets["KEYSTORE_PASSWORD"])
        key_env = dict(store_env, KEY_PASS=secrets["KEY_PASSWORD"])
        alias = secrets["KEY_ALIAS"]
        expected = keystore_certificate(keystore, alias, store_env)
        if source.endswith(".apk"):
            sign_apk(source, target, keystore, alias, key_env, work)
        else:
            sign_bundle(source, target, keystore, alias, key_env)
        if expected not in signer_digests(target):
            raise ci_support.Failure("the signed package's signer is not the keystore's certificate")
        return write_record(source, target, expected)
    except BaseException:
        # A half-signed package must not pass for a signed one.
        for path in (target, record_path(target)):
            if os.path.isfile(path):
                os.remove(path)
        raise
    finally:
        shutil.rmtree(work, ignore_errors=True)


def main(argv):
    secrets = ci_support.take(SECRETS)
    if len(argv) != 3:
        print("usage: tools/ci/android_sign.py <unity package> <signed package>", file=sys.stderr)
        return 2
    try:
        record = sign(argv[1], argv[2], secrets)
    except (ci_support.Failure, OSError, zipfile.BadZipFile) as e:
        ci_support.error("Signing failed: %s" % e)
        return 1
    ci_support.output("cert_sha256", record["certificateSha256"])
    ci_support.summary("Signed %s (%d bytes, sha256 %s) with the key whose certificate SHA-256 is %s." % (
        record["artifact"], record["sizeBytes"], record["sha256"], colons(record["certificateSha256"])))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))

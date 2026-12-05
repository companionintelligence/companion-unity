"""Stand-ins for the signing and packaging tools, for the tests in this folder. Each is a launcher in a temporary bin
that runs `stubs.py <tool> <args>`. STUB_CONFIG (a JSON file) sets what they report; STUB_LOG records each call and
which secrets it could see in its environment."""
import hashlib
import json
import os
import plistlib
import shutil
import stat
import subprocess
import sys
import zipfile

TOOLS = ("zipalign", "apksigner", "keytool", "jarsigner", "zip", "aapt2", "java", "security", "xcodebuild", "ditto",
         "codesign", "lipo", "openssl", "xcrun", "spctl", "gh")
# Environment variables whose presence a stub records.
WATCHED = ("KEYSTORE_BASE64", "KEYSTORE_PASSWORD", "KEY_ALIAS", "KEY_PASSWORD", "KS_PASS", "KEY_PASS",
           "IOS_DIST_CERT_P12_BASE64", "IOS_DIST_CERT_PASSWORD", "APPLE_TEAM_ID", "IOS_PROVISIONING_PROFILE_BASE64",
           "APPLE_CERTIFICATE", "APPLE_CERTIFICATE_PASSWORD", "APPSTORE_ISSUER_ID", "APPSTORE_KEY_ID",
           "APPSTORE_PRIVATE_KEY")
CERTIFICATE = b"STUB-CERTIFICATE"
DIGEST = hashlib.sha256(CERTIFICATE).hexdigest()
SIGNATURE = "META-INF/STUB.SF"


def install(folder, config, extra=()):
    """Writes launchers for every tool, and the EXTRA ones, into FOLDER and returns the environment that puts them
    first."""
    os.makedirs(folder, exist_ok=True)
    for name in TOOLS + tuple(extra):
        path = os.path.join(folder, name)
        with open(path, "w", encoding="utf-8") as f:
            f.write('#!/bin/sh\nexec "%s" -I -B "%s" %s "$@"\n' % (sys.executable, os.path.abspath(__file__), name))
        os.chmod(path, os.stat(path).st_mode | stat.S_IXUSR)
    config_path = os.path.join(folder, "config.json")
    with open(config_path, "w", encoding="utf-8") as f:
        json.dump(config, f)
    env = {"PATH": folder + os.pathsep + os.environ.get("PATH", ""), "STUB_CONFIG": config_path,
           "STUB_LOG": os.path.join(folder, "calls.jsonl")}
    for name in ("zipalign", "apksigner", "keytool", "jarsigner", "zip", "aapt2", "java"):
        env[name.upper()] = os.path.join(folder, name)
    return env


def calls(env):
    """The recorded calls, oldest first."""
    path = env["STUB_LOG"]
    if not os.path.exists(path):
        return []
    with open(path, encoding="utf-8") as f:
        return [json.loads(line) for line in f]


def signer(package):
    """The digest a stub signature in PACKAGE names; None when it has none."""
    with zipfile.ZipFile(package) as z:
        return z.read(SIGNATURE).decode() if SIGNATURE in z.namelist() else None


def add_entry(package, name, data):
    with zipfile.ZipFile(package, "a") as z:
        z.writestr(name, data)


def after(args, flag):
    return args[args.index(flag) + 1]


def fail(code, message):
    print(message, file=sys.stderr)
    sys.exit(code)


def need(name, value):
    if os.environ.get(name) != value:
        fail(1, "keytool error: password was incorrect")


def zip_folder(source, target, parent):
    root = os.path.dirname(source) if parent else source
    with zipfile.ZipFile(target, "w") as z:
        for base, _, files in os.walk(source):
            for name in files:
                path = os.path.join(base, name)
                z.write(path, os.path.relpath(path, root))


def tool_zipalign(args, config):
    if "-c" in args:
        if config.get("misaligned"):
            print("      4096 lib/arm64-v8a/libil2cpp.so (BAD - 4096)")
            sys.exit(1)
        print("Verification successful")
    else:
        shutil.copyfile(args[-2], args[-1])


def tool_apksigner(args, config):
    if args[0] == "sign":
        need("KS_PASS", config.get("store_password", "store-pass"))
        need("KEY_PASS", config.get("key_password", "key-pass"))
        shutil.copyfile(args[-1], after(args, "--out"))
        add_entry(after(args, "--out"), SIGNATURE, config.get("signed_with", DIGEST))
        return
    digest = signer(args[-1])
    if digest is None:
        fail(1, "DOES NOT VERIFY")
    print("Verifies")
    print("Verified using v2 scheme (APK Signature Scheme v2): %s" % ("false" if config.get("v1_only") else "true"))
    print("Number of signers: 1")
    print("Signer #1 certificate DN: %s" % config.get("dn", "CN=Jane Holder, O=Example"))
    print("Signer #1 certificate SHA-256 digest: %s" % digest)


def tool_keytool(args, config):
    if "-exportcert" in args:
        need("KS_PASS", config.get("store_password", "store-pass"))
        sys.stdout.buffer.write(CERTIFICATE)
        return
    digest = signer(args[-1])
    if digest is None:
        print("Not a signed jar file")
        return
    print("Signer #1:\n\nOwner: %s\nIssuer: %s\nCertificate fingerprints:" % ((config.get("dn", "CN=Jane Holder"),) * 2))
    print("\t SHA256: " + ":".join(digest[i:i + 2] for i in range(0, 64, 2)).upper())


def tool_jarsigner(args, config):
    if "-verify" in args:
        print("jar verified." if signer(args[-1]) else "no manifest.")
        return
    need("KS_PASS", config.get("store_password", "store-pass"))
    need("KEY_PASS", config.get("key_password", "key-pass"))
    add_entry(args[-2], SIGNATURE, config.get("signed_with", DIGEST))


def tool_zip(args, config):
    target, drop = args[2], set(args[3:])
    with zipfile.ZipFile(target) as z:
        kept = [(i, z.read(i)) for i in z.infolist() if i.filename not in drop]
    with zipfile.ZipFile(target, "w") as z:
        for info, data in kept:
            z.writestr(info, data)


def tool_aapt2(args, config):
    print(config["badging"])


def tool_java(args, config):
    if "config" in args:
        print(json.dumps(config["bundle_config"]))
    else:
        print(config["bundle_manifest"])


def tool_security(args, config):
    command = args[0]
    if command == "create-keychain":
        open(args[-1], "w").close()
    elif command == "delete-keychain":
        os.remove(args[-1])
    elif command == "list-keychains" and "-s" not in args:
        print('    "/Users/runner/Library/Keychains/login.keychain-db"')
    elif command == "import":
        if after(args, "-P") != config.get("p12_password", "p12-pass"):
            fail(1, "security: SecKeychainItemImport: MAC verification failed during PKCS12 import (wrong password?)")
    elif command == "find-identity":
        names = config.get("identities", [])
        for index, (sha1, name) in enumerate(names):
            print('  %d) %s "%s"' % (index + 1, sha1, name))
        print("     %d valid identities found" % len(names))
    elif command == "cms":
        with open(config["profile"], "rb") as f:
            sys.stdout.buffer.write(f.read())
    elif command == "find-certificate":
        print("-----BEGIN CERTIFICATE-----\nc3R1Yg==\n-----END CERTIFICATE-----")


def tool_xcodebuild(args, config):
    if args == ["-version"]:
        print("Xcode 26.6\nBuild version 17F113")
        return
    if "-exportArchive" in args:
        if config.get("export_fails"):
            fail(70, "error: exportArchive: No signing certificate \"Apple Distribution: Jane Holder (ABCDE12345)\" found")
        archive, folder = after(args, "-archivePath"), after(args, "-exportPath")
        os.makedirs(folder)
        staging = os.path.join(folder, "staging", "Payload")
        shutil.copytree(os.path.join(archive, "Products", "Applications"), staging)
        zip_folder(staging, os.path.join(folder, "Unity-iPhone.ipa"), parent=True)
        shutil.rmtree(os.path.join(folder, "staging"))
        return
    if config.get("archive_fails"):
        print("error: Provisioning profile \"Jane Holder Profile\" doesn't include signing certificate")
        print("error: Signing certificate is invalid. Apple Distribution: Jane Holder (ABCDE12345)")
        sys.exit(65)
    app = os.path.join(after(args, "-archivePath"), "Products", "Applications", "companion.app")
    os.makedirs(os.path.join(app, "Frameworks", "UnityFramework.framework"))
    open(os.path.join(app, "Frameworks", "UnityFramework.framework", "PrivacyInfo.xcprivacy"), "w").close()
    with open(os.path.join(app, "Info.plist"), "wb") as f:
        plistlib.dump(config["info"], f)


def tool_ditto(args, config):
    if args[:2] == ["-x", "-k"]:
        with zipfile.ZipFile(args[2]) as z:
            z.extractall(args[3])
    elif args[:2] == ["-c", "-k"]:
        zip_folder(os.path.abspath(args[-2]), os.path.abspath(args[-1]), parent="--keepParent" in args)
    else:
        shutil.copytree(args[0], args[1])


def tool_codesign(args, config):
    if "--entitlements" in args:
        shutil.copyfile(after(args, "--entitlements"),
                        os.path.join(os.path.dirname(os.environ["STUB_CONFIG"]), "entitlements.plist"))


def tool_lipo(args, config):
    print(config.get("archs", "arm64"))


def tool_openssl(args, config):
    print(config.get("issuer", "issuer=CN=Developer ID Certification Authority, OU=G2, O=Apple Inc., C=US"))


def tool_xcrun(args, config):
    if args[:2] == ["notarytool", "submit"]:
        if not os.path.isfile(after(args, "--key")):
            fail(1, "no key")
        print(json.dumps({"id": "00000000-0000-0000-0000-000000000000", "status": config.get("notary", "Accepted")}))
    elif args[:2] == ["notarytool", "log"]:
        print(json.dumps({"issues": [{"severity": "error", "path": "companion.app/Contents/MacOS/Companion",
                                      "message": "The signature does not include a secure timestamp."}]}))


def tool_spctl(args, config):
    print("companion.app: accepted\nsource=Notarized Developer ID\n"
          "origin=Developer ID Application: Jane Holder (ABCDE12345)", file=sys.stderr)


def tool_gh(args, config):
    """The two API calls the workflows make: list the run's artifacts, a page at a time and filtered by the real jq, and
    delete one."""
    artifacts = config["artifacts"]
    if "--method" in args:
        number = int(args[-1].rsplit("/", 1)[1])
        if artifacts[number - 1]["name"] in config.get("undeletable", []):
            fail(1, "gh: Resource not accessible by integration (HTTP 403)")
        return
    if config.get("list_fails"):
        fail(1, "gh: Server Error (HTTP 502)")
    size = config.get("page_size", 100)
    pages = [artifacts[start:start + size] for start in range(0, len(artifacts), size)] or [[]]
    for page in pages if "--paginate" in args else pages[:1]:
        body = json.dumps({"total_count": len(artifacts), "artifacts": page}).encode()
        result = subprocess.run([config["jq"], "-r", after(args, "--jq")], input=body, stdout=subprocess.PIPE, check=True)
        sys.stdout.buffer.write(result.stdout)
        sys.stdout.flush()


def tool_python3(args, config):
    """For a workflow step run by itself: the call is all that matters."""


def tool_rm(args, config):
    """As tool_python3."""


def main(argv):
    name, args = argv[1], argv[2:]
    with open(os.environ["STUB_CONFIG"], encoding="utf-8") as f:
        config = json.load(f)
    with open(os.environ["STUB_LOG"], "a", encoding="utf-8") as f:
        f.write(json.dumps({"tool": name, "args": args, "env": [n for n in WATCHED if n in os.environ]}) + "\n")
    globals()["tool_" + name](args, config)


if __name__ == "__main__":
    main(sys.argv)

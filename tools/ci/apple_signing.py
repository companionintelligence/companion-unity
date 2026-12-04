"""What the iOS and macOS steps share: a throwaway keychain holding one signing certificate (macOS's `security`) and
reading Mach-O files. Identity names, which carry the certificate holder, are masked before anything else can print
them."""
import os
import re
import secrets

import ci_support

IDENTITY = re.compile(r'^\s*[0-9]+\)\s+([0-9A-F]{40})\s+"(.+)"', re.MULTILINE)
TEAM_SUFFIX = re.compile(r"^[^:]+:\s*(.*?)\s*\(([A-Z0-9]{10})\)$")
# 64- and 32-bit little-endian Mach-O, and universal binaries.
THIN = (b"\xcf\xfa\xed\xfe", b"\xce\xfa\xed\xfe")
UNIVERSAL = (b"\xca\xfe\xba\xbe", b"\xca\xfe\xba\xbf")


def head(path):
    with open(path, "rb") as f:
        return f.read(16)


def is_universal(data):
    # A Java class file has the same magic, followed by what reads as a large number of architectures.
    return data[:4] in UNIVERSAL and 0 < int.from_bytes(data[4:8], "big") < 20


def is_macho(data):
    return data[:4] in THIN or is_universal(data)


def security(*args, check=True):
    return ci_support.run(["security"] + list(args), "security " + args[0], check=check)


def mask_identity(name):
    ci_support.mask(name)
    match = TEAM_SUFFIX.match(name)
    if match:
        ci_support.mask(match.group(1))
        ci_support.mask(match.group(2))


class Keychain:
    """Created in WORK, put first in the user's search list, and deleted again on leaving."""

    def __init__(self, work):
        self.work = work
        self.path = os.path.join(work, "signing.keychain-db")
        self.password = secrets.token_hex(24)
        self.saved = None

    def __enter__(self):
        ci_support.mask(self.password)
        security("create-keychain", "-p", self.password, self.path)
        try:
            security("set-keychain-settings", "-lut", "21600", self.path)
            security("unlock-keychain", "-p", self.password, self.path)
            self.saved = re.findall(r'"([^"]+)"', security("list-keychains", "-d", "user"))
            security("list-keychains", "-d", "user", "-s", self.path, *self.saved)
        except BaseException:
            self.__exit__()
            raise
        return self

    def __exit__(self, *unused):
        if self.saved is not None:
            security("list-keychains", "-d", "user", "-s", *self.saved, check=False)
        security("delete-keychain", self.path, check=False)

    def import_p12(self, data, passphrase):
        p12 = os.path.join(self.work, "certificate.p12")
        ci_support.write_private(p12, data)
        try:
            security("import", p12, "-k", self.path, "-P", passphrase, "-f", "pkcs12",
                     "-T", "/usr/bin/codesign", "-T", "/usr/bin/security")
        finally:
            os.remove(p12)
        security("set-key-partition-list", "-S", "apple-tool:,apple:,codesign:", "-s", "-k", self.password, self.path)

    def identities(self):
        """(SHA-1, name) of each usable code-signing identity, the names masked."""
        found = IDENTITY.findall(security("find-identity", "-v", "-p", "codesigning", self.path))
        for _, name in found:
            mask_identity(name)
        return found

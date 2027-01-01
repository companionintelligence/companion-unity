"""Host-only checks for the Android fast path, independent of a real model or debug key."""
import hashlib
from pathlib import Path
import struct
import tempfile
import unittest
from unittest.mock import patch
import zipfile

from align_debug_apk import debug_signer, payloads
from check_apk import check_compiled_guide, mapped_model_offset
from stage import SHA


class PocketAlignmentTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.apk = Path(tmp.name) / "fixture.apk"

    def package(self, target, content=b"GGUF", extra=b""):
        with zipfile.ZipFile(target, "w") as z:
            model = zipfile.ZipInfo("assets/Pocket/model.gguf")
            model.extra = extra
            z.writestr(model, content)
        return model

    def test_accepts_aligned_payload_not_header(self):
        # The ZIP local header starts at 0. Only the model bytes must be aligned.
        field = struct.pack("<HH", 0xcafe, 6) + b"x" * 6
        model = self.package(self.apk, extra=field)
        self.assertEqual(mapped_model_offset(self.apk, model, True), 64)

    def test_unaligned_model_keeps_buffered_fallback(self):
        model = self.package(self.apk)
        self.assertEqual(mapped_model_offset(self.apk, model), 54)
        with self.assertRaisesRegex(ValueError, "buffered loading"):
            mapped_model_offset(self.apk, model, True)

    def test_bad_local_header_rejected(self):
        model = self.package(self.apk)
        self.apk.write_bytes(b"GGUF")
        with self.assertRaisesRegex(ValueError, "local header"):
            mapped_model_offset(self.apk, model)

    def test_malformed_model_rejected(self):
        model = self.package(self.apk, b"oops")
        with self.assertRaisesRegex(ValueError, "Model header"):
            mapped_model_offset(self.apk, model)

    def test_content_verified_independent_of_alignment(self):
        other = self.apk.with_name("other.apk")
        self.package(self.apk)
        self.package(other, extra=struct.pack("<HH", 0xcafe, 0))
        self.assertEqual(payloads(self.apk), payloads(other))
        self.package(other, b"GGUFx")
        self.assertNotEqual(payloads(self.apk), payloads(other))

    def test_signed_assets_must_match_compilation(self):
        with zipfile.ZipFile(self.apk, "w") as package:
            package.writestr("assets/Pocket/launch.txt", b"test launch")
            package.writestr("lib/arm64-v8a/libpocket_native.so", b"test library")
        record = dict(launch_sha256=hashlib.sha256(b"test launch").hexdigest(),
                      binary_sha256=hashlib.sha256(b"test library").hexdigest(), model_sha256=SHA)
        with zipfile.ZipFile(self.apk) as package:
            check_compiled_guide(package, record)
            for key in record:
                with self.subTest(key=key), self.assertRaises(ValueError):
                    check_compiled_guide(package, {**record, key: "changed"})

    @patch("align_debug_apk.subprocess.check_output")
    def test_non_debug_and_multiple_signers_rejected(self, call):
        digest = hashlib.sha256(b"fixture").hexdigest()
        text = f"Signer #1 certificate DN: CN=Android Debug, O=Android, C=US\nSigner #1 certificate SHA-256 digest: {digest}\n"
        call.return_value = text
        self.assertEqual(debug_signer("apksigner", self.apk), digest)
        for value in (text.replace("Android Debug", "Release"), text + text.replace("#1", "#2")):
            call.return_value = value
            with self.assertRaisesRegex(ValueError, "debug signer"):
                debug_signer("apksigner", self.apk)


if __name__ == "__main__":
    unittest.main()

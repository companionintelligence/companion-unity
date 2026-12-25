import unittest

from check_compass_pico import PACKAGE, check_apk, check_record


class CompassPicoStoreTests(unittest.TestCase):
    def setUp(self):
        self.badging = f"package: name='{PACKAGE}'\nnative-code: 'arm64-v8a'"
        self.manifest = '"android.intent.category.LAUNCHER" "pvr.app.type" "pvr.sdk.version"'
        self.digest = 'ab' * 32
        self.signer = 'Signer #1 certificate SHA-256 digest: ' + self.digest

    def test_local_build_cannot_be_used_for_store(self):
        with self.assertRaisesRegex(ValueError, 'COMPANION_PICO_ROUTE'):
            check_record({'route': 'KhronosOpenXR'})

    def test_store_build_requires_sdk_in_actual_apk(self):
        with self.assertRaisesRegex(ValueError, 'SDK version'):
            check_apk(self.badging, self.manifest.replace('pvr.sdk.version', ''), self.signer, self.digest)
        check_apk(self.badging, self.manifest, self.signer, self.digest)

    def test_wrong_app_or_signer_cannot_pass(self):
        with self.assertRaisesRegex(ValueError, 'application ID'):
            check_apk(self.badging.replace(PACKAGE, 'other.app'), self.manifest, self.signer, self.digest)
        with self.assertRaisesRegex(ValueError, 'publisher'):
            check_apk(self.badging, self.manifest, self.signer, 'cd' * 32)

    def test_debug_and_unneeded_permissions_fail(self):
        with self.assertRaisesRegex(ValueError, 'Debuggable'):
            check_apk(self.badging + '\napplication-debuggable', self.manifest, self.signer, self.digest)
        for permission in ['WRITE_SETTINGS', 'RECORD_AUDIO']:
            with self.assertRaisesRegex(ValueError, 'permissions'):
                check_apk(self.badging, self.manifest + ' android.permission.' + permission, self.signer, self.digest)


if __name__ == '__main__':
    unittest.main()

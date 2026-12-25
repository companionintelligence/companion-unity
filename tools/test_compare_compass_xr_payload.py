import unittest

from compare_compass_xr_payload import check, GAME, payload_path, PROFILES, REQUIRED


class CompassXrPayloadTests(unittest.TestCase):
    def test_profile_mapping_is_scoped_to_bundle(self):
        for suffix in ['prof', 'profm']:
            name = PROFILES + 'baseline.' + suffix
            self.assertEqual(payload_path(name, True), 'assets/dexopt/baseline.' + suffix)
            self.assertIsNone(payload_path(name, False))
        self.assertIsNone(payload_path(PROFILES + 'baseline.other', True))
        self.assertEqual(payload_path('base/' + GAME, True), GAME)
        self.assertIsNone(payload_path('base/manifest/AndroidManifest.xml', True))

    def test_empty_or_non_unity_reference_never_passes(self):
        for reference in [{}, dict.fromkeys(REQUIRED, b'a')]:
            with self.assertRaisesRegex(ValueError, 'reference APK'):
                check(reference, reference)

    def test_payload_must_match_in_both_directions(self):
        ref = dict.fromkeys(REQUIRED | {'assets/bin/Data/boot.config'}, b'a')
        check(ref, ref.copy())
        for actual in [{**ref, GAME: b'b'}, {**ref, 'assets/extra': b'x'}, {}]:
            with self.assertRaisesRegex(ValueError, 'payload entries'):
                check(ref, actual)


if __name__ == '__main__':
    unittest.main()

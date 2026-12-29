import unittest

from check_compass_xr_journey import check

FOCUS = 'I/Unity (9): [xr-input] state: focused=yes'
PINS = 'I/Unity (9): [Compass] Places refreshed: OSM 12, 12 labels.'
PACK = 'E/Unity (9): java.lang.ClassNotFoundException: Didn\'t find class "com.google.android.play.core.assetpacks.AssetPackManager" on path: ...'
PROBE = 'E/Unity (9): xrGetInstanceProcAddr(xrSetHandTrackingFrequencyHintMETA) failed with error code XR_ERROR_FUNCTION_UNSUPPORTED.'
WALK = ['I/Unity (9): [Discovery25] ' + s for s in (
    'begin', 'ok selection', 'ok consent', 'ok retry', 'ok start', 'ok left', 'ok right',
    'ok off path', 'ok rejoin', 'ok arrival', 'ok finish', 'DONE walking')]
PLACES = ['I/Unity (9): [Discovery25] ' + s for s in (
    'begin', 'ok single restroom charge', 'ok level and charge', 'ok four water results',
    'ok one more water result', 'ok nearest fountain details', 'ok bearing guide follows selection', 'DONE services')]


class JourneyTests(unittest.TestCase):
    def test_exact_standalone_diagnostics_remain_visible(self):
        lines = [PACK, PROBE, 'I/Unity (9): [Info   ] Color Submission Modes: kRenderTextureFormatGroup8888', FOCUS, PINS]
        error, notes = check(lines, 'regular', standalone=True)
        self.assertIsNone(error)
        self.assertEqual(len(notes), 2)
        for probe in (PACK, PROBE):
            self.assertIsNotNone(check([probe, FOCUS, PINS], 'regular')[0])

    def test_near_matches_and_failures_cannot_pass(self):
        for failure in (PACK.replace('AssetPackManager', 'OtherClass'), PROBE.replace('HintMETA', 'Hint'),
                        PROBE + ' XR_ERROR_LAYER_INVALID', 'FATAL EXCEPTION', 'Fatal signal 11',
                        'RenderTexture.Create failed', 'NullReferenceException: example',
                        'xrEndFrame: Layer type is unsupported'):
            with self.subTest(failure=failure):
                self.assertIsNotNone(check([FOCUS, PINS, failure], 'regular', standalone=True)[0])

    def test_require_same_process_focus_and_populated_release(self):
        for lines in ([PINS], [FOCUS], [FOCUS, PINS.split(': ', 1)[1]], [FOCUS, PINS.replace('12 labels', '0 labels')],
                      [FOCUS, PINS.replace('(9)', '(90)')], [FOCUS, PINS, *WALK]):
            self.assertIsNotNone(check(lines, 'regular')[0])
        self.assertIsNone(check([FOCUS, PINS], 'regular')[0])

    def test_both_journeys_require_ordered_steps_and_finish(self):
        for name, steps in [('walking', WALK), ('services', PLACES)]:
            self.assertIsNone(check([FOCUS, *steps], name)[0])
            for index in range(len(steps)):
                self.assertIsNotNone(check([FOCUS, *steps[:index], *steps[index+1:]], name)[0])
            for bad in (steps + steps, [steps[0], *reversed(steps[1:-1]), steps[-1]],
                        [*steps, 'I/Unity (9): [Discovery25] FAIL late'],
                        [steps[0].replace('25', '24'), *steps[1:]]):
                self.assertIsNotNone(check([FOCUS, *bad], name)[0])

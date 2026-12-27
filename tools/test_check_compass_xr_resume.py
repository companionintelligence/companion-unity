import unittest

from check_compass_xr_resume import check


LOST = 'I/OpenXR_SessionImpl: PostSessionStateChange:[pid: 1] XR_SESSION_STATE_FOCUSED -> XR_SESSION_STATE_VISIBLE'
BACK = 'I/OpenXR_SessionImpl: PostSessionStateChange:[pid: 1] XR_SESSION_STATE_VISIBLE -> XR_SESSION_STATE_FOCUSED'
ERROR = 'E/Unity: [OpenXR Meta] xrEndFrame failed with error code XR_ERROR_LAYER_INVALID'


class ResumeTests(unittest.TestCase):
    def test_full_cycle(self):
        self.assertIsNone(check([LOST, BACK, LOST, BACK]))

    def test_focus_does_not_hide_a_bad_frame(self):
        for lines in ([LOST, ERROR, BACK, '[xr-input] state: focused=yes'], [LOST, BACK, ERROR]):
            self.assertIn('XR_ERROR_LAYER_INVALID', check(lines))

    def test_incomplete_window(self):
        for lines in ([], [BACK], [BACK, LOST], [LOST, BACK, LOST]):
            self.assertIn('Missing', check(lines))

    def test_history_and_input_do_not_prove_resume(self):
        history = 'XrEventDataSessionStateChanged: XR_SESSION_STATE_VISIBLE->XR_SESSION_STATE_FOCUSED'
        self.assertIn('Missing', check([LOST, history, '[xr-input] state: focused=yes']))

    def test_crash_after_return(self):
        self.assertIn('failed', check([LOST, BACK, 'FATAL EXCEPTION: main']))


if __name__ == '__main__':
    unittest.main()

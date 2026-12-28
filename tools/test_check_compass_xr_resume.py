import unittest

from check_compass_xr_resume import check


LOST = 'I/OpenXR_SessionImpl: PostSessionStateChange:[pid: 1] XR_SESSION_STATE_FOCUSED -> XR_SESSION_STATE_VISIBLE'
BACK = 'I/OpenXR_SessionImpl: PostSessionStateChange:[pid: 1] XR_SESSION_STATE_VISIBLE -> XR_SESSION_STATE_FOCUSED'
ERROR = 'E/Unity: [OpenXR Meta] xrEndFrame failed with error code XR_ERROR_LAYER_INVALID'


IDLE = LOST.replace('FOCUSED', 'STOPPING').replace('VISIBLE', 'IDLE')
READY = IDLE.replace('IDLE', 'READY').replace('STOPPING', 'IDLE')
LAYER = 'I/OpenXR_Passthrough: xrCreatePassthroughLayerFB: Created Insight MR layer'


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

    def test_sleep_requires_a_new_layer_and_a_full_session_cycle(self):
        cycle = [LOST, IDLE, READY, LAYER, BACK]
        self.assertIsNone(check(cycle * 2, sleep_cycles=2))
        for partial in ([LOST, BACK], [LOST, IDLE, READY, BACK], [LAYER, LOST, IDLE, READY, BACK]):
            self.assertIn('Only 1 of 2', check(cycle + partial, sleep_cycles=2))

    def test_dequeue_must_belong_to_this_stop(self):
        removed = 'I/Unity: [CompassResume] Dequeued passthrough order -1'
        cycle = [LOST, removed, IDLE, READY, LAYER, BACK]
        self.assertIsNone(check(cycle * 2, sleep_cycles=2, require_dequeue=True))
        for late in ([removed, LOST, IDLE, READY], [LOST, IDLE, READY, removed], [LOST, IDLE, READY]):
            with self.subTest(late=late):
                result = check(cycle + late + [LAYER, BACK], sleep_cycles=2, require_dequeue=True)
                self.assertIn('Missing passthrough dequeue', result)

    def test_clean_second_wake_does_not_erase_first_rejection(self):
        cycle = [LOST, IDLE, READY, LAYER, BACK]
        failed = [LOST, IDLE, READY, LAYER, ERROR, BACK]
        self.assertIn('XR_ERROR_LAYER_INVALID', check(failed + cycle, sleep_cycles=2))

    def test_startup_restart_before_first_passthrough_does_not_count_as_sleep(self):
        # Quest may briefly pause the Activity before the camera subsystem starts.
        startup = [LOST, IDLE, READY, BACK, LAYER]
        cycle = [LOST, '[CompassResume] Dequeued passthrough order -1', IDLE, READY, LAYER, BACK]
        self.assertIsNone(check(startup + cycle * 2, sleep_cycles=2, require_dequeue=True))
        self.assertIn('Only 1 of 2', check(startup + cycle, sleep_cycles=2, require_dequeue=True))
        self.assertIn('XR_ERROR_LAYER_INVALID', check([ERROR] + startup + cycle * 2, 2, True))

    def test_missing_first_dequeue_still_fails(self):
        destroyed = 'I/OpenXR_Passthrough: xrDestroyPassthroughLayerFB: Destroyed Insight MR layer'
        for first in ([LOST, IDLE, READY, LAYER, BACK], [LAYER, LOST, IDLE, READY, BACK],
                      [LOST, destroyed, IDLE, READY, BACK]):
            with self.subTest(first=first):
                self.assertIn('Missing passthrough dequeue', check(first, sleep_cycles=1, require_dequeue=True))

    def test_runtime_rejection_before_focus(self):
        failure = 'W/RuntimeTelemetryThread: [OpenXR] xrEndFrame: Layer type is unsupported; -1154001440'
        self.assertIn('XR_ERROR_LAYER_INVALID', check([LOST, IDLE, READY, LAYER, failure, BACK]))

    def test_relaunch_cannot_count_as_resume(self):
        self.assertIn('Process changed', check([LOST, BACK.replace('pid: 1', 'pid: 2')]))

    def test_crash_after_return(self):
        self.assertIn('failed', check([LOST, BACK, 'FATAL EXCEPTION: main']))


if __name__ == '__main__':
    unittest.main()

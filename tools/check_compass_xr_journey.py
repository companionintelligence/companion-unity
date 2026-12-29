"""Verify one Compass logcat -v time PID window. Never echo private device logs."""
import argparse
import re
import sys


STEPS = {
    'services': ('single restroom charge', 'level and charge', 'four water results',
                 'one more water result', 'nearest fountain details', 'bearing guide follows selection'),
    'walking': ('selection', 'consent', 'retry', 'start', 'left', 'right',
                'off path', 'rejoin', 'arrival', 'finish'),
}
PID = re.compile(r'\b[A-Z]/[^()]+\(\s*(\d+)\):')
APP_FOCUS = re.compile(r'\[xr-input\] state: focused=(yes|no)\b')
TRANSITION = re.compile(
    r'PostSessionStateChange:\s*\[pid:\s*(\d+)\]\s*'
    r'XR_SESSION_STATE_\w+\s*->\s*XR_SESSION_STATE_(\w+)'
)
REFRESH = re.compile(r'\[Compass\] Places refreshed:.*\b[1-9]\d* labels?\b')
PROBE = 'xrGetInstanceProcAddr(xrSetHandTrackingFrequencyHintMETA) failed with error code XR_ERROR_FUNCTION_UNSUPPORTED'
PACK = 'java.lang.ClassNotFoundException: Didn\'t find class "com.google.android.play.core.assetpacks.AssetPackManager" on path:'
MARK = re.compile(r'\[Discovery(\d+)\] (.*)$')


def check(lines, journey, standalone=False):
    """Standalone exceptions apply only to base APKs verified to contain all assets."""
    seen = set()
    notes = set()
    app_focus = xr_focus = None
    observed_focus = refreshed = False
    markers = []
    build = None
    for line in lines:
        pid = PID.search(line)
        if pid:
            seen.add(pid[1])
        if 'FATAL EXCEPTION' in line or 'Fatal signal' in line or 'AndroidRuntime: FATAL' in line:
            return 'Process failed', notes
        if standalone and PACK in line:
            notes.add('Play asset pack manager unavailable')
            line = line.replace(PACK, '')
        if standalone and PROBE in line:
            notes.add('Optional hand tracking frequency hint unavailable')
            line = line.replace(PROBE, '')
        if 'XR_ERROR_' in line or 'Exception:' in line or 'xrEndFrame: Layer type is unsupported' in line:
            return 'Runtime error', notes
        if 'RenderTexture' in line and not re.search(r'\[Info\s*\]\s*(?:Color Submission Modes: )?kRenderTextureFormatGroup8888\s*$', line):
            return 'Unexpected render texture diagnostic', notes
        # Ignore continuation lines as evidence. They can identify failures,
        # but cannot establish process identity or positive checkpoints.
        if not pid:
            continue
        app = APP_FOCUS.search(line)
        if app:
            app_focus = app[1] == 'yes'
        transition = TRANSITION.search(line)
        if transition:
            if pid[1] != transition[1]:
                return 'OpenXR process mismatch', notes
            xr_focus = transition[2] == 'FOCUSED'
        # Either stream can be absent. A reported loss requires recovery
        # from that same stream before we count any more checkpoints.
        focused = (app_focus is True or xr_focus is True) and False not in (app_focus, xr_focus)
        observed_focus |= focused
        if focused and REFRESH.search(line):
            refreshed = True
        marker = MARK.search(line.rstrip())
        if marker:
            if build and marker[1] != build:
                return 'Mixed QA builds', notes
            build = marker[1]
            if marker[2].startswith('FAIL'):
                return 'Failed QA step', notes
            if not focused:
                return 'QA step outside focus', notes
            markers.append(marker[2])
    if len(seen) != 1:
        return 'Expected exactly one process', notes
    if not observed_focus:
        return 'No OpenXR focus observed', notes
    if journey == 'regular':
        if markers:
            return 'Unexpected test harness in release', notes
        if not refreshed:
            return 'No populated refresh observed', notes
    else:
        if not markers or markers[0] != 'begin' or markers[-1] != 'DONE ' + journey:
            return 'Incomplete journey', notes
        if markers.count('begin') != 1 or sum(s.startswith('DONE') for s in markers) != 1:
            return 'Multiple journeys in one window', notes
        actions = [m for m in markers if m.startswith('ok ')]
        if actions != ['ok ' + step for step in STEPS[journey]]:
            return 'Missing, duplicate or out-of-order step', notes
    return None, notes


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('journey', choices=['regular', *STEPS])
    parser.add_argument('--standalone', action='store_true',
                        help='Only for standalone headsets without Play asset delivery')
    args = parser.parse_args()
    error, notes = check(sys.stdin, args.journey, args.standalone)
    for note in sorted(notes):
        print('Observation:', note)
    if error:
        sys.exit(error)
    print('Observed OpenXR focus and', 'a populated feed' if args.journey == 'regular' else args.journey + ' completion')

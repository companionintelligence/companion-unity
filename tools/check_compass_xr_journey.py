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
FOCUS = re.compile(r'\[xr-input\] state: focused=yes\b|->\s*XR_SESSION_STATE_FOCUSED\b')
REFRESH = re.compile(r'\[Compass\] Places refreshed:.*\b[1-9]\d* labels?\b')
PROBE = 'xrGetInstanceProcAddr(xrSetHandTrackingFrequencyHintMETA) failed with error code XR_ERROR_FUNCTION_UNSUPPORTED'
PACK = 'java.lang.ClassNotFoundException: Didn\'t find class "com.google.android.play.core.assetpacks.AssetPackManager" on path:'
MARK = re.compile(r'\[Discovery(\d+)\] (.*)$')


def check(lines, journey, standalone=False):
    """Standalone exceptions apply only to base APKs verified to contain all assets."""
    seen = set()
    notes = set()
    focused = refreshed = False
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
        focused |= bool(FOCUS.search(line))
        refreshed |= bool(REFRESH.search(line))
        marker = MARK.search(line.rstrip())
        if marker:
            if build and marker[1] != build:
                return 'Mixed QA builds', notes
            build = marker[1]
            if marker[2].startswith('FAIL'):
                return 'Failed QA step', notes
            markers.append(marker[2])
    if len(seen) != 1:
        return 'Expected exactly one process', notes
    if not focused:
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
        progress = iter(markers)
        for step in STEPS[journey]:
            if 'ok ' + step not in progress:
                return 'Missing or out-of-order step: ' + step, notes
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

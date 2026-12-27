"""Check a single Compass PID's logcat window spanning focus loss and return."""

import re
import sys


def check(lines):
    lost = returned = False
    for line in lines:
        if 'XR_ERROR_LAYER_INVALID' in line:
            return 'OpenXR reported XR_ERROR_LAYER_INVALID'
        if 'FATAL EXCEPTION' in line or 'Fatal signal' in line:
            return 'Compass process failed'
        # Unity reprints session history in its diagnostic report. Only use
        # runtime events for the transition, even if that report says focused.
        if 'PostSessionStateChange:' not in line:
            continue
        if re.search(r'XR_SESSION_STATE_FOCUSED\s*->\s*XR_SESSION_STATE_VISIBLE\b', line):
            lost, returned = True, False
        elif lost and re.search(r'XR_SESSION_STATE_VISIBLE\s*->\s*XR_SESSION_STATE_FOCUSED\b', line):
            returned = True
    if not lost:
        return 'Missing runtime focus loss'
    if not returned:
        return 'Missing runtime focus return'
    return None


if __name__ == '__main__':
    error = check(sys.stdin)
    if error:
        sys.exit(error)
    print('Observed OpenXR focus loss and return without a reported invalid layer or crash.')

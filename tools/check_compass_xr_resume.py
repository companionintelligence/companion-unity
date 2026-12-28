"""Check a single Compass PID's logcat window spanning focus loss and return."""

import argparse
import re
import sys


TRANSITION = re.compile(
    r'PostSessionStateChange:\s*\[pid:\s*(\d+)\]\s*'
    r'XR_SESSION_STATE_(\w+)\s*->\s*XR_SESSION_STATE_(\w+)'
)


def check(lines, sleep_cycles=0, require_dequeue=False):
    dequeued = False
    seen_passthrough = False
    lost = False
    returns = sleeps = 0
    pid = None
    phase = None
    for line in lines:
        if 'XR_ERROR_LAYER_INVALID' in line or 'xrEndFrame: Layer type is unsupported' in line:
            return 'OpenXR reported XR_ERROR_LAYER_INVALID'
        if 'FATAL EXCEPTION' in line or 'Fatal signal' in line:
            return 'Compass process failed'
        # A headset menu can interrupt focus without ending the session.
        # For a sleep test also require a rebuilt passthrough layer after idle.
        if lost and phase in (None, 'idle') and '[CompassResume] Dequeued passthrough order ' in line:
            dequeued = True
        if 'xrCreatePassthroughLayerFB: Created' in line:
            seen_passthrough = True
            if phase == 'ready':
                phase = 'passthrough'
        elif 'xrDestroyPassthroughLayerFB: Destroyed' in line:
            seen_passthrough = True
        event = TRANSITION.search(line)
        if not event:
            continue
        current, before, after = event.groups()
        if pid is not None and pid != current:
            return 'Process changed during capture'
        pid = current
        if (before, after) == ('FOCUSED', 'VISIBLE'):
            lost, phase, dequeued = True, None, False
        elif lost and (before, after) == ('STOPPING', 'IDLE'):
            phase = 'idle'
        elif phase == 'idle' and (before, after) == ('IDLE', 'READY'):
            phase = 'ready'
        elif lost and (before, after) == ('VISIBLE', 'FOCUSED'):
            # A startup session can restart before a passthrough layer exists.
            # Check at focus return so a newly created layer also requires a
            # dequeue from before READY, even if logging began mid-session.
            if require_dequeue and phase in ('ready', 'passthrough') and seen_passthrough and not dequeued:
                return 'Missing passthrough dequeue before session restart'
            returns += 1
            if phase == 'passthrough':
                sleeps += 1
            lost, phase = False, None
    if not lost and not returns:
        return 'Missing runtime focus loss'
    if lost:
        return 'Missing runtime focus return'
    if sleeps < sleep_cycles:
        return f'Only {sleeps} of {sleep_cycles} requested sleep cycles restored passthrough and focus'
    return None


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--sleep-cycles', type=int, default=0,
                        help='Minimum full Quest sleep cycles with restored passthrough')
    parser.add_argument('--require-dequeue', action='store_true',
                        help='Check that each sleep removed the old passthrough order before restart')
    args = parser.parse_args()
    if args.sleep_cycles < 0:
        parser.error('--sleep-cycles must be nonnegative')
    if args.require_dequeue and not args.sleep_cycles:
        parser.error('--require-dequeue requires a positive --sleep-cycles count')
    error = check(sys.stdin, args.sleep_cycles, args.require_dequeue)
    if error:
        sys.exit(error)
    print('Observed OpenXR focus loss and return without a reported invalid layer or crash.')

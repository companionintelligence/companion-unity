#!/usr/bin/env python3
"""Gate opt-in Android Unity Pocket QA runs, including the first active reply.

For each run pass GUIDE:VOICE_INDEX:DIR. DIR contains a launch.log beginning
with epoch=<device seconds before am start -W>, the launch result, one process'
logcat -v epoch Unity [PocketQA] records in run.log, and the synthetic.bin saved
by the private test player. Also supply the exact signed-16 LE visitor fixture.
Do not collect microphone audio. The output contains no audio or transcripts.

LaunchState COLD describes a process. This test cannot establish disk cache
state, visible pixels or audible hardware output. It compares input and output
PCM on Unity's playback clock. Active audio starts at the first sample above
1.5% of full scale and ends immediately after the last such sample. The input
and output gap excludes visitor silence and includes reply silence. A missing
stage or any sample >= 2000 ms fails.

Example for a single run with voice index zero and a compiled guide

    python3 tools/pocket/cold_gate.py --fixture visitor.pcm --restore 1939656 june:0:trial
"""
import argparse
from decimal import Decimal
import json
import math
from pathlib import Path
import re
import struct
import sys


THRESHOLD = 0.015
LIMIT_MS = 2000
BOOT = ('panel-frame', 'ready', 'prompt-ready', 'ear-ready')


def need(value, reason):
    if not value:
        raise ValueError(reason)


def audio(raw, fixture):
    """Read saved (sample rate, Unity ms, frame count, mono float32[]) clips."""
    offset = 0
    chunks = []
    while offset < len(raw):
        need(len(raw) - offset >= 12, 'truncated header')
        rate, ms, frames = struct.unpack_from('<iii', raw, offset)
        offset += 12
        end = offset + frames * 4
        need(8000 <= rate <= 48000 and ms >= 0 and 0 < frames <= rate * 60
             and end <= len(raw), 'invalid clip')
        if not chunks:
            need(rate == 16000 and len(fixture) == frames * 2, 'visitor length or rate')
        first = last = None
        for i, (v,) in enumerate(struct.iter_unpack('<f', memoryview(raw)[offset:end])):
            need(math.isfinite(v), 'invalid PCM')
            if not chunks:
                need(round(v * 32768) == struct.unpack_from('<h', fixture, i * 2)[0],
                     'visitor mismatch')
            if abs(v) > THRESHOLD:
                if first is None:
                    first = i
                last = i + 1
        need(first is not None, 'silent clip')
        chunks.append((ms, 1000 * first / rate, 1000 * last / rate, 1000 * frames / rate))
        offset = end
    return chunks


def measure(launch, trace, raw, fixture, guide, voice, restore=None, expected=None, *, require_speech_handoff=False):
    starts = re.findall(r'^epoch=(\d+\.\d+)$', launch, re.M)
    need(len(starts) == 1 and re.findall(r'^LaunchState: (\w+)$', launch, re.M) == ['COLD']
         and 'Status: ok' in launch.splitlines(), 'expected one process-cold launch')
    origin = Decimal(starts[0])
    events = {}
    pids = set()
    for line in trace.splitlines():
        if '[PocketQA]' not in line:
            continue
        m = re.match(r'^\s*(\d+\.\d+)\s+(\d+)\s+.*?\[PocketQA\] ([a-z-]+)\b(.*)$', line)
        need(m, 'expected epoch logcat')
        stamp, pid, stage, fields = m.groups()
        pids.add(pid)
        elapsed = float((Decimal(stamp) - origin) * 1000)
        need(elapsed >= 0, 'stale timestamp')
        need(not stage.endswith('-error') and stage not in ('ask-failed', 'not-ready', 'no-viewer'),
             'failed QA run')
        events.setdefault(stage, []).append((elapsed, fields))
    need(len(pids) == 1, 'expected one process')
    for key in (*BOOT, 'stt-start', 'heard', 'stt-finish', 'done', 'saved'):
        need(len(events.get(key, [])) == 1, 'missing or repeated ' + key)
    if require_speech_handoff:
        # An expired preload may silently fall back to opening a second model.
        # Only count an adoption observed in this process before recognition.
        stages = ('speech-begin', 'speech-loaded', 'speech-adopted', 'ear-ready', 'heard')
        need('speech-lazy' not in events and
             all(len(events.get(key, [])) == 1 for key in stages),
             'missing or repeated speech handoff, or lazy load')
        times = [events[key][0][0] for key in stages]
        need(times == sorted(times), 'unexpected speech handoff order')
    if restore is not None:
        need(restore > 0 and len(events.get('adopted', [])) == 1 and
             [fields.strip() for _, fields in events.get('seq-restore', [])] ==
             [f'bytes={restore} expected={restore}'], 'prefix was not restored and adopted')
    need(f' person={guide} voice={voice} ' in events['ready'][0][1] + ' ',
         'wrong guide or voice')
    if expected is not None:
        heard = re.search(r' text=(.*?) t=[0-9]+$', events['heard'][0][1])
        need(expected and heard and heard[1] == expected, 'recognition mismatch')
    clips = audio(raw, fixture)
    need(len(clips) >= 2 and f' count={len(clips)} ' in events['saved'][0][1] + ' ',
         'missing playback')
    answers = len(clips) - 1
    for stage in ('submit', 'voice-start', 'turn-end'):
        need(len(events.get(stage, [])) == answers, 'incomplete ' + stage)
    need(all('speech=True' in f for _, f in events['turn-end']), 'missing speech')
    def unity(key, idx=0):
        t = re.search(r'\bt=(\d+)\b', events[key][idx][1])
        need(t, 'missing Unity ' + key)
        return int(t[1])
    need(abs(clips[0][0] - unity('stt-start')) <= 50, 'visitor clock mismatch')
    for i, (ms, _, _, _) in enumerate(clips[1:]):
        need(unity('submit', i) <= ms <= unity('turn-end', i)
             and abs(ms - unity('voice-start', i)) <= 50, 'reply clock mismatch')
    visitor, _, active_end, length = clips[0]
    reply, leading, _, _ = clips[1]
    need(visitor + length <= unity('submit') and unity('stt-start') <= unity('stt-finish') <= unity('submit'),
         'visitor and submission overlap')
    def stamp(key):
        return events[key][0][0]
    need(stamp('stt-start') <= stamp('voice-start') <= stamp('done') <= stamp('saved'),
         'unexpected event order')
    return dict(interactive=max(stamp('ready'), stamp('panel-frame')),
                selectedPrompt=stamp('prompt-ready'), recognizer=stamp('ear-ready'),
                scheduledReply=reply - visitor - active_end,
                activeReply=reply + leading - visitor - active_end)


def gate(samples, fixture, restore, expected=None, *, require_speech_handoff=False):
    results = []
    for i, item in enumerate(samples):
        row = dict(index=i, passed=False)
        try:
            guide, voice, directory = item.split(':', 2)
            d = Path(directory)
            need(re.fullmatch('[a-z0-9_-]+', guide) and voice.isdigit(), 'invalid selection')
            ms = measure((d/'launch.log').read_text(), (d/'run.log').read_text(),
                         (d/'synthetic.bin').read_bytes(), fixture, guide, int(voice), restore, expected,
                         require_speech_handoff=require_speech_handoff)
            row.update(ms=ms, passed=all(0 <= v < LIMIT_MS for v in ms.values()))
        except OSError:
            row['error'] = 'missing or unreadable evidence'
        except ValueError as e:
            row['error'] = str(e)
        results.append(row)
    return dict(passed=bool(results) and all(r['passed'] for r in results),
                processColdOnly=True, threshold=THRESHOLD, exclusiveLimitMs=LIMIT_MS, runs=results)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--fixture', type=Path, required=True)
    parser.add_argument('--restore', type=int, help='Require this exact compiled prefix byte count')
    parser.add_argument('--require-speech-handoff', action='store_true',
                        help='Require QA speech preload and adoption before recognition')
    parser.add_argument('--expected', help='Exact recognized words for the synthetic fixture')
    parser.add_argument('sample', nargs='+', metavar='GUIDE:VOICE_INDEX:DIR')
    args = parser.parse_args()
    result = gate(args.sample, args.fixture.read_bytes(), args.restore, args.expected,
                  require_speech_handoff=args.require_speech_handoff)
    print(json.dumps(result, indent=2))
    sys.exit(0 if result['passed'] else 1)

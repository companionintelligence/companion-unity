import json
from pathlib import Path
import struct
import tempfile
import unittest

from cold_gate import gate, measure


LAUNCH = "epoch=1700000000.000\nStatus: ok\nLaunchState: COLD\n"
FIXTURE = struct.pack('<32h', *([16384] * 16 + [0] * 16))


def clip(ms, values):
    return struct.pack('<iii', 16000, ms, len(values)) + struct.pack(f'<{len(values)}f', *values)


def sample(reply=1101, delay=32):
    events = [
        (100, 'seq-restore bytes=101 expected=101'), (180, 'adopted'),
        (200, 'panel-frame'), (205, 'prompt-ready'), (210, 'ready person=june voice=0'),
        (220, 'stt-start'), (260, 'ear-ready'), (300, 'heard fixture=test.pcm text=secret transcript'),
        (301, 'stt-finish'), (302, 'submit'), (120 + reply, 'voice-start'),
        (130 + reply, 'turn-end speech=True'), (200 + reply, 'done'),
        (210 + reply, 'saved count=2'),
    ]
    def line(n, event):
        elapsed = '' if n < 200 else f' t={n-120}'
        return f'170000000{n//1000}.{n%1000:03d} 500 512 I Unity : [PocketQA] {event}{elapsed}'
    trace = '\n'.join(line(n, e) for n, e in events)
    raw = clip(100, [.5] * 16 + [0] * 16) + clip(reply, [0] * delay + [.2] * 16)
    return trace, raw


class ColdGateTests(unittest.TestCase):
    def test_elapsed_clocks_and_pcm(self):
        trace, raw = sample()
        self.assertEqual(measure(LAUNCH, trace, raw, FIXTURE, 'june', 0, 101, 'secret transcript'), dict(
            interactive=210, selectedPrompt=205, recognizer=260, scheduledReply=1000, activeReply=1002))

    def test_trace_only_speech_handoff(self):
        trace, raw = sample()
        def handoff(log):
            return measure(LAUNCH, log, raw, FIXTURE, 'june', 0, 101,
                           require_speech_handoff=True)
        def marker(ms, stage):
            return f'1700000000.{ms} 500 510 I Unity : [PocketQA] speech-{stage}\n'
        adopted = marker(110, 'begin') + marker(200, 'loaded') + marker(251, 'adopted')
        good = adopted + trace
        self.assertEqual(handoff(good)['activeReply'], 1002)
        for log in (trace, adopted + good, marker(252, 'lazy') + good,
                    good.replace('.251', '.261'), good.replace('.200', '.105'),
                    good.replace('speech-loaded', 'missing')):
            with self.subTest(log=log), self.assertRaisesRegex(ValueError, 'speech handoff'):
                handoff(log)

    def test_transcript(self):
        trace, raw = sample()
        with self.assertRaisesRegex(ValueError, 'recognition mismatch'):
            measure(LAUNCH, trace, raw, FIXTURE, 'june', 0, 101, 'wrong words')

    def test_reject_invalid_provenance_clock_and_clips(self):
        trace, raw = sample()
        cases = [
            (LAUNCH.replace('COLD', 'HOT'), trace, raw),
            (LAUNCH, trace.replace('june', 'kai'), raw),
            (LAUNCH, trace.replace('voice=0', 'voice=1'), raw),
            (LAUNCH, trace.replace('bytes=101', 'bytes=100'), raw),
            (LAUNCH, trace.replace('adopted', 'skipped'), raw),
            (LAUNCH, trace.replace('ready person', 'bad person'), raw),
            (LAUNCH, trace.replace('t=1101', 't=1160'), raw),
            (LAUNCH, trace.replace('500', '502', 1), raw),
            (LAUNCH, trace + '\n' + trace, raw),
            (LAUNCH, trace, raw[:-1]),
            (LAUNCH, trace, raw[:12] + struct.pack('<f', .1) + raw[16:]),
            (LAUNCH, trace, raw[:-4] + struct.pack('<f', float('nan'))),
            (LAUNCH, trace, raw[:-64] + bytes(64)),
        ]
        for launch, log, audio in cases:
            with self.subTest(length=len(log)), self.assertRaises(ValueError):
                measure(launch, log, audio, FIXTURE, 'june', 0, 101)

    def test_exclusive_limit_and_failures_count(self):
        with tempfile.TemporaryDirectory() as folder:
            d = Path(folder)
            args = ['june:0:' + folder]
            (d/'launch.log').write_text(LAUNCH)
            for n, expected in [(2098, True), (2099, False), (2100, False)]:
                trace, raw = sample(n)
                (d/'run.log').write_text(trace)
                (d/'synthetic.bin').write_bytes(raw)
                result = gate(args, FIXTURE, 101)
                self.assertEqual(result['passed'], expected)
                self.assertEqual(result['runs'][0]['ms']['activeReply'], n - 99)
                self.assertNotIn('secret', json.dumps(result))
            result = gate(args + ['kai:1:' + folder + '/missing'], FIXTURE, 101)
            self.assertFalse(result['passed'])
            self.assertEqual(len(result['runs']), 2)
            self.assertFalse(gate([], FIXTURE, 101)['passed'])


if __name__ == '__main__':
    unittest.main()

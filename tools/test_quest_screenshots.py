#!/usr/bin/env python3
"""Test of how this repository's scripts take pictures of a headset. It reads the scripts and runs none of them:

    python tools/test_quest_screenshots.py

metavr's own screenshot command saves the picture in the headset's gallery, which Horizon OS uploads to the signed-in Meta
account while its photo and video sync is on (tools/quest/README.md). A picture has to come straight to the PC instead.
"""
import re
import unittest
from pathlib import Path

TOOLS = Path(__file__).resolve().parent
# `metavr capture …`, also with options before the command, and as Invoke-Metavr in quest-ui-test.ps1.
CAPTURE = re.compile(r'metavr\s+(?:--?[\w-]+\s+\S+\s+)*capture\b', re.IGNORECASE)


class QuestScreenshotTests(unittest.TestCase):
    def test_no_script_saves_a_picture_on_the_headset(self):
        scripts = [path for path in TOOLS.rglob('*') if path.suffix in ('.ps1', '.sh', '.py')]
        self.assertIn(TOOLS / 'quest' / 'quest-ui-test.ps1', scripts)
        found = [f'{script.relative_to(TOOLS).as_posix()}:{number}: {line.strip()}' for script in scripts
                 for number, line in enumerate(script.read_text(encoding='utf-8').splitlines(), 1)
                 if CAPTURE.search(line.split('#')[0])]  # a comment may name the command
        self.assertEqual([], found)


if __name__ == '__main__':
    unittest.main()

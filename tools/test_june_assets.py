"""Check the actual Night Shift assets without importing a Unity Library."""
from pathlib import Path
import json
import re
import struct
import unittest
import wave

ROOT = Path(__file__).resolve().parents[1] / "Assets/Apps/Avatar"
BAY = ROOT / "Bay07"


def glb(path):
    data = path.read_bytes()
    magic, version, size, n, kind = struct.unpack_from("<4sIII4s", data)
    if (magic, version, size, kind) != (b"glTF", 2, len(data), b"JSON"):
        raise ValueError(f"Missing or invalid binary glTF at {path.name}")
    model = json.loads(data[20:20+n])
    length, kind = struct.unpack_from("<I4s", data, 20+n)
    if kind != b"BIN\0" or 28+n+length != size or model["buffers"][0]["byteLength"] > length:
        raise ValueError(f"Missing or truncated payload at {path.name}")
    return model


class NightShift(unittest.TestCase):
    def test_scene_links_and_no_private_replay(self):
        scene = (ROOT / "Scenes/NightShift.unity").read_text()
        for asset in ("June.glb", "bay07.glb", "JuneAI.asset", "JuneLlm.asset", "JuneVoice.asset",
                      "JuneWelcome.wav", "JuneTapes.wav", "JuneScreen.wav", "bay07.wav"):
            with self.subTest(asset=asset):
                meta = (BAY / (asset + ".meta")).read_text()
                guid = re.search(r"^guid: ([0-9a-f]{32})$", meta, re.M).group(1)
                self.assertIn("guid: " + guid, scene, msg=asset)
        private = re.compile(r"JuneQA|demo-2@|://(?:localhost|127\.|\[::1\])", re.I)
        for text in [scene] + [p.read_text() for p in BAY.glob("June*.asset")]:
            self.assertIsNone(private.search(text), "Remove private replay routes from the release scene")

    def test_expression_targets_and_room(self):
        self.assertTrue(glb(BAY / "bay07.glb")["meshes"])
        head = next(m for m in glb(BAY / "June.glb")["meshes"] if m["name"] == "HeadMesh")
        names = head["extras"]["targetNames"]
        expected = {"viseme_" + v for v in "Sil PP FF TH DD KK CH SS nn RR aa E I O U".split()}
        expected.update(("eyeBlinkLeft", "eyeBlinkRight", "mouthSmileLeft", "mouthSmileRight", "jawOpen"))
        self.assertFalse(expected.difference(names))
        self.assertEqual(len(names), len(set(names)))
        for primitive in head["primitives"]:
            self.assertEqual(len(primitive["targets"]), len(names))

    def test_guided_audio(self):
        for name in ("JuneWelcome", "JuneTapes", "JuneScreen"):
            with self.subTest(clip=name), wave.open(str(BAY / (name + ".wav"))) as clip:
                self.assertEqual((clip.getnchannels(), clip.getsampwidth(), clip.getframerate()), (1, 2, 24000))
                data = clip.readframes(clip.getnframes())
                self.assertEqual(len(data), clip.getnframes() * 2)
                self.assertTrue(any(data), "Silent guided tour clip")


if __name__ == "__main__":
    unittest.main()

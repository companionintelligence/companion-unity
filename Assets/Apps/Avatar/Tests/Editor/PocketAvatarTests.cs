using System;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Companion.Avatar.Tests
{
    public class PocketAvatarTests
    {
        [TestCase(33, false, ' ', true)]
        [TestCase(32, false, ' ', false)]
        [TestCase(40, false, 's', false)]
        [TestCase(40, true, ' ', false)]
        public void FirstSpokenPhraseUsesAWordBoundary(int length, bool sent, char token, bool split)
        {
            Assert.AreEqual(split, PocketDeviceBrain.SplitBefore(length, sent, token));
        }

        [Test]
        public void OfflineDictationClipsToSignedLittleEndianPcm()
        {
            CollectionAssert.AreEqual(new byte[] { 0, 128, 0, 192, 0, 0, 0, 64, 255, 127 },
                PocketDictation.Pcm(new[] { -1.3f, -.5f, 0f, .5f, 1.5f }));
        }

        [TestCase(8, "PICO Emulator", 1)]
        [TestCase(8, "sdk_gphone64_arm64", 1)]
        [TestCase(8, "Quest 3", 3)]
        [TestCase(6, "XREAL", 3)]
        [TestCase(4, "Android", 2)]
        [TestCase(0, null, 1)]
        public void LocalWorkerLeavesCapacityForTheCompositor(int cores, string model, int expected)
        {
            Assert.AreEqual(expected, PocketDeviceBrain.ThreadBudget(cores, model));
        }

        [TestCase("How were FLOPPIES used?", "1.44 MB")]
        [TestCase("What was a punched card?", "columns")]
        [TestCase("Can you explain tape?", "sequentially")]
        [TestCase("Show me the Xerox Alto.", "1973")]
        public void DeviceGuideKeepsFactsLocal(string question, string expected)
        {
            StringAssert.Contains(expected, PocketDeviceBrain.ExhibitNote(question));
            Assert.IsEmpty(PocketDeviceBrain.ExhibitNote("Show me the taper."));
        }

        [Test]
        public void OnlyDirectExhibitQuestionsTakeTheLabelRoute()
        {
            string disk = PocketDeviceBrain.ExhibitNote("A floppy disk");
            StringAssert.Contains("documents", PocketDeviceBrain.LabelAnswer("What was a floppy disk used for?", disk));
            StringAssert.Contains("magnetic", PocketDeviceBrain.LabelAnswer("What did it look like?", disk));
            Assert.IsEmpty(PocketDeviceBrain.LabelAnswer("What did it look like?", ""));
            Assert.IsEmpty(PocketDeviceBrain.LabelAnswer("How can I preserve a floppy disk?", disk));
            Assert.IsEmpty(PocketDeviceBrain.LabelAnswer("Tell me about a computer.", disk));
            string card = PocketDeviceBrain.ExhibitNote("What are punch cards?");
            StringAssert.Contains("patterns of holes", PocketDeviceBrain.LabelAnswer("Did punch cards use holes or ink?", card));
            StringAssert.Contains("numbers", PocketDeviceBrain.LabelAnswer("What could those holes represent?", card));
            Assert.IsEmpty(PocketDeviceBrain.LabelAnswer("What could those holes represent?", disk));
            Assert.IsEmpty(PocketDeviceBrain.LabelAnswer("Did punch cards use ink to record music?", card));
        }

        [TestCase("nia", 2)]
        [TestCase("mara", 0)]
        [TestCase("unknown", 0)]
        [TestCase(null, 0)]
        public void PrewarmUsesTheRequestedGuideOrTheFirstCatalogEntry(string id, int expected)
        {
            var people = new[] { new PocketAvatarClient.Character { id = "mara" },
                new PocketAvatarClient.Character { id = "leo" }, new PocketAvatarClient.Character { id = "nia" } };
            Assert.AreEqual(expected, PocketAvatarClient.GuideIndex(people, id));
        }

        [Test]
        public void DeviceChatRequiresAStagedPlayerAndNeverConnectsToABridge()
        {
            var host = new GameObject("No model staged");
            try
            {
                var client = host.AddComponent<PocketAvatarClient>();
                Assert.IsNull(PocketAvatarClient.PrepareDevice("nia"));
                Assert.IsFalse(client.PromptReady);
                Assert.IsFalse(client.ConnectDevice());
                Assert.IsFalse(client.Connected);
                Assert.IsFalse(client.OnDevice);
                Assert.IsFalse(client.AskLocal("Hello"));
                Assert.IsFalse(client.Speak("Hello"));
            }
            finally { Object.DestroyImmediate(host); }
        }

        [Test]
        public void AskLocalUsesTextOnlyAndNeverTruncates()
        {
            Assert.IsNull(PocketAvatarClient.ChatCommand(null));
            Assert.IsNull(PocketAvatarClient.ChatCommand("A\0B"));
            Assert.IsNull(PocketAvatarClient.ChatCommand(" \r\n "));
            Assert.IsNull(PocketAvatarClient.ChatCommand(new string('a', 321)));
            Assert.IsNotNull(PocketAvatarClient.ChatCommand(new string('a', 320)));
            Assert.AreEqual("{\"op\":\"chat\",\"text\":\"What about \\\"B\\\"?\"}",
                PocketAvatarClient.ChatCommand(" What about \"B\"? "));
        }

        [Test]
        public void LocalChatRequiresExplicitCapabilityOnTheCurrentConnection()
        {
            var host = new GameObject("Optional portrait");
            try
            {
                var client = host.AddComponent<PocketAvatarClient>();
                client.ApplyState("{\"phase\":\"idle\",\"localChat\":true}");
                Assert.IsTrue(client.LocalChat);
                Assert.IsFalse(client.CanAskLocal);
                Assert.IsFalse(client.ResetChat());
                client.ApplyState("{\"phase\":\"idle\"}");
                Assert.IsFalse(client.LocalChat);
                client.ApplyState("{\"phase\":\"idle\",\"localChat\":true}");
                client.ApplyState(null);
                Assert.IsFalse(client.LocalChat);
                client.ApplyState("{\"phase\":\"idle\",\"localChat\":true}");
                client.Disconnect();
                Assert.IsFalse(client.LocalChat);
            }
            finally { Object.DestroyImmediate(host); }
        }

        [TestCase(null, false)]
        [TestCase("", false)]
        [TestCase("http://localhost:1234", false)]
        [TestCase("http://127.0.0.1", false)]
        [TestCase("http://127.0.0.1:0", false)]
        [TestCase("http://127.0.0.1:65536", false)]
        [TestCase("http://127.0.0.1:1234@outside.test", false)]
        [TestCase("http://127.0.0.1:1234/other", false)]
        [TestCase("http://127.0.0.1:1234?url=whatever", false)]
        [TestCase("https://127.0.0.1:443", false)]
        [TestCase("http://127.0.0.1:61773", true)]
        [TestCase("http://127.0.0.1:65535/", true)]
        public void RequiresAnExplicitLocalPort(string origin, bool valid) =>
            Assert.AreEqual(valid, PocketProtocol.ValidOrigin(origin));

        [Test]
        public void VoiceRequiresCompleteMonoPcmAt24k()
        {
            using var data = new MemoryStream();
            using var w = new BinaryWriter(data);
            w.Write(0x46464952); w.Write(40); w.Write(0x45564157); w.Write(0x20746d66); w.Write(16);
            w.Write((short)1); w.Write((short)1); w.Write(24000); w.Write(48000); w.Write((short)2);
            w.Write((short)16); w.Write(0x61746164); w.Write(4); w.Write(short.MinValue); w.Write((short)16384);
            byte[] wave = data.ToArray();
            CollectionAssert.AreEqual(new[] {-1f, .5f}, PocketProtocol.DecodeWave(wave));
            foreach (int index in new[] {0, 4, 8, 16, 20, 22, 24, 28, 32, 34, 36, 40})
            {
                byte[] broken = (byte[])wave.Clone();
                broken[index] ^= 1;
                Assert.IsNull(PocketProtocol.DecodeWave(broken));
            }
            Assert.IsNull(PocketProtocol.DecodeWave(new byte[42]));
        }

        [Test]
        public void SyntheticPortraitDimensionsAreCheckedBeforeDecoding()
        {
            var image = new Texture2D(512, 512, TextureFormat.RGB24, false);
            try
            {
                image.Apply();
                byte[] good = image.EncodeToJPG(70);
                Assert.IsTrue(PocketProtocol.Portrait(good));
                Assert.IsFalse(PocketProtocol.Portrait(new byte[] {255, 216, 255, 218}));
                Assert.IsFalse(PocketProtocol.Portrait(null));
            }
            finally { Object.DestroyImmediate(image); }
        }

        [Test]
        public void SyntheticStillRotatesAndResizesWithoutUsingACamera()
        {
            var pixels = new Color32[1024 * 512];
            pixels[0] = new Color32(255, 0, 0, 255);
            var still = PocketStillCamera.Snapshot(pixels, 1024, 512, 90, false);
            try
            {
                Assert.AreEqual(256, still.width);
                Assert.AreEqual(512, still.height);
                Assert.AreEqual(1f, still.GetPixel(0, 511).r);
                Assert.LessOrEqual(still.EncodeToJPG(82).Length, PocketProtocol.StillLimit);
            }
            finally { Object.DestroyImmediate(still); }
        }

        [Test]
        public void ClientAndCameraStartOff()
        {
            var host = new GameObject("Optional portrait");
            try
            {
                var client = host.AddComponent<PocketAvatarClient>();
                var camera = host.AddComponent<PocketStillCamera>();
                Assert.IsFalse(client.Connected);
                Assert.IsFalse(client.AskLocal("test"));
                Assert.IsFalse(client.ResetChat());
                Assert.IsFalse(client.Speak("test"));
                Assert.IsFalse(client.Select("mara"));
                Assert.IsFalse(client.Ask("question", Array.Empty<byte>()));
                Assert.IsFalse(camera.Busy);
                Assert.IsNull(camera.Still);
                Assert.IsFalse(client.Connect("http://localhost:80"));
                Assert.IsFalse(client.Connected);
            }
            finally { Object.DestroyImmediate(host); }
        }
    }
}

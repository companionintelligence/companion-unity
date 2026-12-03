// What the Quest scan adds to the capture contract: each keyframe's own facts in its record (the camera, its timestamps,
// the head pose, the lens, tracking, battery and heat), the scan's upload and the finalize body that names it, a recentre
// starting a new epoch, and the room's scene permission.

using System.Collections.Generic;
using NUnit.Framework;
using static Companion.Capture.Tests.TestMath;

namespace Companion.Capture.Tests
{
    public class KeyframeFrameFactsTests
    {
        private static readonly FrameIntrinsics Intrinsics = FrameIntrinsics.FromFieldOfView(60f, 1280, 960, 1280, 960);

        private static Dictionary<string, object> Parse(string json)
        {
            Assert.IsTrue(JsonText.TryParse(json, out object value, out string error), error + "\n" + json);
#if !UNITY_5_3_OR_NEWER
            using (System.Text.Json.JsonDocument.Parse(json)) { }
#endif
            return (Dictionary<string, object>)value;
        }

        [Test]
        public void WithoutFrameFacts_TheRecordIsAsBefore()
        {
            var context = new KeyframeContext { ScaleMode = KeyframeContext.NativeMetric, Device = "quest3", HasPoseSource = true };
            Dictionary<string, object> root = Parse(KeyframeRecord.ToJson(0, 1, 2, 0, Still(), Intrinsics, context));
            foreach (string key in new[] { "camera", "imageTimestamp", "frameTimestampNs", "headPose", "lens", "trackingState", "battery", "thermal" })
            {
                Assert.IsFalse(root.ContainsKey(key), key + " is left out while unset");
            }
        }

        [Test]
        public void TheFramesOwnFacts_AreWritten()
        {
            var context = new KeyframeContext
            {
                Device = "quest3",
                HasPoseSource = true,
                PoseSource = PoseSource.HeadAndLens,
                Camera = "left",
                ImageTimestamp = 1234.5678,
                FrameTimestampNs = 98765432101234,
                HeadPose = new PoseF(0.1f, 1.6f, -0.2f, 0, 0, 0, 1),
                Lens = new LensFacts
                {
                    CameraId = "50",
                    Translation = new[] { 0.03f, -0.01f, -0.05f },
                    Rotation = new[] { 0f, 0f, 0f, 1f },
                    Reference = 2,
                    Calibration = new[] { 870f, 870f, 640f, 480f, 0f },
                    MetaSource = 0,
                    MetaPosition = 0,
                },
                TrackingState = "tracking",
                BatteryLevel = 0.81,
                BatteryStatus = "discharging",
                ThermalStatus = 1,
                ThermalHeadroom = 0.42,
            };
            Dictionary<string, object> root = Parse(KeyframeRecord.ToJson(3, 1000.5, 1764324000000, 1, At(0.1f, 1.55f, -0.25f), Intrinsics, context));

            Assert.AreEqual("left", root["camera"]);
            Assert.AreEqual(1234.5678, (double)root["imageTimestamp"], 1e-9);
            Assert.AreEqual(98765432101234.0, (double)root["frameTimestampNs"], "nanoseconds as a whole number");
            var head = (Dictionary<string, object>)((Dictionary<string, object>)root["headPose"])["position"];
            Assert.AreEqual(1.6, (double)head["y"], 1e-6);
            var lens = (Dictionary<string, object>)root["lens"];
            Assert.AreEqual("50", lens["cameraId"]);
            Assert.AreEqual(3, ((List<object>)lens["translation"]).Count);
            Assert.AreEqual(2.0, (double)lens["reference"]);
            Assert.AreEqual(5, ((List<object>)lens["calibration"]).Count);
            Assert.AreEqual(0.0, (double)lens["metaPosition"]);
            Assert.AreEqual("tracking", root["trackingState"]);
            var battery = (Dictionary<string, object>)root["battery"];
            Assert.AreEqual(0.81, (double)battery["level"], 1e-9);
            Assert.AreEqual("discharging", battery["status"]);
            var thermal = (Dictionary<string, object>)root["thermal"];
            Assert.AreEqual(1.0, (double)thermal["status"]);
            Assert.AreEqual(0.42, (double)thermal["headroom"], 1e-9);
            Assert.AreEqual("head+lens", root["poseSource"], "the session's fields stay");
        }

        [Test]
        public void PartialFacts_WriteOnlyWhatIsKnown()
        {
            var context = new KeyframeContext { Lens = new LensFacts { CameraId = "1" }, ThermalHeadroom = double.NaN, BatteryStatus = "full" };
            Dictionary<string, object> root = Parse(KeyframeRecord.ToJson(0, 0, 0, 0, Still(), Intrinsics, context));
            Assert.AreEqual(1, ((Dictionary<string, object>)root["lens"]).Count);
            Assert.IsFalse(root.ContainsKey("thermal"), "a NaN headroom is no reading");
            var battery = (Dictionary<string, object>)root["battery"];
            Assert.IsFalse(battery.ContainsKey("level"));
            Assert.AreEqual("full", battery["status"]);
        }
    }

    public class ScanUploadContractTests
    {
        [Test]
        public void Finalize_NamesTheUploadedScanAndItsCounts()
        {
            Assert.AreEqual("{}", ScanServer.FinalizeJson(null, null, null), "nothing uploaded: the old body");
            Assert.AreEqual("{\"glbFilename\":\"1764_quest-scan.glb\",\"detectionCount\":4,\"poseCount\":120}",
                            ScanServer.FinalizeJson("1764_quest-scan.glb", 4, 120));
            Assert.AreEqual("{\"detectionCount\":0}", ScanServer.FinalizeJson("", 0, null));
        }

        [TestCase("{\"filename\":\"1764_quest-scan.glb\",\"size\":10,\"job\":\"j1\"}", "1764_quest-scan.glb")]
        [TestCase("{\"filename\":\"\"}", null)]
        [TestCase("{\"filename\":\"notes.txt\"}", null)]
        [TestCase("<!doctype html>", null)]
        [TestCase(null, null)]
        public void TheUploadsReply_GivesTheStoredName(string reply, string filename)
        {
            Assert.AreEqual(filename != null, ScanServer.TryParseUploadReply(reply, out string stored));
            Assert.AreEqual(filename, stored);
        }

        [Test]
        public void TheScanRoutes_AreTheServers()
        {
            Assert.AreEqual("/upload-scan", ScanServer.UploadScanPath);
            Assert.AreEqual("/scans/a%20b.glb", ScanServer.ScanPath("a b.glb"));
            Assert.Throws<System.ArgumentException>(() => ScanServer.ScanPath(""));
            Assert.AreEqual(300_000_000L - 10_000_000L, ScanServer.MaxScanBytes,
                            "the server's 300,000,000-byte cap on the whole body, less room for the sidecar (ScanContractTests)");
        }

        [TestCase("4b1e0c2a-9f7d-4e55-8a31-0c6f2d9e7b10", true)]
        [TestCase("1764000000000-ab12", true)]
        [TestCase("local-20261128-101500", true)]
        [TestCase("..", false)]
        [TestCase(".", false)]
        [TestCase("../other", false)]
        [TestCase("a/b", false)]
        [TestCase("a\\b", false)]
        [TestCase("C:", false)]
        [TestCase(" padded", false)]
        [TestCase("a\nb", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void OnlyAPlainSessionId_NamesAFolderOnTheDevice(string sessionId, bool usable)
        {
            // The folder is deleted when consent is withdrawn: an id from the server must not reach outside it.
            Assert.AreEqual(usable, ScanServer.IsFolderName(sessionId));
        }
    }

    public class OriginChangeTests
    {
        [Test]
        public void ARecentre_MovesTheEpochOn_AndTheNextFrameIsTaken()
        {
            var gate = new KeyframeGate(new KeyframeSchedule());
            gate.Begin();
            Assert.AreEqual(GateDecision.Capture, gate.Check(0f, false, true, Still()));
            gate.TakeIndex();
            Assert.AreEqual(GateDecision.NotDue, gate.Check(0.1f, false, true, Still()));
            gate.OriginChanged(0.2f);
            Assert.AreEqual(1, gate.Epoch);
            Assert.AreEqual(GateDecision.Capture, gate.Check(0.3f, false, true, At(2, 0, 0)),
                            "the last keyframe's pose is in the old frame, so the next one is taken at once");
            gate.TakeIndex();
            Assert.AreEqual(1, gate.Epoch, "the jump across the recentre is not counted again");
        }

        [Test]
        public void TheEpochs_DoNotCompareAcrossARecentre()
        {
            var epochs = new TrackingEpochs();
            Assert.AreEqual(TrackingVerdict.Accepted, epochs.Offer(true, Still(), 0.0));
            epochs.OriginChanged(0.05);
            Assert.AreEqual(1, epochs.Current);
            Assert.AreEqual(TrackingVerdict.Accepted, epochs.Offer(true, At(3, 0, 0), 0.06), "no jump against a pose of the old frame");
            Assert.AreEqual(1, epochs.Current);
        }

        [Test]
        public void TheQuestAndTheAura_AskForTheRoomsLayout_AndNoOtherDeviceDoes()
        {
            CollectionAssert.AreEqual(new[] { CaptureProfile.MetaUseScene }, CaptureProfile.ForDeviceId("quest3").ScenePermissions);
            Assert.AreEqual("com.oculus.permission.USE_SCENE", CaptureProfile.MetaUseScene);
            CollectionAssert.Contains(CaptureProfile.ForDeviceId("aura").ScenePermissions, CaptureProfile.AndroidXrSceneUnderstandingCoarse);
            foreach (string device in new[] { "pico4pro", "android", "ios", "macos", "editor" })
            {
                CollectionAssert.IsEmpty(CaptureProfile.ForDeviceId(device).ScenePermissions, device);
            }
        }
    }
}

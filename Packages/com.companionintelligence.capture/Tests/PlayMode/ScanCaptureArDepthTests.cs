// An iPhone or iPad with LiDAR sends ARKit's scene depth with each keyframe (review of the iOS clients, 2026-12-02,
// U-14), in the Editor against MockScanServer: the PNG as the upload's `depth` part, and the record of it in the meta,
// or the meta's depthMissing saying why a keyframe went without one; a keyframe kept on the device after a failed upload
// goes up the same. A phone's AR camera gives the Editor no frames, so they reach the capture as its frame source hands
// them over (ScanCapture.FrameForTests), each with the depth map ARKit gave with it, or none.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Companion.Core.Settings;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Companion.Capture.Tests.PlayMode
{
    [Category("iPhone")]
    public class ScanCaptureArDepthTests
    {
        /// The camera image's pinhole: 640 x 480, the 4:3 of ARKit's scene depth.
        private static readonly PinholeIntrinsics Picture = new PinholeIntrinsics(500, 500, 320, 240, 640, 480);

        private MockScanServer _server;
        private GameObject _camera;
        private ScanCapture _capture;
        private ScanServerClient _client;

        [SetUp]
        public void SetUp()
        {
            ConfigOverrides.Store = new MemorySettingsStore();
            ScanCapture.SleepTimeoutForTests = _ => { };
            // A failed keyframe pauses capture for a moment only, so the one kept on the device goes up within the test's
            // time.
            ScanCapture.FailurePauseSecondsForTests = 0.3f;
            _server = new MockScanServer();
            // A rig camera, so the capture has its depth reader as on the phone (ArDepthReader). The Editor has no
            // occlusion subsystem, so the reader reads nothing here: each map comes with its frame.
            _camera = new GameObject("Test camera", typeof(Camera));
            ServiceEndpoints endpoints = ServiceEndpoints.CreateEmpty();
            endpoints.SetAssetValue(CompanionService.ScanServer, _server.BaseUrl);
            endpoints.devCleartextHosts.Add("127.0.0.1");
            _capture = new GameObject("Scan depth test").AddComponent<ScanCapture>();
            _capture.placeholderFrames = true;
            _client = new ScanServerClient(endpoints.Resolve(CompanionService.ScanServer), "");
            _capture.Configure(CaptureProfile.ForDeviceId("ios", new DeviceSensing(true, true)),
                               _client, _camera.transform, null);
        }

        [TearDown]
        public void TearDown()
        {
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            UnityEngine.Object.DestroyImmediate(_camera);
            _server.Dispose();
            ScanCapture.SleepTimeoutForTests = null;
            ScanCapture.FailurePauseSecondsForTests = null;
            DeviceStatus.ReadsThermalState = false;
            BackgroundTask.End();
            ConfigOverrides.ResetToDefaults();
        }

        private static IEnumerator Until(Func<bool> condition, float seconds, string what)
        {
            float deadline = Time.realtimeSinceStartup + seconds;
            while (!condition())
            {
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("timed out waiting for " + what);
                yield return null;
            }
        }

        /// A frame as ARKit's CPU image gives one, taken at <paramref name="seconds"/> on the runtime's clock.
        private static CapturedFrame Frame(double seconds, FrameDepth depth)
        {
            var pose = new PoseF(0.2f, 1.4f, -0.5f, 0f, 0.1305262f, 0f, 0.9914449f);
            return new CapturedFrame(FrameEncoderTests.BlankJpeg(), FrameIntrinsics.FromPinhole(Picture, 640, 480, IntrinsicsSource.Runtime),
                                     Picture, pose, PoseSource.Camera, seconds * 1000.0, 1764324000000L)
            {
                ImageTimestamp = seconds,
                Depth = depth,
            };
        }

        /// ARKit's scene depth of a frame at <paramref name="seconds"/>: 256 x 192, everything 1.5 m away but one sample
        /// without a measurement.
        private static FrameDepth SceneDepth(double seconds)
        {
            var millimetres = new ushort[256 * 192];
            for (int i = 0; i < millimetres.Length; i++) millimetres[i] = 1500;
            millimetres[0] = 0;
            return new FrameDepth(256, 192, millimetres, FrameDepth.ArKitSource, seconds);
        }

        /// Hands <paramref name="frame"/> to the capture and waits for the server to have it: its keyframe as received.
        private IEnumerator Send(CapturedFrame frame, Action<MockScanServer.Keyframe, Dictionary<string, object>> received)
        {
            int before = _server.Keyframes.Length;
            _capture.FrameForTests(frame);
            yield return Until(() => _server.Keyframes.Length > before && !_capture.KeyframeInFlightForTests, 10f, "the keyframe at the server");
            MockScanServer.Keyframe keyframe = _server.Keyframes.Last();
            Assert.IsTrue(JsonText.TryParse(keyframe.Meta, out object parsed, out string error), error);
            received(keyframe, (Dictionary<string, object>)parsed);
        }

        private static double Number(Dictionary<string, object> json, params string[] path)
        {
            object at = json;
            foreach (string key in path) at = ((Dictionary<string, object>)at)[key];
            return (double)at;
        }

        [TestCase(1, false)]
        [TestCase(20, false)]
        [TestCase(1, true)]
        [Category("Aura")]
        public void AuraDepthReadbackBudget(int ticks, bool throws)
        {
            bool finished = false;
            bool disposed = false;
            IEnumerator Read()
            {
                try
                {
                    for (int i = 0; i < ticks; ++i) yield return null;
                    if (throws) throw new InvalidOperationException("provider failure");
                    finished = true;
                }
                finally { disposed = true; }
            }
            double now = 0;
            string why = null;
            IEnumerator read = EnvironmentDepthCapture.BoundedReadback(Read(), () => now, reason => why = reason);
            while (read.MoveNext())
            {
                now += 0.025;
                Assert.LessOrEqual(now, 0.100, "optional depth must not block a tracked photograph");
            }
            Assert.IsTrue(disposed);
            Assert.AreEqual(ticks == 1 && !throws, finished, "prompt depth is retained");
            if (throws) StringAssert.Contains("failed", why);
            else if (ticks == 20) StringAssert.Contains("100 ms", why);
            else Assert.IsNull(why);
        }

        [UnityTest, Category("Aura")]
        public IEnumerator AuraDispatchesFirstValidImageBeforeDetection_AndDoesNotDetectAgainOnRetry()
        {
            _capture.Configure(CaptureProfile.ForDeviceId("aura"), _client, _camera.transform, null);
            _server.FailNextKeyframes(1);
            _capture.StartScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the Aura session to open");
            int delivered = 0;
            int inflightAtDetection = 0;
            int detectedIndex = -1;
            _capture.KeyframeCaptured += (frame, index, session) =>
            {
                delivered++;
                detectedIndex = index;
                inflightAtDetection = _client.RequestsInFlight;
            };
            var damaged = Frame(10, null);
            damaged.Jpeg[0] = 0;
            _capture.FrameForTests(damaged);
            Assert.AreEqual(0, delivered);
            Assert.AreEqual(0, _capture.Gate.NextIndex);
            yield return Send(Frame(11, null), (k, m) =>
            {
                Assert.AreEqual(0, Number(m, "index"));
                Assert.IsTrue(m.ContainsKey("depthMissing"));
            });
            Assert.AreEqual(0, detectedIndex);
            Assert.AreEqual(1, delivered);
            Assert.Greater(inflightAtDetection, 0, "detection must wait for dispatch, not a response");
            Assert.AreEqual(1, _server.Keyframes.Length);
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 10f, "the scan to finish");
        }

        [UnityTest]
        public IEnumerator InvalidOrRepeatedImages_DoNotReachTheServerOrDetector_OrConsumeAnIndex()
        {
            _capture.StartScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the session to open");
            int delivered = 0;
            _capture.KeyframeCaptured += (frame, index, session) => delivered++;
            var damaged = Frame(10, null);
            damaged.Jpeg[0] = 0;
            _capture.FrameForTests(damaged);
            var valid = Frame(11, null);
            var rotated = Picture.Rotated(90);
            _capture.FrameForTests(new CapturedFrame(valid.Jpeg, FrameIntrinsics.FromPinhole(rotated, 480, 640, IntrinsicsSource.Runtime),
                rotated, valid.CameraPose, PoseSource.Camera, valid.TimestampMs, valid.CapturedAtMs));
            Assert.AreEqual(0, delivered);
            Assert.AreEqual(0, _capture.Gate.NextIndex);
            yield return Send(valid, (k, m) => Assert.AreEqual(0, Number(m, "index")));
            var repeated = Frame(12, null);
            repeated.ImageTimestamp = valid.ImageTimestamp;
            _capture.FrameForTests(repeated);
            Assert.AreEqual(1, delivered);
            Assert.AreEqual(1, _capture.Gate.NextIndex);
            Assert.AreEqual(3, _capture.Gate.Unavailable);
            Assert.AreEqual(1, _server.Keyframes.Length);
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 10f, "the scan to finish");
        }

        [UnityTest]
        public IEnumerator EachKeyframe_GoesUpWithItsSceneDepth_OrSaysWhyNot()
        {
            _capture.StartScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the session to open");
            string session = _capture.SessionId;

            // A frame with its own depth map: the map goes up as the keyframe's `depth` part, the PNG the Quest 3 and the
            // Aura send, and the record says what it is and where it was seen from.
            FrameDepth depth = SceneDepth(12.5);
            MockScanServer.Keyframe sent = null;
            Dictionary<string, object> meta = null;
            yield return Send(Frame(12.5, depth), (k, m) =>
            {
                sent = k;
                meta = m;
            });
            Assert.AreEqual(session, sent.SessionId);
            CollectionAssert.AreEqual(depth.ToPng(), sent.DepthBytes, "the map, as a 16-bit PNG of millimetres");
            Assert.IsTrue(meta.ContainsKey("depth"), sent.Meta);
            Assert.IsFalse(meta.ContainsKey("depthMissing"), sent.Meta);
            var record = (Dictionary<string, object>)meta["depth"];
            Assert.AreEqual(FrameDepth.ArKitSource, record["source"]);
            Assert.AreEqual("mm", record["units"]);
            Assert.AreEqual("z", record["kind"]);
            Assert.AreEqual(256.0, record["width"], "the map's own size");
            Assert.AreEqual(192.0, record["height"]);
            // The picture's pinhole scaled to the map: 640 x 480 to 256 x 192 is 0.4 on each axis.
            Assert.AreEqual(200.0, Number(record, "intrinsics", "fx"), 1e-6);
            Assert.AreEqual(200.0, Number(record, "intrinsics", "fy"), 1e-6);
            Assert.AreEqual(128.0, Number(record, "intrinsics", "cx"), 1e-6);
            Assert.AreEqual(96.0, Number(record, "intrinsics", "cy"), 1e-6);
            Assert.AreEqual(12.5e9, Number(record, "timestampNs"), "the picture's own frame");
            foreach (string axis in new[] { "x", "y", "z" })
            {
                Assert.AreEqual(Number(meta, "pose", "position", axis), Number(record, "pose", "position", axis), "seen from the keyframe's camera");
            }
            foreach (string axis in new[] { "x", "y", "z", "w" })
            {
                Assert.AreEqual(Number(meta, "pose", "rotation", axis), Number(record, "pose", "rotation", axis), "seen from the keyframe's camera");
            }

            // A frame ARKit gave no depth map with: the keyframe goes without one, and says so.
            yield return Send(Frame(13.0, null), (k, m) =>
            {
                sent = k;
                meta = m;
            });
            Assert.IsNull(sent.DepthBytes, "no depth part");
            Assert.IsFalse(meta.ContainsKey("depth"), sent.Meta);
            Assert.AreEqual("no scene depth for this picture", meta["depthMissing"]);

            // A map from another frame than the picture's was measured at another pose than the keyframe's: it is not sent.
            yield return Send(Frame(14.0, SceneDepth(13.9)), (k, m) =>
            {
                sent = k;
                meta = m;
            });
            Assert.IsNull(sent.DepthBytes, "no depth part");
            Assert.IsFalse(meta.ContainsKey("depth"), sent.Meta);
            StringAssert.StartsWith("the depth map is from another frame than the picture", (string)meta["depthMissing"]);

            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "the finalize");
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized);
            Assert.AreEqual(3, _server.Keyframes.Count(k => k.SessionId == session));
        }

        [UnityTest]
        public IEnumerator AKeptKeyframe_GoesUpAsItWasToGo_WithItsIntrinsicsAndDepth()
        {
            // A keyframe whose upload fails is kept on the device as it was to go up (KeyframeQueue): its meta as written,
            // with the contract's intrinsics fields and its depth record, and its depth map beside it. Sent again, it lands
            // as the server would have had it the first time.
            _capture.StartScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the session to open");
            string session = _capture.SessionId;
            string server = _capture.Client.Address;

            _server.FailNextKeyframes(UploadPolicy.Attempts);
            FrameDepth depth = SceneDepth(12.5);
            _capture.FrameForTests(Frame(12.5, depth));
            yield return Until(() => _capture.QueueForTests.Count(server, session) == 1, 15f, "the keyframe kept on the device");
            Assert.IsEmpty(_server.Keyframes, "each attempt failed");
            Assert.IsTrue(_capture.QueueForTests.Keyframes(server, session)[0].HasDepth, "its depth map is kept with it");

            // Once capture's pause after the failure is over, the kept keyframe goes up in the upload's slot.
            yield return Until(() => _server.Keyframes.Length == 1 && _capture.Gate.Waiting == 0 && !_capture.KeyframeInFlightForTests, 15f,
                               "the kept keyframe at the server");
            MockScanServer.Keyframe sent = _server.Keyframes[0];
            Assert.AreEqual(session, sent.SessionId);
            CollectionAssert.AreEqual(depth.ToPng(), sent.DepthBytes, "the map, as it was to go");
            Assert.IsTrue(JsonText.TryParse(sent.Meta, out object parsed, out string error), error);
            var meta = (Dictionary<string, object>)parsed;
            Assert.AreEqual(0.0, meta["index"]);
            var intrinsics = (Dictionary<string, object>)meta["intrinsics"];
            Assert.AreEqual("runtime", intrinsics["source"], "the contract's intrinsics fields go with it");
            Assert.AreEqual(true, intrinsics["perFrame"]);
            Assert.AreEqual(500.0, Number(meta, "intrinsics", "fx"), 1e-6);
            Assert.IsTrue(meta.ContainsKey("depth"), sent.Meta);
            Assert.IsFalse(meta.ContainsKey("depthMissing"), sent.Meta);
            Assert.AreEqual(FrameDepth.ArKitSource, ((Dictionary<string, object>)meta["depth"])["source"]);
            Assert.AreEqual(200.0, Number(meta, "depth", "intrinsics", "fx"), 1e-6, "the picture's pinhole scaled to the map");
            Assert.AreEqual(12.5e9, Number(meta, "depth", "timestampNs"), "the picture's own frame");
            Assert.AreEqual(0, _capture.QueueForTests.Count(server, session), "nothing is left on the device");
            Assert.AreEqual(0, _capture.Gate.Failed, "none is lost");

            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "the finalize");
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized);
        }
    }
}

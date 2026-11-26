// ScanCapture end to end in the Editor: generated frames, the real UnityWebRequest uploads and the coroutines, against
// MockScanServer on a loopback port. What a device run adds is the camera and the pose, not the session flow.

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
    public class ScanCaptureFlowTests
    {
        private MockScanServer _server;
        private GameObject _root;
        private Transform _camera;
        private ScanCapture _capture;

        [SetUp]
        public void SetUp()
        {
            _server = new MockScanServer();
            _root = new GameObject("Scan test");
            _camera = new GameObject("Test camera").transform;
            _capture = _root.AddComponent<ScanCapture>();
            _capture.placeholderFrames = true;
            _capture.minIntervalSeconds = 0.1f;
            _capture.minMoveMetres = 0.05f;

            ServiceEndpoints endpoints = ServiceEndpoints.CreateEmpty();
            endpoints.SetAssetValue(CompanionService.ScanServer, _server.BaseUrl);
            endpoints.devCleartextHosts.Add("127.0.0.1");
            var client = new ScanServerClient(endpoints.Resolve(CompanionService.ScanServer), "");
            Assert.IsTrue(client.IsUsable, "the loopback server is allowed in the Editor: " + client.Problem);
            _capture.Configure(CaptureProfile.ForDeviceId("editor"), client, _camera, null);
        }

        [TearDown]
        public void TearDown()
        {
            UnityEngine.Object.Destroy(_root);
            UnityEngine.Object.Destroy(_camera.gameObject);
            _server.Dispose();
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

        /// Moves the camera 10 cm along +Z (Unity) every frame, so every interval a keyframe is due.
        private IEnumerator Walk(int keyframes)
        {
            float deadline = Time.realtimeSinceStartup + 20f;
            while (_server.Keyframes.Length < keyframes)
            {
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("timed out waiting for " + keyframes + " keyframes; status: " + _capture.Status);
                _camera.position += new Vector3(0f, 0f, 0.1f);
                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator AScan_OpensUploadsAndFinalizesASession()
        {
            _capture.StartScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the session to open");
            Assert.AreEqual(1, _server.Sessions.Length);
            string session = _server.Sessions[0];
            Assert.AreEqual(session, _capture.SessionId);

            yield return Walk(3);
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 10f, "the session to finalize");
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized);

            MockScanServer.Keyframe[] keyframes = _server.Keyframes;
            Assert.GreaterOrEqual(keyframes.Length, 3);
            for (int i = 0; i < keyframes.Length; i++)
            {
                MockScanServer.Keyframe kf = keyframes[i];
                Assert.AreEqual(session, kf.SessionId);
                Assert.AreEqual("kf-" + i + ".jpg", kf.ImageName, "the web client's file name");
                Assert.AreEqual("image/jpeg", kf.ImageType);
                Assert.Greater(kf.ImageBytes, 1000, "a JPEG");
                Assert.IsTrue(JsonText.TryParse(kf.Meta, out object parsed, out string error), error);
                var meta = (Dictionary<string, object>)parsed;
                Assert.AreEqual((double)i, meta["index"], "indices count up from 0");
                Assert.AreEqual(0.0, meta["epoch"]);
                Assert.AreEqual("editor", meta["device"]);
                Assert.IsFalse(meta.ContainsKey("scaleMode"), "the Editor's camera is not metric");
                var intrinsics = (Dictionary<string, object>)meta["intrinsics"];
                Assert.AreEqual(1280.0, intrinsics["width"]);
                Assert.AreEqual(720.0, intrinsics["height"]);
                Assert.AreEqual(60.0, (double)intrinsics["fovYDeg"], 1e-3);
                var position = (Dictionary<string, object>)((Dictionary<string, object>)meta["pose"])["position"];
                Assert.LessOrEqual((double)position["z"], 0.0, "Unity's +Z walk is the server's -Z");
            }
            Assert.AreEqual(keyframes.Length, _capture.Gate.Sent);
            Assert.AreEqual(0, _capture.Gate.Failed);
        }

        [UnityTest]
        public IEnumerator Withdrawing_DeletesTheSessionsFrames()
        {
            _capture.StartScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the session to open");
            yield return Walk(1);
            string session = _capture.SessionId;
            _capture.WithdrawConsent();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 10f, "the withdrawal");
            CollectionAssert.AreEqual(new[] { session }, _server.Deleted);
            Assert.IsEmpty(_server.Finalized, "a withdrawn session is not finalized");
            StringAssert.Contains("deleted on the server", _capture.Status);
        }

        [UnityTest]
        public IEnumerator AFailingServer_IsRetried_ThenTheCaptureGoesOn()
        {
            _capture.StartScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the session to open");
            _server.FailNextKeyframes(1); // one 503: the upload's own retry gets the frame through
            yield return Walk(2);
            Assert.AreEqual(0, _capture.Gate.Failed, "a 503 is retried within the upload");
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 10f, "the session to finalize");
            Assert.AreEqual(_server.Keyframes.Length, _capture.Gate.Sent);
        }

        [UnityTest]
        public IEnumerator AnAddressThatDoesNotAnswer_LeavesTheCaptureIdle()
        {
            ServiceEndpoints endpoints = ServiceEndpoints.CreateEmpty();
            endpoints.SetAssetValue(CompanionService.ScanServer, "http://127.0.0.1:9");
            endpoints.devCleartextHosts.Add("127.0.0.1");
            _capture.Configure(CaptureProfile.ForDeviceId("editor"), new ScanServerClient(endpoints.Resolve(CompanionService.ScanServer), ""), _camera, null);
            _capture.StartScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle && _capture.Status.StartsWith("could not open", StringComparison.Ordinal),
                               15f, "the open to fail");
            Assert.IsNull(_capture.SessionId);
        }

        [Test]
        public void PlainHttp_ToAnotherHost_IsRefused()
        {
            ServiceEndpoints endpoints = ServiceEndpoints.CreateEmpty();
            endpoints.SetAssetValue(CompanionService.ScanServer, "http://beta-glass.capybara-ulmer.ts.net:5173");
            var client = new ScanServerClient(endpoints.Resolve(CompanionService.ScanServer), "");
            Assert.IsFalse(client.IsUsable, "only allow-listed LAN hosts may use http, and only in development");
        }
    }
}

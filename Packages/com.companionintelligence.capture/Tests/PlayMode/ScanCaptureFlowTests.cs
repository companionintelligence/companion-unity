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
            // The capture keeps the sessions it has not finalized in the settings store: memory here, never the Editor's
            // own PlayerPrefs.
            ConfigOverrides.Store = new MemorySettingsStore();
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
            // At once, so no coroutine of the capture writes to the settings store after it is reset.
            UnityEngine.Object.DestroyImmediate(_root);
            UnityEngine.Object.Destroy(_camera.gameObject);
            _server.Dispose();
            ConfigOverrides.ResetToDefaults();
            RuntimePermissions.AskerForTests = null;
        }

        /// Permissions whose prompts the test answers, on a clock the test moves.
        private sealed class ScriptedPermissions : IPermissionSystem
        {
            public readonly HashSet<string> Granted = new HashSet<string>();
            public readonly List<PermissionPrompt> Prompts = new List<PermissionPrompt>();
            public double Now;

            public bool IsGranted(string permission) => Granted.Contains(permission);

            public IPermissionPrompt Ask(string permission)
            {
                var prompt = new PermissionPrompt();
                Prompts.Add(prompt);
                return prompt;
            }

            public static ScriptedPermissions InPlaceOfTheDevices()
            {
                var permissions = new ScriptedPermissions();
                RuntimePermissions.AskerForTests = new PermissionAsker(permissions, () => permissions.Now);
                return permissions;
            }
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

        /// A finisher that uploads a tiny GLB with a sidecar, as DetectionPinner uploads a scan.
        private sealed class UploadingFinisher : IScanFinisher
        {
            public string SessionSeen;

            public IEnumerator Finish(string sessionId, ScanServerClient client, Action<ScanFinish> done)
            {
                SessionSeen = sessionId;
                var glb = new byte[] { 0x67, 0x6C, 0x54, 0x46, 2, 0, 0, 0, 12, 0, 0, 0 };
                ApiResult result = default;
                string stored = null;
                yield return client.UploadScan(glb, "quest-scan-test.glb", "{\"sessionId\":\"" + sessionId + "\",\"detectionCount\":2}",
                                               (r, f) =>
                                               {
                                                   result = r;
                                                   stored = f;
                                               });
                done(new ScanFinish
                {
                    GlbFilename = result.Ok ? stored : null,
                    DetectionCount = 2,
                    PoseCount = 7,
                    Status = result.Ok ? "uploaded " + stored : "not uploaded: " + result.Describe(),
                });
            }
        }

        [UnityTest]
        public IEnumerator AFinishedScan_IsUploaded_ThenFinalizedNamingIt()
        {
            var finisher = new UploadingFinisher();
            _capture.Finisher = finisher;
            _capture.StartScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the session to open");
            string session = _capture.SessionId;
            yield return Walk(2);
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "the scan to upload and finalize");

            Assert.AreEqual(session, finisher.SessionSeen);
            MockScanServer.Upload upload = _server.Uploads.Single();
            Assert.AreEqual("quest-scan-test.glb", upload.FileName, "the multipart file name");
            Assert.AreEqual("model/gltf-binary", upload.FileType);
            Assert.AreEqual(12, upload.Bytes.Length);
            Assert.IsTrue(JsonText.TryParse(upload.Metadata, out object metadata, out string error), error);
            Assert.AreEqual(session, ((Dictionary<string, object>)metadata)["sessionId"], "the sidecar names the session");

            Assert.AreEqual(1, _server.FinalizeBodies.Length);
            Assert.IsTrue(JsonText.TryParse(_server.FinalizeBodies[0], out object body, out error), error);
            var finalize = (Dictionary<string, object>)body;
            Assert.AreEqual(upload.StoredName, finalize["glbFilename"], "finalize names the stored GLB");
            Assert.AreEqual(2.0, finalize["detectionCount"]);
            Assert.AreEqual(7.0, finalize["poseCount"]);
            Assert.AreEqual(upload.StoredName, _capture.LastGlbFilename);
            StringAssert.Contains("uploaded", _capture.Status);
            Assert.GreaterOrEqual(_capture.CameraPath.Count, 2, "the walk's path was sampled");

            _capture.WithdrawConsent();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 10f, "the withdrawal");
            CollectionAssert.AreEqual(new[] { upload.StoredName }, _server.DeletedScans, "withdrawing deletes the uploaded scan");
            CollectionAssert.AreEqual(new[] { session }, _server.Deleted, "and the session's frames");
            StringAssert.Contains("model are deleted", _capture.Status);
            Assert.IsNull(_capture.LastGlbFilename);
        }

        private static ScanServerClient ClientFor(MockScanServer server)
        {
            ServiceEndpoints endpoints = ServiceEndpoints.CreateEmpty();
            endpoints.SetAssetValue(CompanionService.ScanServer, server.BaseUrl);
            endpoints.devCleartextHosts.Add("127.0.0.1");
            return new ScanServerClient(endpoints.Resolve(CompanionService.ScanServer), "");
        }

        /// Settings can point the app at another server once a scan is finalized, while that scan can still be withdrawn.
        /// The withdrawal must delete where the scan is, not ask the new server (which answers 404, and 404 counts as gone).
        [UnityTest]
        public IEnumerator WithdrawingAfterTheServerChanged_DeletesOnTheServerTheScanRanOn()
        {
            var finisher = new UploadingFinisher();
            _capture.Finisher = finisher;
            _capture.StartScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the session to open");
            string session = _capture.SessionId;
            yield return Walk(2);
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "the scan to upload and finalize");
            MockScanServer.Upload upload = _server.Uploads.Single();

            var other = new MockScanServer();
            try
            {
                Assert.IsTrue(_capture.SetClient(ClientFor(other)), "the server can change once the scan is finalized");
                Assert.IsTrue(_capture.CanWithdraw, "and the finished scan can still be withdrawn");
                StringAssert.Contains(other.BaseUrl, _capture.ServerAddress, "the next scan goes to the new server");

                _capture.WithdrawConsent();
                yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 10f, "the withdrawal");
                CollectionAssert.AreEqual(new[] { upload.StoredName }, _server.DeletedScans, "the scan is deleted where it was uploaded");
                CollectionAssert.AreEqual(new[] { session }, _server.Deleted, "and so are the session's frames");
                Assert.IsEmpty(other.DeletedScans, "nothing is asked of the new server");
                Assert.IsEmpty(other.Deleted);
                StringAssert.Contains("model are deleted", _capture.Status);
                Assert.IsFalse(_capture.CanWithdraw);

                // The next scan runs, and is withdrawn, on the new server.
                _capture.Finisher = null;
                _capture.StartScan();
                yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the next session to open");
                string next = _capture.SessionId;
                CollectionAssert.AreEqual(new[] { next }, other.Sessions);
                _capture.WithdrawConsent();
                yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 10f, "the second withdrawal");
                CollectionAssert.AreEqual(new[] { next }, other.Deleted, "a session is withdrawn on its own server");
            }
            finally
            {
                other.Dispose();
            }
        }

        /// Uploads as UploadingFinisher does, then holds its answer until the test lets it go: the scan is on the server
        /// when consent is withdrawn, and the capture does not know its name yet.
        private sealed class HeldFinisher : IScanFinisher
        {
            public bool Uploaded;
            public bool Release;

            public IEnumerator Finish(string sessionId, ScanServerClient client, Action<ScanFinish> done)
            {
                ApiResult result = default;
                string stored = null;
                yield return client.UploadScan(new byte[] { 0x67, 0x6C, 0x54, 0x46, 2, 0, 0, 0, 12, 0, 0, 0 }, "quest-scan-held.glb", "{}",
                                               (r, f) =>
                                               {
                                                   result = r;
                                                   stored = f;
                                               });
                Uploaded = true;
                while (!Release) yield return null;
                done(new ScanFinish { GlbFilename = result.Ok ? stored : null, DetectionCount = 0, PoseCount = 1 });
            }
        }

        [UnityTest]
        public IEnumerator AScanUploadedAsConsentIsWithdrawn_IsDeletedToo()
        {
            var finisher = new HeldFinisher();
            _capture.Finisher = finisher;
            _capture.StartScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the session to open");
            string session = _capture.SessionId;
            yield return Walk(1);
            _capture.StopScan();
            yield return Until(() => finisher.Uploaded, 20f, "the scan's upload");
            Assert.AreEqual(1, _server.Uploads.Length);

            _capture.WithdrawConsent();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 10f, "the withdrawal");
            CollectionAssert.AreEqual(new[] { session }, _server.Deleted, "the session's frames go at once");
            Assert.IsEmpty(_server.DeletedScans, "the withdrawal could not name the scan yet");

            finisher.Release = true;
            yield return Until(() => _server.DeletedScans.Length == 1, 10f, "the late scan's deletion");
            Assert.AreEqual(_server.Uploads[0].StoredName, _server.DeletedScans[0]);
            Assert.IsEmpty(_server.Finalized, "a withdrawn session is not finalized");
            Assert.IsNull(_capture.LastGlbFilename);
        }

        /// Records a finished scan with an UploadingFinisher, and waits for it to be finalized: the state a person is in when
        /// they look at their tags and change one.
        private IEnumerator FinishAScan(Action<string, MockScanServer.Upload> done)
        {
            _capture.Finisher = new UploadingFinisher();
            _capture.StartScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the session to open");
            string session = _capture.SessionId;
            yield return Walk(2);
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "the scan to upload and finalize");
            done(session, _server.Uploads.Single());
        }

        [UnityTest]
        public IEnumerator AChangedScan_IsSentAgain_AndTheEarlierCopyIsReplaced()
        {
            string session = null;
            MockScanServer.Upload first = null;
            yield return FinishAScan((s, u) =>
            {
                session = s;
                first = u;
            });
            Assert.AreEqual(first.StoredName, _capture.LastGlbFilename);
            Assert.IsTrue(_capture.HasScanToResave, "from Stop until the next Start, the scan can be sent again");
            Assert.IsTrue(_capture.CanResave);

            _capture.ResaveScan();
            Assert.IsTrue(_capture.IsResaving);
            Assert.IsFalse(_capture.CanResave, "one at a time");
            _capture.StartScan();
            Assert.AreEqual(ScanCapture.Phase.Idle, _capture.CurrentPhase, "a new scan waits for the changes to be sent");
            StringAssert.Contains("still being sent", _capture.Status);
            yield return Until(() => !_capture.IsResaving, 20f, "the scan to be sent again");

            Assert.AreEqual(2, _server.Uploads.Length, "the scan is uploaded anew");
            string second = _server.Uploads[1].StoredName;
            Assert.AreNotEqual(first.StoredName, second);
            Assert.AreEqual(second, _capture.LastGlbFilename, "the copy the session names now");
            Assert.AreEqual(2, _server.FinalizeBodies.Length, "the session is finalized again");
            StringAssert.Contains(second, _server.FinalizeBodies[1], "naming the new copy");
            CollectionAssert.AreEqual(new[] { first.StoredName }, _server.DeletedScans, "and only then is the earlier copy deleted");
            Assert.IsEmpty(_server.Deleted, "the session's frames stay");
            StringAssert.Contains("saved in the scan", _capture.Status);
            Assert.IsTrue(_capture.CanResave, "and a later change can be sent too");

            // A withdrawal now deletes the one copy the server holds, and the session's frames.
            _capture.WithdrawConsent();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 10f, "the withdrawal");
            CollectionAssert.AreEqual(new[] { first.StoredName, second }, _server.DeletedScans);
            CollectionAssert.AreEqual(new[] { session }, _server.Deleted);
            Assert.IsFalse(_capture.HasScanToResave, "a withdrawn scan has nothing to send");
        }

        [UnityTest]
        public IEnumerator AChangedScanThatCannotBeFinalized_StaysBesideTheFirst_UntilAFinalizeNamesIt()
        {
            string session = null;
            MockScanServer.Upload first = null;
            yield return FinishAScan((s, u) =>
            {
                session = s;
                first = u;
            });

            _server.FailNextFinalizes(1);
            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "the attempt to end");

            string second = _server.Uploads[1].StoredName;
            Assert.IsEmpty(_server.DeletedScans, "the changes are in the new copy, and the session still names the first");
            Assert.AreEqual(second, _capture.LastGlbFilename);
            StringAssert.StartsWith("your changes are uploaded, but the session could not be updated", _capture.Status);
            PendingFinalize pending = ScanCapture.Pending.Find(session);
            Assert.AreEqual(second, pending.GlbFilename, "the next launch names the new copy");
            CollectionAssert.AreEqual(new[] { first.StoredName }, pending.Replaced);
            Assert.IsTrue(_capture.LastChangesWait);
            Assert.IsFalse(_capture.LastFinalizeFailed, "the scan is finalized still");

            // Another change before that goes up with them, and then both older copies go.
            Assert.IsTrue(_capture.CanResave);
            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "the scan to be sent again");
            string third = _server.Uploads[2].StoredName;
            StringAssert.Contains(third, _server.FinalizeBodies.Last());
            CollectionAssert.AreEqual(new[] { first.StoredName, second }, _server.DeletedScans);
            Assert.AreEqual(third, _capture.LastGlbFilename);
            Assert.IsFalse(_capture.LastFinalizeFailed);
            Assert.IsFalse(_capture.LastChangesWait);
            Assert.IsNull(ScanCapture.Pending.Find(session));
        }

        [UnityTest]
        public IEnumerator AChangedScanTheServerRefusesToFinalize_LeavesTheScanAsItWas()
        {
            string session = null;
            MockScanServer.Upload first = null;
            yield return FinishAScan((s, u) =>
            {
                session = s;
                first = u;
            });

            _server.FailNextFinalizes(1, 400); // it would refuse the same again
            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "the attempt to end");

            Assert.AreEqual(2, _server.Uploads.Length, "the new copy was uploaded");
            Assert.AreEqual(first.StoredName, _capture.LastGlbFilename, "but the session still names the first");
            CollectionAssert.AreEqual(new[] { _server.Uploads[1].StoredName }, _server.DeletedScans, "so the new copy, which nothing names, goes");
            Assert.IsNull(ScanCapture.Pending.Find(session), "and the next launch has nothing to finalize");
            Assert.IsFalse(_capture.LastFinalizeFailed);
            StringAssert.StartsWith("your changes are not saved yet, and the session could not be updated: ", _capture.Status, "nor kept on the device");
            Assert.IsTrue(_capture.CanResave, "and the changes can be sent again");
        }

        [UnityTest]
        public IEnumerator AnEarlierCopyThatCannotBeDeleted_IsDeletedByTheWithdrawal()
        {
            MockScanServer.Upload first = null;
            yield return FinishAScan((s, u) => first = u);

            _server.FailNextScanDeletes(1);
            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "the scan to be sent again");
            string second = _server.Uploads[1].StoredName;
            Assert.AreEqual(second, _capture.LastGlbFilename);
            Assert.IsEmpty(_server.DeletedScans, "the earlier copy could not be deleted");
            StringAssert.Contains("earlier copy is still on the server", _capture.Status);

            _capture.WithdrawConsent();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 10f, "the withdrawal");
            CollectionAssert.AreEquivalent(new[] { first.StoredName, second }, _server.DeletedScans, "no copy of a withdrawn scan is left");
            StringAssert.Contains("model are deleted", _capture.Status);
        }

        [UnityTest]
        public IEnumerator ThereIsNothingToSendAgain_BeforeAScan_WhileItRecords_Or_WithoutAFinisher()
        {
            Assert.IsFalse(_capture.HasScanToResave, "no scan yet");
            _capture.ResaveScan();
            Assert.IsFalse(_capture.IsResaving);

            _capture.StartScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the session to open");
            Assert.IsFalse(_capture.HasScanToResave, "a scan that records is not finished");
            yield return Walk(1);
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 10f, "the session to finalize");
            Assert.IsFalse(_capture.HasScanToResave, "a scan with no finisher built no model to send again");
            Assert.IsFalse(_capture.CanResave);
        }

        [UnityTest]
        public IEnumerator WithoutAFinisher_FinalizeSendsTheEmptyBody()
        {
            _capture.StartScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the session to open");
            yield return Walk(1);
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 10f, "the session to finalize");
            CollectionAssert.AreEqual(new[] { "{}" }, _server.FinalizeBodies);
            Assert.IsEmpty(_server.Uploads);
        }

        [UnityTest]
        public IEnumerator ARefusedCamera_OpensNoSession_AndSaysWhy()
        {
            // A phone's profile, with the Editor's generated frames standing in for ARCore's. The phone emulator run of
            // 2026-12-01 recorded a scan that sent nothing with the camera refused.
            yield return RefusedCameraOpensNoSession("android", CaptureProfile.AndroidCamera);
        }

        [UnityTest]
        [Category("iPhone")]
        public IEnumerator ARefusedCameraOnAnIphone_OpensNoSession_AndSaysWhy()
        {
            // The iPhone's camera is asked for before the session opens, as Unity's user authorization (review 2026-12-02,
            // U-03): iOS asked on the camera's first use, after the session was open, so a refusal sent nothing.
            yield return RefusedCameraOpensNoSession("ios", CaptureProfile.IosCamera);
        }

        private IEnumerator RefusedCameraOpensNoSession(string device, string permission)
        {
            _capture.Configure(CaptureProfile.ForDeviceId(device), ClientFor(_server), _camera, null);
            RuntimePermissions.RefusedForTests.Add(permission);
            try
            {
                _capture.StartScan();
                yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle && _capture.Status == ScanCapture.CameraRefusedStatus,
                                   10f, "the refusal");
                Assert.IsEmpty(_server.Sessions, "no session is opened");
                Assert.IsFalse(_capture.CanWithdraw, "and there is nothing to withdraw");
            }
            finally
            {
                RuntimePermissions.RefusedForTests.Clear();
            }

            // Allowed again, the next Start records.
            _capture.StartScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the session to open");
            Assert.AreEqual(1, _server.Sessions.Length);
        }

        [UnityTest]
        public IEnumerator ACameraPromptTheSystemCloses_IsNotARefusal_AndStartAsksAgain()
        {
            // On an XREAL Aura the system's thermal emergency closed the open camera prompt, and Scan said the camera was
            // refused although nobody had answered (2026-12-03).
            ScriptedPermissions permissions = ScriptedPermissions.InPlaceOfTheDevices();
            _capture.Configure(CaptureProfile.ForDeviceId("android"), ClientFor(_server), _camera, null);

            _capture.StartScan();
            yield return Until(() => _capture.AwaitingPermission == CaptureProfile.AndroidCamera, 10f, "the wait for the prompt");
            Assert.AreEqual(ScanCapture.Phase.Preparing, _capture.CurrentPhase);
            Assert.AreEqual(ScanCapture.CameraWaitingStatus, _capture.Status, "a phone's prompt is on its screen");

            permissions.Prompts[0].Settle(PromptAnswer.Closed);
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 10f, "the start to end");
            yield return null;
            Assert.AreEqual(ScanCapture.CameraUnansweredStatus, _capture.Status);
            Assert.IsNull(_capture.AwaitingPermission);
            Assert.IsEmpty(_server.Sessions, "no session is opened");

            _capture.StartScan();
            yield return Until(() => permissions.Prompts.Count == 2, 10f, "the prompt asked again");
            permissions.Granted.Add(CaptureProfile.AndroidCamera);
            permissions.Prompts[1].Settle(PromptAnswer.Allowed);
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the session to open");
            Assert.AreEqual(1, _server.Sessions.Length);
        }

        [UnityTest]
        public IEnumerator OnAnAura_TheWaitSaysWhereThePromptMayBe_AndAPromptThatTimedOutIsWaitedForAgain()
        {
            // The immersive app's camera prompt was drawn on the puck's built-in screen: in the glasses, "Connecting…"
            // seemed frozen, and after 60 s the camera was reported refused (2026-12-03).
            ScriptedPermissions permissions = ScriptedPermissions.InPlaceOfTheDevices();
            CaptureProfile aura = CaptureProfile.ForDeviceId("aura");
            _capture.Configure(aura, ClientFor(_server), _camera, null);

            _capture.StartScan();
            yield return Until(() => _capture.AwaitingPermission == CaptureProfile.AndroidCamera, 10f, "the wait for the prompt");
            StringAssert.StartsWith(ScanCapture.CameraWaitingStatus, _capture.Status);
            StringAssert.Contains("on the puck's own screen, not in the glasses", _capture.Status);

            permissions.Now += PermissionAsker.WaitSeconds;
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 10f, "the wait to run out");
            yield return null;
            Assert.AreEqual(ScanCapture.CameraUnansweredStatusFor(aura), _capture.Status);
            StringAssert.Contains("on the puck's own screen", _capture.Status);

            // The prompt may still be open: the next Start waits for it again rather than queueing a second behind it.
            _capture.StartScan();
            yield return Until(() => _capture.AwaitingPermission != null, 10f, "the wait");
            Assert.AreEqual(1, permissions.Prompts.Count);

            permissions.Prompts[0].Settle(PromptAnswer.Refused);
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 10f, "the refusal");
            Assert.AreEqual(ScanCapture.CameraRefusedStatus, _capture.Status);
            Assert.IsEmpty(_server.Sessions);
        }

        [UnityTest]
        public IEnumerator WhatStartAlsoAsks_ComesAfterTheCamera_AndTheScanStartsWhateverItComesTo()
        {
            // The Scan app asks again for the room's permissions nobody answered at launch, before the scan records.
            ScriptedPermissions permissions = ScriptedPermissions.InPlaceOfTheDevices();
            CaptureProfile aura = CaptureProfile.ForDeviceId("aura");
            _capture.Configure(aura, ClientFor(_server), _camera, null);
            _capture.AlsoAsk = () => new[] { CaptureProfile.AndroidXrHandTracking };
            PermissionOutcome answered = null;
            _capture.PermissionsAnswered += outcome => answered = outcome;

            _capture.StartScan();
            yield return Until(() => _capture.AwaitingPermission == CaptureProfile.AndroidCamera, 10f, "the camera's wait");
            permissions.Prompts[0].Settle(PromptAnswer.Closed);
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 10f, "the start to end");
            yield return null;
            Assert.AreEqual(1, permissions.Prompts.Count, "nothing else is asked for without the camera");

            _capture.StartScan();
            yield return Until(() => permissions.Prompts.Count == 2, 10f, "the camera asked again");
            permissions.Granted.Add(CaptureProfile.AndroidCamera);
            permissions.Prompts[1].Settle(PromptAnswer.Allowed);
            yield return Until(() => _capture.AwaitingPermission == CaptureProfile.AndroidXrHandTracking, 10f, "the other wait");
            Assert.AreEqual(ScanCapture.WithPromptPlace(ScanCapture.PermissionWaitingStatus, aura), _capture.Status);
            Assert.IsEmpty(_server.Sessions, "no session while a prompt is waited for");

            permissions.Prompts[2].Settle(PromptAnswer.Closed);
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the session to open");
            CollectionAssert.AreEqual(new[] { CaptureProfile.AndroidCamera }, answered.Granted);
            CollectionAssert.AreEqual(new[] { CaptureProfile.AndroidXrHandTracking }, answered.Unanswered);
        }

        [Test]
        public void TheCameraEachDeviceNeeds_IsNamed()
        {
            Assert.AreEqual(CaptureProfile.HorizonHeadsetCamera, CaptureProfile.ForDeviceId("quest3").CameraPermission);
            Assert.AreEqual(CaptureProfile.AndroidCamera, CaptureProfile.ForDeviceId("android").CameraPermission);
            Assert.AreEqual(CaptureProfile.AndroidCamera, CaptureProfile.ForDeviceId("aura").CameraPermission);
            Assert.AreEqual(CaptureProfile.IosCamera, CaptureProfile.ForDeviceId("ios").CameraPermission);
            Assert.IsNull(CaptureProfile.ForDeviceId("editor").CameraPermission, "generated frames need no camera");
            Assert.IsFalse(ScanCapture.CameraAmong(CaptureProfile.ForDeviceId("quest3"), new[] { CaptureProfile.AndroidCamera }),
                           "the Quest's frames come with its headset camera permission");
        }

        [UnityTest]
        public IEnumerator Withdrawing_DeletesTheSessionsFrames()
        {
            _capture.StartScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the session to open");
            yield return Walk(1);
            string session = _capture.SessionId;
            _capture.WithdrawConsent();
            StringAssert.StartsWith("withdrawing consent: deleting", _capture.Status, "the press is answered at once, before the delete");
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 10f, "the withdrawal");
            CollectionAssert.AreEqual(new[] { session }, _server.Deleted);
            Assert.IsEmpty(_server.Finalized, "a withdrawn session is not finalized");
            StringAssert.Contains("deleted on the server", _capture.Status);
        }

        [UnityTest]
        [Category("iPhone")]
        public IEnumerator WithdrawWhileANewScanAsksPermission_CancelsOnlyTheStart()
        {
            string session = null;
            MockScanServer.Upload upload = null;
            yield return FinishAScan((s, u) =>
            {
                session = s;
                upload = u;
            });
            ScriptedPermissions permissions = ScriptedPermissions.InPlaceOfTheDevices();
            _capture.Configure(CaptureProfile.ForDeviceId("android"), ClientFor(_server), _camera, null);

            _capture.StartScan();
            yield return Until(() => _capture.AwaitingPermission == CaptureProfile.AndroidCamera, 10f, "the wait for the prompt");
            Assert.IsTrue(_capture.CanWithdraw);
            _capture.WithdrawConsent();

            Assert.AreEqual(ScanCapture.Phase.Idle, _capture.CurrentPhase, "the start is cancelled, and nothing is withdrawn");
            Assert.IsTrue(_capture.StartCancelled);
            Assert.AreEqual("the new scan was cancelled before it started; the scan before it is unchanged", _capture.Status);
            Assert.IsNull(_capture.AwaitingPermission);
            Assert.AreEqual(session, _capture.SessionId);
            Assert.AreEqual(upload.StoredName, _capture.LastGlbFilename);
            Assert.IsTrue(_capture.CanWithdraw, "the scan before it can still be withdrawn");
            Assert.IsTrue(_capture.CancelledStartEnding, "and waits to be sent again until the start has ended");

            _capture.StartScan(); // the cancelled start still waits for its prompt
            Assert.AreEqual(ScanCapture.Phase.Idle, _capture.CurrentPhase);
            StringAssert.Contains("still ending", _capture.Status);

            permissions.Granted.Add(CaptureProfile.AndroidCamera);
            permissions.Prompts[0].Settle(PromptAnswer.Allowed);
            yield return Until(() => _capture.HasScanToResave, 10f, "the cancelled start to end");
            Assert.IsFalse(_capture.CancelledStartEnding);
            Assert.AreEqual(1, _server.Sessions.Length, "no session is opened for the cancelled start");
            Assert.IsFalse(_server.Authorizations.Any(a => a.Key.StartsWith("DELETE ", StringComparison.Ordinal)), "and nothing is deleted");
            Assert.IsEmpty(ScanCapture.Withdrawals.All());

            _capture.StartScan();
            Assert.IsFalse(_capture.StartCancelled);
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the next session to open");
        }

        [UnityTest]
        [Category("iPhone")]
        public IEnumerator WithdrawWhileANewSessionOpens_DeletesOnlyThatSession()
        {
            string session = null;
            MockScanServer.Upload upload = null;
            yield return FinishAScan((s, u) =>
            {
                session = s;
                upload = u;
            });

            _server.HoldSessions = true;
            _capture.StartScan();
            yield return Until(() => _server.HeldSessions == 1, 10f, "the next session to be opened");
            Assert.AreEqual(ScanCapture.Phase.Opening, _capture.CurrentPhase);
            var said = new List<string>();
            _capture.Changed += () => said.Add(_capture.Status);
            _capture.WithdrawConsent();
            Assert.AreEqual(ScanCapture.Phase.Idle, _capture.CurrentPhase);

            _server.HoldSessions = false;
            yield return Until(() => _capture.HasScanToResave, 10f, "the cancelled start to end");
            string opened = _server.Sessions[1];
            CollectionAssert.AreEqual(new[] { opened }, _server.Deleted, "only the new session is deleted");
            Assert.IsEmpty(_server.DeletedScans, "the scan before it stays");
            Assert.AreEqual(session, _capture.SessionId);
            Assert.AreEqual(upload.StoredName, _capture.LastGlbFilename);
            Assert.IsEmpty(ScanCapture.Withdrawals.All());
            Assert.IsNull(ScanCapture.Pending.Find(opened), "the new session is not to be finalized");
            foreach (string line in said) StringAssert.DoesNotContain("withdrawn", line);
        }

        [UnityTest]
        [Category("iPhone")]
        public IEnumerator ACancelledStartsSessionDeletedLater_SaysNothingOfTheScanBefore()
        {
            yield return FinishAScan((s, u) => { });
            _server.HoldSessions = true;
            _capture.StartScan();
            yield return Until(() => _server.HeldSessions == 1, 10f, "the next session to be opened");
            // Refused once (409), so it is confirmed by a delete asked again; and by a server whose session delete says
            // nothing of scans, which for a session that never had a frame is all of it.
            _server.RefuseNextDeletes(1);
            _server.SessionDeleteWithoutScans = true;
            var said = new List<string>();
            _capture.Changed += () => said.Add(_capture.Status);
            _capture.WithdrawConsent();
            _server.HoldSessions = false;

            yield return Until(() => _capture.Status.Contains("confirms now"), 10f, "the delete asked again");
            Assert.AreEqual("the server confirms now that the session opened for the cancelled scan is deleted", _capture.Status);
            CollectionAssert.AreEqual(new[] { _server.Sessions[1] }, _server.Deleted);
            Assert.IsEmpty(ScanCapture.Withdrawals.All());
            foreach (string line in said)
            {
                StringAssert.DoesNotContain("withdrawn", line);
                StringAssert.DoesNotContain("too old", line);
            }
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
            endpoints.SetAssetValue(CompanionService.ScanServer, "http://scan.example.ts.net:5173");
            var client = new ScanServerClient(endpoints.Resolve(CompanionService.ScanServer), "");
            Assert.IsFalse(client.IsUsable, "only allow-listed LAN hosts may use http, and only in development");
        }
    }
}

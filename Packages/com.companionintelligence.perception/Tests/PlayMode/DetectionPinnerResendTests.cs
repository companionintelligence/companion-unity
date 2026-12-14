// DetectionPinner with a real ScanCapture, as the Scan app wires them, in the Editor: generated frames, no detector and no
// room, MockScanServer on a loopback port, and the scans' folders and queued keyframes in a temporary folder. A scan's
// model the server has not taken is kept on the device, and sent again from there, in this run or at the next launch. So is
// a walk still recording: it is kept now and then and on the way to the background, and sent at the next launch when the
// app ends before Stop.

using System;
using System.Collections;
using System.IO;
using System.Linq;
using Companion.Capture;
using Companion.Capture.Tests.PlayMode;
using Companion.Core.Devices;
using Companion.Core.Settings;
using Companion.Core.UI;
using Companion.Perception.Export;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Companion.Perception.Tests.PlayMode
{
    [Category("iPhone")]
    public class DetectionPinnerResendTests
    {
        private MockScanServer _server;
        private GameObject _host;
        private Transform _camera;
        private ScanCapture _capture;
        private DetectionPinner _pinner;
        private string _root;
        private string _queueBefore;

        [SetUp]
        public void SetUp()
        {
            ConfigOverrides.Store = new MemorySettingsStore();
            ConfigOverrides.EnvironmentReader = _ => null;
            _root = Path.Combine(Path.GetTempPath(), "companion-scan-resend-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            DetectionPinner.SessionsRootForTests = _root;
            _queueBefore = ScanCapture.QueueFolderForTests;
            ScanCapture.QueueFolderForTests = Path.Combine(_root, "keyframe-queue");
            _server = new MockScanServer();
            _camera = new GameObject("Test camera").transform;
            Launch();
        }

        /// The capture and the pinner, set up as the Scan app sets them up when it starts.
        private void Launch()
        {
            _host = new GameObject("Pinner test");
            _capture = _host.AddComponent<ScanCapture>();
            _capture.placeholderFrames = true;
            _capture.minIntervalSeconds = 0.1f;
            _capture.minMoveMetres = 0.05f;
            _pinner = _host.AddComponent<DetectionPinner>();
            _capture.Models = _pinner;
            _capture.Configure(CaptureProfile.ForDeviceId("editor"), Client(), _camera, null);
            _pinner.Configure(_capture, null, null, null, null, null, null, UiTheme.For(DisplayKind.VideoPassthrough));
        }

        /// The app ends, wherever the scan is, and its pins with it. What it kept on the device and its settings stay.
        private void Close()
        {
            UnityEngine.Object.DestroyImmediate(_host);
            for (GameObject pins = GameObject.Find("Pins"); pins != null; pins = GameObject.Find("Pins")) UnityEngine.Object.DestroyImmediate(pins);
        }

        [TearDown]
        public void TearDown()
        {
            // At once, so no coroutine of theirs writes to the settings store or the folders after they are reset.
            Close();
            UnityEngine.Object.Destroy(_camera.gameObject);
            ScanCapture.WaitingRetrySecondsForTests = null;
            DetectionPinner.KeepSecondsForTests = null;
            DetectionPinner.SessionsRootForTests = null;
            ScanCapture.QueueFolderForTests = _queueBefore;
            _server.Dispose();
            ConfigOverrides.ResetToDefaults();
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }

        [UnityTest]
        public IEnumerator AStartCancelledByWithdraw_LeavesThePreviousScansFolder()
        {
            _capture.StartScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the session to open");
            string session = _capture.SessionId;
            yield return Walk(1);
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "the scan to upload and finalize");
            string folder = Path.Combine(_root, session);
            Assert.AreEqual(1, Directory.GetFiles(folder, "*.glb").Length, "the scan's copy on the device");

            _server.HoldSessions = true;
            _capture.StartScan();
            yield return Until(() => _server.HeldSessions == 1, 10f, "the next session to be opened");
            Assert.AreEqual(ScanCapture.Phase.Opening, _capture.CurrentPhase);
            _capture.WithdrawConsent();
            _server.HoldSessions = false;
            yield return Until(() => _server.Deleted.Length == 1, 10f, "the cancelled scan's session to be deleted");

            Assert.IsTrue(Directory.Exists(folder), "the scan before keeps its folder");
            Assert.AreEqual(1, Directory.GetFiles(folder, "*.glb").Length, "and its copy of the scan");
            CollectionAssert.AreEqual(new[] { _server.Sessions[1] }, _server.Deleted, "only the new session is deleted");
            Assert.IsEmpty(_server.DeletedScans);
        }

        [UnityTest]
        public IEnumerator AScanWhoseUploadFailsAtStop_IsSentByItself()
        {
            ScanCapture.WaitingRetrySecondsForTests = 1f;
            _server.FailNextScanUploads(UploadPolicy.Attempts);
            string session = null;
            yield return RecordAndStop(s => session = s);

            string folder = Path.Combine(_root, session);
            Assert.AreEqual(DetectionPinner.ExportStep.Failed, _pinner.Export);
            Assert.IsTrue(SessionFolders.IsNotUploaded(folder), "the folder holds the only copy");
            Assert.AreEqual(Path.GetFileName(Directory.GetFiles(folder, "*.glb").Single()), ScanCapture.Pending.Find(session)?.ModelFile,
                            "and the capture knows that copy is owed");
            Assert.IsEmpty(_server.Finalized);

            yield return Until(() => _pinner.Export == DetectionPinner.ExportStep.Uploaded && !_capture.LastFinalizeFailed, 20f,
                               "the model to go up and the session to be finalized");
            MockScanServer.Upload upload = _server.Uploads.Single();
            AssertFinalizedNaming(session, upload.StoredName);
            Assert.AreEqual(upload.StoredName, _pinner.UploadedFile);
            Assert.IsFalse(_pinner.HasUnsavedEdits);
            Assert.IsFalse(SessionFolders.IsNotUploaded(folder));
            Assert.IsNull(ScanCapture.Pending.Find(session));
        }

        [UnityTest]
        public IEnumerator AFailedUpload_ThenTheAppCloses_IsSentAtTheNextLaunch()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f; // nothing is sent again before the app closes
            _server.FailNextScanUploads(UploadPolicy.Attempts);
            string session = null;
            yield return RecordAndStop(s => session = s);
            Assert.IsEmpty(_server.Uploads);
            Close();

            Launch();
            yield return Until(() => ScanCapture.Pending.Find(session) == null, 20f, "the model to go up and the session to be finalized");
            AssertFinalizedNaming(session, _server.Uploads.Single().StoredName);
            Assert.IsFalse(SessionFolders.IsNotUploaded(Path.Combine(_root, session)));
        }

        [UnityTest]
        public IEnumerator AScanTheServerRefusesAtStop_IsFinalizedWithoutItsModel_AndNotSentAgain()
        {
            // The refusal counts as the server's own by its body, which the pinner hands on (ScanFinish.UploadBody).
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _server.ScanUploadStatus = 400;
            string session = null;
            yield return RecordAndStop(s => session = s);

            Assert.AreEqual(DetectionPinner.ExportStep.Failed, _pinner.Export);
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized);
            Assert.IsFalse(JsonText.TryGetString(_server.FinalizeBodies.Single(), "glbFilename", out string named), "it names " + named);
            Assert.IsNull(ScanCapture.Pending.Find(session), "nothing is sent again");
            Assert.IsTrue(SessionFolders.IsNotUploaded(Path.Combine(_root, session)), "the folder holds the only copy");
        }

        [UnityTest]
        public IEnumerator AFinishedScansChange_WhoseUploadFails_IsSentByItself()
        {
            ScanCapture.WaitingRetrySecondsForTests = 1f;
            string session = null;
            yield return Record(s => session = s);
            string chair = _pinner.AddManualTag("chair", new Vector3(0f, 0f, 1f), Vector3.up);
            yield return Walk(2);
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "the scan to be stopped");
            string first = _server.Uploads.Single().StoredName;
            string folder = Path.Combine(_root, session);
            Assert.IsFalse(SessionFolders.IsNotUploaded(folder));

            Assert.IsTrue(_pinner.Delete(chair));
            _server.FailNextScanUploads(UploadPolicy.Attempts);
            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "the change to be tried");
            Assert.AreEqual(DetectionPinner.ExportStep.Failed, _pinner.Export);
            Assert.IsTrue(_pinner.HasUnsavedEdits);
            Assert.IsTrue(SessionFolders.IsNotUploaded(folder), "the folder holds the only copy of the change");

            yield return Until(() => _server.DeletedScans.Length > 0, 20f, "the change, its finalize, then the first copy's delete");
            MockScanServer.Upload changed = _server.Uploads.Last();
            StringAssert.DoesNotContain("\"chair\"", changed.Metadata);
            Assert.IsTrue(JsonText.TryGetString(_server.FinalizeBodies.Last(), "glbFilename", out string named));
            Assert.AreEqual(changed.StoredName, named);
            CollectionAssert.AreEqual(new[] { first }, _server.DeletedScans);
            Assert.AreEqual(DetectionPinner.ExportStep.Uploaded, _pinner.Export);
            Assert.IsFalse(_pinner.HasUnsavedEdits);
            Assert.IsFalse(SessionFolders.IsNotUploaded(folder));
            Assert.IsNull(ScanCapture.Pending.Find(session));
        }

        [UnityTest]
        public IEnumerator AChangeTheServerDoesNotKeep_StaysOnTheDevice([Values("no session", "no session, and no scan before", "refused")] string why)
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            string session = null;
            yield return Record(s => session = s);
            string chair = _pinner.AddManualTag("chair", new Vector3(0f, 0f, 1f), Vector3.up);
            yield return Walk(2);
            if (why == "no session, and no scan before") _server.FailNextScanUploads(UploadPolicy.Attempts); // Stop's
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "the scan to be stopped");
            if (why == "refused") _server.FailNextFinalizes(1, 400);
            else yield return Client().DeleteSession(session, _ => { }); // deleted on the server since

            Assert.IsTrue(_pinner.Delete(chair));
            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "the change to be sent");
            CollectionAssert.AreEqual(new[] { _server.Uploads.Last().StoredName }, _server.DeletedScans, "the changed copy, which nothing names");
            StringAssert.StartsWith("your changes are kept on this device, but ", _capture.Status);

            // Ten newer scans, or 30 days, take the folder of a scan the server has.
            string folder = Path.Combine(_root, session);
            Assert.IsTrue(SessionFolders.IsNotUploaded(folder), "the folder holds the only copy");
            SessionFolders.Prune(_root, "sess-later", DateTime.UtcNow.AddDays(SessionFolders.MaxAgeDays + 1));
            Assert.AreEqual(1, Directory.GetFiles(folder, "*.glb").Length);
        }

        [UnityTest]
        public IEnumerator AnEarlierScansModelLandingLater_LeavesTheLaterScansExportAlone()
        {
            string earlier = null;
            yield return RecordAndStop(s => earlier = s);
            _capture.StartScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the next session to open");

            _pinner.Uploaded(earlier, "ios-scan-2026-12-02T12-00-00.glb", "ios-scan-2026-12-02T12-00-00.glb");

            Assert.AreEqual(DetectionPinner.ExportStep.None, _pinner.Export);
            Assert.IsNull(_pinner.UploadedFile);
        }

        [UnityTest]
        public IEnumerator AWalkCutOff_IsSavedAsAScanAtTheNextLaunch()
        {
            string session = null;
            yield return Record(s => session = s);
            yield return Walk(2);
            Assert.IsNotNull(_pinner.AddManualTag("chair", new Vector3(0f, 0f, 1f), Vector3.up));
            _pinner.KeepWalkForTests();
            Close(); // the app ends, without a Stop
            Assert.IsEmpty(_server.Uploads);

            Launch();
            yield return Until(() => ScanCapture.Pending.Find(session) == null, 20f, "the walk's model to go up and the session to be finalized");
            MockScanServer.Upload upload = _server.Uploads.Single();
            Assert.IsTrue(JsonText.TryGetString(upload.Metadata, "sessionId", out string named), upload.Metadata);
            Assert.AreEqual(session, named);
            StringAssert.Contains("\"chair\"", upload.Metadata);
            AssertFinalizedNaming(session, upload.StoredName);
            StringAssert.Contains("\"detectionCount\":1,\"poseCount\":", _server.FinalizeBodies.Single());
            Assert.IsFalse(SessionFolders.IsNotUploaded(Path.Combine(_root, session)));
        }

        [UnityTest]
        public IEnumerator AWalkCutOffAndThenSent_IsNotTakenForAnEarlierVersionsCopy()
        {
            // On a device with no folders marked yet: the first prune marks each unmarked folder that holds a model as one
            // an earlier version left, which is never pruned.
            string cutOff = null;
            yield return Record(s => cutOff = s);
            yield return Walk(1);
            _pinner.KeepWalkForTests();
            Close(); // the app ends, without a Stop

            Launch();
            yield return Until(() => ScanCapture.Pending.Find(cutOff) == null, 20f, "the walk's model to go up");
            yield return RecordAndStop(_ => { }); // the first Stop of this version on the device, which prunes

            string folder = Path.Combine(_root, cutOff);
            Assert.AreEqual(1, Directory.GetFiles(folder, "*.glb").Length, "its copy is on the device");
            Assert.IsFalse(SessionFolders.IsNotUploaded(folder), "and the server has it");
        }

        [UnityTest]
        public IEnumerator AWalk_IsKeptByItself_WhileItRecords()
        {
            DetectionPinner.KeepSecondsForTests = 0.2f;
            string session = null;
            yield return Record(s => session = s);
            yield return Walk(1);

            yield return Until(() => ScanCapture.Pending.Find(session)?.ModelFile != null, 10f, "a copy of the walk");
            Assert.IsTrue(File.Exists(Path.Combine(_root, session, ScanCapture.Pending.Find(session).ModelFile)));
        }

        [UnityTest]
        public IEnumerator APause_KeepsTheWalk()
        {
            DetectionPinner.KeepSecondsForTests = 600f; // no copy of the walk by itself
            string session = null;
            yield return Record(s => session = s);
            yield return Walk(1);
            Assert.IsNull(ScanCapture.Pending.Find(session).ModelFile, "nothing kept yet");

            _pinner.PauseForTests(true);

            string glb = Directory.GetFiles(Path.Combine(_root, session), "*.glb").Single();
            Assert.IsTrue(File.Exists(Path.ChangeExtension(glb, ".json")));
            Assert.AreEqual(Path.GetFileName(glb), ScanCapture.Pending.Find(session).ModelFile);
            _pinner.PauseForTests(false);
        }

        [UnityTest]
        public IEnumerator AnAppThatEndsBetweenStopAndTheBuild_StillSendsTheWalk()
        {
            DetectionPinner.KeepSecondsForTests = 600f; // no copy of the walk by itself
            string session = null;
            yield return Record(s => session = s);
            yield return Walk(1);
            _server.HoldKeyframes = true; // the next keyframe is still on its way at Stop, so the build waits for it
            yield return Until(() =>
            {
                _camera.position += new Vector3(0f, 0f, 0.1f);
                return _server.HeldKeyframes == 1;
            }, 10f, "a keyframe on its way");
            Assert.IsNotNull(_pinner.AddManualTag("chair", new Vector3(0f, 0f, 1f), Vector3.up));
            _capture.StopScan();
            Assert.AreEqual(ScanCapture.Phase.Finalizing, _capture.CurrentPhase);
            Close(); // the app ends before the model is built
            _server.HoldKeyframes = false;
            Assert.IsEmpty(_server.Uploads);

            Launch();
            yield return Until(() => ScanCapture.Pending.Find(session) == null, 20f, "the walk's model to go up and the session to be finalized");
            MockScanServer.Upload upload = _server.Uploads.Single();
            StringAssert.Contains("\"chair\"", upload.Metadata);
            AssertFinalizedNaming(session, upload.StoredName);
        }

        // Play the same path on slow and fast Editors: advance only when the loopback server has the last pose.
        // Read back the bytes the app actually uploaded. A server and a GLB that both flipped the wrong axis
        // would agree with one another, so check each against the independent Unity-space waypoints.
        [UnityTest]
        public IEnumerator AReplayedCameraWalk_ExportsTheUploadedKeyframesInScanCoordinates()
        {
            Vector3[] path =
            {
                new Vector3(0f, 1.5f, 0f), new Vector3(0.5f, 1.5f, 0f),
                new Vector3(0.5f, 1.25f, 0.75f), new Vector3(-0.25f, 1.5f, 0.75f),
            };
            _server.KeepImages = true;
            _camera.position = path[0];
            string session = null;
            yield return Record(id => session = id);
            for (int i = 0; i < path.Length; i++)
            {
                _camera.position = path[i];
                yield return Until(() => _server.Keyframes.Length > i, 20f, "waypoint " + i);
            }
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "the walk to finish");

            MockScanServer.Upload upload = _server.Uploads.Single();
            AssertFinalizedNaming(session, upload.StoredName);
            Assert.IsTrue(GlbFile.TryRead(upload.Bytes, out GlbFile glb, out string error), error);
            JToken node = glb.Json["nodes"].Single(n => (string)n["name"] == "camera-path");
            JToken primitive = glb.Json["meshes"][(int)node["mesh"]]["primitives"][0];
            Assert.AreEqual(GlbWriter.ModeLineStrip, (int)primitive["mode"]);
            float[] positions = glb.Floats((int)primitive["attributes"]["POSITION"]);
            // The GLB also samples the camera on a timer, so a waypoint held during an upload may occur
            // several times. All those samples must remain on the walk, in order, however long a frame took.
            Assert.AreEqual(0, positions.Length % 3);
            int waypoint = -1;
            Vector3 last = default;
            for (int offset = 0; offset < positions.Length; offset += 3)
            {
                var point = new Vector3(positions[offset], positions[offset + 1], positions[offset + 2]);
                if (waypoint >= 0 && point.Equals(last)) continue;
                last = point;
                Assert.Less(++waypoint, path.Length, "extra GLB waypoint");
                Vector3 position = path[waypoint];
                Assert.AreEqual(new Vector3(position.x, position.y, -position.z), point, "GLB " + waypoint);
            }
            Assert.AreEqual(path.Length, waypoint + 1, "all waypoints in the GLB");
            JObject sidecar = JObject.Parse(upload.Metadata);
            Assert.AreEqual(session, (string)sidecar["sessionId"]);
            Assert.AreEqual(positions.Length / 3, (int)sidecar["poseCount"]);
            MockScanServer.Keyframe[] frames = _server.Keyframes;
            Assert.AreEqual(path.Length, frames.Length);
            for (int i = 0; i < frames.Length; i++)
            {
                Assert.AreEqual(session, frames[i].SessionId);
                Assert.AreEqual("image/jpeg", frames[i].ImageType);
                Assert.Greater(frames[i].ImageBytes, 1000);
                JObject meta = JObject.Parse(frames[i].Meta);
                Assert.AreEqual(i, (int)meta["index"]);
                var image = new Texture2D(2, 2);
                try
                {
                    Assert.IsTrue(image.LoadImage(frames[i].Image), "JPEG " + i);
                    Assert.AreEqual((int)meta["intrinsics"]["width"], image.width, "width " + i);
                    Assert.AreEqual((int)meta["intrinsics"]["height"], image.height, "height " + i);
                }
                finally { UnityEngine.Object.DestroyImmediate(image); }
                JToken p = meta["pose"]["position"];
                var expected = new Vector3(path[i].x, path[i].y, -path[i].z);
                Assert.AreEqual(expected, new Vector3((float)p["x"], (float)p["y"], (float)p["z"]), "frame " + i);
            }

            // Optional artifacts for a viewer or a second decoder. Ordinary runs leave only the fixture's temporary files.
            string output = Environment.GetEnvironmentVariable("SCAN_TEST_EXPORT_DIR");
            if (string.IsNullOrWhiteSpace(output)) yield break;
            Directory.CreateDirectory(output);
            File.WriteAllBytes(Path.Combine(output, "walk.glb"), upload.Bytes);
            File.WriteAllText(Path.Combine(output, "walk.json"), upload.Metadata);
            File.WriteAllLines(Path.Combine(output, "keyframes.jsonl"), frames.Select(frame => frame.Meta));
            for (int i = 0; i < frames.Length; i++)
                File.WriteAllBytes(Path.Combine(output, "kf-" + i + ".jpg"), frames[i].Image);
        }

        [UnityTest]
        public IEnumerator AFinishedWalk_LeavesOneModel()
        {
            string session = null;
            yield return Record(s => session = s);
            yield return Walk(1);
            _pinner.KeepWalkForTests();
            string folder = Path.Combine(_root, session);
            Assert.AreEqual(1, Directory.GetFiles(folder, "*.glb").Length);

            yield return new WaitForSecondsRealtime(1.1f); // Stop's copy is named by a later second
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "the scan to be stopped");

            Assert.AreEqual(_server.Uploads.Single().FileName, Path.GetFileName(Directory.GetFiles(folder, "*.glb").Single()));
            Assert.AreEqual(1, Directory.GetFiles(folder, "*-scan-*.json").Length);
        }

        [UnityTest]
        public IEnumerator AWithdrawnWalk_LeavesNothing_AndIsNeverSent()
        {
            string session = null;
            yield return Record(s => session = s);
            yield return Walk(2);
            _pinner.KeepWalkForTests();
            string folder = Path.Combine(_root, session);
            Assert.AreEqual(1, Directory.GetFiles(folder, "*.glb").Length);

            // The server cannot delete the session, so it still has it: only the withdrawal keeps the walk back.
            _server.NoSessionDeleteRoute = true;
            _capture.WithdrawConsent();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 10f, "the withdrawal");
            Assert.IsEmpty(_server.Deleted);
            Assert.IsFalse(Directory.Exists(folder));
            Close();

            Launch();
            yield return new WaitForSecondsRealtime(1f);
            Assert.IsEmpty(_server.Uploads);
            Assert.IsEmpty(_server.Finalized);
            Assert.IsNull(ScanCapture.Pending.Find(session));
        }

        private IEnumerator Record(Action<string> opened)
        {
            _capture.StartScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the session to open");
            opened(_capture.SessionId);
        }

        private IEnumerator RecordAndStop(Action<string> done)
        {
            _capture.StartScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the session to open");
            string session = _capture.SessionId;
            yield return Walk(2);
            // A walk of more than a second, so Stop's model is named apart from the copy of the walk kept as Stop is pressed.
            yield return new WaitForSecondsRealtime(1.1f);
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "the scan to be stopped");
            done(session);
        }

        private void AssertFinalizedNaming(string session, string glbFilename)
        {
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized);
            string body = _server.FinalizeBodies.Single();
            Assert.IsTrue(JsonText.TryGetString(body, "glbFilename", out string named), body);
            Assert.AreEqual(glbFilename, named);
        }

        private ScanServerClient Client()
        {
            ServiceEndpoints endpoints = ServiceEndpoints.CreateEmpty();
            endpoints.SetAssetValue(CompanionService.ScanServer, _server.BaseUrl);
            endpoints.devCleartextHosts.Add("127.0.0.1");
            var client = new ScanServerClient(endpoints.Resolve(CompanionService.ScanServer), "");
            Assert.IsTrue(client.IsUsable, "the loopback server is allowed in the Editor: " + client.Problem);
            return client;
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

        /// Moves the camera 10 cm along +Z (Unity) every frame until the server holds `keyframes` keyframes.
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
    }
}

// A scan's model kept on the device until the server holds it (IScanModels, PendingFinalize.ModelFile), in the Editor
// against MockScanServer. A model whose upload failed at Stop stayed on the device and nothing sent it again, while its
// session was finalized naming none. Now the app sends it, in this run and at a later launch, and finalizes the session
// naming it. KeptModels stands in for the perception package's DetectionPinner.

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Companion.Core.Settings;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Companion.Capture.Tests.PlayMode
{
    [Category("iPhone")]
    public class ScanCaptureModelTests
    {
        private MockScanServer _server;
        private Transform _camera;
        private ScanCapture _capture;
        private KeptModels _models;
        private readonly List<GameObject> _roots = new List<GameObject>();
        private string _folder;
        private string _folderBefore;

        [SetUp]
        public void SetUp()
        {
            ConfigOverrides.Store = new MemorySettingsStore();
            _folderBefore = ScanCapture.QueueFolderForTests;
            _folder = Path.Combine(Path.GetTempPath(), "companion-capture-models-" + Guid.NewGuid().ToString("N"), KeyframeQueue.FolderName);
            ScanCapture.QueueFolderForTests = _folder;
            ScanCapture.SleepTimeoutForTests = _ => { };
            // The app's own later try comes soon.
            ScanCapture.WaitingRetrySecondsForTests = 1f;
            _server = new MockScanServer();
            _camera = new GameObject("Test camera").transform;
            _models = new KeptModels();
        }

        [TearDown]
        public void TearDown()
        {
            // At once, so no coroutine of theirs writes to the settings store or the folder after they are gone.
            foreach (GameObject root in _roots)
            {
                if (root != null) UnityEngine.Object.DestroyImmediate(root);
            }
            _roots.Clear();
            UnityEngine.Object.Destroy(_camera.gameObject);
            _server.Dispose();
            ScanCapture.SleepTimeoutForTests = null;
            ScanCapture.WaitingRetrySecondsForTests = null;
            ScanCapture.QueueFolderForTests = _folderBefore;
            ConfigOverrides.ResetToDefaults();
            string device = Path.GetDirectoryName(_folder);
            if (Directory.Exists(device)) Directory.Delete(device, true);
        }

        /// A capture as the app sets one up when it starts: the models are set (unless <paramref name="withModels"/> is
        /// false) before Configure, which sends what an earlier run left, then the finisher.
        private ScanCapture NewCapture(ScanServerClient client, bool withModels = true, Func<string, bool> sendingAllowed = null)
        {
            var root = new GameObject("Scan model test");
            _roots.Add(root);
            var capture = root.AddComponent<ScanCapture>();
            capture.placeholderFrames = true;
            capture.minIntervalSeconds = 0.1f;
            capture.minMoveMetres = 0.05f;
            capture.SendingAllowed = sendingAllowed;
            _models.Capture = capture;
            if (withModels) capture.Models = _models;
            capture.Configure(CaptureProfile.ForDeviceId("editor"), client, _camera, null);
            capture.Finisher = _models;
            return capture;
        }

        private static ScanServerClient ClientFor(MockScanServer server, Func<string> token = null)
        {
            ServiceEndpoints endpoints = ServiceEndpoints.CreateEmpty();
            endpoints.SetAssetValue(CompanionService.ScanServer, server.BaseUrl);
            endpoints.devCleartextHosts.Add("127.0.0.1");
            return new ScanServerClient(endpoints.Resolve(CompanionService.ScanServer), token ?? (() => ""));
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

        /// Moves the camera 10 cm along +Z (Unity) every frame until the server holds `keyframes` of the scan recording.
        private IEnumerator Walk(int keyframes)
        {
            string session = _capture.SessionId;
            float deadline = Time.realtimeSinceStartup + 20f;
            while (_server.Keyframes.Count(k => k.SessionId == session) < keyframes)
            {
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("timed out waiting for keyframes; status: " + _capture.Status);
                _camera.position += new Vector3(0f, 0f, 0.1f);
                yield return null;
            }
        }

        /// A finalized scan with a change kept as owed (DetectionPinner.KeepChanges) whose send has failed: its session id
        /// and the name the server took the scan by at Stop.
        private IEnumerator KeepAChangeThatCannotBeSentYet(Action<string, string> done)
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f; // the app's own try stays out of the way
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);
            string first = _server.Uploads.Single().StoredName;

            _server.FailNextScanUploads(UploadPolicy.Attempts);
            Assert.IsTrue(_capture.KeepChangedModel(session, _models.Keep(session), 3, 8));
            yield return Until(() => _server.UploadKeys.Length == 1 + UploadPolicy.Attempts && !_capture.IsSendingKept, 20f,
                               "the change's send to fail");
            done(session, first);
        }

        /// Records a short scan and stops it, and waits for the capture to be idle again: its session id.
        private IEnumerator RecordAndStop(Action<string> done)
        {
            _capture.StartScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the session to open");
            string session = _capture.SessionId;
            yield return Walk(2);
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "the scan to be stopped");
            done(session);
        }

        /// A session an earlier run left with its model still waiting on the device.
        private void PutOwed(string session, string file, int queued = 0)
        {
            ScanCapture.Pending.Put(new PendingFinalize
            {
                SessionId = session, Server = ClientFor(_server).Address, Stage = PendingStage.Recording, ModelFile = file,
                SavedAtUtc = DateTime.UtcNow, QueuedFrames = queued,
            });
        }

        private static void AssertNames(string finalizeBody, string glbFilename)
        {
            Assert.IsTrue(JsonText.TryGetString(finalizeBody, "glbFilename", out string named), finalizeBody);
            Assert.AreEqual(glbFilename, named);
        }

        private int Index(string call) => Array.IndexOf(_server.Authorizations.Select(a => a.Key).ToArray(), call);

        [UnityTest]
        public IEnumerator AModelThatFailsAtStop_IsSentLater_ThenFinalizedNamingIt()
        {
            _capture = NewCapture(ClientFor(_server));
            _server.FailNextScanUploads(UploadPolicy.Attempts); // Stop's upload fails
            string session = null;
            yield return RecordAndStop(s => session = s);

            Assert.IsEmpty(_server.Finalized, "no finalize that would name no model");
            PendingFinalize owed = ScanCapture.Pending.Find(session);
            Assert.AreEqual(PendingStage.Finalizing, owed.Stage);
            Assert.IsNotNull(owed.ModelFile);
            Assert.IsTrue(_capture.LastFinalizeFailed);
            StringAssert.StartsWith("not finalized yet: the scan was not uploaded", _capture.Status);

            yield return Until(() => !_capture.LastFinalizeFailed, 20f, "the model to go up and the session to be finalized");
            MockScanServer.Upload upload = _server.Uploads.Single();
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized);
            AssertNames(_server.FinalizeBodies.Single(), upload.StoredName);
            CollectionAssert.AreEqual(new[] { session + " " + owed.ModelFile + " " + upload.StoredName }, _models.SentByApp);
            Assert.AreEqual(upload.StoredName, _capture.LastGlbFilename);
            Assert.IsNull(ScanCapture.Pending.Find(session));
            StringAssert.Contains("the scan's model went up after waiting on this device", _capture.Status);
        }

        [UnityTest]
        public IEnumerator AModelOwedByAnEarlierRun_IsSentAtLaunch()
        {
            string session = _server.PlantSession();
            PutOwed(session, _models.Keep(session));
            _capture = NewCapture(ClientFor(_server), withModels: false);
            yield return new WaitForSecondsRealtime(0.5f);
            Assert.IsEmpty(_server.Uploads, "nothing reads the model yet");
            Assert.IsEmpty(_server.Finalized, "and the session waits for it");

            _capture.Models = _models;
            yield return Until(() => _capture.Status.StartsWith("a walk cut off last time", StringComparison.Ordinal), 20f,
                               "the model, then the finalize");
            Assert.AreEqual("a walk cut off last time is saved as a scan now: session " + session, _capture.Status);
            AssertNames(_server.FinalizeBodies.Single(), _server.Uploads.Single().StoredName);
            Assert.IsNull(ScanCapture.Pending.Find(session));
        }

        [UnityTest]
        public IEnumerator WhatEarlierRunsLeft_IsSentOnceAtLaunch()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f; // only the launch's pass sends
            string refused = _server.PlantSession(); // one with nothing but its finalize, which fails
            ScanCapture.Pending.Put(new PendingFinalize
            {
                SessionId = refused, Server = ClientFor(_server).Address, Stage = PendingStage.Finalizing, SavedAtUtc = DateTime.UtcNow,
            });
            string owing = _server.PlantSession();
            PutOwed(owing, _models.Keep(owing));
            _server.FailNextFinalizes(1);

            _capture = NewCapture(ClientFor(_server));
            _capture.Models = _models; // as DetectionPinner.Configure sets it again
            yield return Until(() => ScanCapture.Pending.Find(owing) == null, 20f, "the model, then its finalize");
            yield return new WaitForSecondsRealtime(1.5f); // a second pass would follow at once

            Assert.AreEqual(1, ScanCapture.Pending.Find(refused).Attempts, "one try at this launch");
            Assert.AreEqual(1, _server.Authorizations.Count(a => a.Key == "POST /sessions/" + refused + "/finalize"));
            CollectionAssert.AreEqual(new[] { owing }, _server.Finalized);
            Assert.AreEqual(1, _server.Uploads.Length);
        }

        [UnityTest]
        public IEnumerator AModelOwedWithKeyframesWaiting_FollowsThem_AndTheFinalizeFollowsIt()
        {
            string session = _server.PlantSession();
            var queue = new KeyframeQueue(_folder);
            for (int index = 0; index < 2; index++)
            {
                Assert.IsTrue(queue.TryAdd(ClientFor(_server).Address, session, index, new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 },
                                           "{\"index\":" + index + "}", null, out string problem), problem);
            }
            PutOwed(session, _models.Keep(session), queued: 2);

            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Pending.Find(session) == null, 20f, "the keyframes, the model and the finalize");
            Assert.AreEqual(2, _server.Keyframes.Count(k => k.SessionId == session));
            string[] calls = _server.Authorizations.Select(a => a.Key).ToArray();
            int upload = Index("POST /upload-scan");
            Assert.Greater(upload, Array.LastIndexOf(calls, "POST /sessions/" + session + "/keyframes"), "the model after the keyframes");
            Assert.Greater(Index("POST /sessions/" + session + "/finalize"), upload, "and the finalize after the model");
        }

        [UnityTest]
        public IEnumerator AModelRefusedForASignIn_WaitsForOne()
        {
            string token = "first-token";
            _server.RequiredToken = token;
            _capture = NewCapture(ClientFor(_server, () => token));
            _capture.StartScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the session to open");
            string session = _capture.SessionId;
            yield return Walk(2);
            yield return Until(() => !_capture.KeyframeInFlightForTests, 10f, "the last keyframe");
            _server.RequiredToken = "next-token"; // the sign-in is over
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "the scan to be stopped");

            Assert.IsEmpty(_server.Uploads);
            StringAssert.Contains("once the server takes your sign-in", _capture.Status);
            int requests = _server.Authorizations.Length;
            yield return new WaitForSecondsRealtime(3f); // a few idle tries' worth
            Assert.AreEqual(requests, _server.Authorizations.Length, "nothing is asked again with the refused token");
            Assert.AreEqual(0, ScanCapture.Pending.Find(session).Attempts);

            token = "next-token";
            _capture.RetryPendingNow();
            yield return Until(() => !_capture.LastFinalizeFailed, 20f, "the model and the finalize once signed in");
            AssertNames(_server.FinalizeBodies.Single(), _server.Uploads.Single().StoredName);
        }

        [UnityTest]
        public IEnumerator AModelTheServerRefusesForGood_IsGivenUp()
        {
            _server.ScanUploadStatus = 413;
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);

            CollectionAssert.AreEqual(new[] { session }, _server.Finalized, "finalized at once, without it");
            StringAssert.DoesNotContain("glbFilename", _server.FinalizeBodies.Single());
            Assert.IsFalse(_capture.LastFinalizeFailed);
            Assert.IsNull(ScanCapture.Pending.Find(session));

            // One an earlier run left, refused for good with another status: given up, and its session finalized without it.
            _server.ScanUploadStatus = 422;
            string earlier = _server.PlantSession();
            PutOwed(earlier, _models.Keep(earlier));
            _capture.RetryPendingNow();
            yield return Until(() => ScanCapture.Pending.Find(earlier) == null, 20f, "the earlier session's finalize");
            CollectionAssert.AreEqual(new[] { session, earlier }, _server.Finalized);
            StringAssert.DoesNotContain("glbFilename", _server.FinalizeBodies[1]);
            yield return new WaitForSecondsRealtime(2f);
            Assert.AreEqual(2, _server.UploadKeys.Length, "each was sent once");
            Assert.IsEmpty(_server.Uploads);
        }

        [UnityTest]
        public IEnumerator AModelSomethingElseRefuses_StaysToBeSent()
        {
            // A file server that has the address now answers 405, a refusal that says nothing of the model: the session was
            // finalized without it.
            ScanCapture.WaitingRetrySecondsForTests = 600f; // the app's own try stays out of the way
            _server.AnswerAs(MockScanServer.FileServer, call => call == "POST /upload-scan");
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);
            Assert.IsEmpty(_server.Finalized, "not at Stop");
            Assert.IsNotNull(ScanCapture.Pending.Find(session)?.ModelFile, "the model is owed");

            _capture.RetryPendingNow();
            yield return Until(() => _server.UploadKeys.Length == 2 && !_capture.IsSendingKept, 20f, "the app's own send");
            Assert.IsEmpty(_server.Finalized, "nor then");
            Assert.IsNotNull(ScanCapture.Pending.Find(session)?.ModelFile, "it still is");

            _server.AnswerAs(null);
            _capture.RetryPendingNow();
            yield return Until(() => !_capture.LastFinalizeFailed, 20f, "the model and the finalize, once the server is back");
            AssertNames(_server.FinalizeBodies.Single(), _server.Uploads.Single().StoredName);
        }

        [UnityTest]
        public IEnumerator TheCopyAFinalizeReplaces_Stays_WhileSomethingElseAnswersIt()
        {
            // That copy goes once the finalize lands. A sign-in page's 200 passed for that, and the copy the session still
            // named was deleted.
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);
            string first = _server.Uploads.Single().StoredName;

            string finalize = "POST /sessions/" + session + "/finalize";
            _server.AnswerAs(MockScanServer.SignInPage, call => call == finalize);
            Assert.IsTrue(_capture.KeepChangedModel(session, _models.Keep(session), 3, 8));
            yield return Until(() => _server.Uploads.Length == 2 && !_capture.IsSendingKept, 20f, "the change to go up, and its finalize");
            string second = _server.Uploads[1].StoredName;
            Assert.IsEmpty(_server.DeletedScans);
            Assert.IsTrue(_capture.LastFinalizeFailed);
            PendingFinalize pending = ScanCapture.Pending.Find(session);
            Assert.AreEqual(second, pending.GlbFilename);
            CollectionAssert.AreEqual(new[] { first }, pending.Replaced);

            // The next launch meets the server: the session names the change, and then the first copy goes.
            _server.AnswerAs(null);
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => _server.DeletedScans.Contains(first), 20f, "the finalize, then the first copy's delete");
            AssertNames(_server.FinalizeBodies.Last(), second);
            Assert.IsNull(ScanCapture.Pending.Find(session));
        }

        [UnityTest]
        public IEnumerator AModelThatCannotBeRead_IsGivenUp()
        {
            string session = _server.PlantSession();
            PutOwed(session, "quest-scan-missing.glb");
            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Pending.Find(session) == null, 20f, "the finalize without it");
            CollectionAssert.AreEqual(new[] { "{}" }, _server.FinalizeBodies);
            Assert.IsEmpty(_server.UploadKeys);
        }

        [UnityTest]
        public IEnumerator FailedSendsOfAModel_CountOnceARun()
        {
            ScanCapture.WaitingRetrySecondsForTests = 0.2f;
            _server.ScanUploadStatus = 503;
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);

            // Stop's upload, two of the app's own (each UploadPolicy.Attempts attempts), and the next one begun.
            yield return Until(() => _server.UploadKeys.Length > 3 * UploadPolicy.Attempts, 30f, "the app's sends");
            Assert.AreEqual(1, ScanCapture.Pending.Find(session).Attempts, "one try for the run, however often it failed");

            // The next launch counts its own.
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Pending.Find(session).Attempts == 2, 20f, "the next launch's send");
            Assert.IsNotNull(ScanCapture.Pending.Find(session).ModelFile);
            Assert.IsEmpty(_server.Finalized);
        }

        [UnityTest]
        public IEnumerator AResaveThatCannotBeFinalized_AfterAFailedFirstUpload_KeepsTheNewCopy()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f; // the app's own try stays out of the way
            _server.FailNextScanUploads(UploadPolicy.Attempts);
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);
            Assert.IsTrue(_capture.CanResave, "the person changes a tag");

            _server.FailNextFinalizes(1);
            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "the changes to be sent");

            MockScanServer.Upload upload = _server.Uploads.Single();
            Assert.IsEmpty(_server.DeletedScans, "the server's only copy of the scan stays");
            Assert.AreEqual(upload.StoredName, _capture.LastGlbFilename);
            Assert.IsTrue(_capture.LastFinalizeFailed);
            StringAssert.StartsWith("your changes are uploaded, but the session could not be updated", _capture.Status);
            PendingFinalize pending = ScanCapture.Pending.Find(session);
            Assert.AreEqual(upload.StoredName, pending.GlbFilename);
            Assert.IsNull(pending.ModelFile, "nothing is left to upload");

            // The next launch names it.
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Pending.Find(session) == null, 20f, "the finalize at the next launch");
            AssertNames(_server.FinalizeBodies.Single(), upload.StoredName);
            Assert.IsEmpty(_server.DeletedScans);
            Assert.AreEqual(1, _server.Uploads.Length, "and it is not sent twice");
        }

        [UnityTest]
        public IEnumerator AResaveThatCannotBeFinalized_AfterAFailedFinalize_GoesUpAtTheNextLaunch()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _server.FailNextFinalizes(2); // Stop's, and the resave's
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);
            string first = _server.Uploads.Single().StoredName;

            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "the changes to be sent");

            string second = _server.Uploads[1].StoredName;
            Assert.IsEmpty(_server.DeletedScans, "the changed copy stays to be named, and the first until then");
            Assert.AreEqual(second, _capture.LastGlbFilename);
            PendingFinalize pending = ScanCapture.Pending.Find(session);
            Assert.AreEqual(second, pending.GlbFilename);
            CollectionAssert.AreEqual(new[] { first }, pending.Replaced);

            // The next launch names the changed copy, and then the first one goes.
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => _server.DeletedScans.Contains(first), 20f, "the finalize, then the first copy's delete");
            AssertNames(_server.FinalizeBodies.Single(), second);
            Assert.IsNull(ScanCapture.Pending.Find(session));
            Assert.AreEqual(2, _server.Uploads.Length);
        }

        [UnityTest]
        public IEnumerator AResaveWhoseFinalizeSomethingElseAnswers404_IsKeptForTheNextLaunch()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _server.FailNextFinalizes(1); // Stop's
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);

            _server.FailNextFinalizes(1, 404); // not the route's "Session not found"
            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "the changes to be sent");

            PendingFinalize pending = ScanCapture.Pending.Find(session);
            Assert.IsNotNull(pending, "the session is still to be finalized");
            Assert.AreEqual(_server.Uploads[1].StoredName, pending.GlbFilename);
            StringAssert.EndsWith("; the app tries again when it next starts", _capture.Status);
        }

        [UnityTest]
        public IEnumerator AHeldServersKeyframes_TakeNoneOfAnothersRoom()
        {
            const string held = "https://held.example.org:5173";
            _capture = NewCapture(ClientFor(_server), sendingAllowed: server => server != held);

            Assert.IsTrue(_capture.QueueForTests.SetAside(held));
            Assert.IsFalse(_capture.QueueForTests.SetAside(ClientFor(_server).Address));
            yield break;
        }

        [UnityTest]
        public IEnumerator ASessionTheServerNoLongerHas_GetsNoModel()
        {
            const string session = "sess-test-gone"; // deleted on the server since
            PutOwed(session, _models.Keep(session));
            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Pending.Find(session) == null, 20f, "the record to be dropped");
            Assert.IsEmpty(_server.UploadKeys, "no scan of it is sent");
            Assert.IsEmpty(_server.Finalized);
        }

        [UnityTest]
        public IEnumerator AScanWithdrawnAfterItsUploadFailed_IsNeverSent()
        {
            _server.FailNextScanUploads(UploadPolicy.Attempts);
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);
            int uploads = _server.UploadKeys.Length;

            // The server cannot delete the session, so it still has it: only the withdrawal keeps the model back.
            _server.NoSessionDeleteRoute = true;
            _capture.WithdrawConsent();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 10f, "the withdrawal");
            Assert.IsEmpty(_server.Deleted);
            yield return new WaitForSecondsRealtime(2f);
            Assert.AreEqual(uploads, _server.UploadKeys.Length, "not sent in this run");

            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            _capture = NewCapture(ClientFor(_server));
            yield return new WaitForSecondsRealtime(1f);
            Assert.AreEqual(uploads, _server.UploadKeys.Length, "nor at the next launch");
            Assert.IsEmpty(_server.Finalized);
            Assert.IsNull(ScanCapture.Pending.Find(session));
        }

        [UnityTest]
        public IEnumerator WithdrawingWhileTheModelIsSentAgain_DeletesWhatLanded()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _server.FailNextScanUploads(UploadPolicy.Attempts);
            ScanServerClient client = ClientFor(_server);
            _capture = NewCapture(client);
            string session = null;
            yield return RecordAndStop(s => session = s);

            // The model is on the server, its reply not yet back.
            _server.HoldUploadReplies = true;
            _capture.RetryPendingNow();
            yield return Until(() => _server.HeldUploadReplies == 1 && client.ScanUploadLanding, 10f, "the model to land");
            Assert.IsFalse(_capture.CanResave, "not while it goes up");
            _capture.WithdrawConsent();
            _server.HoldUploadReplies = false;

            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle && ScanCapture.Withdrawals.All().Count == 0 &&
                                     _server.DeletedScans.Length == 1, 20f, "the withdrawal");
            CollectionAssert.AreEqual(new[] { _server.Uploads.Single().StoredName }, _server.DeletedScans);
            CollectionAssert.AreEqual(new[] { session }, _server.Deleted);
            Assert.IsEmpty(_server.Finalized);
            Assert.IsEmpty(_models.SentByApp, "and the model's keeper is not told it was sent");
        }

        [UnityTest]
        public IEnumerator AScanStartedWhileTheModelIsSentAgain_Records_AndTheEarlierScanIsStillFinalized()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _server.FailNextScanUploads(UploadPolicy.Attempts);
            ScanServerClient client = ClientFor(_server);
            _capture = NewCapture(client);
            string earlier = null;
            yield return RecordAndStop(s => earlier = s);

            _server.HoldUploadReplies = true;
            _capture.RetryPendingNow();
            yield return Until(() => _server.HeldUploadReplies == 1 && client.ScanUploadLanding, 10f, "the model to land");
            _capture.StartScan();
            Assert.AreNotEqual(ScanCapture.Phase.Idle, _capture.CurrentPhase, "the earlier scan's model does not hold Start back");
            _server.HoldUploadReplies = false;

            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording && ScanCapture.Pending.Find(earlier) == null, 20f,
                               "the new scan, and the earlier one's finalize");
            string later = _capture.SessionId;
            CollectionAssert.AreEqual(new[] { earlier }, _server.Finalized);
            AssertNames(_server.FinalizeBodies.Single(), _server.Uploads.Single().StoredName);
            Assert.IsNull(_capture.LastGlbFilename, "the new scan has no model yet");
            yield return Walk(1);
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "the new scan to be finalized");
            CollectionAssert.AreEqual(new[] { earlier, later }, _server.Finalized);
            Assert.IsEmpty(_server.DeletedScans);
        }

        [UnityTest]
        public IEnumerator AModelWhoseTriesAreUsedUp_IsGivenUp_AndItsSessionFinalized()
        {
            string session = _server.PlantSession();
            PutOwed(session, _models.Keep(session));
            PendingFinalize owed = ScanCapture.Pending.Find(session);
            owed.GlbFilename = "1764324000_quest-scan.glb"; // the earlier copy the server has
            owed.Attempts = PendingFinalizeStore.MaxAttempts - 1;
            ScanCapture.Pending.Put(owed);
            _server.ScanUploadStatus = 503;

            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Pending.Find(session) == null, 20f, "the finalize without it");
            AssertNames(_server.FinalizeBodies.Single(), "1764324000_quest-scan.glb");
            Assert.IsEmpty(_models.SentByApp);
            Assert.IsEmpty(_server.DeletedScans, "the earlier copy stays");
        }

        [UnityTest]
        public IEnumerator AModelThatKeepsFailing_IsSentLessAndLessOften_UntilASignIn()
        {
            string session = _server.PlantSession();
            PutOwed(session, _models.Keep(session));
            _server.ScanUploadStatus = 404; // not the client's to retry, nor a try the record counts
            _capture = NewCapture(ClientFor(_server));

            // The idle tries come every second here: a send at launch, then 2 and 4 s on, and the next 8 s after that.
            yield return new WaitForSecondsRealtime(9f);
            int sends = _server.UploadKeys.Length;
            Assert.That(sends, Is.InRange(2, 4));
            Assert.IsNotNull(ScanCapture.Pending.Find(session).ModelFile, "and it is still owed");

            _capture.RetryPendingNow(); // a sign-in
            yield return Until(() => _server.UploadKeys.Length > sends, 3f, "a send at once");
        }

        [UnityTest]
        public IEnumerator AModelOwedWaits_WhileAChangedScanGoesUp()
        {
            ScanServerClient client = ClientFor(_server);
            _capture = NewCapture(client);
            yield return RecordAndStop(_ => { });
            string earlier = _server.PlantSession();
            PutOwed(earlier, _models.Keep(earlier));

            _server.HoldUploadReplies = true;
            _capture.ResaveScan();
            yield return Until(() => _server.HeldUploadReplies == 1, 10f, "the changed scan to land");
            _capture.RetryPendingNow(); // a sign-in
            yield return new WaitForSecondsRealtime(1f);
            Assert.AreEqual(1, client.RequestsInFlight, "nothing but the changed scan is on its way");
            _server.HoldUploadReplies = false;

            yield return Until(() => !_capture.IsResaving && ScanCapture.Pending.Find(earlier) == null, 20f,
                               "the changed scan, then the earlier one's model and finalize");
            Assert.AreEqual(3, _server.Uploads.Length);
            Assert.AreEqual(earlier, _server.Finalized.Last());
        }

        [UnityTest]
        public IEnumerator AModelSentWhoseFinalizeFails_LeavesTheEarlierCopyUntilOneLands()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);
            string first = _server.Uploads.Single().StoredName;

            _server.FailNextFinalizes(1);
            Assert.IsTrue(_capture.KeepChangedModel(session, _models.Keep(session), 3, 8));
            yield return Until(() => _server.Uploads.Length == 2 && !_capture.IsSendingKept, 20f,
                               "the change to go up, and its finalize to fail");

            string second = _server.Uploads[1].StoredName;
            Assert.IsEmpty(_server.DeletedScans, "the copy the session still names stays");
            PendingFinalize pending = ScanCapture.Pending.Find(session);
            Assert.AreEqual(second, pending.GlbFilename);
            CollectionAssert.AreEqual(new[] { first }, pending.Replaced);

            // The next launch names the change, and then the first copy goes.
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => _server.DeletedScans.Contains(first), 20f, "the finalize, then the first copy's delete");
            AssertNames(_server.FinalizeBodies.Last(), second);
            Assert.IsNull(ScanCapture.Pending.Find(session));
            CollectionAssert.AreEqual(new[] { first }, _server.DeletedScans);
        }

        [UnityTest]
        public IEnumerator AResaveThatCannotUpload_LeavesAFinalizedScanFinalized()
        {
            yield return KeepAChangeThatCannotBeSentYet((s, f) => { });

            _server.FailNextScanUploads(2 * UploadPolicy.Attempts); // the resave's, and the next try's
            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "the changes to be tried");
            Assert.IsFalse(_capture.LastFinalizeFailed, "nothing was finalized again, so the scan still is");

            _capture.RetryPendingNow();
            yield return Until(() => _server.UploadKeys.Length == 1 + 3 * UploadPolicy.Attempts && !_capture.IsSendingKept, 20f,
                               "the next try to fail");
            StringAssert.StartsWith("your changes wait on this device for the server", _capture.Status);
        }

        [UnityTest]
        public IEnumerator AChangeStillOwed_WhenAResaveCannotFinalizeIt_IsKeptOnTheServer()
        {
            string session = null, first = null;
            yield return KeepAChangeThatCannotBeSentYet((s, f) => (session, first) = (s, f));
            StringAssert.StartsWith("your changes wait on this device for the server", _capture.Status,
                                    "the scan is finalized: only the change waits");
            Assert.IsTrue(_capture.CanResave, "the person taps Done again");

            _server.FailNextFinalizes(1);
            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "the changes to be sent");

            string uploaded = _server.Uploads.Last().StoredName;
            Assert.IsEmpty(_server.DeletedScans, "the new copy stays, and so does the one the session names");
            PendingFinalize kept = ScanCapture.Pending.Find(session);
            Assert.AreEqual(uploaded, kept.GlbFilename);
            Assert.IsNull(kept.ModelFile, "the server has the change: only the session has to name it");
            Assert.AreEqual(uploaded, _capture.LastGlbFilename);
            Assert.IsTrue(_capture.LastFinalizeFailed);
            StringAssert.EndsWith("; the app tries again when it next starts", _capture.Status);

            // A withdrawal deletes both by name: an old server's session delete leaves scans.
            _server.SessionDeleteWithoutScans = true;
            _capture.WithdrawConsent();
            yield return Until(() => _server.DeletedScans.Contains(uploaded) && _server.DeletedScans.Contains(first), 20f,
                               "the withdrawal");
        }

        [UnityTest]
        public IEnumerator AChangeKeptByAFailedFinalize_IsNamedAtTheNextLaunch()
        {
            string session = null, first = null;
            yield return KeepAChangeThatCannotBeSentYet((s, f) => (session, first) = (s, f));
            _server.FailNextFinalizes(1);
            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "the changes to be sent");
            string uploaded = _server.Uploads.Last().StoredName;
            int uploads = _server.Uploads.Length;

            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => _server.DeletedScans.Contains(first), 20f, "the finalize at the next launch, then the delete");

            AssertNames(_server.FinalizeBodies.Last(), uploaded);
            Assert.IsNull(ScanCapture.Pending.Find(session));
            Assert.AreEqual(uploads, _server.Uploads.Length, "nothing is uploaded again");
            CollectionAssert.AreEqual(new[] { first }, _server.DeletedScans, "the copy it replaced");
        }

        // A scan finalized at Stop has nothing pending. One sent again with changes had none of it recorded either, so the
        // changes went only when the person tapped Done again: an upload that failed, or was cut off, was not tried again,
        // and the copy of a finalize that failed was deleted.

        [UnityTest]
        public IEnumerator AFinalizedScansChange_WhoseFinalizeFails_IsNamedAtTheNextLaunch()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);
            string first = _server.Uploads.Single().StoredName;
            Assert.IsNull(ScanCapture.Pending.Find(session), "finalized at Stop");

            _server.FailNextFinalizes(1);
            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "the change to be sent");
            string second = _server.Uploads[1].StoredName;
            Assert.IsEmpty(_server.DeletedScans);
            StringAssert.EndsWith("; the app tries again when it next starts", _capture.Status);

            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => _server.DeletedScans.Length > 0, 20f, "the finalize at the next launch, then the delete");
            AssertNames(_server.FinalizeBodies.Last(), second);
            CollectionAssert.AreEqual(new[] { first }, _server.DeletedScans, "the copy it replaced");
            Assert.AreEqual(2, _server.Uploads.Length, "nothing is uploaded again");
            Assert.IsNull(ScanCapture.Pending.Find(session));
        }

        [UnityTest]
        public IEnumerator AFinalizedScansChange_WhoseUploadFails_GoesUpByItself()
        {
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);
            string first = _server.Uploads.Single().StoredName;

            _server.FailNextScanUploads(UploadPolicy.Attempts);
            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "the change to be tried");
            Assert.IsNotNull(ScanCapture.Pending.Find(session)?.ModelFile, "the change is owed to the server");
            StringAssert.EndsWith("; the app sends them when the server answers again", _capture.Status);
            Assert.IsFalse(_capture.LastFinalizeFailed, "the scan is finalized still, naming the first copy");

            yield return Until(() => _server.DeletedScans.Length > 0, 20f, "the change, its finalize, then the first copy's delete");
            string second = _server.Uploads[1].StoredName;
            AssertNames(_server.FinalizeBodies.Last(), second);
            CollectionAssert.AreEqual(new[] { first }, _server.DeletedScans);
            Assert.AreEqual(second, _capture.LastGlbFilename);
            Assert.IsNull(ScanCapture.Pending.Find(session));
        }

        [UnityTest]
        public IEnumerator AFinalizedScansChange_CutOffAsItGoesUp_GoesAtTheNextLaunch()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);
            string first = _server.Uploads.Single().StoredName;

            _server.FailNextScanUploads(1); // the upload waits to be tried again
            _capture.ResaveScan();
            yield return Until(() => _server.UploadKeys.Length == 2, 20f, "the change's first attempt");
            UnityEngine.Object.DestroyImmediate(_capture.gameObject); // the app ends

            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => _server.DeletedScans.Length > 0, 20f, "the change, its finalize, then the first copy's delete");
            AssertNames(_server.FinalizeBodies.Last(), _server.Uploads[1].StoredName);
            CollectionAssert.AreEqual(new[] { first }, _server.DeletedScans);
            Assert.AreEqual(_server.UploadKeys[1], _server.UploadKeys[2], "as the same upload, should the cut-off one have landed");
            Assert.IsNull(ScanCapture.Pending.Find(session));
        }

        [UnityTest]
        public IEnumerator AFinalizedScansChange_TheServerWillNotTake_LeavesNothingToSend()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);
            string first = _server.Uploads.Single().StoredName;

            _server.ScanUploadStatus = 413;
            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "the change to be refused");

            StringAssert.StartsWith("your changes are kept on this device, but the scan was not sent again", _capture.Status);
            Assert.IsNull(ScanCapture.Pending.Find(session));
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized, "finalized at Stop, and not again");
            Assert.AreEqual(first, _capture.LastGlbFilename);
            Assert.IsEmpty(_server.DeletedScans);
            Assert.IsFalse(_capture.LastFinalizeFailed);
        }

        [UnityTest]
        public IEnumerator AWithdrawalAsAChangedScanIsFinalized_LeavesNoCopyOfIt()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);
            string first = _server.Uploads.Single().StoredName;

            _server.SessionDeleteWithoutScans = true; // only a delete by name takes a copy
            _capture.ResaveScan();
            yield return Until(() => _server.Finalized.Length == 2, 20f, "the finalize naming the changed copy");
            _capture.WithdrawConsent(); // its answer is on the way, or just in
            string second = _server.Uploads[1].StoredName;
            yield return Until(() => _server.DeletedScans.Contains(first) && _server.DeletedScans.Contains(second), 20f, "both copies' deletes");
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle && !_capture.IsResaving, 20f, "the withdrawal");
            Assert.IsNull(ScanCapture.Pending.Find(session));
        }

        [UnityTest]
        public IEnumerator AChangeKeptBetweenTwoTries_BringsOneTryAtOnce_AndGoesWithWhatWaits()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            _capture.StartScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the session to open");
            string session = _capture.SessionId;
            yield return Walk(1);
            _server.FailNextKeyframes(1000);
            yield return Until(() =>
            {
                _camera.position += new Vector3(0f, 0f, 0.1f);
                return _capture.WaitingKeyframes > 0;
            }, 20f, "a keyframe kept on the device");
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 40f, "the scan to be stopped");
            string first = _server.Uploads.Single().StoredName;

            int tries = 0;
            _capture.RetryForTests += (_, started) => tries += started ? 1 : 0;
            yield return new WaitForSecondsRealtime(0.5f);
            Assert.AreEqual(0, tries, "the next try is a while away");
            Assert.IsFalse(_capture.CanResave, "and the keyframes go first");
            Assert.IsTrue(_capture.KeepChangedModel(session, _models.Keep(session), 3, 8));
            yield return Until(() => tries > 0 && !_capture.IsSendingKept, 20f, "the try it brings to fail");
            yield return new WaitForSecondsRealtime(1f);
            Assert.AreEqual(1, tries, "one, not two in a row");

            _server.FailNextKeyframes(0);
            _capture.RetryPendingNow();
            yield return Until(() => _server.DeletedScans.Length > 0, 20f, "the keyframes, the change, the finalize, then the delete");
            string second = _server.Uploads[1].StoredName;
            AssertNames(_server.FinalizeBodies.Single(), second);
            CollectionAssert.AreEqual(new[] { first }, _server.DeletedScans);
            Assert.IsNull(ScanCapture.Pending.Find(session));
        }

        [UnityTest]
        public IEnumerator WithdrawingALaterScan_DeletesNothingOfAnEarlierOne()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            yield return RecordAndStop(_ => { });
            string first = _server.Uploads.Single().StoredName;
            _server.FailNextScanDeletes(1); // the earlier scan's resave cannot delete the copy it replaced
            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "the changes to be sent");
            StringAssert.Contains("the earlier copy is still on the server", _capture.Status);

            string later = null;
            yield return RecordAndStop(s => later = s);
            string laterCopy = _server.Uploads.Last().StoredName;
            _capture.WithdrawConsent();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle && _server.Deleted.Contains(later), 20f,
                               "the withdrawal");

            CollectionAssert.Contains(_server.DeletedScans, laterCopy);
            CollectionAssert.DoesNotContain(_server.DeletedScans, first, "the earlier scan's copy is not this one's to delete");
        }

        [UnityTest]
        public IEnumerator AModelHeldFromItsServer_DoesNotAgeMeanwhile()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            string session = _server.PlantSession();
            PutOwed(session, _models.Keep(session));
            PendingFinalize owed = ScanCapture.Pending.Find(session);
            owed.SavedAtUtc = DateTime.UtcNow.AddDays(-PendingFinalizeStore.MaxAgeDays - 6);
            ScanCapture.Pending.Put(owed);

            bool allowed = false;
            _capture = NewCapture(ClientFor(_server), sendingAllowed: _ => allowed);
            yield return Until(() => (DateTime.UtcNow - ScanCapture.Pending.Find(session).SavedAtUtc).TotalDays < 1, 10f,
                               "the launch's pass");
            Assert.IsNotNull(ScanCapture.Pending.Find(session).ModelFile, "held, it is not given up for its age");

            allowed = true;
            _capture.RetryPendingNow();
            yield return Until(() => ScanCapture.Pending.Find(session) == null, 20f, "the model, then the finalize");
            Assert.AreEqual(1, _models.SentByApp.Count);
        }

        [UnityTest]
        public IEnumerator AChangeOwed_WhoseFinalizeTheServerRefuses_IsNotSentAgain()
        {
            string session = null, first = null;
            yield return KeepAChangeThatCannotBeSentYet((s, f) => (session, first) = (s, f));

            _server.FailNextFinalizes(1, 400);
            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "the changes to be sent");

            CollectionAssert.AreEqual(new[] { _server.Uploads.Last().StoredName }, _server.DeletedScans, "the new copy goes");
            Assert.AreEqual(first, _capture.LastGlbFilename);
            Assert.IsNull(ScanCapture.Pending.Find(session).ModelFile, "nothing is owed: the server would refuse it again");
        }

        [UnityTest]
        public IEnumerator AServerHeldWhileTheLastScansModelGoesUp_GetsNoFinalize()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            bool allowed = true;
            _server.FailNextScanUploads(UploadPolicy.Attempts); // Stop's upload fails
            _capture = NewCapture(ClientFor(_server), sendingAllowed: _ => allowed);
            string session = null;
            yield return RecordAndStop(s => session = s);

            _server.HoldUploadReplies = true;
            _capture.RetryPendingNow();
            yield return Until(() => _server.HeldUploadReplies == 1, 10f, "the model to land");
            allowed = false; // as a Withdraw of a later scan holds the server while the model is on its way
            _server.HoldUploadReplies = false;
            yield return Until(() => !_capture.IsSendingKept, 10f, "the try to end");

            Assert.AreEqual(1, _models.SentByApp.Count, "the model had gone");
            Assert.IsEmpty(_server.Finalized, "no finalize goes to a server that may not be sent to");
            Assert.IsNotNull(ScanCapture.Pending.Find(session), "it is kept for when it may");
        }

        [UnityTest]
        public IEnumerator WhileSendingIsNotAllowed_WhatWaitsStaysOnTheDevice()
        {
            bool allowed = true;
            string address = ClientFor(_server).Address;
            _server.FailNextScanUploads(UploadPolicy.Attempts); // Stop's upload fails
            _capture = NewCapture(ClientFor(_server), sendingAllowed: server => allowed && server == address);
            string session = null;
            yield return RecordAndStop(s => session = s);
            int uploads = _server.UploadKeys.Length;

            // The person's yes is gone. An earlier run's scan, with keyframes and its model, waits too.
            allowed = false;
            string earlier = _server.PlantSession();
            var queue = new KeyframeQueue(_folder);
            Assert.IsTrue(queue.TryAdd(address, earlier, 0, new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }, "{\"index\":0}", null,
                                       out string problem), problem);
            PutOwed(earlier, _models.Keep(earlier), queued: 1);
            // And one with nothing left but its finalize.
            string unfinished = _server.PlantSession();
            ScanCapture.Pending.Put(new PendingFinalize
            {
                SessionId = unfinished, Server = address, Stage = PendingStage.Finalizing, SavedAtUtc = DateTime.UtcNow,
            });
            int requests = _server.Authorizations.Length;
            _capture.RetryPendingNow();
            yield return new WaitForSecondsRealtime(2.5f); // a couple of idle tries' worth
            Assert.AreEqual(requests, _server.Authorizations.Length, "nothing goes to the server");
            Assert.IsFalse(_capture.CanResave);
            Assert.IsTrue(_capture.ResaveWithheld);

            allowed = true;
            yield return Until(() => ScanCapture.Pending.Find(session) == null && ScanCapture.Pending.Find(earlier) == null, 20f,
                               "both scans' data, once it may be sent");
            Assert.AreEqual(1, _server.Keyframes.Count(k => k.SessionId == earlier));
            Assert.AreEqual(2, _server.UploadKeys.Length - uploads, "each model once");
            _capture.RetryPendingNow(); // a finalize alone goes at a launch, a server change or a sign-in
            yield return Until(() => ScanCapture.Pending.Find(unfinished) == null, 20f, "the finalize that waited");
            CollectionAssert.AreEquivalent(new[] { session, earlier, unfinished }, _server.Finalized);
        }

        [UnityTest]
        public IEnumerator AModelSentAfterAFailedResave_TakesTheEarlierCopysPlace()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _server.FailNextFinalizes(1); // Stop's: the first copy is up, its session not finalized
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);
            string first = _server.Uploads.Single().StoredName;

            _server.FailNextScanUploads(UploadPolicy.Attempts); // the changed copy's
            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "the changes to be tried");
            _capture.RetryPendingNow();
            yield return Until(() => _server.DeletedScans.Length > 0, 20f, "the changed copy, the finalize, then the delete");

            string second = _server.Uploads[1].StoredName;
            CollectionAssert.AreEqual(new[] { first }, _server.DeletedScans, "the copy it replaces goes");
            AssertNames(_server.FinalizeBodies.Last(), second);
            Assert.AreEqual(second, _capture.LastGlbFilename);
        }

        [UnityTest]
        public IEnumerator AResaveTheServerRefusesForGood_FinalizesTheSessionThen()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f; // the app's own try stays out of the way
            _server.FailNextScanUploads(UploadPolicy.Attempts); // Stop's upload fails
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);
            Assert.IsEmpty(_server.Finalized);

            _server.ScanUploadStatus = 413;
            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "the changes to be refused");

            CollectionAssert.AreEqual(new[] { session }, _server.Finalized, "finalized now, without a model");
            StringAssert.DoesNotContain("glbFilename", _server.FinalizeBodies.Single());
            Assert.IsNull(ScanCapture.Pending.Find(session));
            Assert.IsFalse(_capture.LastFinalizeFailed);
            StringAssert.StartsWith("your changes are kept on this device, but the scan was not sent again", _capture.Status);
        }

        [UnityTest]
        public IEnumerator AResaveRefusedForASignIn_SaysItGoesOnceSignedIn()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _server.FailNextScanUploads(UploadPolicy.Attempts); // Stop's upload fails
            _capture = NewCapture(ClientFor(_server));
            yield return RecordAndStop(_ => { });

            _server.RequiredToken = "next-token"; // the sign-in is over
            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "the changes to be tried");

            StringAssert.Contains("the app sends them once the server takes your sign-in", _capture.Status);
        }

        [UnityTest]
        public IEnumerator Withdraw_AlsoStopsAnEarlierScansModelGoingUpWithAnotherClient()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            yield return RecordAndStop(_ => { });
            string earlier = _server.PlantSession();
            PutOwed(earlier, _models.Keep(earlier));
            int before = _server.UploadKeys.Length;
            _server.FailNextScanUploads(UploadPolicy.Attempts);

            // A new client for the server, as Settings make one: the retry it starts sends the earlier scan's model with it.
            Assert.IsTrue(_capture.SetClient(ClientFor(_server)));
            yield return Until(() => _server.UploadKeys.Length > before, 10f, "the earlier scan's first try");
            _capture.WithdrawConsent(); // the scan just recorded, which went up with the first client
            yield return new WaitForSecondsRealtime(2.5f); // the tries left would follow within this

            Assert.AreEqual(before + 1, _server.UploadKeys.Length, "no try after the Withdraw");
            Assert.IsNotNull(ScanCapture.Pending.Find(earlier)?.ModelFile, "and it is still owed");
        }

        [UnityTest]
        public IEnumerator WhatAnOldServersDeleteLeftUnsaid_IsStillSaidWhenTheScansDeleteConfirms()
        {
            _capture = NewCapture(ClientFor(_server));
            yield return RecordAndStop(_ => { });

            // A server from before ?withScans=1 that cannot delete the scan for now: its answer for the session comes first.
            _server.SessionDeleteWithoutScans = true;
            _server.RefuseNextDeletes(1);
            _capture.WithdrawConsent();

            yield return Until(() => _capture.Status.Contains("too old to say whether another model made from them is left"), 15f,
                               "the scan's delete asked again; status: " + _capture.Status);
            CollectionAssert.AreEqual(new[] { _server.Uploads.Single().StoredName }, _server.DeletedScans);
            Assert.IsEmpty(ScanCapture.Withdrawals.All());
        }

        [UnityTest]
        public IEnumerator WhatAnOldServersDeleteLeftUnsaid_IsStillSaidAfterARestart()
        {
            _capture = NewCapture(ClientFor(_server));
            yield return RecordAndStop(_ => { });

            // The old server answers for the session, and cannot delete the scan until after the app has ended.
            _server.SessionDeleteWithoutScans = true;
            _server.FailNextScanDeletes(1000);
            _capture.WithdrawConsent();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle && ScanCapture.Withdrawals.All().Count == 1, 15f,
                               "the session's delete");
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            _server.FailNextScanDeletes(0);

            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => _capture.Status.Contains("too old to say whether another model made from them is left"), 15f,
                               "the scan's delete at the next launch");
            Assert.IsEmpty(ScanCapture.Withdrawals.All());
        }

        [UnityTest]
        public IEnumerator AResaveForASessionTheServerNoLongerHas_KeepsNoCopyThere()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _server.FailNextScanUploads(UploadPolicy.Attempts); // Stop's upload fails: the server has no copy yet
            ScanServerClient client = ClientFor(_server);
            _capture = NewCapture(client);
            string session = null;
            yield return RecordAndStop(s => session = s);
            yield return client.DeleteSession(session, _ => { }); // deleted on the server since

            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "the changes to be sent");
            CollectionAssert.AreEqual(new[] { _server.Uploads.Single().StoredName }, _server.DeletedScans, "the new copy goes");
            Assert.IsNull(ScanCapture.Pending.Find(session));
            Assert.IsFalse(_capture.LastFinalizeFailed);
            StringAssert.Contains("no longer on the server", _capture.Status);
        }

        /// The perception package's part, in memory: each model is kept, and recorded as owed (ScanCapture.KeepModel)
        /// before it is uploaded, as DetectionPinner does, and read back when the app sends it again.
        private sealed class KeptModels : IScanFinisher, IScanModels
        {
            public ScanCapture Capture;
            /// Each model the app sent again and the server took: "session file stored".
            public readonly List<string> SentByApp = new List<string>();
            private readonly Dictionary<string, byte[]> _kept = new Dictionary<string, byte[]>();
            private int _builds;

            /// A model of <paramref name="sessionId"/> kept on the device: its file name.
            public string Keep(string sessionId)
            {
                string file = "quest-scan-" + (++_builds) + ".glb";
                _kept[sessionId + "/" + file] = new byte[] { 0x67, 0x6C, 0x54, 0x46, 2, 0, 0, 0, 12, 0, 0, (byte)_builds };
                return file;
            }

            public IEnumerator Finish(string sessionId, ScanServerClient client, Action<ScanFinish> done)
            {
                string file = Keep(sessionId);
                Capture.KeepModel(sessionId, file, 2, 7);
                ApiResult result = default;
                string stored = null;
                yield return client.UploadScan(_kept[sessionId + "/" + file], file, Sidecar(sessionId), (r, f) =>
                {
                    result = r;
                    stored = f;
                }, sessionId);
                done(new ScanFinish
                {
                    GlbFilename = result.Ok ? stored : null,
                    DetectionCount = 2,
                    PoseCount = 7,
                    Status = result.Ok ? "scan uploaded as " + stored : "the scan was not uploaded: " + result.Describe(),
                    UploadStatus = result.Ok ? 0 : result.Status,
                    UploadBody = result.Ok ? null : result.Body,
                });
            }

            public bool TryRead(string sessionId, string modelFile, out byte[] glb, out string sidecar)
            {
                sidecar = Sidecar(sessionId);
                return _kept.TryGetValue(sessionId + "/" + modelFile, out glb);
            }

            public void Uploaded(string sessionId, string modelFile, string storedFilename) =>
                SentByApp.Add(sessionId + " " + modelFile + " " + storedFilename);

            private static string Sidecar(string sessionId) => "{\"sessionId\":\"" + sessionId + "\"}";
        }
    }
}

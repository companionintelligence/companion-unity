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
            ScanServerClient.UtcNowForTests = null;
            ScanCapture.QueueFolderForTests = _folderBefore;
            ConfigOverrides.ResetToDefaults();
            string device = Path.GetDirectoryName(_folder);
            if (Directory.Exists(device)) Directory.Delete(device, true);
        }

        [Test]
        public void MockServer_WhenTheProbedPortIsAlreadyInUse_ChoosesAnother()
        {
            var occupied = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            occupied.Start();
            try
            {
                int port = ((System.Net.IPEndPoint)occupied.LocalEndpoint).Port;
                using (var other = new MockScanServer(firstCandidate: port))
                    Assert.AreNotEqual(port, other.Port);
            }
            finally { occupied.Stop(); }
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
            return new ScanServerClient(endpoints.Resolve(CompanionService.ScanServer), token ?? (() => ""), () => ScanQueueOwner.Public);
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
                Owner = ScanQueueOwner.Public, SessionId = session, Server = ClientFor(_server).Address, Stage = PendingStage.Recording, ModelFile = file,
                SavedAtUtc = DateTime.UtcNow, QueuedFrames = queued,
            });
        }

        /// A session an earlier run left with only its finalize to send, with <paramref name="attempts"/> of its tries used.
        private void PutFinalize(string session, int attempts = 0)
        {
            ScanCapture.Pending.Put(new PendingFinalize
            {
                Owner = ScanQueueOwner.Public, SessionId = session, Server = ClientFor(_server).Address, Stage = PendingStage.Finalizing, SavedAtUtc = DateTime.UtcNow,
                Attempts = attempts,
            });
        }

        private static void AssertNames(string finalizeBody, string glbFilename)
        {
            Assert.IsTrue(JsonText.TryGetString(finalizeBody, "glbFilename", out string named), finalizeBody);
            Assert.AreEqual(glbFilename, named);
        }

        private int Index(string call) => Array.IndexOf(_server.Authorizations.Select(a => a.Key).ToArray(), call);

        /// The names the server took the copies of <paramref name="session"/>'s scan by, in order.
        private string[] CopiesOf(string session) => _server.Uploads.Where(u => (u.Metadata ?? "").Contains("\"" + session + "\""))
                                                                    .Select(u => u.StoredName).ToArray();

        /// The change <paramref name="session"/> is pending with was made longer ago than it replaces the earlier copy for.
        private static void ChangedLongAgo(string session)
        {
            PendingFinalize pending = ScanCapture.Pending.Find(session);
            Assert.IsNotNull(pending.ChangedAtUtc);
            pending.ChangedAtUtc = DateTime.UtcNow.AddMinutes(-PendingFinalizeStore.ReplaceMinutes - 1);
            ScanCapture.Pending.Put(pending);
        }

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
                Owner = ScanQueueOwner.Public, SessionId = refused, Server = ClientFor(_server).Address, Stage = PendingStage.Finalizing, SavedAtUtc = DateTime.UtcNow,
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
        public IEnumerator AModelOwed_OutlastsEveryAnswerThatIsNotTheServers()
        {
            // At Stop, when the person sends the scan again, and on the app's own try.
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            const string upload = "POST /upload-scan";
            _capture = NewCapture(ClientFor(_server));
            foreach (MockScanServer.Stranger stranger in MockScanServer.Strangers.Append(MockScanServer.SmallProxy))
            {
                _server.AnswerAs(stranger, call => call == upload);
                string session = null;
                yield return RecordAndStop(s => session = s);
                AssertOwed(session, "at Stop, answered " + stranger);
                Assert.IsTrue(_capture.CanResave);
                _capture.ResaveScan();
                yield return Until(() => !_capture.IsResaving, 20f, "the scan to be sent again");
                AssertOwed(session, "sent again, answered " + stranger);

                _server.AnswerAs(stranger); // everything now, so the server does not answer for the session either
                int requests = _server.Authorizations.Length;
                _capture.RetryPendingNow();
                yield return Until(() => _server.Authorizations.Length > requests && !_capture.IsSendingKept, 20f, "the app's own try");
                AssertOwed(session, "on the app's own try, answered " + stranger);

                _server.AnswerAs(null);
                _capture.RetryPendingNow();
                yield return Until(() => ScanCapture.Pending.Find(session) == null, 20f, "the model and the finalize, once the server is back");
                AssertNames(_server.FinalizeBodies.Last(), CopiesOf(session).Single());
            }
        }

        private void AssertOwed(string session, string when)
        {
            PendingFinalize owed = ScanCapture.Pending.Find(session);
            Assert.IsNotNull(owed?.ModelFile, "the model is owed, " + when);
            Assert.AreEqual(0, owed.Attempts, "with no try used up, " + when);
            CollectionAssert.DoesNotContain(_server.Finalized, session, "not finalized without it, " + when);
        }

        [UnityTest]
        public IEnumerator AModelTooLargeForAProxy_IsGivenUp_OnceTheServerItselfAnswers()
        {
            // Not at Stop, which does not ask who refuses it. The app's own try asks the server for the session once more: what
            // refused the model is in front of the server then, and would each time.
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _server.AnswerAs(MockScanServer.SmallProxy, call => call == "POST /upload-scan");
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);
            AssertOwed(session, "at Stop");

            _capture.RetryPendingNow();
            yield return Until(() => !_capture.LastFinalizeFailed, 20f, "the finalize without it");
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized);
            StringAssert.DoesNotContain("glbFilename", _server.FinalizeBodies.Single());
            Assert.IsNull(ScanCapture.Pending.Find(session));
        }

        [UnityTest]
        public IEnumerator AModelTooLargeForWhatTookTheServersPlace_StaysOwed()
        {
            // The server answers for the session, and something else has its address by the time the model goes. Its 413 was
            // taken for that of a proxy in front of the server, and the model given up.
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            const string upload = "POST /upload-scan";
            int Sent() => _server.Authorizations.Count(a => a.Key == upload);
            string token = "the-old-session-token";
            _server.AnswerAs(MockScanServer.SmallProxy, call => call == upload);
            _capture = NewCapture(ClientFor(_server, () => token));
            string session = null;
            yield return RecordAndStop(s => session = s);
            AssertOwed(session, "at Stop");

            bool gone = false;
            _server.AnswerAs(MockScanServer.SmallProxy, call => gone |= call == upload);
            int sent = Sent();
            _capture.RetryPendingNow();
            yield return Until(() => Sent() == sent + 1 && !_capture.IsSendingKept, 20f, "the try something else answers");
            AssertOwed(session, "with something else at the address from then on");

            // The server has its address again, and wants a sign-in before it answers for the session.
            _server.AnswerAs(MockScanServer.SmallProxy, call =>
            {
                if (call != upload) return false;
                _server.RequiredToken = "the-next-session-token";
                return true;
            });
            _capture.RetryPendingNow();
            yield return Until(() => Sent() == sent + 2 && !_capture.IsSendingKept, 20f, "the try the server wants a sign-in after");
            AssertOwed(session, "with a sign-in wanted");
            StringAssert.Contains("once the server takes your sign-in", _capture.Status);

            token = "the-next-session-token";
            _server.AnswerAs(null);
            _capture.RetryPendingNow();
            yield return Until(() => ScanCapture.Pending.Find(session) == null, 20f, "the model and the finalize, signed in");
            AssertNames(_server.FinalizeBodies.Last(), CopiesOf(session).Single());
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
            Assert.IsTrue(_capture.LastChangesWait);
            Assert.IsFalse(_capture.LastFinalizeFailed, "the scan itself is finalized, naming the first copy");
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
            yield return Until(() => ScanCapture.Pending.Find(session) == null && !_capture.IsSendingKept, 20f, "the finalize without it");
            CollectionAssert.AreEqual(new[] { "{}" }, _server.FinalizeBodies);
            Assert.IsEmpty(_server.UploadKeys);
            StringAssert.EndsWith("; its model could not be sent", _capture.Status, "nothing is there to stay on this device");
        }

        [UnityTest]
        public IEnumerator AChangeThatCannotBeRead_IsSaidToBe()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);
            Assert.IsTrue(_capture.KeepChangedModel(session, "quest-scan-missing.glb", 3, 8));
            yield return Until(() => ScanCapture.Pending.Find(session) == null && !_capture.IsSendingKept, 20f, "the change to be given up");
            Assert.AreEqual("your changes could not be sent (the copy on this device cannot be read); the scan on the server stays as it was",
                            _capture.Status);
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
            Assert.IsTrue(_capture.LastFinalizeFailed, "the session was never finalized");
            Assert.IsFalse(_capture.LastChangesWait, "so it is not only its changes that wait");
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
        public IEnumerator ASessionTheServerNoLongerHas_GetsNoModel([Values] bool changes)
        {
            const string session = "sess-test-gone"; // deleted on the server since
            PutOwed(session, _models.Keep(session));
            if (changes)
            {
                PendingFinalize owed = ScanCapture.Pending.Find(session);
                owed.GlbFilename = owed.Named = "1764324000_quest-scan.glb";
                ScanCapture.Pending.Put(owed);
            }
            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Pending.Find(session) == null, 20f, "the record to be dropped");
            Assert.IsEmpty(_server.UploadKeys, "no scan of it is sent");
            Assert.IsEmpty(_server.Finalized);
            Assert.AreEqual((changes ? "the changes to" : "the model of") + " a scan from last time (session " + session + ") could not be sent, as the " +
                            "session is no longer on the server; " + (changes ? "they stay" : "it stays") + " on this device", _capture.Status);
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

        /// The Scan server's own failure, in its words.
        private static readonly MockScanServer.Stranger OwnFailure =
            new MockScanServer.Stranger(500, "{\"error\":\"Internal server error\"}", "application/json");

        [UnityTest]
        public IEnumerator AModelWhoseSessionTheServerFailsToTellOf_UsesOneOfItsTriesARun()
        {
            // No try was used, so the scan was never finalized.
            string session = _server.PlantSession();
            PutOwed(session, _models.Keep(session));
            string query = "GET /sessions/" + session;
            _server.AnswerAs(OwnFailure, call => call == query);

            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => _server.Authorizations.Any(a => a.Key == query), 30f, "the question");
            float first = Time.realtimeSinceStartup;
            yield return Until(() => _server.Authorizations.Count(a => a.Key == query) >= 3, 30f, "the question asked three times");
            Assert.Greater(Time.realtimeSinceStartup - first, 4f, "each failure puts the next one off for twice as long");
            Assert.AreEqual(1, ScanCapture.Pending.Find(session).Attempts);
            Assert.IsNotNull(ScanCapture.Pending.Find(session).ModelFile);
        }

        [UnityTest]
        public IEnumerator AModelWhoseSessionTheServerFailsToTellOf_AtItsLastTry_IsGivenUp_AndItsSessionFinalized()
        {
            string session = _server.PlantSession();
            PutOwed(session, _models.Keep(session));
            PendingFinalize owed = ScanCapture.Pending.Find(session);
            owed.Attempts = PendingFinalizeStore.MaxAttempts - 1;
            ScanCapture.Pending.Put(owed);
            _server.AnswerAs(OwnFailure, call => call == "GET /sessions/" + session);

            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Pending.Find(session) == null, 20f, "the finalize without it");
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized);
            Assert.IsEmpty(_server.UploadKeys, "the model was never sent");
            StringAssert.EndsWith("; its model could not be sent, and stays on this device", _capture.Status);
        }

        [UnityTest]
        public IEnumerator AModelGivenUp_IsSaid_BeforeTheFinalizeAfterItIsAnswered()
        {
            // It was said only after the finalize, which can take its whole time: a Start meanwhile lost it.
            string session = _server.PlantSession();
            PutOwed(session, _models.Keep(session));
            PendingFinalize owed = ScanCapture.Pending.Find(session);
            owed.SavedAtUtc = DateTime.UtcNow.AddDays(-PendingFinalizeStore.MaxUnansweredDays - 1);
            ScanCapture.Pending.Put(owed);
            _server.AnswerAs(MockScanServer.WebFront, call => call == "POST /upload-scan");
            _server.HoldFinalizeReplies = true;

            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => _server.HeldFinalizeReplies >= 1, 20f, "the finalize after the model is given up");
            Assert.AreEqual("the model of a scan from last time (session " + session + ") could not be sent (waited too long, or failed " +
                            "too often) and stays on this device", _capture.Status);
            _server.HoldFinalizeReplies = false;
            yield return Until(() => ScanCapture.Pending.Find(session) == null, 20f, "the finalize's reply");
        }

        [UnityTest]
        public IEnumerator WhatIsGivenUp_DuringAWithdrawal_IsSaidAfterIt()
        {
            _capture = NewCapture(ClientFor(_server));
            yield return RecordAndStop(_ => { });
            // An earlier scan at its last try, the answer to its finalize still on its way.
            string left = _server.PlantSession();
            PutFinalize(left, PendingFinalizeStore.MaxAttempts - 1);
            _server.FailNextFinalizes(1);
            _server.HoldFinalizeReplies = true;
            _capture.RetryPendingNow();
            yield return Until(() => _server.HeldFinalizeReplies >= 1, 20f, "its finalize");

            _capture.WithdrawConsent();
            _server.HoldScanDeletes = true; // the server answers one request at a time: the delete waits behind the finalize
            _server.HoldFinalizeReplies = false;
            yield return Until(() => ScanCapture.Pending.Find(left) == null, 20f, "it to be given up");
            Assert.AreEqual(ScanCapture.Phase.Withdrawing, _capture.CurrentPhase);

            _server.HoldScanDeletes = false;
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "the withdrawal");
            StringAssert.StartsWith("a scan from last time (session " + left + ") could not be finalized (waited too long, or failed too often); " +
                                    "given up; consent withdrawn: ", _capture.Status);
        }

        [UnityTest]
        public IEnumerator TheLastScansModel_GivenUpByTheApp_StaysSaid()
        {
            // The next retry's line replaced it, and nothing had it after that.
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            _server.FailNextScanUploads(UploadPolicy.Attempts); // Stop's upload fails
            string session = null;
            yield return RecordAndStop(s => session = s);
            _server.ScanUploadStatus = 422; // the server will not take it
            _server.HoldFinalizeReplies = true;
            _capture.RetryPendingNow();
            yield return Until(() => _server.HeldFinalizeReplies >= 1, 20f, "the finalize after the model is given up");
            StringAssert.StartsWith("the scan's model could not be sent (HTTP 422", _capture.Status, "said before the finalize's reply");
            Assert.AreEqual(_capture.GivenUp, _capture.Status, "once");
            _server.HoldFinalizeReplies = false;
            yield return Until(() => !_capture.LastFinalizeFailed && !_capture.IsSendingKept, 20f, "the finalize without it");
            StringAssert.StartsWith("finalized: session " + session, _capture.Status);
            StringAssert.EndsWith("; the scan's model could not be sent, and stays on this device", _capture.Status);

            string earlier = _server.PlantSession();
            PutFinalize(earlier);
            _capture.RetryPendingNow();
            yield return Until(() => ScanCapture.Pending.Find(earlier) == null, 20f, "the earlier scan's finalize");
            StringAssert.StartsWith("the scan's model could not be sent (HTTP 422", _capture.Status);
            StringAssert.EndsWith(") and stays on this device; a scan from last time is finalized now: session " + earlier, _capture.Status);
        }

        [UnityTest]
        public IEnumerator TheLastScansSessionGone_StaysSaid_UntilTheScanIsWithdrawn()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            _server.FailNextScanUploads(UploadPolicy.Attempts); // Stop's upload fails
            string session = null;
            yield return RecordAndStop(s => session = s);
            ApiResult deleted = default;
            yield return ClientFor(_server).DeleteSession(session, r => deleted = r);
            Assert.IsTrue(deleted.Ok, deleted.Describe());
            _capture.RetryPendingNow();
            yield return Until(() => ScanCapture.Pending.Find(session) == null && !_capture.IsSendingKept, 20f, "the model's try");
            string gone = "session " + session + " is no longer on the server, so its model is not sent; it stays on this device";
            Assert.AreEqual(gone, _capture.Status);

            string earlier = _server.PlantSession();
            PutFinalize(earlier);
            _capture.RetryPendingNow();
            yield return Until(() => ScanCapture.Pending.Find(earlier) == null, 20f, "the earlier scan's finalize");
            Assert.AreEqual(gone + "; a scan from last time is finalized now: session " + earlier, _capture.Status);

            // Withdrawn, the scan is the withdrawal's to speak of. What is given up after it is still said.
            _capture.WithdrawConsent();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "the withdrawal");
            StringAssert.StartsWith("consent withdrawn: ", _capture.Status);
            Assert.IsEmpty(_capture.GivenUp);
            PutFinalize("sess-gone");
            _capture.RetryPendingNow();
            yield return Until(() => ScanCapture.Pending.Find("sess-gone") == null, 20f, "another scan given up");
            Assert.AreEqual("a scan from last time (session sess-gone) could not be finalized: the session is no longer on the server",
                            _capture.GivenUp);
        }

        [UnityTest]
        public IEnumerator AGivenUpModel_IsNotSaid_OnceANewerCopyIsKept()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            _server.FailNextScanUploads(UploadPolicy.Attempts); // Stop's upload fails
            string session = null;
            yield return RecordAndStop(s => session = s);
            _server.ScanUploadStatus = 422;
            _capture.RetryPendingNow();
            yield return Until(() => !_capture.LastFinalizeFailed && !_capture.IsSendingKept, 20f, "the finalize without it");
            Assert.IsNotEmpty(_capture.GivenUp);

            // A tag changes, and the server takes the newer copy.
            _server.ScanUploadStatus = 0;
            Assert.IsTrue(_capture.KeepChangedModel(session, _models.Keep(session), 3, 8));
            yield return Until(() => _server.Uploads.Length == 1 && ScanCapture.Pending.Find(session) == null && !_capture.IsSendingKept, 20f,
                               "the newer copy to go up, and its finalize");
            Assert.IsEmpty(_capture.GivenUp);
            StringAssert.StartsWith("finalized: session ", _capture.Status);
        }

        [UnityTest]
        public IEnumerator AGivenUpModel_IsNotSaid_OnceANewerCopyIsSent_ThatTheDeviceCouldNotKeep()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            _server.FailNextScanUploads(UploadPolicy.Attempts); // Stop's upload fails
            yield return RecordAndStop(_ => { });
            _server.ScanUploadStatus = 422;
            _capture.RetryPendingNow();
            yield return Until(() => !_capture.LastFinalizeFailed && !_capture.IsSendingKept, 20f, "the finalize without it");
            Assert.IsNotEmpty(_capture.GivenUp);

            // A tag changes. The device has no room for the newer copy, and the server takes it.
            _server.ScanUploadStatus = 0;
            _models.HasRoom = false;
            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "the changes to be sent");
            Assert.IsEmpty(_capture.GivenUp);
            Assert.AreEqual("your changes are saved in the scan", _capture.Status);
        }

        [UnityTest]
        public IEnumerator AModelRefusedAfterTheNextStart_IsSaidOfItsOwnScan([Values] bool cancelled)
        {
            // It read as the new scan's model, and after a cancelled start the status line never had it.
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            ScanServerClient client = ClientFor(_server);
            _capture = NewCapture(client);
            _server.FailNextScanUploads(UploadPolicy.Attempts); // Stop's upload fails
            string session = null;
            yield return RecordAndStop(s => session = s);
            _server.ScanUploadStatus = 422;
            _server.HoldUploadReplies = true;
            _capture.RetryPendingNow();
            yield return Until(() => _server.HeldUploadReplies == 1 && client.ScanUploadLanding, 10f, "the model to land");
            _capture.StartScan();
            if (cancelled) _capture.WithdrawConsent(); // which only calls off the new scan
            _server.ScanUploadStatus = 0;
            _server.HoldUploadReplies = false;

            string line = "the model of a scan from last time (session " + session + ") could not be sent (HTTP 422";
            if (cancelled)
            {
                yield return Until(() => ScanCapture.Pending.Find(session) == null && !_capture.IsSendingKept, 20f,
                                   "the finalize without it");
                StringAssert.StartsWith(line, _capture.Status);
                StringAssert.EndsWith("; the new scan was cancelled before it started; the scan before it is unchanged", _capture.Status);
            }
            else
            {
                yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording && ScanCapture.Pending.Find(session) == null,
                                   20f, "the new scan, and the earlier one's finalize");
                string later = _capture.SessionId;
                yield return Walk(1);
                _capture.StopScan();
                yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "the new scan to be finalized");
                StringAssert.StartsWith(line, _capture.Status);
                StringAssert.Contains("; finalized: session " + later, _capture.Status);
            }
            StringAssert.StartsWith(line, _capture.GivenUp);
        }

        [UnityTest]
        public IEnumerator AModelAndItsFinalizeRefusedAfterTheNextStart_AreBothSaid([Values] bool cancelled)
        {
            // The finalize's line took the model's place, and nothing then said the model was never sent.
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            ScanServerClient client = ClientFor(_server);
            _capture = NewCapture(client);
            _server.FailNextScanUploads(UploadPolicy.Attempts); // Stop's upload fails
            string session = null;
            yield return RecordAndStop(s => session = s);
            _server.ScanUploadStatus = 422;
            _server.HoldUploadReplies = true;
            _server.FailNextFinalizes(1, 422);
            _capture.RetryPendingNow();
            yield return Until(() => _server.HeldUploadReplies == 1 && client.ScanUploadLanding, 10f, "the model to land");
            _capture.StartScan();
            if (cancelled) _capture.WithdrawConsent(); // which only calls off the new scan
            _server.ScanUploadStatus = 0;
            _server.HoldUploadReplies = false;

            if (cancelled)
            {
                yield return Until(() => ScanCapture.Pending.Find(session) == null && !_capture.IsSendingKept, 20f, "both refusals");
            }
            else
            {
                // What was given up is said once the new scan has ended.
                yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording && ScanCapture.Pending.Find(session) == null,
                                   20f, "the new scan, and both refusals");
                yield return Walk(1);
                _capture.StopScan();
                yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "the new scan to be finalized");
            }
            StringAssert.StartsWith("a scan from last time (session " + session + ") could not be finalized: HTTP 422",
                                    _capture.GivenUp);
            StringAssert.Contains("; given up; its model could not be sent, and stays on this device", _capture.GivenUp);
        }

        [UnityTest]
        public IEnumerator AnEarlierScansModelAndFinalizeRefused_AreBothKept()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            _server.FailNextScanUploads(UploadPolicy.Attempts); // the first scan's upload at Stop fails
            string earlier = null;
            yield return RecordAndStop(s => earlier = s);
            yield return RecordAndStop(s => { });
            _server.ScanUploadStatus = 422;
            _server.FailNextFinalizes(1, 422);
            _capture.RetryPendingNow();

            yield return Until(() => ScanCapture.Pending.Find(earlier) == null && !_capture.IsSendingKept, 20f, "both refusals");
            StringAssert.StartsWith("a scan from last time (session " + earlier + ") could not be finalized: HTTP 422",
                                    _capture.GivenUp);
            StringAssert.Contains("; given up; its model could not be sent, and stays on this device", _capture.GivenUp);
        }

        [UnityTest]
        public IEnumerator ASessionFoundGoneAfterACancelledStart_IsSaid()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            _server.FailNextScanUploads(UploadPolicy.Attempts); // Stop's upload fails
            string session = null;
            yield return RecordAndStop(s => session = s);
            ApiResult deleted = default;
            yield return ClientFor(_server).DeleteSession(session, r => deleted = r);
            Assert.IsTrue(deleted.Ok, deleted.Describe());
            _capture.RetryPendingNow(); // the server is asked about the session
            _capture.StartScan();
            _capture.WithdrawConsent(); // and the new start called off before the answer is in
            yield return Until(() => ScanCapture.Pending.Find(session) == null && !_capture.IsSendingKept, 20f, "the answer");
            StringAssert.StartsWith("session " + session + " is no longer on the server", _capture.Status);
            StringAssert.EndsWith("; the new scan was cancelled before it started; the scan before it is unchanged", _capture.Status);
        }

        [UnityTest]
        public IEnumerator AFinalizeRefusedAfterTheNextStart_IsStillSaid([Values] bool cancelled)
        {
            // The record went, and only the log said so.
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            _server.FailNextScanUploads(UploadPolicy.Attempts); // Stop's upload fails
            string session = null;
            yield return RecordAndStop(s => session = s);
            _server.FailNextFinalizes(1, 422);
            _server.HoldFinalizeReplies = true;
            _capture.RetryPendingNow(); // the model goes up, then the finalize
            yield return Until(() => _server.HeldFinalizeReplies >= 1, 20f, "the finalize");
            _capture.StartScan();
            if (cancelled) _capture.WithdrawConsent(); // which only calls off the new scan
            _server.HoldFinalizeReplies = false;

            string line = "a scan from last time (session " + session + ") could not be finalized: HTTP 422";
            if (cancelled)
            {
                yield return Until(() => ScanCapture.Pending.Find(session) == null && !_capture.IsSendingKept, 20f, "the refusal");
                StringAssert.StartsWith(line, _capture.Status);
                StringAssert.EndsWith("; given up; the new scan was cancelled before it started; the scan before it is unchanged",
                                      _capture.Status);
            }
            else
            {
                yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording && ScanCapture.Pending.Find(session) == null,
                                   20f, "the new scan, and the refusal");
                string later = _capture.SessionId;
                yield return Walk(1);
                _capture.StopScan();
                yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "the new scan to be finalized");
                StringAssert.StartsWith(line, _capture.Status);
                StringAssert.Contains("; given up; finalized: session " + later, _capture.Status);
            }
            StringAssert.StartsWith(line, _capture.GivenUp);
        }

        [UnityTest]
        public IEnumerator TheLastChanges_TheSessionRefuses_StaySaid_WhenAnotherScanIsFinalized()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);
            _server.FailNextFinalizes(1, 422);
            Assert.IsTrue(_capture.KeepChangedModel(session, _models.Keep(session), 3, 8));
            yield return Until(() => _server.Uploads.Length == 2 && ScanCapture.Pending.Find(session) == null && !_capture.IsSendingKept,
                               20f, "the change to go up, and its finalize to be refused");
            string refused = _capture.Status;
            StringAssert.StartsWith("your changes are uploaded, but the session could not be updated: HTTP 422", refused);
            Assert.AreEqual(refused, _capture.GivenUp);

            string earlier = _server.PlantSession();
            PutFinalize(earlier);
            _capture.RetryPendingNow();
            yield return Until(() => ScanCapture.Pending.Find(earlier) == null, 20f, "the earlier scan's finalize");
            Assert.AreEqual(refused + "; a scan from last time is finalized now: session " + earlier, _capture.Status);
        }

        [UnityTest]
        public IEnumerator AnEarlierScanGivenUp_WhileTheLastFinalizeStaysFailed_CountsNothingTwice()
        {
            // The last scan's model, which its line states, was listed again in front and counted as one more scan.
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            _server.FailNextScanUploads(UploadPolicy.Attempts); // Stop's upload fails
            yield return RecordAndStop(_ => { });
            _server.ScanUploadStatus = 422;
            _server.FailNextFinalizes(1);
            _capture.RetryPendingNow();
            yield return Until(() => !_capture.IsSendingKept && _capture.Status.StartsWith("finalize failed: ", StringComparison.Ordinal),
                               20f, "the model to be given up, and the finalize to fail");
            string failed = _capture.Status;

            string earlier = _server.PlantSession();
            PutFinalize(earlier, PendingFinalizeStore.MaxAttempts - 1);
            _server.FailNextFinalizes(1);
            _capture.RetryPendingNow();
            yield return Until(() => ScanCapture.Pending.Find(earlier) == null, 20f, "the earlier scan to be given up");
            Assert.AreEqual("a scan from last time (session " + earlier + ") could not be finalized (waited too long, or failed too " +
                            "often); given up; " + failed, _capture.Status);
        }

        [UnityTest]
        public IEnumerator AModelWhoseSessionIsGone_StaysSaid([Values] bool afterAFailedFinalize)
        {
            const string gone = "sess-gone";
            const string line = "the model of a scan from last time (session sess-gone) could not be sent, as the session is no longer on " +
                                "the server; it stays on this device";
            string then = null;
            var said = new List<string>();
            if (afterAFailedFinalize)
            {
                // The last scan's line stays, so the retry's own is only logged.
                _capture = NewCapture(ClientFor(_server));
                _server.FailNextFinalizes(1);
                yield return RecordAndStop(_ => { });
                Assert.IsTrue(_capture.LastFinalizeFailed);
                then = _capture.Status;
                PutOwed(gone, _models.Keep(gone));
                _capture.Changed += () => said.Add(_capture.Status);
                _capture.RetryPendingNow();
            }
            else
            {
                PutOwed(gone, _models.Keep(gone));
                string sent = _server.PlantSession();
                PutFinalize(sent);
                then = "a scan from last time is finalized now: session " + sent;
                _capture = NewCapture(ClientFor(_server));
                _capture.Changed += () => said.Add(_capture.Status);
            }
            yield return Until(() => ScanCapture.Pending.Find(gone) == null && said.Any(t => t.EndsWith(then, StringComparison.Ordinal)), 20f,
                               "it to be given up, and said");
            Assert.AreEqual(line + "; " + then, _capture.Status);
            Assert.IsEmpty(said.FindAll(t => t.IndexOf(line, StringComparison.Ordinal) != t.LastIndexOf(line, StringComparison.Ordinal)),
                           "no line says it twice");
        }

        [UnityTest]
        public IEnumerator ARefusalOfStart_WhileChangesGoUp_ComesBeforeWhatWasGivenUp()
        {
            _capture = NewCapture(ClientFor(_server));
            yield return RecordAndStop(_ => { });
            _server.HoldUploadReplies = true;
            _capture.ResaveScan();
            yield return Until(() => _server.HeldUploadReplies >= 1, 20f, "the changed copy to go up");
            // A scan for a server the app no longer points at, past the longest wait.
            ScanCapture.Pending.Put(new PendingFinalize
            {
                Owner = ScanQueueOwner.Public, SessionId = "sess-left", Server = "http://127.0.0.1:9/", Stage = PendingStage.Finalizing,
                SavedAtUtc = DateTime.UtcNow.AddDays(-PendingFinalizeStore.MaxUnansweredDays - 1),
            });
            _capture.RetryPendingNow();
            yield return Until(() => ScanCapture.Pending.Find("sess-left") == null, 20f, "it to be given up");

            _capture.StartScan();
            Assert.AreEqual("your changes are still being sent to the scan; try again in a moment; a scan from last time (session " +
                            "sess-left) could not be finalized (waited too long, or failed too often); given up", _capture.Status);
            _server.HoldUploadReplies = false;
            yield return Until(() => !_capture.IsResaving, 20f, "the changes to land");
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
        public IEnumerator AModelThatWaitedTooLong_IsSentWhenTheServerAnswers([Values] bool pastTheLongestWait)
        {
            // It was given up at the launch before it was sent even once.
            string session = _server.PlantSession();
            PutOwed(session, _models.Keep(session));
            PendingFinalize owed = ScanCapture.Pending.Find(session);
            owed.SavedAtUtc = DateTime.UtcNow.AddDays(-(pastTheLongestWait ? PendingFinalizeStore.MaxUnansweredDays : PendingFinalizeStore.MaxAgeDays) - 1);
            ScanCapture.Pending.Put(owed);

            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Pending.Find(session) == null && !_capture.IsSendingKept, 20f, "the model, then the finalize");
            Assert.AreEqual(1, _models.SentByApp.Count);
            AssertNames(_server.FinalizeBodies.Single(), _server.Uploads.Single().StoredName);
        }

        [UnityTest]
        public IEnumerator AModelThatWaitedTooLong_WaitsOnWhileTheServerIsOutOfReach()
        {
            string session = _server.PlantSession();
            PutOwed(session, _models.Keep(session));
            PendingFinalize owed = ScanCapture.Pending.Find(session);
            owed.SavedAtUtc = DateTime.UtcNow.AddDays(-PendingFinalizeStore.MaxUnansweredDays - 1);
            ScanCapture.Pending.Put(owed);
            _server.AnswerAs(MockScanServer.SignInPage);

            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => _capture.Status.StartsWith("the model of a scan from last time (session " + session + ") still waits"), 20f,
                               "the launch's try to be answered; it says " + _capture.Status);
            Assert.IsNotNull(ScanCapture.Pending.Find(session).ModelFile, "something else's answer is not the server's");
        }

        [UnityTest]
        public IEnumerator AModelTheServerFails_IsNotGivenUpForItsAge()
        {
            string session = _server.PlantSession();
            PutOwed(session, _models.Keep(session));
            PendingFinalize owed = ScanCapture.Pending.Find(session);
            owed.SavedAtUtc = DateTime.UtcNow.AddDays(-PendingFinalizeStore.MaxUnansweredDays - 1);
            ScanCapture.Pending.Put(owed);
            _server.ScanUploadStatus = 503;

            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => _capture.Status.StartsWith("the model of a scan from last time (session " + session + ") still waits"), 20f,
                               "the launch's try to fail; it says " + _capture.Status);
            Assert.IsNotNull(ScanCapture.Pending.Find(session).ModelFile);
            Assert.AreEqual(1, ScanCapture.Pending.Find(session).Attempts);
        }

        [UnityTest]
        public IEnumerator WhatWaitedTooLong_IsSaidToBeGivenUp([Values] bool finalized)
        {
            string session = null;
            if (finalized)
            {
                yield return KeepAChangeThatCannotBeSentYet((s, f) => session = s);
                UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            }
            else
            {
                session = _server.PlantSession();
                PutOwed(session, _models.Keep(session));
            }
            PendingFinalize owed = ScanCapture.Pending.Find(session);
            owed.SavedAtUtc = DateTime.UtcNow.AddDays(-PendingFinalizeStore.MaxUnansweredDays - 1);
            ScanCapture.Pending.Put(owed);
            // Its web front answers in the server's place when the model arrives.
            _server.AnswerAs(MockScanServer.WebFront, call => call == "POST /upload-scan");

            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Pending.Find(session) == null && !_capture.IsSendingKept, 20f, "the launch to give it up");
            if (finalized)
            {
                Assert.AreEqual("the changes to a scan from last time (session " + session + ") could not be sent (waited too long, or " +
                                "failed too often) and stay on this device; the scan on the server stays as it was", _capture.Status);
            }
            else
            {
                StringAssert.EndsWith("session " + session + "; its model could not be sent, and stays on this device", _capture.Status);
            }
        }

        [UnityTest]
        public IEnumerator AnUploadedChangeNotNamedInTime_IsSaidToBeGivenUp([Values(0, 1, 2)] int others)
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);
            _server.FailNextFinalizes(1);
            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "a change to go up, and its finalize to fail");
            StringAssert.EndsWith("; the app tries again when it next starts", _capture.Status);
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);

            PendingFinalize owed = ScanCapture.Pending.Find(session);
            Assert.IsNull(owed.ModelFile);
            owed.SavedAtUtc = DateTime.UtcNow.AddDays(-PendingFinalizeStore.MaxUnansweredDays - 1);
            for (int i = 1; i <= others; i++) // finished scans whose changes wait on the device as long
            {
                string other = _server.PlantSession();
                ScanCapture.Pending.Put(new PendingFinalize
                {
                    Owner = ScanQueueOwner.Public, SessionId = other, Server = owed.Server, Stage = PendingStage.Finalizing, Named = i + ".glb", GlbFilename = i + ".glb",
                    ModelFile = _models.Keep(other), SavedAtUtc = owed.SavedAtUtc,
                });
            }
            ScanCapture.Pending.Put(owed);
            // The server's web front answers in its place.
            _server.AnswerAs(MockScanServer.WebFront, call => call == "POST /upload-scan" || call.EndsWith("/finalize", StringComparison.Ordinal));

            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Pending.All().Count == 0, 20f, "the launch to give them up");
            Assert.AreEqual("the changes to a scan from last time (session " + session + ") are uploaded, but the session could not be updated " +
                            "(waited too long, or failed too often); given up" +
                            (others == 0 ? "" : others == 1 ? "; what 1 more scan still had to send is given up too"
                                                            : "; what 2 more scans still had to send is given up too"), _capture.Status);
            Assert.AreEqual(1, _server.Finalized.Count(id => id == session), "Stop's alone");
            Assert.AreEqual(3, _server.Authorizations.Count(a => a.Key == "POST /sessions/" + session + "/finalize"),
                            "Stop's, the change's, and the one try before it is given up");
        }

        [UnityTest]
        public IEnumerator WhatStillWaitsAfterALaunch_IsNamed_WithWhenItGoes([Values] bool finalized)
        {
            string session = null;
            if (finalized)
            {
                yield return KeepAChangeThatCannotBeSentYet((s, f) => session = s);
                UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            }
            else
            {
                ScanCapture.WaitingRetrySecondsForTests = 600f;
                session = _server.PlantSession();
                PutOwed(session, _models.Keep(session));
            }
            int tries = _server.UploadKeys.Length;
            _server.FailNextScanUploads(UploadPolicy.Attempts);
            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => _server.UploadKeys.Length == tries + UploadPolicy.Attempts && !_capture.IsSendingKept, 20f,
                               "the launch's send to fail");
            StringAssert.StartsWith((finalized ? "the changes to a scan from last time (session " + session + ") still wait"
                                               : "the model of a scan from last time (session " + session + ") still waits") +
                                    " on this device for the server (", _capture.Status);
            StringAssert.EndsWith(finalized ? "); the app sends them when the server answers again"
                                            : "); the app sends it when the server answers again", _capture.Status);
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
            Assert.IsTrue(_capture.LastChangesWait);
            Assert.IsFalse(_capture.LastFinalizeFailed, "the scan itself is finalized, naming the first copy");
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
            Assert.IsTrue(_capture.LastChangesWait, "the change waits");
            Assert.IsFalse(_capture.LastFinalizeFailed, "the scan is finalized still, naming the first copy");

            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => _server.DeletedScans.Length > 0, 20f, "the finalize at the next launch, then the delete");
            AssertNames(_server.FinalizeBodies.Last(), second);
            CollectionAssert.AreEqual(new[] { first }, _server.DeletedScans, "the copy it replaced");
            Assert.AreEqual(2, _server.Uploads.Length, "nothing is uploaded again");
            Assert.IsNull(ScanCapture.Pending.Find(session));
            yield return Until(() => _capture.Status == "the changes to a scan from last time are saved now: session " + session, 5f,
                               "the launch to say so; status: " + _capture.Status);
        }

        [UnityTest]
        public IEnumerator AFinalizedScansChange_OnAServerTheAppLeft_SaysWhichStartSendsItAgain()
        {
            // A launch finalizes only on the server the settings name.
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            yield return RecordAndStop(_ => { });
            using (var other = new MockScanServer())
            {
                Assert.IsTrue(_capture.SetClient(ClientFor(other)));
                _server.FailNextFinalizes(1);
                _capture.ResaveScan();
                yield return Until(() => !_capture.IsResaving, 20f, "the change to be sent");
                Assert.IsTrue(_capture.LastChangesWait);
                StringAssert.EndsWith("; the app tries again when it next starts, pointed at that server", _capture.Status);
                Assert.IsEmpty(other.Authorizations);
            }
        }

        [UnityTest]
        public IEnumerator AChangeGivenUp_AfterTheScansKeyframesWaited_DoesNotSayTheModelIsMissing()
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
                return _capture.Gate.Waiting > 0;
            }, 20f, "a keyframe kept on the device");
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 40f, "the scan to be stopped");
            string first = CopiesOf(session).Single();

            // A change of the person's is kept behind it, and the server will not take that one.
            _server.ScanUploadStatus = 413;
            Assert.IsTrue(_capture.KeepChangedModel(session, _models.Keep(session), 3, 8));
            _server.FailNextKeyframes(0);
            _capture.RetryPendingNow();
            yield return Until(() => !_capture.LastFinalizeFailed && !_capture.IsSendingKept, 30f, "the keyframe, then the finalize");
            AssertNames(_server.FinalizeBodies.Single(), first);
            StringAssert.EndsWith("; your changes to it could not be sent, and stay on this device", _capture.Status);
            StringAssert.StartsWith("your changes could not be sent (", _capture.GivenUp, "beside Stop's copy, it is a change");
        }

        [UnityTest]
        public IEnumerator AFinalizedScansChange_CutOffAsItIsFinalized_IsNamedAtTheNextLaunch()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);
            string first = _server.Uploads.Single().StoredName;

            _server.HoldFinalizeReplies = true;
            _capture.ResaveScan();
            yield return Until(() => _server.HeldFinalizeReplies > 0, 20f, "the finalize naming the changed copy");
            string second = _server.Uploads[1].StoredName;
            UnityEngine.Object.DestroyImmediate(_capture.gameObject); // the app ends before its answer is in
            _server.HoldFinalizeReplies = false;
            PendingFinalize left = ScanCapture.Pending.Find(session);
            Assert.AreEqual(second, left?.GlbFilename, "noted before the finalize went");
            CollectionAssert.AreEqual(new[] { first }, left.Replaced);

            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => _server.DeletedScans.Length > 0, 20f, "the finalize at the next launch, then the delete");
            AssertNames(_server.FinalizeBodies.Last(), second);
            CollectionAssert.AreEqual(new[] { first }, _server.DeletedScans, "the copy it replaced");
            Assert.AreEqual(2, _server.Uploads.Length, "nothing is uploaded again");
            Assert.IsNull(ScanCapture.Pending.Find(session));
        }

        [UnityTest]
        public IEnumerator AFinalizedScansChange_WhoseFinalizeSomethingElseAnswers_IsStillOwed()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);

            string finalize = "POST /sessions/" + session + "/finalize";
            foreach (MockScanServer.Stranger stranger in MockScanServer.Strangers.Append(MockScanServer.WebFront))
            {
                _server.AnswerAs(stranger, call => call == finalize);
                _capture.ResaveScan(); // each sends a copy of its own
                yield return Until(() => !_capture.IsResaving, 20f, "the change to be sent, answered " + stranger);
                PendingFinalize pending = ScanCapture.Pending.Find(session);
                Assert.AreEqual(_server.Uploads.Last().StoredName, pending?.GlbFilename, "still to be named, answered " + stranger);
                Assert.AreEqual(0, pending.Attempts, "and no try is used up, answered " + stranger);
                Assert.IsEmpty(_server.DeletedScans, "nor any copy deleted, answered " + stranger);
                Assert.IsTrue(_capture.LastChangesWait, "answered " + stranger);
                StringAssert.EndsWith("; the app tries again when it next starts", _capture.Status, "answered " + stranger);
            }

            // The next launch meets the server: the session names the last copy, and the others go.
            _server.AnswerAs(null);
            string[] copies = _server.Uploads.Select(u => u.StoredName).ToArray();
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => _server.DeletedScans.Length == copies.Length - 1, 20f, "the finalize, then the earlier copies' deletes");
            AssertNames(_server.FinalizeBodies.Last(), copies.Last());
            CollectionAssert.AreEquivalent(copies.Take(copies.Length - 1), _server.DeletedScans);
            Assert.IsNull(ScanCapture.Pending.Find(session));
        }

        // Deleting a scan also deletes what was done with it on the server since, and the server does not say whether anything
        // was. So only a change named soon after it was made takes the earlier copy's place.

        [UnityTest]
        public IEnumerator AChangeNamedLongAfterItWasMade_LeavesTheEarlierCopy_ForAWithdrawalToDelete()
        {
            string session = null, first = null;
            yield return KeepAChangeThatCannotBeSentYet((s, f) => (session, first) = (s, f));
            ChangedLongAgo(session);
            _capture.RetryPendingNow();
            yield return Until(() => ScanCapture.Pending.Find(session) == null && !_capture.IsSendingKept, 20f, "the change, then its finalize");
            string second = _server.Uploads.Last().StoredName;
            AssertNames(_server.FinalizeBodies.Last(), second);
            Assert.IsEmpty(_server.DeletedScans);
            Assert.AreEqual("your changes are saved in the scan; the earlier copy stays on the server too: delete it there if you do not need it",
                            _capture.Status);
            Assert.IsFalse(_capture.LastChangesWait);

            _server.SessionDeleteWithoutScans = true; // only a delete by name takes a copy
            _capture.WithdrawConsent();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle && _server.DeletedScans.Length == 2, 20f, "the withdrawal");
            CollectionAssert.AreEquivalent(new[] { first, second }, _server.DeletedScans);
        }

        [UnityTest]
        public IEnumerator AChangeNamedAtAMuchLaterLaunch_LeavesTheEarlierCopy()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);
            _server.FailNextFinalizes(1);
            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "the change to go up, and its finalize to fail");

            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            ChangedLongAgo(session);
            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Pending.Find(session) == null && !_capture.IsSendingKept, 20f, "the finalize at the launch");
            AssertNames(_server.FinalizeBodies.Last(), _server.Uploads[1].StoredName);
            Assert.IsEmpty(_server.DeletedScans);
            Assert.AreEqual("the changes to a scan from last time are saved now: session " + session +
                            "; the earlier copy stays on the server too: delete it there if you do not need it", _capture.Status);
        }

        [UnityTest]
        public IEnumerator AChangeThatTookLongToGoUp_CountsFromWhenItWasMade()
        {
            // The app can be away for hours while its copy goes up, and the earlier one be worked with on the server meanwhile.
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);
            _server.HoldUploadReplies = true;
            _capture.ResaveScan();
            yield return Until(() => _server.HeldUploadReplies == 1, 20f, "the change to go up");
            DateTime sent = DateTime.UtcNow;
            yield return new WaitForSecondsRealtime(1.5f);
            _server.FailNextFinalizes(1);
            _server.HoldUploadReplies = false;
            yield return Until(() => !_capture.IsResaving, 20f, "its finalize to fail");
            Assert.LessOrEqual(ScanCapture.Pending.Find(session).ChangedAtUtc.Value, sent);
        }

        [UnityTest]
        public IEnumerator AChangeMadeLongBeforeItIsSent_LeavesTheEarlierCopy([Values] bool keptFirst)
        {
            // One that waited for an earlier change's upload while the app was away (ScanApp).
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);
            DateTime made = DateTime.UtcNow.AddMinutes(-PendingFinalizeStore.ReplaceMinutes - 1);
            if (keptFirst) Assert.IsTrue(_capture.KeepChangedModel(session, _models.Keep(session), 3, 8, made));
            else _capture.ResaveScan(made);
            yield return Until(() => _server.Finalized.Length == 2 && !_capture.IsSendingKept && !_capture.IsResaving, 20f, "the change, then its finalize");
            AssertNames(_server.FinalizeBodies.Last(), _server.Uploads[1].StoredName);
            Assert.IsEmpty(_server.DeletedScans);
            Assert.AreEqual("your changes are saved in the scan; the earlier copy stays on the server too: delete it there if you do not need it",
                            _capture.Status);
        }

        [UnityTest]
        public IEnumerator TheTimeSinceTheChange_IsLookedAtAgain_BeforeEachCopysDelete()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            yield return RecordAndStop(_ => { });
            string first = _server.Uploads.Single().StoredName;
            _server.FailNextFinalizes(1);
            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "a change to go up, and its finalize to fail");

            // The next change replaces both copies, and the app is away for a while as the first one's delete is out.
            _server.HoldScanDeletes = true;
            _capture.ResaveScan();
            yield return Until(() => _server.HeldScanDeletes == 1, 20f, "the first copy's delete");
            ScanServerClient.UtcNowForTests = () => DateTime.UtcNow.AddMinutes(PendingFinalizeStore.ReplaceMinutes + 1);
            _server.HoldScanDeletes = false;
            yield return Until(() => !_capture.IsResaving, 20f, "its answer");
            CollectionAssert.AreEqual(new[] { first }, _server.DeletedScans, "the second copy stays");
            StringAssert.EndsWith("; the earlier copy stays on the server too: delete it there if you do not need it", _capture.Status);
        }

        [UnityTest]
        public IEnumerator EveryEarlierCopyThatStays_IsSpokenOf([Values("too late", "jobs use both", "a delete fails, a job uses the other")] string why)
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);
            for (int change = 1; change <= 2; change++)
            {
                _server.FailNextFinalizes(1);
                _capture.ResaveScan();
                yield return Until(() => !_capture.IsResaving, 20f, "change " + change + " to go up, and its finalize to fail");
            }
            if (why == "too late") ChangedLongAgo(session);
            else _server.HoldJobs = true;
            if (why.StartsWith("a delete fails")) _server.FailNextScanDeletes(1);

            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => _capture.Status.StartsWith("the changes to a scan from last time are saved now"), 20f, "the next launch");
            Assert.IsEmpty(_server.DeletedScans);
            Assert.AreEqual(why == "too late" ? 0 : why == "jobs use both" ? 2 : 1, _server.DeletesWaiting.Length);
            StringAssert.Contains(why == "too late" ? "; earlier copies stay on the server too: delete them there if you do not need them"
                                  : why == "jobs use both" ? "; the server deletes the earlier copies once the jobs using them have ended"
                                  : "; the earlier copy is still on the server (", _capture.Status);
        }

        [UnityTest]
        public IEnumerator AnEarlierCopyAJobStillUses_IsSaidToGoOnceThatEnds()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            yield return RecordAndStop(_ => { });
            _server.HoldJobs = true;
            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "a change, its finalize, then the first copy's delete");
            Assert.AreEqual("your changes are saved in the scan; the server deletes the earlier copy once the jobs using it have ended", _capture.Status);
        }

        // The server finalizes a session naming a copy it does not have. The copies that one replaces are then all that is left
        // of the scan, and the session's camera frames go with the last of them.

        [UnityTest]
        public IEnumerator AChangedCopyDeletedOnTheServer_LeavesTheEarlierOne_AtTheNextLaunch()
        {
            // Until that launch the server lists both, and someone deletes the newer one there.
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);
            _server.FailNextFinalizes(1);
            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "the change to go up, and its finalize to fail");
            string second = _server.Uploads[1].StoredName;
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            _server.DeleteScanByHand(second);

            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Pending.Find(session) == null && !_capture.IsSendingKept, 20f, "the finalize at the launch");
            AssertNames(_server.FinalizeBodies.Last(), second);
            CollectionAssert.AreEqual(new[] { second }, _server.DeletedScans, "the earlier copy stays");
            Assert.AreEqual("the changes to a scan from last time are not in it: session " + session +
                            "; the server no longer has the changed copy, so the earlier one stays", _capture.Status);
        }

        [UnityTest]
        public IEnumerator AChangedCopyDeletedOnTheServer_LeavesTheEarlierOne_ForAWithdrawalToDelete([Values] bool keptFirst)
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);
            string first = _server.Uploads.Single().StoredName;
            _server.HoldUploadReplies = true;
            if (keptFirst) Assert.IsTrue(_capture.KeepChangedModel(session, _models.Keep(session), 3, 8));
            else _capture.ResaveScan();
            yield return Until(() => _server.HeldUploadReplies == 1, 20f, "the change to land");
            string second = _server.Uploads[1].StoredName;
            _server.DeleteScanByHand(second);
            _server.HoldUploadReplies = false;
            yield return Until(() => _server.Finalized.Length == 2 && !_capture.IsSendingKept && !_capture.IsResaving, 20f, "the finalize");
            CollectionAssert.AreEqual(new[] { second }, _server.DeletedScans, "the earlier copy stays");
            Assert.AreEqual("your changes are not in the scan; the server no longer has the changed copy, so the earlier one stays", _capture.Status);

            _server.SessionDeleteWithoutScans = true; // only a delete by name takes a copy
            _capture.WithdrawConsent();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle && _server.DeletedScans.Contains(first), 20f, "the withdrawal");
        }

        [UnityTest]
        public IEnumerator OnlyTheServersWordThatItHasTheChangedCopy_LetsTheEarlierOneGo()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            yield return RecordAndStop(_ => { });
            foreach (MockScanServer.Stranger stranger in MockScanServer.Strangers.Append(MockScanServer.WebFront))
            {
                _server.AnswerAs(stranger, call => call.StartsWith("HEAD ", StringComparison.Ordinal));
                _capture.ResaveScan(); // each sends a copy of its own
                yield return Until(() => !_capture.IsResaving, 20f, "the change to be sent, the question answered " + stranger);
                Assert.IsEmpty(_server.DeletedScans, "answered " + stranger);
                StringAssert.EndsWith(stranger.Status == 404
                                          ? "; the server no longer has the changed copy, so the earlier one stays"
                                          : "; the server did not say whether it has the changed copy, so the earlier one stays",
                                      _capture.Status, "answered " + stranger);
            }

            _server.AnswerAs(null);
            string last = _capture.LastGlbFilename;
            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "a change the server itself answers for");
            CollectionAssert.AreEqual(new[] { last }, _server.DeletedScans, "the copy it replaced");
            Assert.AreEqual("your changes are saved in the scan", _capture.Status);
        }

        // A change given up leaves the scan on the server as it was: finalizing it again would change nothing there.

        [UnityTest]
        public IEnumerator AFinalizedScansChange_GivenUp_LeavesTheScanAsItWas()
        {
            string session = null, first = null;
            yield return KeepAChangeThatCannotBeSentYet((s, f) => (session, first) = (s, f));
            Assert.IsTrue(_capture.LastChangesWait, "it waits on the device");
            _server.ScanUploadStatus = 422; // the server will not take it
            _capture.RetryPendingNow();
            yield return Until(() => ScanCapture.Pending.Find(session) == null && !_capture.IsSendingKept, 20f, "the change to be given up");

            CollectionAssert.AreEqual(new[] { session }, _server.Finalized, "finalized at Stop, and not again");
            Assert.IsEmpty(_server.DeletedScans);
            Assert.AreEqual(first, _capture.LastGlbFilename);
            Assert.IsFalse(_capture.LastChangesWait);
            StringAssert.StartsWith("your changes could not be sent (", _capture.Status);
            StringAssert.EndsWith(") and stay on this device; the scan on the server stays as it was", _capture.Status);
        }

        [UnityTest]
        public IEnumerator AFinalizedScansChange_GivenUpAtALaunch_LeavesTheScanAsItWas()
        {
            string session = null;
            yield return KeepAChangeThatCannotBeSentYet((s, f) => session = s);
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            _server.ScanUploadStatus = 422;
            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Pending.Find(session) == null && !_capture.IsSendingKept, 20f, "the change to be given up");

            CollectionAssert.AreEqual(new[] { session }, _server.Finalized, "finalized at Stop, and not again");
            Assert.IsEmpty(_server.DeletedScans);
            StringAssert.StartsWith("the changes to a scan from last time (session " + session + ") could not be sent (", _capture.Status);
            StringAssert.EndsWith(") and stay on this device; the scan on the server stays as it was", _capture.Status);
        }

        [UnityTest]
        public IEnumerator AChangeGivenUp_AfterOneTheSessionDoesNotNameYet_LeavesThatOneToBeNamed()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);
            string first = _server.Uploads.Single().StoredName;
            _server.FailNextFinalizes(1);
            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "a change to go up, and its finalize to fail");
            string second = _server.Uploads[1].StoredName;
            ChangedLongAgo(session);

            _server.ScanUploadStatus = 422; // the next one the server will not take
            Assert.IsTrue(_capture.KeepChangedModel(session, _models.Keep(session), 3, 8));
            yield return Until(() => ScanCapture.Pending.Find(session) == null && !_capture.IsSendingKept, 20f,
                               "the next change to be given up, then the finalize");
            AssertNames(_server.FinalizeBodies.Last(), second);
            Assert.IsEmpty(_server.DeletedScans, "the change that replaces " + first + " is not the one just made");
            Assert.AreEqual("your changes are saved in the scan; the last of them could not be sent, and stay on this device" +
                            "; the earlier copy stays on the server too: delete it there if you do not need it", _capture.Status);
        }

        [UnityTest]
        public IEnumerator WhatIsGivenUp_IsSaid_WhenTheFinalizeAfterItFailsToo([Values] bool finalized)
        {
            // Nothing says it later: the next launch finds the record without it.
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            if (!finalized) _server.FailNextScanUploads(UploadPolicy.Attempts); // Stop's upload fails: the scan's model is owed
            string session = null;
            yield return RecordAndStop(s => session = s);
            if (finalized)
            {
                _server.FailNextFinalizes(1);
                _capture.ResaveScan();
                yield return Until(() => !_capture.IsResaving, 20f, "a change to go up, and its finalize to fail");
            }

            _server.ScanUploadStatus = 422; // the server will not take what is sent next
            _server.FailNextFinalizes(1);
            if (finalized) Assert.IsTrue(_capture.KeepChangedModel(session, _models.Keep(session), 3, 8));
            else _capture.RetryPendingNow();
            yield return Until(() => ScanCapture.Pending.Find(session)?.ModelFile == null && !_capture.IsSendingKept, 20f,
                               "it to be given up, and the finalize to fail");
            Assert.IsNotNull(ScanCapture.Pending.Find(session), "the finalize goes again at the next launch");
            StringAssert.StartsWith(finalized ? "your changes are uploaded, but the session could not be updated: " : "finalize failed: ", _capture.Status);
            StringAssert.EndsWith("; the app tries again when it next starts" +
                                  (finalized ? "; the last of them could not be sent, and stay on this device"
                                             : "; the scan's model could not be sent, and stays on this device"), _capture.Status);
        }

        [UnityTest]
        public IEnumerator AModelGivenUpAtALaunch_IsSaid_WhateverBecomesOfItsFinalize([Values("no keyframe goes", "no finalize lands", "another server")] string then)
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            _capture.StartScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the session to open");
            string session = _capture.SessionId;
            yield return Walk(1);
            if (then != "no finalize lands") // there the keyframes go, and give the scan its time again
            {
                _server.FailNextKeyframes(1000);
                yield return Until(() =>
                {
                    _camera.position += new Vector3(0f, 0f, 0.1f);
                    return _capture.WaitingKeyframes > 0;
                }, 20f, "a keyframe kept on the device");
            }
            _server.FailNextScanUploads(UploadPolicy.Attempts); // Stop's upload fails
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 40f, "the scan to be stopped");

            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            PendingFinalize owed = ScanCapture.Pending.Find(session);
            Assert.IsNotNull(owed.ModelFile);
            // For another server no try can be made: it waits three months. The others are on their last try, of the
            // keyframes or of the model.
            owed.SavedAtUtc = DateTime.UtcNow.AddDays(-(then == "another server" ? PendingFinalizeStore.MaxUnansweredDays
                                                                                 : PendingFinalizeStore.MaxAgeDays) - 1);
            if (then != "another server") owed.Attempts = PendingFinalizeStore.MaxAttempts - 1;
            ScanCapture.Pending.Put(owed);
            if (then == "no finalize lands")
            {
                _server.ScanUploadStatus = 503;
                _server.FailNextFinalizes(1);
            }
            var other = new MockScanServer();
            try
            {
                int answered = _server.Authorizations.Length;
                _capture = NewCapture(ClientFor(then == "another server" ? other : _server));
                string begins = then == "no keyframe goes" ? "a scan from last time (session " + session + ") is not finalized yet: "
                              : then == "no finalize lands" ? "a scan from last time (session " + session + ") could not be finalized: "
                              : "the model of a scan from last time (session " + session + ") could not be sent (";
                yield return Until(() => _capture.Status.StartsWith(begins), 20f, "the launch to say what became of the scan");
                StringAssert.EndsWith(then == "another server" ? ") and stays on this device" : "; its model could not be sent, and stays on this device",
                                      _capture.Status);
                Assert.IsNotNull(ScanCapture.Pending.Find(session), "its finalize goes later");
                Assert.IsNull(ScanCapture.Pending.Find(session).ModelFile, "without its model");
                if (then != "no finalize lands") Assert.Greater(_capture.QueueForTests.Count(), 0, "its keyframes wait on");
                Assert.AreEqual(then == "another server", answered == _server.Authorizations.Length);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(_capture.gameObject);
                other.Dispose();
            }
        }

        [UnityTest]
        public IEnumerator AChangeGivenUpAtALaunch_AfterACopyTheSessionDoesNotNameYet_IsSaid([Values] bool elsewhere, [Values] bool finalized)
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            if (!finalized) _server.FailNextFinalizes(1); // Stop's
            yield return RecordAndStop(s => session = s);
            if (finalized)
            {
                _server.FailNextFinalizes(1);
                _capture.ResaveScan();
                yield return Until(() => !_capture.IsResaving, 20f, "a change to go up, and its finalize to fail");
            }
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            PendingFinalize owed = ScanCapture.Pending.Find(session);
            Assert.AreEqual(finalized, owed.HasChanges);
            Assert.AreEqual(_server.Uploads.Last().StoredName, owed.GlbFilename, "the server has a copy of the scan");
            owed.ModelFile = _models.Keep(session); // the next change, which waited too long
            owed.SavedAtUtc = DateTime.UtcNow.AddDays(-(elsewhere ? PendingFinalizeStore.MaxUnansweredDays : PendingFinalizeStore.MaxAgeDays) - 1);
            if (!elsewhere) owed.Attempts = PendingFinalizeStore.MaxAttempts - 1;
            ScanCapture.Pending.Put(owed);
            if (!elsewhere) _server.ScanUploadStatus = 503; // the server itself fails its last try

            var other = new MockScanServer();
            try
            {
                _capture = NewCapture(ClientFor(elsewhere ? other : _server));
                yield return Until(() => _capture.Status.StartsWith(elsewhere ? "the last changes to a scan from last time (session " + session + ") could not be sent ("
                                                                    : finalized ? "the changes to a scan from last time are saved now: session " + session
                                                                                : "a scan from last time is finalized now: session " + session), 20f,
                                   "the launch to say what became of them; it says " + _capture.Status);
                StringAssert.Contains(elsewhere ? ") and stay on this device"
                                      : finalized ? "; the last of them could not be sent, and stay on this device"
                                                  : "; the changes to it could not be sent, and stay on this device", _capture.Status);
                Assert.AreEqual(elsewhere, ScanCapture.Pending.Find(session) != null, "that copy's finalize goes on its server");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(_capture.gameObject);
                other.Dispose();
            }
        }

        [UnityTest]
        public IEnumerator AResaveTheServerRefuses_HasAnEarlierChangeNamedAtOnce([Values] bool anotherOwed, [Values] bool longAgo)
        {
            // Nothing else would name it before the next launch, and the panel said that the last changes went then.
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);
            string first = _server.Uploads.Single().StoredName;
            _server.FailNextFinalizes(1);
            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "a change to go up, and its finalize to fail");
            string second = _server.Uploads[1].StoredName;
            if (longAgo) ChangedLongAgo(session);
            if (anotherOwed)
            {
                int tries = _server.UploadKeys.Length;
                _server.FailNextScanUploads(UploadPolicy.Attempts);
                Assert.IsTrue(_capture.KeepChangedModel(session, _models.Keep(session), 3, 8));
                yield return Until(() => _server.UploadKeys.Length == tries + UploadPolicy.Attempts && !_capture.IsSendingKept, 20f,
                                   "another change's send to fail");
            }

            _server.ScanUploadStatus = 413;
            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "the last change to be refused");
            string finalize = _server.FinalizeBodies.Last();
            AssertNames(finalize, second);
            Assert.AreEqual(!anotherOwed, finalize.Contains("detectionCount"), "the count of a model given up is not that copy's: " + finalize);
            Assert.IsNull(ScanCapture.Pending.Find(session));
            Assert.IsFalse(_capture.LastChangesWait, "nothing is left to send");
            StringAssert.StartsWith("your changes are kept on this device, but the scan was not sent again", _capture.Status);
            if (longAgo || anotherOwed) // with another owed, nothing says when the one named now was made
            {
                Assert.IsEmpty(_server.DeletedScans);
                StringAssert.EndsWith("; the earlier copy stays on the server too: delete it there if you do not need it", _capture.Status);
            }
            else CollectionAssert.AreEqual(new[] { first }, _server.DeletedScans);
        }

        [UnityTest]
        public IEnumerator AChangeKeptAsTheEarlierCopyIsDeleted_IsOneToAFinalizedScan()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _server.FailNextFinalizes(1); // Stop's: the first copy is up, its session not finalized
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);
            Assert.IsTrue(_capture.LastFinalizeFailed);

            _server.HoldScanDeletes = true;
            Assert.IsTrue(_capture.KeepChangedModel(session, _models.Keep(session), 3, 8));
            yield return Until(() => _server.HeldScanDeletes == 1, 20f, "a change, its finalize, then the first copy's delete");
            Assert.IsFalse(_capture.LastFinalizeFailed, "the scan is finalized, naming the change");
            Assert.IsTrue(_capture.KeepChangedModel(session, _models.Keep(session), 4, 8));
            Assert.AreEqual(_server.Uploads[1].StoredName, ScanCapture.Pending.Find(session).Named);
            Assert.IsTrue(_capture.LastChangesWait, "only the next change waits");
            _server.HoldScanDeletes = false;
            yield return Until(() => _server.DeletedScans.Length == 2, 20f, "the next change, its finalize, then the second copy's delete");
            AssertNames(_server.FinalizeBodies.Last(), _server.Uploads[2].StoredName);
        }

        [UnityTest]
        public IEnumerator AChangeKeptAsTheOneBeforeItIsFinalized_IsNotSaidToBeSavedWithIt([Values] bool landed)
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);
            if (landed) _server.HoldScanDeletes = true; // the first copy's delete, after a finalize that landed
            else
            {
                _server.FailNextFinalizes(1);
                _server.HoldFinalizeReplies = true;
            }
            Assert.IsTrue(_capture.KeepChangedModel(session, _models.Keep(session), 3, 8));
            yield return Until(() => (landed ? _server.HeldScanDeletes : _server.HeldFinalizeReplies) > 0, 20f, "a change, then its finalize");
            Assert.IsTrue(_capture.KeepChangedModel(session, _models.Keep(session), 4, 8));
            _server.HoldUploadReplies = true;
            _server.HoldScanDeletes = false;
            _server.HoldFinalizeReplies = false;
            yield return Until(() => _server.HeldUploadReplies == 1, 20f, "the next change to go up");
            StringAssert.StartsWith("your last changes are kept on this device, and go to the server next; those before them are " +
                                    (landed ? "saved in the scan" : "uploaded, but the session could not be updated: "), _capture.Status);

            _server.HoldUploadReplies = false;
            yield return Until(() => ScanCapture.Pending.Find(session) == null && !_capture.IsSendingKept, 20f, "its finalize");
            Assert.AreEqual("your changes are saved in the scan", _capture.Status);
        }

        // The server refused the model at Stop, so it has no scan: what waits later is the scan itself, not a change to it.

        [UnityTest]
        public IEnumerator AScanFinalizedWithoutItsModel_HasNoChangesWaiting_ButTheModel()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _server.ScanUploadStatus = 413;
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized);
            Assert.IsFalse(_capture.LastFinalizeFailed);

            _server.ScanUploadStatus = 0;
            int tries = _server.UploadKeys.Length;
            _server.FailNextScanUploads(2 * UploadPolicy.Attempts); // the resave's, and the next try's
            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "the scan to be tried");
            Assert.IsNotNull(_capture.OwedModel(session));
            Assert.IsFalse(_capture.LastChangesWait);
            _capture.RetryPendingNow();
            yield return Until(() => _server.UploadKeys.Length == tries + 2 * UploadPolicy.Attempts && !_capture.IsSendingKept, 20f,
                               "the next try to fail");
            StringAssert.StartsWith("the scan's model waits on this device for the server (", _capture.Status);
            StringAssert.EndsWith("); the app sends it when the server answers again", _capture.Status);

            _server.FailNextFinalizes(1);
            _capture.RetryPendingNow();
            yield return Until(() => _server.Uploads.Length == 1 && !_capture.IsSendingKept, 20f, "the model to go up, and its finalize to fail");
            Assert.IsTrue(_capture.LastFinalizeFailed, "no session names it yet");
            Assert.IsFalse(_capture.LastChangesWait);
        }

        [UnityTest]
        public IEnumerator AScanFinalizedWithoutItsModel_SentAgain_IsNotFinalizedUntilASessionNamesIt()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _server.ScanUploadStatus = 413;
            _capture = NewCapture(ClientFor(_server));
            yield return RecordAndStop(_ => { });
            _server.ScanUploadStatus = 0;
            _server.FailNextFinalizes(1);
            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "the scan to go up, and its finalize to fail");
            Assert.AreEqual(1, _server.Uploads.Length);
            Assert.IsTrue(_capture.LastFinalizeFailed);
            Assert.IsFalse(_capture.LastChangesWait);
        }

        [UnityTest]
        public IEnumerator AScanFinalizedWithoutItsModel_GivenUpAgain_IsNotSaidToStayOnTheServer()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _server.ScanUploadStatus = 413;
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);
            Assert.IsTrue(_capture.KeepChangedModel(session, _models.Keep(session), 3, 8));
            yield return Until(() => ScanCapture.Pending.Find(session) == null && !_capture.IsSendingKept, 20f, "the model to be given up");
            StringAssert.StartsWith("the scan's model could not be sent (", _capture.Status);
            StringAssert.EndsWith(") and stays on this device", _capture.Status);
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized, "finalized at Stop, and not again");
        }

        [UnityTest]
        public IEnumerator AResaveThatKeptNothingOnTheDevice_DoesNotSayThatItDid()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            yield return RecordAndStop(_ => { });
            foreach (bool room in new[] { true, false })
            {
                _models.HasRoom = room;
                _server.FailNextScanUploads(UploadPolicy.Attempts);
                _capture.ResaveScan();
                yield return Until(() => !_capture.IsResaving, 20f, "the changes to be tried");
                StringAssert.StartsWith(room ? "your changes are kept on this device, but the scan was not sent again: "
                                             : "your changes are not saved yet, and the scan was not sent again: ", _capture.Status);
            }
        }

        [UnityTest]
        public IEnumerator AScanRecordedWhileAnEarlierOnesChangeIsOwed_KeepsItsOwnCopy()
        {
            string earlier = null, first = null;
            yield return KeepAChangeThatCannotBeSentYet((s, f) => (earlier, first) = (s, f));
            string later = null;
            yield return RecordAndStop(s => later = s);
            _capture.RetryPendingNow();
            yield return Until(() => _server.DeletedScans.Length > 0 && !_capture.IsSendingKept, 20f,
                               "the earlier scan's change, its finalize, then its first copy's delete");

            CollectionAssert.AreEqual(new[] { first }, _server.DeletedScans);
            string[] ofEarlier = CopiesOf(earlier);
            Assert.AreEqual(2, ofEarlier.Length);
            AssertNames(_server.FinalizeBodies[Array.LastIndexOf(_server.Finalized, earlier)], ofEarlier[1]);
            string ofLater = CopiesOf(later).Single();
            AssertNames(_server.FinalizeBodies[Array.IndexOf(_server.Finalized, later)], ofLater);
            Assert.AreEqual(ofLater, _capture.LastGlbFilename, "the copy a withdrawal of the last scan deletes");
            Assert.AreEqual(1, _server.Finalized.Count(s => s == later));
            Assert.IsNull(ScanCapture.Pending.Find(earlier));
        }

        [UnityTest]
        public IEnumerator WithdrawingWhileAFinalizedScansChangeGoesUp_LeavesNeitherCopy()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            ScanServerClient client = ClientFor(_server);
            _capture = NewCapture(client);
            string session = null;
            yield return RecordAndStop(s => session = s);
            string first = _server.Uploads.Single().StoredName;

            // The changed copy is on the server, its reply not yet back.
            _server.SessionDeleteWithoutScans = true; // only a delete by name takes a copy
            _server.HoldUploadReplies = true;
            Assert.IsTrue(_capture.KeepChangedModel(session, _models.Keep(session), 3, 8));
            yield return Until(() => _server.HeldUploadReplies == 1 && client.ScanUploadLanding, 10f, "the change to land");
            string second = _server.Uploads[1].StoredName;
            _capture.WithdrawConsent();
            _server.HoldUploadReplies = false;

            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle && _server.DeletedScans.Length == 2, 20f, "the withdrawal");
            CollectionAssert.AreEquivalent(new[] { first, second }, _server.DeletedScans);
            CollectionAssert.AreEqual(new[] { session }, _server.Deleted);
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized, "finalized at Stop, and not again");
            Assert.IsNull(ScanCapture.Pending.Find(session));
        }

        [UnityTest]
        public IEnumerator AFinalizedScansChange_WithdrawnAfterItsUploadFailed_IsNeverSent()
        {
            string session = null, first = null;
            yield return KeepAChangeThatCannotBeSentYet((s, f) => (session, first) = (s, f));
            int uploads = _server.UploadKeys.Length;

            // The server cannot delete the session, so it still has it: only the withdrawal keeps the change back.
            _server.NoSessionDeleteRoute = true;
            _capture.WithdrawConsent();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle && _server.DeletedScans.Length > 0, 10f, "the withdrawal");
            CollectionAssert.AreEqual(new[] { first }, _server.DeletedScans);
            Assert.IsNull(ScanCapture.Pending.Find(session));

            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            _capture = NewCapture(ClientFor(_server));
            yield return new WaitForSecondsRealtime(1f);
            Assert.AreEqual(uploads, _server.UploadKeys.Length, "the change is not sent, at the next launch either");
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized, "finalized at Stop, and not again");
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
            Assert.IsTrue(_capture.LastChangesWait, "the change waits");

            yield return Until(() => _server.DeletedScans.Length > 0, 20f, "the change, its finalize, then the first copy's delete");
            string second = _server.Uploads[1].StoredName;
            AssertNames(_server.FinalizeBodies.Last(), second);
            CollectionAssert.AreEqual(new[] { first }, _server.DeletedScans);
            Assert.AreEqual(second, _capture.LastGlbFilename);
            Assert.IsNull(ScanCapture.Pending.Find(session));
            Assert.IsFalse(_capture.LastChangesWait);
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
            _server.HoldFinalizeReplies = true;
            _capture.ResaveScan();
            yield return Until(() => _server.HeldFinalizeReplies > 0, 20f, "the finalize naming the changed copy");
            string second = _server.Uploads[1].StoredName;
            _capture.WithdrawConsent(); // before its answer is in
            _server.HoldFinalizeReplies = false;
            yield return Until(() => _server.DeletedScans.Contains(first) && _server.DeletedScans.Contains(second), 20f, "both copies' deletes");
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle && !_capture.IsResaving, 20f, "the withdrawal");
            Assert.IsNull(ScanCapture.Pending.Find(session));
        }

        [UnityTest]
        public IEnumerator AWithdrawalAsTheEarlierCopyIsDeleted_LeavesNoChangedCopyEither()
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            _capture = NewCapture(ClientFor(_server));
            string session = null;
            yield return RecordAndStop(s => session = s);
            string first = _server.Uploads.Single().StoredName;

            // The finalize naming the changed copy has landed, and the first copy's delete is not answered yet.
            _server.SessionDeleteWithoutScans = true; // only a delete by name takes a copy
            _server.HoldScanDeletes = true;
            _capture.ResaveScan();
            yield return Until(() => _server.HeldScanDeletes > 0, 20f, "the first copy's delete");
            string second = _server.Uploads[1].StoredName;
            AssertNames(_server.FinalizeBodies.Last(), second);
            _capture.WithdrawConsent();
            _server.HoldScanDeletes = false;
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "the withdrawal");
            CollectionAssert.AreEquivalent(new[] { first, second }, _server.DeletedScans);
            CollectionAssert.AreEqual(new[] { session }, _server.Deleted);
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
            _server.Dispose();
            _server = new MockScanServer(canGoOffline: true);
            string session = _server.PlantSession();
            PutOwed(session, _models.Keep(session));
            PendingFinalize owed = ScanCapture.Pending.Find(session);
            owed.SavedAtUtc = DateTime.UtcNow.AddDays(-PendingFinalizeStore.MaxUnansweredDays - 6);
            ScanCapture.Pending.Put(owed);

            bool allowed = false;
            _capture = NewCapture(ClientFor(_server), sendingAllowed: _ => allowed);
            yield return Until(() => (DateTime.UtcNow - ScanCapture.Pending.Find(session).SavedAtUtc).TotalDays < 1, 10f,
                               "the launch's pass");
            Assert.IsNotNull(ScanCapture.Pending.Find(session).ModelFile, "held, it is not given up for its age");

            allowed = true;
            _server.Offline = true; // the first try after the hold gets no answer, which would end a model that had aged
            _capture.RetryPendingNow();
            yield return Until(() => _capture.Status.StartsWith("the model of a scan from last time (session " + session + ") still waits"),
                               20f, "that try to get no answer; it says " + _capture.Status);
            Assert.IsNotNull(ScanCapture.Pending.Find(session)?.ModelFile, "its time counts from when sending was allowed again");

            _server.Offline = false;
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
            Assert.IsNull(ScanCapture.Pending.Find(session), "nothing is left to do: the server would refuse it again, and the scan is finalized");
            Assert.IsFalse(_capture.LastChangesWait);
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
                Owner = ScanQueueOwner.Public, SessionId = unfinished, Server = address, Stage = PendingStage.Finalizing, SavedAtUtc = DateTime.UtcNow,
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
            CollectionAssert.AreEqual(new[] { session }, _models.NotThere, "and the device's is the only one");
            Assert.IsNull(ScanCapture.Pending.Find(session));
            Assert.IsFalse(_capture.LastFinalizeFailed);
            StringAssert.Contains("no longer on the server", _capture.Status);
        }

        [UnityTest]
        public IEnumerator AWithdrawalAsACopyNoSessionNamesIsDeleted_HasTheLastWord([Values] bool deleted)
        {
            ScanCapture.WaitingRetrySecondsForTests = 600f;
            ScanServerClient client = ClientFor(_server);
            _capture = NewCapture(client);
            string session = null;
            yield return RecordAndStop(s => session = s);
            yield return client.DeleteSession(session, _ => { }); // deleted on the server since
            _server.HoldScanDeletes = true;
            if (!deleted) _server.FailNextScanDeletes(1);
            _capture.ResaveScan();
            yield return Until(() => _server.HeldScanDeletes == 1, 20f, "the changed copy to go up, then its delete");

            var said = new List<string>();
            _capture.Changed += () => said.Add(_capture.Status);
            _capture.WithdrawConsent(); // which deletes what the device kept of the scan
            _server.HoldScanDeletes = false;
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle && _server.DeletesWaiting.Length == 0, 20f, "the withdrawal");
            yield return Until(() => ScanCapture.Withdrawals.All().Count == 0, 20f, "its deletes");
            Assert.IsEmpty(said.FindAll(s => !s.StartsWith("consent withdrawn") && !s.StartsWith("withdrawing consent")),
                           "only the withdrawal speaks of the scan");
            Assert.IsFalse(_capture.IsResaving);
        }

        /// The perception package's part, in memory: each model is kept, and recorded as owed (ScanCapture.KeepModel)
        /// before it is uploaded, as DetectionPinner does, and read back when the app sends it again.
        private sealed class KeptModels : IScanFinisher, IScanModels
        {
            public ScanCapture Capture;
            /// Whether Finish can keep its model: without room, nothing is recorded as owed.
            public bool HasRoom = true;
            /// Each model the app sent again and the server took: "session file stored".
            public readonly List<string> SentByApp = new List<string>();
            /// The sessions whose last copy the server did not keep.
            public readonly List<string> NotThere = new List<string>();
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
                if (HasRoom) Capture.KeepModel(sessionId, file, 2, 7);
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

            public void NotOnServer(string sessionId) => NotThere.Add(sessionId);

            private static string Sidecar(string sessionId) => "{\"sessionId\":\"" + sessionId + "\"}";
        }
    }
}

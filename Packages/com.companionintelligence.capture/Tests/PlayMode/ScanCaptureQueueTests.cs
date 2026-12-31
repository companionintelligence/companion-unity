// Keyframes kept on the device while the Scan server cannot be reached (KeyframeQueue), in the Editor against
// MockScanServer. A keyframe whose upload failed was dropped after its third try (review of the iOS clients, 2026-12-02,
// U-12). Now it waits on the device and goes up when the server answers again: between later keyframes, before the
// finalize, when the app is back, or at the next launch. The scan is finalized only once the server holds them all, as
// the server counts its keyframes then. MockScanServer.Offline stands in for the network going: each request ends with
// no answer. Each test has a queue folder of its own.

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Companion.Core.Settings;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Companion.Capture.Tests.PlayMode
{
    public class ScanCaptureQueueTests
    {
        private MockScanServer _server;
        /// Other servers a test sets up (another server in Settings), disposed with the first.
        private readonly List<MockScanServer> _others = new List<MockScanServer>();
        private Transform _camera;
        private ScanCapture _capture;
        private string _folder;
        private string _folderBefore;
        private readonly List<GameObject> _roots = new List<GameObject>();

        [SetUp]
        public void SetUp()
        {
            // The sessions not yet finalized are kept in the settings store: memory here, never the Editor's PlayerPrefs.
            ConfigOverrides.Store = new MemorySettingsStore();
            _folderBefore = ScanCapture.QueueFolderForTests;
            _folder = Path.Combine(Path.GetTempPath(), "companion-capture-queue-" + Guid.NewGuid().ToString("N"), KeyframeQueue.FolderName);
            ScanCapture.QueueFolderForTests = _folder;
            // A failed keyframe pauses capture for a moment only, so the walk goes on within the test's time.
            ScanCapture.FailurePauseSecondsForTests = 0.3f;
            ScanCapture.SleepTimeoutForTests = _ => { };
            _server = new MockScanServer(canGoOffline: true);
            _camera = new GameObject("Test camera").transform;
            _capture = NewCapture(ClientFor(_server));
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
            foreach (MockScanServer other in _others) other.Dispose();
            _others.Clear();
            ScanCapture.SleepTimeoutForTests = null;
            ScanCapture.FailurePauseSecondsForTests = null;
            ScanCapture.WaitingRetrySecondsForTests = null;
            ScanCapture.QueueFolderForTests = _folderBefore;
            // An iPhone's profile reads the thermal state: the next test starts from none.
            DeviceStatus.ReadsThermalState = false;
#if UNITY_EDITOR
            DeviceStatus.ThermalStateForTests = -1;
            DeviceStatus.RefreshNowForTests();
#endif
            BackgroundTask.End();
            ConfigOverrides.ResetToDefaults();
            string device = Path.GetDirectoryName(_folder);
            if (Directory.Exists(device)) Directory.Delete(device, true);
        }

        /// A capture as the app sets one up when it starts: Configure sends what an earlier run left. The Editor's profile,
        /// unless <paramref name="profile"/> is given.
        private ScanCapture NewCapture(ScanServerClient client, CaptureProfile profile = null)
        {
            var root = new GameObject("Scan queue test");
            _roots.Add(root);
            var capture = root.AddComponent<ScanCapture>();
            capture.placeholderFrames = true;
            capture.minIntervalSeconds = 0.1f;
            capture.minMoveMetres = 0.05f;
            capture.Configure(profile ?? CaptureProfile.ForDeviceId("editor"), client, _camera, null);
            return capture;
        }

        /// A client of `server` that sends no token, or the one `token` gives at each request, as the Scan app's reads the
        /// Companion Account's.
        private static ScanServerClient ClientFor(MockScanServer server, Func<string> token = null, Func<string> owner = null)
        {
            ServiceEndpoints endpoints = ServiceEndpoints.CreateEmpty();
            endpoints.SetAssetValue(CompanionService.ScanServer, server.BaseUrl);
            endpoints.devCleartextHosts.Add("127.0.0.1");
            return new ScanServerClient(endpoints.Resolve(CompanionService.ScanServer), token ?? (() => ""), owner ?? (() => ScanQueueOwner.Public));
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

        /// Moves the camera 10 cm along +Z (Unity) every frame until `condition` holds.
        private IEnumerator WalkUntil(Func<bool> condition, float seconds, string what)
        {
            float deadline = Time.realtimeSinceStartup + seconds;
            while (!condition())
            {
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("timed out waiting for " + what + "; status: " + _capture.Status);
                _camera.position += new Vector3(0f, 0f, 0.1f);
                yield return null;
            }
        }

        /// Opens a session and walks until the server holds a keyframe of it.
        private IEnumerator Recording()
        {
            _capture.StartScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the session to open");
            yield return WalkUntil(() => _server.Keyframes.Length >= 1, 20f, "a keyframe");
        }

        /// The network goes, and the walk goes on until the capture keeps `count` keyframes on the device. Each failed
        /// keyframe takes its three tries first (UploadPolicy).
        private IEnumerator LoseTheServer(int count)
        {
            _server.Offline = true;
            yield return WalkUntil(() => _capture.Gate.Waiting >= count, 40f, count + " keyframes kept on the device");
        }

        /// Stops the walk while the server is out of reach: the capture is idle again with the scan not finalized.
        private IEnumerator StopOffline()
        {
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 40f, "the stop to leave the scan for later");
        }

        /// The indices of the keyframes the server holds for `session`, each once, in order.
        private int[] Held(string session)
        {
            return _server.Keyframes.Where(k => k.SessionId == session).Select(k => Index(k.Meta)).Distinct().OrderBy(i => i).ToArray();
        }

        private static int Index(string meta)
        {
            Assert.IsTrue(JsonText.TryParse(meta, out object parsed, out string error), error);
            return (int)(double)((Dictionary<string, object>)parsed)["index"];
        }

        /// The server takes the next keyframe kept on the device that the capture sends again, and holds the one after it:
        /// a try that is landing them, with one on its way.
        private void HoldAfterTheNextKeptKeyframe()
        {
            bool armed = true;
            _capture.KeptKeyframeLandedForTests += () =>
            {
                if (!armed) return;
                armed = false;
                _server.HoldKeyframes = true;
            };
        }

        /// One try of the keyframes kept on the device beginning or ending (ScanCapture.RetryForTests): its server, and
        /// when, by the player's clock.
        private sealed class Try
        {
            public string Server;
            public bool Started;
            public double At;
        }

        /// Records every try of the keyframes kept on the device that `capture` begins or ends from now on.
        private static List<Try> RecordTries(ScanCapture capture)
        {
            var tries = new List<Try>();
            capture.RetryForTests += (server, started) =>
                tries.Add(new Try { Server = server, Started = started, At = Time.realtimeSinceStartupAsDouble });
            return tries;
        }

        /// Whether a try on `server` has begun and not ended.
        private static bool Trying(List<Try> tries, string server)
        {
            for (int i = tries.Count - 1; i >= 0; i--)
            {
                if (tries[i].Server == server) return tries[i].Started;
            }
            return false;
        }

        /// Makes no model and uploads nothing: a scan that can be sent again with changes once it is finalized.
        private sealed class NoModelFinisher : IScanFinisher
        {
            public IEnumerator Finish(string sessionId, ScanServerClient client, Action<ScanFinish> done)
            {
                done(new ScanFinish());
                yield break;
            }
        }

        [UnityTest]
        public IEnumerator AKeyframeThatFails_IsKeptOnTheDevice_AndGoesUpWhenTheServerAnswersAgain()
        {
            yield return Recording();
            string session = _capture.SessionId;
            string server = _capture.Client.Address;

            yield return LoseTheServer(2);
            Assert.AreEqual(ScanCapture.Phase.Recording, _capture.CurrentPhase, "the walk goes on");
            StringAssert.Contains("kept on this device, to send again", _capture.Status);
            int waiting = _capture.Gate.Waiting;
            Assert.AreEqual(waiting, _capture.QueueForTests.Count(server, session));
            Assert.AreEqual(waiting, _capture.WaitingKeyframes);
            Assert.AreEqual(waiting, ScanCapture.Pending.Find(session).QueuedFrames, "the record says what waits, should the app be cut off now");

            // The server answers again. Standing still, no keyframe is due, so those kept go up in the upload's slot.
            _server.Offline = false;
            yield return Until(() => _capture.Gate.Waiting == 0 && !_capture.KeyframeInFlightForTests, 30f, "the kept keyframes to go up");
            int taken = _capture.Gate.NextIndex;
            CollectionAssert.AreEqual(Enumerable.Range(0, taken).ToArray(), Held(session), "every keyframe taken is on the server");
            Assert.AreEqual(0, _capture.Gate.Failed, "none is lost");
            Assert.AreEqual(taken, _capture.Gate.Sent);
            Assert.AreEqual(0, _capture.WaitingKeyframes);
            Assert.AreEqual(0, ScanCapture.Pending.Find(session).QueuedFrames);
            Assert.IsFalse(Directory.Exists(_folder) && Directory.GetDirectories(_folder).Length > 0, "nothing is left on the device");

            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "the session to finalize");
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized);
            StringAssert.StartsWith("finalized: session " + session + ", " + taken + " keyframes sent", _capture.Status);
            Assert.IsFalse(_capture.LastFinalizeFailed);
            Assert.IsNull(ScanCapture.Pending.Find(session));
        }

        [UnityTest]
        public IEnumerator AScanStoppedWithTheServerOutOfReach_IsFinalizedAtTheNextLaunch_AfterItsKeyframes()
        {
            yield return Recording();
            string session = _capture.SessionId;
            string server = _capture.Client.Address;
            yield return LoseTheServer(1);
            yield return StopOffline();

            StringAssert.StartsWith("not finalized yet: ", _capture.Status,
                                    "no finalize is sent: the server would count fewer keyframes than the scan took");
            StringAssert.Contains("on this device for the server", _capture.Status);
            Assert.IsTrue(_capture.LastFinalizeFailed);
            int waiting = _capture.QueueForTests.Count(server, session);
            Assert.Greater(waiting, 0);
            PendingFinalize pending = ScanCapture.Pending.Find(session);
            Assert.AreEqual(PendingStage.Finalizing, pending.Stage);
            Assert.AreEqual(waiting, pending.QueuedFrames, "the record says frames are still queued");
            int taken = _capture.Gate.NextIndex;

            // iOS ends the app in the background. At the next launch the server answers.
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            yield return null;
            _server.Offline = false;
            ScanCapture next = NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Pending.All().Count == 0 && next.Status.Contains("finalized now"), 30f, "the finalize at the next launch");
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized);
            CollectionAssert.AreEqual(Enumerable.Range(0, taken).ToArray(), Held(session), "every keyframe taken is on the server");
            string[] calls = _server.Authorizations.Select(a => a.Key).ToArray();
            Assert.Greater(Array.LastIndexOf(calls, "POST /sessions/" + session + "/finalize"),
                           Array.LastIndexOf(calls, "POST /sessions/" + session + "/keyframes"), "the keyframes went up before the finalize");
            Assert.AreEqual(0, next.WaitingKeyframes);
            Assert.AreEqual(0, next.QueueForTests.Count());
            StringAssert.Contains("finalized now: session " + session, next.Status);
        }

        [UnityTest]
        public IEnumerator KeyframesWaitingOnTheDevice_StayThroughAPause_AndGoUpWhenTheAppIsBack()
        {
            _capture.Finisher = new NoModelFinisher();
            yield return Recording();
            string session = _capture.SessionId;
            yield return LoseTheServer(1);
            yield return StopOffline();
            int waiting = _capture.WaitingKeyframes;
            Assert.Greater(waiting, 0);
            Assert.IsFalse(_capture.CanResave, "not sent again with changes before it is finalized");
            int taken = _capture.Gate.NextIndex;

            // The app goes to the background, and the network comes back meanwhile. A phone runs nothing while away.
            _capture.PauseForTests(true);
            _server.Offline = false;
            yield return new WaitForSecondsRealtime(0.5f);
            Assert.IsEmpty(_server.Finalized, "nothing is sent while the app is away");
            Assert.AreEqual(waiting, _capture.WaitingKeyframes, "and nothing that waits is lost");

            _capture.PauseForTests(false);
            yield return Until(() => !_capture.LastFinalizeFailed, 30f, "the finalize once the app is back");
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized);
            CollectionAssert.AreEqual(Enumerable.Range(0, taken).ToArray(), Held(session), "every keyframe taken is on the server");
            Assert.AreEqual(0, _capture.WaitingKeyframes);
            Assert.AreEqual(0, _capture.Gate.Waiting);
            Assert.AreEqual(0, _capture.Gate.Failed, "the keyframes that waited count as sent");
            Assert.AreEqual(taken, _capture.Gate.Sent);
            StringAssert.Contains("the last of them after waiting on this device", _capture.Status);
            Assert.IsNull(ScanCapture.Pending.Find(session), "nothing is left for the next launch");
            Assert.IsTrue(_capture.CanResave, "finalized, the scan can be sent again with changes");
        }

        [UnityTest]
        public IEnumerator AWithdrawal_DeletesTheKeyframesWaitingOnTheDevice()
        {
            yield return Recording();
            string session = _capture.SessionId;
            yield return LoseTheServer(1);
            int held = _server.Keyframes.Count(k => k.SessionId == session);

            _server.Offline = false; // so the withdrawal reaches the server
            _capture.WithdrawConsent();
            Assert.AreEqual(0, _capture.QueueForTests.Count(), "nothing of the withdrawn scan stays on the device");
            Assert.AreEqual(0, _capture.WaitingKeyframes);
            Assert.AreEqual(0, _capture.Gate.Waiting);
            Assert.IsNull(ScanCapture.Pending.Find(session));
            Assert.IsFalse(Directory.Exists(_folder) && Directory.GetDirectories(_folder).Length > 0, "its folder is gone");

            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "the withdrawal");
            CollectionAssert.AreEqual(new[] { session }, _server.Deleted);
            yield return new WaitForSecondsRealtime(0.5f);
            Assert.AreEqual(held, _server.Keyframes.Count(k => k.SessionId == session), "none of its keyframes is sent after it");
            Assert.IsEmpty(_server.Finalized);
        }

        [UnityTest]
        public IEnumerator KeyframesOfAWithdrawnScan_AreNeverSent_WhateverACutOffLeft()
        {
            // A withdrawal deletes the scan's keyframes kept on the device once its delete is kept (WithdrawConsent). A run
            // cut off before they were gone left them, with or without the record of the scan's finalize. The next launch
            // sends none of them, nor the finalize: they are deleted, and the withdrawal's delete is asked for again.
            string withRecord = null;
            string withoutRecord = null;
            yield return ClientFor(_server).CreateSession((r, id) => withRecord = id);
            yield return ClientFor(_server).CreateSession((r, id) => withoutRecord = id);
            Assert.IsNotNull(withRecord);
            Assert.IsNotNull(withoutRecord);
            string server = ClientFor(_server).Address;

            // What the run that was cut off left.
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            var left = new KeyframeQueue(_folder);
            foreach (string session in new[] { withRecord, withoutRecord })
            {
                for (int index = 0; index < 2; index++)
                {
                    Assert.IsTrue(left.TryAdd(server, session, index, new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }, "{\"index\":" + index + "}", null,
                                              out string problem), problem);
                }
                ScanCapture.Withdrawals.Put(new PendingDelete
                {
                    Owner = ScanQueueOwner.Public, Kind = WithdrawnKind.Session, Name = session, Server = server, SessionId = session, SavedAtUtc = DateTime.UtcNow,
                });
            }
            ScanCapture.Pending.Put(new PendingFinalize
            {
                Owner = ScanQueueOwner.Public, SessionId = withRecord, Server = server, Stage = PendingStage.Finalizing, SavedAtUtc = DateTime.UtcNow, QueuedFrames = 2,
            });

            ScanCapture next = NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Withdrawals.All().Count == 0, 10f, "the withdrawals' deletes");
            yield return new WaitForSecondsRealtime(0.5f);
            CollectionAssert.AreEquivalent(new[] { withRecord, withoutRecord }, _server.Deleted);
            foreach (string session in new[] { withRecord, withoutRecord })
            {
                Assert.IsFalse(_server.Authorizations.Any(a => a.Key == "POST /sessions/" + session + "/keyframes"),
                               "no keyframe of " + session + " was sent");
                Assert.IsFalse(_server.Authorizations.Any(a => a.Key == "POST /sessions/" + session + "/finalize"), "nor its finalize");
            }
            Assert.AreEqual(0, next.QueueForTests.Count(), "nothing of them is left on the device");
            Assert.AreEqual(0, next.WaitingKeyframes);
            Assert.IsNull(ScanCapture.Pending.Find(withRecord), "the finalize's record is dropped");
        }

        /// A server the app no longer points at.
        private const string LeftBehind = "http://127.0.0.1:9/";

        /// A session an earlier run opened and left, last written `days` days ago: `waiting` keyframes on this device, and
        /// its finalize to send, with `attempts` of its tries used up. On `server`, the mock's unless given.
        private string LeftWaiting(int waiting, double days, int attempts = 0, string server = null, string owner = ScanQueueOwner.Public)
        {
            string session = _server.PlantSession();
            if (server == null) server = ClientFor(_server).Address;
            var left = new KeyframeQueue(_folder);
            for (int index = 0; index < waiting; index++)
            {
                Assert.IsTrue(left.TryAdd(server, session, index, new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }, "{\"index\":" + index + "}", null,
                                          out string problem), problem);
            }
            ScanCapture.Pending.Put(new PendingFinalize
            {
                Owner = owner, SessionId = session, Server = server, Stage = PendingStage.Finalizing, QueuedFrames = waiting,
                SavedAtUtc = DateTime.UtcNow.AddDays(-days), Attempts = attempts,
            });
            return session;
        }

        [UnityTest]
        public IEnumerator AnotherEndpointAtLaunch_CannotReceiveOrDisplaceTheOriginalServersPhotos()
        {
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            var sessions = new List<string>();
            ScanServerClient original = ClientFor(_server);
            for (int i = 0; i < PendingFinalizeStore.MaxScans; i++) sessions.Add(LeftWaiting(1, 1, server: original.Address));

            // Same owner, new default server. Neither automatic retries nor Start may redirect a photo.
            var other = new MockScanServer();
            _others.Add(other);
            ScanCapture next = NewCapture(ClientFor(other));
            yield return Until(() => !next.IsSendingKept, 30f, "the launch retry to finish");
            next.RetryPendingNow();
            yield return Until(() => !next.IsSendingKept, 30f, "the sign-in retry to finish");
            next.StartScan();
            yield return Until(() => next.CurrentPhase == ScanCapture.Phase.Idle, 10f, "the full queue to refuse Start");
            StringAssert.Contains("Scan queue full", next.Status);
            Assert.IsFalse(other.Authorizations.Any(a => a.Key.StartsWith("POST /sessions")));
            Assert.AreEqual(sessions.Count, next.QueueForTests.Count());
            foreach (string id in sessions) Assert.AreEqual(1, next.QueueForTests.Count(original.Address, id));

            Assert.IsTrue(next.SetClient(original));
            yield return Until(() => !next.IsSendingKept && sessions.All(id => _server.Finalized.Contains(id)), 30f, "the original server's recovery");
            foreach (string id in sessions) CollectionAssert.AreEqual(new[] { 0 }, Held(id));
            Assert.AreEqual(0, next.QueueForTests.Count());
            Assert.IsFalse(other.Authorizations.Any(a => a.Key.StartsWith("POST /sessions")));
        }

        [UnityTest]
        public IEnumerator LegacyQueue_StaysOnDevice_AfterSignInOnTheSameServer()
        {
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string withFrame = LeftWaiting(1, 1, owner: null);
            string finalizeOnly = LeftWaiting(0, 1, owner: null);
            _server.RequiredToken = "second-account";
            ScanCapture next = NewCapture(ClientFor(_server, () => "second-account", () => "second-subject"));
            yield return Until(() => !next.IsSendingKept, 30f, "the launch retry to finish");
            next.RetryPendingNow();
            yield return Until(() => !next.IsSendingKept, 30f, "the sign-in retry to finish");
            Assert.AreEqual(ScanQueueOwner.HeldLine(2), next.HeldUploads);
            Assert.IsEmpty(_server.Finalized, "neither the JPEG session nor the independent finalize may be sent");
            Assert.IsEmpty(Held(withFrame), "the server received an unowned JPEG");
            Assert.AreEqual(1, next.QueueForTests.Count());
            Assert.IsNotNull(ScanCapture.Pending.Find(withFrame));
            Assert.IsNotNull(ScanCapture.Pending.Find(finalizeOnly));
        }

        [UnityTest]
        public IEnumerator SameServer_OnlyTheOriginalSubjectResumesJpegsAndFinalize_AfterRelaunch()
        {
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string Owner(string id) => ScanQueueOwner.Portal("https://portal.example", id, "urn:ci:device:test");
            string frames = LeftWaiting(2, 1, owner: Owner("a"));
            string onlyFinalize = LeftWaiting(0, 1, owner: Owner("a"));

            string subject = "b";
            string token = "signed-in-as-b";
            _server.RequiredToken = token;
            ScanCapture next = NewCapture(ClientFor(_server, () => token, () => Owner(subject)));
            yield return Until(() => !next.IsSendingKept, 30f, "the launch retry to finish");
            next.RetryPendingNow();
            yield return Until(() => !next.IsSendingKept, 30f, "the sign-in retry to finish");
            Assert.AreEqual(ScanQueueOwner.HeldLine(2), next.HeldUploads);
            StringAssert.StartsWith("2 scans made with a Companion Account: sent once that account is signed in here", next.HeldScansStatus);
            Assert.AreEqual(0, next.WaitingKeyframes, "held photos do not wait for the server");
            Assert.IsEmpty(Held(frames));
            Assert.IsEmpty(_server.Finalized);
            Assert.AreEqual(2, next.QueueForTests.Count());
            Assert.AreEqual(0, ScanCapture.Pending.Find(frames).Attempts);
            Assert.AreEqual(0, ScanCapture.Pending.Find(onlyFinalize).Attempts);

            subject = "a";
            token = "renewed-for-a";
            _server.RequiredToken = token;
            Assert.IsTrue(next.SetClient(ClientFor(_server, () => token, () => Owner(subject))));
            yield return Until(() => _server.Finalized.Contains(frames) && _server.Finalized.Contains(onlyFinalize),
                30f, "the returning owner's keyframes and both finalizes");
            CollectionAssert.AreEqual(new[] { 0, 1 }, Held(frames));
            Assert.IsNull(next.HeldUploads);
            Assert.AreEqual(0, next.QueueForTests.Count());
        }

        [UnityTest]
        public IEnumerator AWithdrawal_RetriesOnlyForItsOriginalSubject()
        {
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string session = _server.PlantSession();
            ScanCapture.Withdrawals.Put(new PendingDelete
            {
                Kind = WithdrawnKind.Session, Name = session, SessionId = session, Server = ClientFor(_server).Address,
                SavedAtUtc = DateTime.UtcNow, Owner = "original",
            });
            ScanCapture next = NewCapture(ClientFor(_server, () => "second-token", () => "second"));
            next.RetryPendingNow();
            yield return null;
            Assert.IsEmpty(_server.Deleted);
            Assert.IsTrue(ScanCapture.Withdrawals.HasSession(session, next.Client.Address));
            Assert.IsTrue(next.SetClient(ClientFor(_server, () => "renewed-token", () => "original")));
            yield return Until(() => _server.Deleted.Contains(session), 10f, "the original subject to complete the withdrawal");
        }

        /// The queue owner of the account `subject` on one device of one Portal, as the Scan app gives it.
        private static string Account(string subject) => ScanQueueOwner.Portal("https://portal.example", subject, "urn:ci:device:test");

        [UnityTest]
        public IEnumerator WithdrawnAfterTheSignInChanged_AScanIsNotSaidToBeDeleted_UntilItsServerSaysSo([Values] bool whileRecording)
        {
            // The app said the frames and the model were deleted on the server, and had asked it for nothing: the delete is
            // kept for the account the scan was made with, and another one was signed in by then.
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string subject = "first";
            _capture = NewCapture(ClientFor(_server, () => "token-of-" + subject, () => Account(subject)));
            yield return Recording();
            string session = _capture.SessionId;
            string server = _capture.ServerAddress;
            if (!whileRecording)
            {
                _capture.StopScan();
                yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "the scan to end");
            }

            subject = "second";
            if (!whileRecording) Assert.IsTrue(_capture.SetClient(ClientFor(_server, () => "token-of-" + subject, () => Account(subject))));
            var said = new List<string>();
            _capture.Changed += () => said.Add(_capture.Status);
            _capture.WithdrawConsent();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 10f, "the withdrawal");
            yield return new WaitForSecondsRealtime(1f);
            Assert.IsEmpty(_server.Deleted);
            StringAssert.DoesNotContain("deleted on the server", _capture.Status, "the server was asked for nothing");
            foreach (string line in said)
            {
                StringAssert.DoesNotContain("deleted on the server", line);
                StringAssert.DoesNotContain("deleting this scan's frames and model on the server", line);
            }
            StringAssert.Contains("nothing of this scan is deleted on the Scan server yet", _capture.Status);
            StringAssert.Contains("sign in again with the Companion Account it was made with", _capture.Status);
            // Settings say that a delete is held, and nothing of whose it is.
            Assert.IsNotNull(_capture.WithdrawalStatus);
            foreach (string personal in new[] { session, server, "first" }) StringAssert.DoesNotContain(personal, _capture.WithdrawalStatus);

            subject = "first";
            Assert.IsTrue(_capture.SetClient(ClientFor(_server, () => "renewed-token", () => Account(subject))));
            yield return Until(() => _server.Deleted.Contains(session), 10f, "the delete, once the first account is back");
            yield return Until(() => _capture.WithdrawalStatus == null, 10f, "Settings to say no more of it");
            StringAssert.Contains("the server confirms now that the withdrawn scan's", _capture.Status);
        }

        [UnityTest]
        public IEnumerator ADeleteKeptBeforeDeletesHadAnOwner_IsAskedForAgain_AndEndsOnlyWhenTheServerConfirmsIt()
        {
            // Versions before 2026-12-29 kept deletes without the account they were made with. Nobody asked for them any more,
            // and nothing said so.
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string session = _server.PlantSession();
            string server = ClientFor(_server).Address;
            ScanCapture.Withdrawals.Put(new PendingDelete
            {
                Kind = WithdrawnKind.Session, Name = session, SessionId = session, Server = server, SavedAtUtc = DateTime.UtcNow,
            });
            _server.RequiredToken = "its-own-account";
            ScanCapture next = NewCapture(ClientFor(_server, () => "another-account", () => Account("second")));
            string delete = "DELETE /sessions/" + session;
            yield return Until(() => _server.Authorizations.Any(a => a.Key.StartsWith(delete)), 30f, "the launch to ask for it");
            yield return new WaitForSecondsRealtime(0.5f);
            Assert.IsEmpty(_server.Deleted);
            Assert.IsNotNull(next.WithdrawalStatus, "refused for want of its sign-in, it is kept, and Settings say so");
            Assert.IsTrue(ScanCapture.Withdrawals.HasSession(session, server));

            Assert.IsTrue(next.SetClient(ClientFor(_server, () => "its-own-account", () => Account("first"))));
            yield return Until(() => _server.Deleted.Contains(session), 30f, "the delete with a sign-in the server takes");
            yield return Until(() => ScanCapture.Withdrawals.All().Count == 0, 10f, "the confirmed delete to be forgotten");
            Assert.IsNull(next.WithdrawalStatus);
        }

        [UnityTest]
        public IEnumerator AScanCutOffWhileItsKeyframesWait_CanBeWithdrawnAtTheNextLaunch_AndNoMoreOfItIsSent()
        {
            // The app sent the rest of the scan by itself at the next launch, and Withdraw could not be pressed.
            yield return Recording();
            string session = _capture.SessionId;
            yield return LoseTheServer(2);
            UnityEngine.Object.DestroyImmediate(_capture.gameObject); // the system ends the app
            int sent = _server.Keyframes.Count(k => k.SessionId == session);

            _capture = NewCapture(ClientFor(_server));
            StringAssert.Contains("Withdraw", _capture.Status, "what waits is said before any of it is sent, and how to stop it");
            Assert.IsTrue(_capture.CanWithdraw);
            _capture.WithdrawConsent();
            Assert.AreEqual(0, _capture.QueueForTests.Count(), "its keyframes on the device are deleted at once");
            Assert.IsNull(ScanCapture.Pending.Find(session));
            _server.Offline = false;
            yield return Until(() => _server.Deleted.Contains(session), 60f, "the delete once the server answers");
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 10f, "the withdrawal to end");
            yield return new WaitForSecondsRealtime(0.5f);
            Assert.AreEqual(sent, _server.Keyframes.Count(k => k.SessionId == session), "none of its keyframes is sent any more");
            Assert.IsEmpty(_server.Finalized);
            Assert.IsFalse(_capture.CanWithdraw, "nothing is left to withdraw");
        }

        [UnityTest]
        public IEnumerator TheLastScans_CanBeWithdrawnAfterARelaunch_TheNewestFirst_UntilANewScanRecords()
        {
            // One the launch finishes sending, and the last one, finished before it.
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string waited = LeftWaiting(2, 0.5);
            _server.FailNextFinalizes(1000);
            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => !_capture.IsSendingKept, 30f, "the launch's try to fail");
            _server.FailNextFinalizes(0);
            yield return Recording();
            string last = _capture.SessionId;
            _capture.StopScan();
            yield return Until(() => _server.Finalized.Contains(last) && _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "the last scan's finalize");

            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => _server.Finalized.Contains(waited) && !_capture.IsSendingKept, 30f, "the launch to finish the earlier scan");
            Assert.IsTrue(_capture.CanWithdraw);
            _capture.WithdrawConsent();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "the first withdrawal");
            CollectionAssert.AreEqual(new[] { last }, _server.Deleted, "the last scan first, as Withdraw does before a restart");
            Assert.IsTrue(_capture.CanWithdraw, "then the one before it");
            _capture.WithdrawConsent();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "the second withdrawal");
            CollectionAssert.AreEqual(new[] { last, waited }, _server.Deleted);
            Assert.IsFalse(_capture.CanWithdraw);

            // A finished scan stays on its server once another one records, as without a restart.
            yield return Recording();
            string kept = _capture.SessionId;
            _capture.StopScan();
            yield return Until(() => _server.Finalized.Contains(kept) && _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "its finalize");
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            _capture = NewCapture(ClientFor(_server));
            yield return Recording();
            string newest = _capture.SessionId;
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "the newest scan to end");
            _capture.WithdrawConsent();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "its withdrawal");
            CollectionAssert.AreEqual(new[] { last, waited, newest }, _server.Deleted);
            Assert.IsFalse(_capture.CanWithdraw);
        }

        [UnityTest]
        public IEnumerator DeleteHeld_WhenTheKeyframesCannotBeDeleted_KeepsTheScanForRetry()
        {
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string session = LeftWaiting(1, 1, owner: Account("first"));
            _capture = NewCapture(ClientFor(_server, () => "second", () => Account("second")));
            yield return Until(() => !_capture.IsSendingKept && _capture.DeletableHeldScans == 1, 10f, "a held scan");

            string folder = Directory.GetDirectories(_folder).Single();
            string aside = _folder + ".held";
            Directory.Move(folder, aside);
            File.WriteAllText(folder, "blocked");
            Assert.AreEqual(0, _capture.DeleteHeldScans());
            Assert.AreEqual(1, _capture.DeletableHeldScans);
            Assert.IsNotNull(ScanCapture.Pending.Find(session));

            File.Delete(folder);
            Directory.Move(aside, folder);
            Assert.AreEqual(1, _capture.DeleteHeldScans());
            Assert.AreEqual(0, _capture.DeletableHeldScans);
            Assert.IsNull(ScanCapture.Pending.Find(session));
            Assert.IsFalse(Directory.Exists(folder));
            Assert.IsEmpty(_server.Deleted);
        }

        [UnityTest]
        public IEnumerator EightHeldScans_RefuseStart_AndTheStatusSaysWhereToDeleteThem()
        {
            // Start is still being set up when it finds the queue full, and nothing can be deleted then: the status said to
            // withdraw one, which cannot be done with a held scan.
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            for (int i = 0; i < PendingFinalizeStore.MaxScans; i++) LeftWaiting(1, 1, owner: Account("first"));
            ScanCapture next = NewCapture(ClientFor(_server, () => "second", () => Account("second")));
            yield return Until(() => !next.IsSendingKept, 30f, "the launch's try to end");
            Assert.IsFalse(next.CanWithdraw);
            next.StartScan();
            yield return Until(() => next.CurrentPhase == ScanCapture.Phase.Idle, 10f, "the full queue to refuse Start");
            StringAssert.StartsWith("Scan queue full", next.Status);
            StringAssert.EndsWith("Settings say what sends the held ones, and can delete them.", next.Status);

            yield return Until(() => next.DeletableHeldScans == PendingFinalizeStore.MaxScans, 5f, "the start to end");
            Assert.AreEqual(PendingFinalizeStore.MaxScans, next.DeleteHeldScans());
            next.StartScan();
            yield return Until(() => next.CurrentPhase == ScanCapture.Phase.Recording, 20f, "a new scan to record");
        }

        [UnityTest]
        public IEnumerator AnEarlierScan_WithdrawnWhileItsFinalizeIsOnItsWay_IsDeleted_AndNotOfferedAgain()
        {
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string session = LeftWaiting(1, 1);
            _server.HoldFinalizeReplies = true;
            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => _server.Authorizations.Any(a => a.Key == "POST /sessions/" + session + "/finalize"), 30f, "the launch's finalize");
            Assert.IsTrue(_capture.CanWithdraw);
            _capture.WithdrawConsent();
            _server.HoldFinalizeReplies = false;
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle && !_capture.IsSendingKept, 30f, "the withdrawal");
            yield return new WaitForSecondsRealtime(1f);
            CollectionAssert.AreEqual(new[] { session }, _server.Deleted);
            Assert.AreEqual("consent withdrawn: the session's frames are deleted on the server", _capture.Status);
            Assert.IsFalse(_capture.CanWithdraw);
            Assert.IsEmpty(ScanCapture.Pending.All());
            Assert.IsEmpty(ScanCapture.Withdrawable.All());
        }

        [UnityTest]
        public IEnumerator AScanHeldForAnotherSignIn_IsGivenUpAfterThreeMonths_AndNothingOfItIsNamed()
        {
            // Held scans took room for ever: only the signed-in account's own were given up for their age.
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string old = LeftWaiting(2, PendingFinalizeStore.MaxUnansweredDays + 1, owner: Account("first"));
            string recent = LeftWaiting(1, PendingFinalizeStore.MaxUnansweredDays - 1, owner: Account("first"));
            ScanCapture next = NewCapture(ClientFor(_server, () => "second", () => Account("second")));
            yield return Until(() => ScanCapture.Pending.Find(old) == null, 10f, "the held scan to be given up");
            Assert.IsNotNull(ScanCapture.Pending.Find(recent));
            Assert.AreEqual(1, next.QueueForTests.Count(), "its keyframes on the device went with it");
            StringAssert.Contains("given up", next.Status);
            StringAssert.DoesNotContain(old, next.Status);
            Assert.IsFalse(_server.Authorizations.Any(a => a.Key.Contains(old)), "nothing of it was sent");
        }

        [UnityTest]
        public IEnumerator SignInChanges_BetweenCreatingTheUploadAndSendingIt()
        {
            string owner = "a";
            string session = _server.PlantSession();
            ScanServerClient client = ClientFor(_server, () => owner, () => owner);
            ApiResult frame = default, finish = default;
            IEnumerator send = client.UploadKeyframe(session, 0, new byte[] { 1 }, "{\"index\":0}", r => frame = r);
            IEnumerator finalize = client.FinalizeSession(session, r => finish = r);
            owner = "b";
            _server.RequiredToken = owner;
            yield return send;
            yield return finalize;
            Assert.IsTrue(frame.Unsent);
            Assert.IsTrue(finish.Unsent);
            Assert.IsEmpty(Held(session));
            Assert.IsEmpty(_server.Finalized);
        }

        /// What the status of a launch begins with when the keyframes of `session` wait on.
        private static string NotFinalizedYet(string session) =>
            "a scan from last time (session " + session + ") is not finalized yet: 2 keyframes wait on this device for the server (";

        [UnityTest]
        public IEnumerator AScanGivenUpAtItsTenthTry_IsSaid_WithItsKeyframes([Values(1, 2)] int waiting, [Values] bool another)
        {
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            const int lastTry = PendingFinalizeStore.MaxAttempts - 1;
            string session = LeftWaiting(waiting, PendingFinalizeStore.MaxAgeDays + 1, lastTry);
            if (another) LeftWaiting(1, PendingFinalizeStore.MaxAgeDays + 1, lastTry);
            _server.FailNextKeyframes(1000); // the server itself fails them

            ScanCapture next = NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Pending.All().Count == 0, 20f, "the launch to give it up");
            Assert.AreEqual("a scan from last time (session " + session + ") could not be finalized (waited too long, or failed too often); given up" +
                            (waiting == 1 ? ", and the keyframe it kept on this device is deleted" : ", and the 2 keyframes it kept on this device are deleted") +
                            (another ? "; what 1 more scan still had to send is given up too" : ""), next.Status);
            Assert.AreEqual(0, next.QueueForTests.Count());
            Assert.IsTrue(_server.Authorizations.Any(a => a.Key == "POST /sessions/" + session + "/keyframes"),
                          "its keyframes are sent before they are given up");
            Assert.IsFalse(_server.Authorizations.Any(a => a.Key == "POST /sessions/" + session + "/finalize"));
        }

        [UnityTest]
        public IEnumerator AScanThatWaitedTooLong_KeepsItsKeyframes_WhenTheServerFailsThem([Values] bool pastTheLongestWait)
        {
            // One failure of the server's own (a full disk, say) deleted all its keyframes.
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string session = LeftWaiting(2, (pastTheLongestWait ? PendingFinalizeStore.MaxUnansweredDays : PendingFinalizeStore.MaxAgeDays) + 1);
            _server.FailNextKeyframes(1000);

            ScanCapture next = NewCapture(ClientFor(_server));
            yield return Until(() => next.Status.StartsWith(NotFinalizedYet(session)), 30f, "the launch's try to fail");
            Assert.AreEqual(2, next.QueueForTests.Count());
            Assert.AreEqual(1, ScanCapture.Pending.Find(session).Attempts, "one of its tries is used up");
        }

        [UnityTest]
        public IEnumerator ManyTriesInOneRun_UseUpOneOfTheScansTries()
        {
            // An idle capture tries again every 30 seconds: all ten tries would be gone in minutes.
            ScanCapture.WaitingRetrySecondsForTests = 0.1f;
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string session = LeftWaiting(2, PendingFinalizeStore.MaxAgeDays + 1);
            string upload = "POST /sessions/" + session + "/keyframes";
            _server.FailNextKeyframes(1000);

            ScanCapture next = NewCapture(ClientFor(_server));
            // One try posts a keyframe that fails UploadPolicy.Attempts times: past three of those, a fourth try is under way.
            yield return Until(() => _server.Authorizations.Count(a => a.Key == upload) > 3 * UploadPolicy.Attempts, 30f, "several tries");
            Assert.AreEqual(1, ScanCapture.Pending.Find(session).Attempts);
            Assert.AreEqual(2, next.QueueForTests.Count());
        }

        [UnityTest]
        public IEnumerator AScanTheServerFails_IsGivenUpAtTheTenthRun()
        {
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string session = LeftWaiting(2, PendingFinalizeStore.MaxAgeDays + 1);
            _server.FailNextKeyframes(1000);

            for (int run = 1; run < PendingFinalizeStore.MaxAttempts; run++)
            {
                ScanCapture earlier = NewCapture(ClientFor(_server));
                yield return Until(() => earlier.Status.StartsWith(NotFinalizedYet(session)), 30f, "the try of run " + run);
                Assert.AreEqual(run, ScanCapture.Pending.Find(session).Attempts);
                Assert.AreEqual(2, earlier.QueueForTests.Count());
                UnityEngine.Object.DestroyImmediate(earlier.gameObject);
            }

            ScanCapture tenth = NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Pending.Find(session) == null, 30f, "the tenth run to give it up");
            Assert.AreEqual(0, tenth.QueueForTests.Count());
            Assert.AreEqual("a scan from last time (session " + session + ") could not be finalized (waited too long, or failed too often); " +
                            "given up, and the 2 keyframes it kept on this device are deleted", tenth.Status);
        }

        [UnityTest]
        public IEnumerator KeyframesThatGoUp_StartTheTriesAgain_SoTheFinalizeHasItsOwn()
        {
            // One record counts the tries for both: what the keyframes used must not be missing for the finalize.
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string session = LeftWaiting(2, PendingFinalizeStore.MaxAgeDays + 1, PendingFinalizeStore.MaxAttempts - 1);
            _server.FailNextFinalizes(1);

            ScanCapture next = NewCapture(ClientFor(_server));
            yield return Until(() => next.Status.StartsWith("a scan from last time (session " + session + ") could not be finalized: HTTP 503"),
                               30f, "the finalize to fail; it says " + next.Status);
            CollectionAssert.AreEqual(new[] { 0, 1 }, Held(session));
            Assert.AreEqual(1, ScanCapture.Pending.Find(session)?.Attempts, "it is kept, with nine tries to go");
        }

        [UnityTest]
        public IEnumerator AScanTheServerFailsToFinalize_IsNotGivenUpForItsAge()
        {
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string session = LeftWaiting(0, PendingFinalizeStore.MaxUnansweredDays + 1);
            _server.FailNextFinalizes(1);

            ScanCapture next = NewCapture(ClientFor(_server));
            yield return Until(() => next.Status.StartsWith("a scan from last time (session " + session + ") could not be finalized: HTTP 503"),
                               30f, "the finalize to fail; it says " + next.Status);
            Assert.AreEqual(1, ScanCapture.Pending.Find(session)?.Attempts);
        }

        [UnityTest]
        public IEnumerator AScanThatWaitedTooLong_GoesUpWhenTheServerAnswers([Values] bool pastTheLongestWait)
        {
            // It was thrown away at the launch before it was sent even once.
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string session = LeftWaiting(2, (pastTheLongestWait ? PendingFinalizeStore.MaxUnansweredDays : PendingFinalizeStore.MaxAgeDays) + 1);

            ScanCapture next = NewCapture(ClientFor(_server));
            yield return Until(() => _server.Finalized.Contains(session) && ScanCapture.Pending.All().Count == 0, 20f, "the launch to send it");
            CollectionAssert.AreEqual(new[] { 0, 1 }, Held(session));
            Assert.AreEqual(0, next.QueueForTests.Count());
            yield return Until(() => next.Status == "a scan from last time is finalized now: session " + session, 5f, "the launch to say so");
        }

        [UnityTest]
        public IEnumerator AScanThatWaitedTooLong_KeepsItsKeyframes_WhileTheServerDoesNotAnswer()
        {
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string session = LeftWaiting(2, PendingFinalizeStore.MaxAgeDays + 1);
            _server.Offline = true;

            ScanCapture next = NewCapture(ClientFor(_server));
            yield return Until(() => next.Status.StartsWith(NotFinalizedYet(session)), 30f, "the launch's try to get no answer");
            Assert.AreEqual(2, next.QueueForTests.Count());
            Assert.IsNotNull(ScanCapture.Pending.Find(session));

            _server.Offline = false;
            next.RetryPendingNow();
            yield return Until(() => _server.Finalized.Contains(session), 30f, "the server back, and the scan sent");
            CollectionAssert.AreEqual(new[] { 0, 1 }, Held(session));
        }

        [UnityTest]
        public IEnumerator AScanThatWaitedTooLong_KeepsItsKeyframes_WhileSomethingElseAnswers([Values(0, 1, 2, 3, 4, 5, 6)] int which)
        {
            // A network's sign-in page, a proxy, or the server's own web front: none of them is the server's word. All but
            // the web front, which says the server is not there, leave it so however long it has been.
            MockScanServer.Stranger stranger = which < MockScanServer.Strangers.Length ? MockScanServer.Strangers[which] : MockScanServer.WebFront;
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string session = LeftWaiting(2, (stranger == MockScanServer.WebFront ? PendingFinalizeStore.MaxAgeDays
                                                                                 : PendingFinalizeStore.MaxUnansweredDays) + 1);
            _server.AnswerAs(stranger);

            ScanCapture next = NewCapture(ClientFor(_server));
            yield return Until(() => next.Status.StartsWith(NotFinalizedYet(session)), 30f, "the launch's try to be answered " + stranger);
            Assert.AreEqual(2, next.QueueForTests.Count(), "answered " + stranger);
            Assert.AreEqual(0, ScanCapture.Pending.Find(session)?.Attempts, "and no try used up, answered " + stranger);
        }

        [UnityTest]
        public IEnumerator AScanThatWaitedTooLong_KeepsItsKeyframes_UntilSignedIn()
        {
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string session = LeftWaiting(2, PendingFinalizeStore.MaxUnansweredDays + 1); // however long the person is away
            _server.RequiredToken = "the-session-token";
            string token = "";

            ScanCapture next = NewCapture(ClientFor(_server, () => token));
            yield return Until(() => next.Status.StartsWith(NotFinalizedYet(session)), 30f, "the launch's try to want a sign-in");
            Assert.AreEqual(2, next.QueueForTests.Count());
            Assert.IsNotNull(ScanCapture.Pending.Find(session));

            token = "the-session-token";
            next.RetryPendingNow();
            yield return Until(() => _server.Finalized.Contains(session), 30f, "the sign-in, and the scan sent");
            CollectionAssert.AreEqual(new[] { 0, 1 }, Held(session));
        }

        [UnityTest]
        public IEnumerator AScanThatWaitedTooLong_KeepsItsKeyframes_WhenANewScanCutsItsSendOff()
        {
            // The app aborts the send itself: that is no answer of the server's, however long the scan has waited.
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string session = LeftWaiting(2, PendingFinalizeStore.MaxUnansweredDays + 1);
            _server.HoldKeyframes = true; // the launch's first keyframe is not answered

            ScanCapture next = NewCapture(ClientFor(_server));
            yield return Until(() => _server.HeldKeyframes >= 1, 20f, "the launch's send");
            next.StartScan();
            _server.HoldKeyframes = false;
            yield return Until(() => next.CurrentPhase == ScanCapture.Phase.Recording, 20f, "the new scan");
            Assert.IsNotNull(ScanCapture.Pending.Find(session));
            Assert.AreEqual(2, next.QueueForTests.Count(ClientFor(_server).Address, session));
        }

        [UnityTest]
        public IEnumerator AScanThatWaitedTooLong_AndTheServerRefuses_IsGivenUp_AndSaid()
        {
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string session = LeftWaiting(1, PendingFinalizeStore.MaxAgeDays + 1);
            _server.FailNextFinalizes(1, 400);

            ScanCapture next = NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Pending.All().Count == 0, 20f, "the refusal");
            yield return Until(() => next.Status.StartsWith("a scan from last time (session " + session + ") could not be finalized: HTTP 400") &&
                                     next.Status.EndsWith("; given up"), 5f, "it to be said; it says " + next.Status);
            CollectionAssert.AreEqual(new[] { 0 }, Held(session), "its keyframe went up first");
        }

        [UnityTest]
        public IEnumerator AScanWhoseKeyframesStillGoUp_IsNotGivenUp_HoweverOld()
        {
            // The server takes the first and then fails: what gets somewhere has not had its last try.
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string session = LeftWaiting(2, PendingFinalizeStore.MaxUnansweredDays + 1, PendingFinalizeStore.MaxAttempts - 1);
            string upload = "POST /sessions/" + session + "/keyframes";
            int asked = 0;
            _server.AnswerAs(new MockScanServer.Stranger(503, "{\"error\":\"down for a moment\"}", "application/json"),
                             call => call == upload && ++asked > 1);

            ScanCapture next = NewCapture(ClientFor(_server));
            yield return Until(() => next.Status.StartsWith("a scan from last time (session " + session + ") is not finalized yet: 1 keyframe waits"),
                               30f, "the second keyframe to fail");
            Assert.AreEqual(1, next.QueueForTests.Count());
            Assert.Less((DateTime.UtcNow - ScanCapture.Pending.Find(session).SavedAtUtc).TotalDays, 1.0, "and it has its time again");
            Assert.AreEqual(0, ScanCapture.Pending.Find(session).Attempts, "and its tries");
        }

        [UnityTest]
        public IEnumerator AScanThatWaitedThreeMonthsForAServerNotReached_IsGivenUpAfterItsTry([Values] bool webFrontAnswers)
        {
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string session = LeftWaiting(2, PendingFinalizeStore.MaxUnansweredDays + 1);
            if (webFrontAnswers) _server.AnswerAs(MockScanServer.WebFront);
            else _server.Offline = true;

            ScanCapture next = NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Pending.All().Count == 0, 30f, "the launch's try, and the scan given up");
            Assert.AreEqual("a scan from last time (session " + session + ") could not be finalized (waited too long, or failed too often); " +
                            "given up, and the 2 keyframes it kept on this device are deleted", next.Status);
            Assert.AreEqual(0, next.QueueForTests.Count());
        }

        /// What the status says of `session` given up with nothing of it left, and no more than that.
        private static string GivenUp(string session) =>
            "a scan from last time (session " + session + ") could not be finalized (waited too long, or failed too often); given up";

        private const string AndItsTwoKeyframes = ", and the 2 keyframes it kept on this device are deleted";

        [UnityTest]
        public IEnumerator WhatWaitedThreeMonthsForAServerTheAppHasLeft_IsSaidToBeGivenUp_AndItsKeyframesDeleted()
        {
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            // A finished scan's changes, kept first: the scan never finalized is still said first.
            ScanCapture.Pending.Put(new PendingFinalize
            {
                Owner = ScanQueueOwner.Public, SessionId = _server.PlantSession(), Server = LeftBehind, Stage = PendingStage.Finalizing, Named = "first.glb",
                GlbFilename = "changed.glb", SavedAtUtc = DateTime.UtcNow.AddDays(-PendingFinalizeStore.MaxUnansweredDays - 1),
            });
            string session = LeftWaiting(2, PendingFinalizeStore.MaxUnansweredDays + 1, server: LeftBehind);

            ScanCapture next = NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Pending.All().Count == 0, 20f, "the launch to give them up");
            Assert.AreEqual(GivenUp(session) + AndItsTwoKeyframes + "; what 1 more scan still had to send is given up too", next.Status);
            Assert.AreEqual(0, next.QueueForTests.Count());
        }

        [UnityTest]
        public IEnumerator AModelGivenUpBesideAScan_IsCountedAsAModel_NotAsAScan([Values(1, 2)] int models)
        {
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string gone = LeftWaiting(0, PendingFinalizeStore.MaxUnansweredDays + 1, server: LeftBehind);
            var stays = new List<string>();
            for (int i = 0; i < models; i++)
            {
                stays.Add(_server.PlantSession());
                ScanCapture.Pending.Put(new PendingFinalize
                {
                    Owner = ScanQueueOwner.Public, SessionId = stays[i], Server = LeftBehind, Stage = PendingStage.Finalizing, ModelFile = "scan.glb",
                    SavedAtUtc = DateTime.UtcNow.AddDays(-PendingFinalizeStore.MaxUnansweredDays - 1),
                });
            }

            ScanCapture next = NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Pending.Find(gone) == null, 20f, "the launch to give them up");
            Assert.AreEqual(GivenUp(gone) + (models == 1 ? "; the model of 1 more scan is given up too"
                                                         : "; the models of 2 more scans are given up too"), next.Status);
            foreach (string session in stays)
            {
                Assert.IsNull(ScanCapture.Pending.Find(session).ModelFile, "its finalize goes on its server");
            }
        }

        [UnityTest]
        public IEnumerator KeyframesNothingWaitsToFinalize_AreDeleted_OnAServerTheAppHasLeftToo()
        {
            // A frame left after its pending record was removed must not outlive its session.
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string orphan = _server.PlantSession();
            Assert.IsTrue(new KeyframeQueue(_folder).TryAdd(LeftBehind, orphan, 0, new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 },
                                                            "{\"index\":0}", null, out string problem), problem);
            string kept = LeftWaiting(1, 1, server: LeftBehind);

            ScanCapture next = NewCapture(ClientFor(_server));
            yield return Until(() => next.QueueForTests.Count(LeftBehind, orphan) == 0, 20f, "the keyframe without a record to go");
            Assert.AreEqual(1, next.QueueForTests.Count(LeftBehind, kept), "the one with a record waits for its server");
        }

        [UnityTest]
        public IEnumerator WhatIsGivenUp_WhileAScanRecords_IsSaidWhenItEnds()
        {
            yield return Recording();
            string session = LeftWaiting(2, PendingFinalizeStore.MaxUnansweredDays + 1, server: LeftBehind);
            string recording = _capture.Status;
            _capture.RetryPendingNow(); // a sign-in, which brings the pass that gives it up
            yield return Until(() => ScanCapture.Pending.Find(session) == null, 20f, "it to be given up");
            Assert.AreEqual(recording, _capture.Status, "the recording's own status stays");

            // A line written while it records goes without what was given up too.
            _server.FailNextKeyframes(UploadPolicy.Attempts);
            yield return WalkUntil(() => _capture.Status != recording, 30f, "a keyframe that fails");
            StringAssert.StartsWith("keyframe ", _capture.Status);

            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 40f, "the scan to be stopped");
            StringAssert.StartsWith(GivenUp(session) + AndItsTwoKeyframes + "; ", _capture.Status);
        }

        [UnityTest]
        public IEnumerator WhatIsGivenUp_AfterTheLastScansFinalizeFailed_IsSaidBeforeThat()
        {
            yield return Recording();
            _server.FailNextFinalizes(1);
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle && _capture.LastFinalizeFailed, 20f,
                               "the finalize to fail");
            string failed = _capture.Status;

            string session = LeftWaiting(2, PendingFinalizeStore.MaxUnansweredDays + 1, server: LeftBehind);
            _capture.RetryPendingNow();
            yield return Until(() => ScanCapture.Pending.Find(session) == null, 20f, "it to be given up");
            Assert.AreEqual(GivenUp(session) + AndItsTwoKeyframes + "; " + failed, _capture.Status);
        }

        [UnityTest]
        public IEnumerator WhatIsGivenUp_StaysSaid_WhenTheNextScanIsFinalized()
        {
            // Its line was replaced by the next record's at once.
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string given = LeftWaiting(2, PendingFinalizeStore.MaxAgeDays + 1, PendingFinalizeStore.MaxAttempts - 1);
            string sent = LeftWaiting(0, 1);
            _server.FailNextKeyframes(1000);

            ScanCapture next = NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Pending.All().Count == 0, 20f, "one given up and the other finalized");
            Assert.AreEqual(GivenUp(given) + AndItsTwoKeyframes + "; a scan from last time is finalized now: session " + sent, next.Status);
        }

        [UnityTest]
        public IEnumerator AScanGivenUpAtItsTenthFinalize_IsCountedWithTheOthers()
        {
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string finalize = LeftWaiting(0, 1, PendingFinalizeStore.MaxAttempts - 1);
            LeftWaiting(2, PendingFinalizeStore.MaxAgeDays + 1, PendingFinalizeStore.MaxAttempts - 1);
            _server.FailNextFinalizes(1);
            _server.FailNextKeyframes(1000);

            ScanCapture next = NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Pending.All().Count == 0, 20f, "the launch to give both up");
            Assert.AreEqual(GivenUp(finalize) + "; what 1 more scan still had to send is given up too", next.Status);
        }

        [UnityTest]
        public IEnumerator AScanGivenUpAtItsFinalize_AfterTheLastScansFinalizeFailed_IsSaidBeforeThat(
            [Values("out of tries", "refused", "gone")] string why)
        {
            yield return Recording();
            _server.FailNextFinalizes(1);
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle && _capture.LastFinalizeFailed, 20f,
                               "the finalize to fail");
            string failed = _capture.Status;

            string session = why == "gone" ? "sess-gone"
                             : LeftWaiting(0, 1, why == "refused" ? 0 : PendingFinalizeStore.MaxAttempts - 1);
            if (why == "gone")
            {
                ScanCapture.Pending.Put(new PendingFinalize
                {
                    Owner = ScanQueueOwner.Public, SessionId = session, Server = ClientFor(_server).Address, Stage = PendingStage.Finalizing, SavedAtUtc = DateTime.UtcNow,
                });
            }
            else if (why == "refused")
            {
                _server.AnswerAs(new MockScanServer.Stranger(400, "{\"error\":\"bad finalize\"}", "application/json"),
                                 call => call == "POST /sessions/" + session + "/finalize");
            }
            else _server.FailNextFinalizes(1);
            _capture.RetryPendingNow();
            yield return Until(() => ScanCapture.Pending.Find(session) == null, 20f, "it to be given up");
            if (why == "out of tries") Assert.AreEqual(GivenUp(session) + "; " + failed, _capture.Status);
            else
            {
                StringAssert.StartsWith("a scan from last time (session " + session + ") could not be finalized: " +
                                        (why == "gone" ? "the session is no longer on the server; " : "HTTP 400"), _capture.Status);
                StringAssert.EndsWith((why == "gone" ? "; " : "; given up; ") + failed, _capture.Status);
            }
        }

        [UnityTest]
        public IEnumerator AScanGivenUpAtItsFinalize_StaysSaid_WhenTheNextOneIsFinalized([Values("refused", "gone")] string why)
        {
            // Its line was replaced by the next record's at once, and no line or page had it after that.
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string given = why == "gone" ? "sess-gone" : LeftWaiting(0, 1);
            if (why == "gone")
            {
                ScanCapture.Pending.Put(new PendingFinalize
                {
                    Owner = ScanQueueOwner.Public, SessionId = given, Server = ClientFor(_server).Address, Stage = PendingStage.Finalizing, SavedAtUtc = DateTime.UtcNow,
                });
            }
            else
            {
                _server.AnswerAs(new MockScanServer.Stranger(400, "{\"error\":\"bad finalize\"}", "application/json"),
                                 call => call == "POST /sessions/" + given + "/finalize");
            }
            string sent = LeftWaiting(0, 1);

            ScanCapture next = NewCapture(ClientFor(_server));
            var said = new List<string>();
            next.Changed += () => said.Add(next.Status);
            yield return Until(() => ScanCapture.Pending.All().Count == 0, 20f, "one given up and the other finalized");
            string given1 = "a scan from last time (session " + given + ") could not be finalized: " +
                            (why == "gone" ? "the session is no longer on the server" : "HTTP 400");
            Assert.IsEmpty(said.FindAll(t => t.IndexOf(given1, StringComparison.Ordinal) != t.LastIndexOf(given1, StringComparison.Ordinal)),
                           "no line says it twice");
            string then = "; a scan from last time is finalized now: session " + sent;
            StringAssert.StartsWith(given1, next.Status);
            StringAssert.EndsWith((why == "gone" ? "" : "; given up") + then, next.Status);
            StringAssert.StartsWith(given1, next.GivenUp);
        }

        [UnityTest]
        public IEnumerator WhatWasGivenUp_IsNotSaidAfterTheNextStart()
        {
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string session = LeftWaiting(2, PendingFinalizeStore.MaxUnansweredDays + 1, server: LeftBehind);
            _capture = NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Pending.Find(session) == null, 20f, "it to be given up");
            StringAssert.StartsWith(GivenUp(session), _capture.Status);

            yield return Recording();
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 40f, "the scan to be stopped");
            Assert.IsEmpty(_capture.GivenUp);
            StringAssert.StartsWith("finalized: session ", _capture.Status);
        }

        [UnityTest]
        public IEnumerator ARefusalOfStart_ComesBeforeWhatWasGivenUp([Values("an earlier scan lands", "a start is ending")] string why)
        {
            // It followed the give-up line, past what a phone's dock shows: Start seemed to do nothing.
            yield return Recording();
            string refusal, session;
            if (why == "an earlier scan lands")
            {
                yield return LoseTheServer(2);
                yield return StopOffline();
                session = LeftWaiting(0, PendingFinalizeStore.MaxUnansweredDays + 1, server: LeftBehind);
                _capture.RetryPendingNow();
                yield return Until(() => ScanCapture.Pending.Find(session) == null, 20f, "it to be given up");
                HoldAfterTheNextKeptKeyframe();
                _server.Offline = false;
                _capture.PauseForTests(true);
                _capture.PauseForTests(false);
                yield return Until(() => _server.HeldKeyframes >= 1, 10f, "a kept keyframe landed, and the next on its way");
                refusal = "an earlier scan is still being sent to the server (";
            }
            else
            {
                _capture.StopScan();
                yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 40f, "the scan to be stopped");
                _server.HoldSessions = true;
                _capture.StartScan();
                yield return Until(() => _server.HeldSessions >= 1, 10f, "the session to be asked for");
                session = LeftWaiting(0, PendingFinalizeStore.MaxUnansweredDays + 1, server: LeftBehind);
                _capture.RetryPendingNow();
                yield return Until(() => ScanCapture.Pending.Find(session) == null, 20f, "it to be given up");
                _capture.WithdrawConsent(); // which only calls off the new scan
                refusal = "the cancelled start is still ending; try again in a moment; ";
            }

            _capture.StartScan();
            StringAssert.StartsWith(refusal, _capture.Status);
            StringAssert.EndsWith("; " + GivenUp(session), _capture.Status);
            _server.HoldSessions = false;
            _server.HoldKeyframes = false;
        }

        [UnityTest]
        public IEnumerator KeyframesOfTwoEarlierScansTheServerRefuses_AreCounted()
        {
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string first = LeftWaiting(1, 1);
            string second = LeftWaiting(1, 1);
            _server.AnswerAs(new MockScanServer.Stranger(400, "{\"error\":\"not a JPEG\"}", "application/json"),
                             call => call == "POST /sessions/" + first + "/keyframes" || call == "POST /sessions/" + second + "/keyframes");

            ScanCapture next = NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Pending.All().Count == 0, 20f, "the launch to finalize both");
            Assert.AreEqual("2 keyframes of 2 scans from last time could not be sent; a scan from last time is finalized now: session " + second,
                            next.Status);
        }

        [UnityTest]
        public IEnumerator LostKeyframes_AfterTheLastScansFinalizeFailed_AreSaidBeforeThat()
        {
            yield return Recording();
            _server.FailNextFinalizes(1);
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle && _capture.LastFinalizeFailed, 20f,
                               "the finalize to fail");
            string failed = _capture.Status;

            string session = LeftWaiting(2, 1);
            string upload = "POST /sessions/" + session + "/keyframes";
            int asked = 0;
            _server.AnswerAs(new MockScanServer.Stranger(400, "{\"error\":\"not a JPEG\"}", "application/json"),
                             call => call == upload && ++asked == 1);
            _capture.RetryPendingNow();
            yield return Until(() => ScanCapture.Pending.Find(session) == null, 20f, "the rest to go up, and the finalize");
            Assert.AreEqual("1 keyframe of a scan from last time (session " + session + ") could not be sent; " + failed, _capture.Status);
        }

        [UnityTest]
        public IEnumerator AKeyframeOfAnEarlierScanTheServerRefuses_IsSaid()
        {
            // It was deleted with a line in the log only.
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string session = LeftWaiting(2, 1);
            string upload = "POST /sessions/" + session + "/keyframes";
            int asked = 0;
            _server.AnswerAs(new MockScanServer.Stranger(400, "{\"error\":\"not a JPEG\"}", "application/json"),
                             call => call == upload && ++asked == 1);

            ScanCapture next = NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Pending.All().Count == 0, 20f, "the launch to send the rest and finalize");
            Assert.AreEqual("1 keyframe of a scan from last time (session " + session + ") could not be sent; " +
                            "a scan from last time is finalized now: session " + session, next.Status);
            CollectionAssert.AreEqual(new[] { 1 }, Held(session));
        }

        [UnityTest]
        public IEnumerator KeyframesWhoseFilesAreGone_LeaveTheFinalizeItsTries()
        {
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string session = LeftWaiting(0, PendingFinalizeStore.MaxAgeDays + 1, PendingFinalizeStore.MaxAttempts - 1);
            PendingFinalize record = ScanCapture.Pending.Find(session);
            record.QueuedFrames = 3; // three were waiting; their files are gone (a restored backup leaves them out)
            ScanCapture.Pending.Put(record);
            _server.FailNextFinalizes(1);

            ScanCapture next = NewCapture(ClientFor(_server));
            yield return Until(() => next.Status.StartsWith("a scan from last time (session " + session + ") could not be finalized: HTTP 503"),
                               20f, "the finalize to fail");
            Assert.AreEqual(1, ScanCapture.Pending.Find(session)?.Attempts, "with nine tries to go");
        }

        [UnityTest]
        public IEnumerator AModelGivenUpForItsKeyframesFailures_IsNotSaidToHaveHadATryOfItsOwn()
        {
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string session = LeftWaiting(2, PendingFinalizeStore.MaxAgeDays + 1, PendingFinalizeStore.MaxAttempts - 1);
            PendingFinalize record = ScanCapture.Pending.Find(session);
            record.ModelFile = "scan.glb";
            ScanCapture.Pending.Put(record);
            _server.FailNextKeyframes(1000);
            LogAssert.Expect(LogType.Warning, new Regex("gave up sending the model of session " + session +
                                                        " .*10 tries of its waiting keyframes.*without a try of its own"));

            NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Pending.Find(session)?.ModelFile == null, 20f, "the model to be given up");
        }

        [UnityTest]
        public IEnumerator AModelGivenUpForAWebFrontsAnswerToItsKeyframes_IsNotSaidToHaveHadATry()
        {
            // The log said "its last try got HTTP 502" of a model that had not been asked about or sent.
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string session = LeftWaiting(2, PendingFinalizeStore.MaxUnansweredDays + 1);
            PendingFinalize record = ScanCapture.Pending.Find(session);
            record.ModelFile = "scan.glb";
            ScanCapture.Pending.Put(record);
            _server.AnswerAs(MockScanServer.WebFront, call => call == "POST /sessions/" + session + "/keyframes");
            LogAssert.Expect(LogType.Warning, new Regex("gave up sending the model of session " + session +
                                                        " .*last try of its waiting keyframes got HTTP 502.*without a try of its own"));

            NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Pending.Find(session)?.ModelFile == null, 30f, "the model to be given up");
        }

        [UnityTest]
        public IEnumerator AKeyframeTheServerRefuses_IsNotKept()
        {
            yield return Recording();
            string session = _capture.SessionId;

            // The session is deleted on the server (from the web app, say): its keyframes are answered 404.
            ApiResult deleted = default;
            yield return ClientFor(_server).DeleteSession(session, r => deleted = r);
            Assert.IsTrue(deleted.Ok, deleted.Describe());
            yield return WalkUntil(() => _capture.Gate.Failed >= 1, 20f, "a keyframe the server refuses");
            Assert.AreEqual(0, _capture.Gate.Waiting);
            Assert.AreEqual(0, _capture.QueueForTests.Count(), "a refusal would only be repeated");
            StringAssert.Contains("the server refused it, so it is not sent again", _capture.Status);

            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "the stop");
            Assert.AreEqual(0, _capture.WaitingKeyframes);
        }

        [UnityTest]
        public IEnumerator WhileSomethingElseAnswers_KeyframesAreKept_AndGoUpOnceTheServerIsBack()
        {
            // A network's sign-in page answers 200 to anything. A keyframe it answered counted as sent, and was gone.
            yield return Recording();
            string session = _capture.SessionId;
            yield return Until(() => !_capture.KeyframeInFlightForTests, 10f, "the keyframe on its way to land");
            int onServer = Held(session).Length;
            _server.AnswerAs(MockScanServer.SignInPage);
            string upload = "POST /sessions/" + session + "/keyframes";
            int sent = _server.Authorizations.Count(a => a.Key == upload);
            yield return WalkUntil(() => _capture.Gate.Waiting >= 1, 20f, "a keyframe kept on the device");
            Assert.AreEqual(sent + 1, _server.Authorizations.Count(a => a.Key == upload), "asked once: it would only answer the same again");
            yield return WalkUntil(() => _capture.Gate.Waiting >= 2, 20f, "another, so the walk goes on");
            StringAssert.Contains("is this the Scan server's address?", _capture.Status);
            StringAssert.Contains("kept on this device", _capture.Status);
            Assert.AreEqual(onServer, _capture.Gate.Sent, "none of them counts as sent");
            Assert.AreEqual(_capture.Gate.Waiting, _capture.Gate.Failed, "nor as lost");

            _server.AnswerAs(null);
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 30f, "the stop");
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized);
            CollectionAssert.AreEqual(Enumerable.Range(0, _capture.Gate.NextIndex).ToArray(), Held(session), "every keyframe taken is on the server");
            Assert.AreEqual(0, _capture.QueueForTests.Count(), "nothing is left on the device");
        }

        [UnityTest]
        public IEnumerator KeyframesWaitingOnTheDevice_OutlastEveryAnswerThatIsNotTheServers()
        {
            // A stopped scan's keyframes are tried again now and then. One answered 404, 405 or 400 by something else at the
            // address was deleted as refused, and one answered 200 as sent, though the server never saw it.
            ScanCapture.WaitingRetrySecondsForTests = 0.1f;
            yield return Recording();
            string session = _capture.SessionId;
            string server = _capture.Client.Address;
            yield return LoseTheServer(2);
            _server.AnswerAs(MockScanServer.Strangers[0]);
            yield return StopOffline();
            int taken = _capture.Gate.NextIndex;
            int waiting = _capture.QueueForTests.Count(server, session);
            Assert.GreaterOrEqual(waiting, 2);

            string upload = "POST /sessions/" + session + "/keyframes";
            _server.Offline = false;
            foreach (MockScanServer.Stranger stranger in MockScanServer.Strangers)
            {
                _server.AnswerAs(stranger);
                int before = _server.Authorizations.Count(a => a.Key == upload);
                // A try ends with the first keyframe that fails, so the third request is sent after two such answers.
                yield return Until(() => _server.Authorizations.Count(a => a.Key == upload) >= before + 3, 20f, "two tries answered " + stranger);
                Assert.AreEqual(waiting, _capture.QueueForTests.Count(server, session), "all kept, answered " + stranger);
                Assert.IsNotNull(ScanCapture.Pending.Find(session), "and the scan is still to be finalized, answered " + stranger);
            }

            _server.AnswerAs(null);
            yield return Until(() => !_capture.LastFinalizeFailed, 20f, "the keyframes and the finalize, once the server is back");
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized);
            CollectionAssert.AreEqual(Enumerable.Range(0, taken).ToArray(), Held(session), "every keyframe taken is on the server");
            Assert.AreEqual(0, _capture.WaitingKeyframes);
            Assert.AreEqual(0, _capture.Gate.Failed, "none was lost");
        }

        [UnityTest]
        public IEnumerator AKeptKeyframeFoundTooLarge_IsLost_OnlyOnceTheServerItselfAnswers()
        {
            // A proxy in front of the server would refuse a keyframe for its size each time, and those behind it would wait for
            // ever. Something else at the address says nothing of it. So the server is asked for the session.
            ScanCapture.WaitingRetrySecondsForTests = 600f; // only the test asks again
            string token = "the-old-session-token";
            Assert.IsTrue(_capture.SetClient(ClientFor(_server, () => token)));
            yield return Recording();
            string session = _capture.SessionId;
            string server = _capture.Client.Address;
            yield return LoseTheServer(1);
            yield return StopOffline();
            int waiting = _capture.QueueForTests.Count(server, session);
            string upload = "POST /sessions/" + session + "/keyframes", ask = "GET /sessions/" + session;
            int Asked(string call) => _server.Authorizations.Count(a => a.Key == call);

            _server.AnswerAs(MockScanServer.SmallProxy); // everything
            _server.Offline = false;
            int sent = Asked(upload);
            _capture.RetryPendingNow();
            yield return Until(() => Asked(upload) == sent + 1 && Asked(ask) == 1 && !_capture.IsSendingKept, 20f, "the try something else answers");
            Assert.AreEqual(waiting, _capture.QueueForTests.Count(server, session), "kept: the server has said nothing");

            // The server answers for the session now, and wants a sign-in first.
            _server.AnswerAs(MockScanServer.SmallProxy, call => call == upload);
            _server.RequiredToken = "the-next-session-token";
            _capture.RetryPendingNow();
            yield return Until(() => Asked(upload) == sent + 2 && Asked(ask) == 2 && !_capture.IsSendingKept, 20f, "the try the server wants a sign-in for");
            Assert.AreEqual(waiting, _capture.QueueForTests.Count(server, session), "kept until then");
            StringAssert.Contains("once the server takes your sign-in", _capture.Status);

            // Signed in: the server has the session, so what refuses the keyframe is in front of it.
            token = "the-next-session-token";
            _capture.RetryPendingNow();
            yield return Until(() => !_capture.LastFinalizeFailed && !_capture.IsSendingKept, 20f, "the scan to be finalized without it");
            Assert.AreEqual(0, _capture.QueueForTests.Count(server, session));
            Assert.AreEqual(waiting, _capture.Gate.Failed, "each is lost");
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized);
            StringAssert.Contains("; " + waiting + (waiting == 1 ? " keyframe" : " keyframes") + " could not be sent", _capture.Status);
            StringAssert.DoesNotContain("after waiting on this device", _capture.Status, "none of them went up");
        }

        [UnityTest]
        public IEnumerator StoppedAsTheServerAnswersAgain_TheKeptKeyframesGoUpBeforeTheFinalize()
        {
            // Stop with keyframes still kept on the device and the server reachable again: they go up first and the
            // finalize after them, so the server counts them all, and nothing is left on the device.
            yield return Recording();
            string session = _capture.SessionId;
            yield return LoseTheServer(1);
            _server.Offline = false;
            Assert.Greater(_capture.Gate.Waiting, 0, "kept on the device as Stop is pressed");
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 30f, "the stop");

            int taken = _capture.Gate.NextIndex;
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized);
            CollectionAssert.AreEqual(Enumerable.Range(0, taken).ToArray(), Held(session), "every keyframe taken is on the server");
            string[] calls = _server.Authorizations.Select(a => a.Key).ToArray();
            Assert.Greater(Array.IndexOf(calls, "POST /sessions/" + session + "/finalize"),
                           Array.LastIndexOf(calls, "POST /sessions/" + session + "/keyframes"), "the kept keyframes went up before the finalize");
            Assert.AreEqual(0, _capture.QueueForTests.Count(), "nothing is left on the device");
            Assert.AreEqual(0, _capture.WaitingKeyframes);
            Assert.IsFalse(_capture.LastFinalizeFailed);
            Assert.IsNull(ScanCapture.Pending.Find(session));
            StringAssert.StartsWith("finalized: session " + session + ", " + taken + " keyframes sent", _capture.Status);
        }

        [UnityTest]
        public IEnumerator AKeyframeHeldPastTheDrain_IsKept_SentAgain_AndThenTheScanIsFinalized()
        {
            // Stop gives the keyframe on its way UploadPolicy.DrainSeconds. One whose answer has not come by then is cut off
            // and kept on the device, and goes up again before the finalize, so the server counts it.
            yield return Recording();
            string session = _capture.SessionId;
            string server = _capture.Client.Address;
            _server.HoldKeyframes = true;
            yield return WalkUntil(() => _server.HeldKeyframes == 1, 20f, "a keyframe whose answer does not come");
            int held = _capture.Gate.NextIndex - 1;
            _capture.StopScan();

            yield return Until(() => _capture.QueueForTests.Count(server, session) == 1, UploadPolicy.DrainSeconds + 10f,
                               "the keyframe cut off as the drain ran out, kept on the device");
            Assert.AreEqual(held, _capture.QueueForTests.Keyframes(server, session)[0].Index);
            Assert.AreEqual(ScanCapture.Phase.Finalizing, _capture.CurrentPhase, "its second try waits behind the one the server holds");
            Assert.IsEmpty(_server.Finalized, "not finalized without it");

            _server.HoldKeyframes = false;
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 30f, "the finalize");
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized);
            CollectionAssert.AreEqual(Enumerable.Range(0, held + 1).ToArray(), Held(session), "the server has every keyframe, the one cut off too");
            string[] calls = _server.Authorizations.Select(a => a.Key).ToArray();
            Assert.Greater(Array.IndexOf(calls, "POST /sessions/" + session + "/finalize"),
                           Array.LastIndexOf(calls, "POST /sessions/" + session + "/keyframes"), "sent again before the finalize");
            Assert.AreEqual(0, _capture.QueueForTests.Count(), "nothing is left on the device");
            Assert.IsFalse(_capture.LastFinalizeFailed);
            Assert.IsNull(ScanCapture.Pending.Find(session));
        }

        /// A headset reads the depth map between the picture and its upload (UploadWithDepth), and a Withdraw can land
        /// there. UploadForTests is that upload, arriving after it.
        [UnityTest]
        public IEnumerator AKeyframeThatReachesItsUploadAfterAWithdraw_IsNotSent()
        {
            yield return Recording();
            string session = _capture.SessionId;
            yield return WalkUntil(() => _server.Keyframes.Length >= 1, 20f, "a keyframe");
            yield return Until(() => !_capture.KeyframeInFlightForTests, 10f, "its upload to end");
            _capture.WithdrawConsent();
            string upload = "POST /sessions/" + session + "/keyframes";
            int sent = _server.Authorizations.Count(a => a.Key == upload);

            yield return _capture.UploadForTests(session, 99, new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }, "{\"index\":99}");

            Assert.AreEqual(sent, _server.Authorizations.Count(a => a.Key == upload), "the picture stays on the device");
        }

        [UnityTest]
        public IEnumerator AKeyframeThatReachesItsUploadAfterAWithdraw_IsNotKeptForASignInEither()
        {
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            string token = "a-session-token";
            _server.RequiredToken = token;
            ScanServerClient client = ClientFor(_server, () => token);
            _capture = NewCapture(client);
            yield return Recording();
            string session = _capture.SessionId;
            _server.RequiredToken = "the-next-session-token";
            yield return WalkUntil(() => _capture.HeldForSignIn, 20f, "a keyframe refused for want of a sign-in");
            yield return Until(() => !_capture.KeyframeInFlightForTests, 10f, "its upload to end");
            _capture.WithdrawConsent();

            yield return _capture.UploadForTests(session, 99, new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }, "{\"index\":99}");

            Assert.AreEqual(0, _capture.QueueForTests.Count(client.Address, session), "nothing of the withdrawn scan is kept");
        }

        [UnityTest]
        [Category("iPhone")]
        public IEnumerator KeyframesRefusedForWantOfASignIn_WhileRecording_AreKeptWithNoTryAndNoPause_UntilSignedIn()
        {
            // A 401 while recording paused capture for ten seconds at each keyframe, and each keyframe tried with the token
            // refused asked for the sign-in again (review of 2026-12-02, U-11). Now the scan goes on: its keyframes are kept
            // on the device without a try (HeldForSignIn), and go up once the token changes.
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            ScanCapture.FailurePauseSecondsForTests = 30f; // a pause would stop the walk for longer than the test waits
            string token = "a-session-token";
            _server.RequiredToken = token;
            int prompts = 0;
            ScanServerClient client = ClientFor(_server, () => token);
            client.Unauthorized += _ => prompts++;
            _capture = NewCapture(client);
            yield return Recording();
            string session = _capture.SessionId;
            Assert.IsFalse(_capture.HeldForSignIn);

            // The server no longer takes that token: the keyframe is kept, and those after it are kept without a try.
            _server.RequiredToken = "the-next-session-token";
            yield return WalkUntil(() => _capture.HeldForSignIn, 20f, "a keyframe refused for want of a sign-in");
            Assert.AreEqual(1, prompts, "the refusal asked for the sign-in");
            int requests = _server.Authorizations.Length;
            int kept = _capture.Gate.Waiting;
            Assert.AreEqual(1, kept);
            yield return WalkUntil(() => _capture.Gate.Waiting >= kept + 3, 10f, "three more keyframes kept, with no pause between them");
            Assert.IsTrue(_capture.HeldForSignIn);
            Assert.AreEqual(requests, _server.Authorizations.Length, "none is tried with the token refused");
            Assert.AreEqual(1, prompts, "so the sign-in is not asked for again");
            Assert.AreEqual(_capture.Gate.Waiting, _capture.QueueForTests.Count(client.Address, session), "each waits on the device");
            StringAssert.Contains("until the server takes your sign-in", _capture.Status);

            // Signed in: the next keyframes go up, and the kept ones between them.
            token = "the-next-session-token";
            yield return WalkUntil(() => _capture.Gate.Waiting == 0, 20f, "the keyframes kept for the sign-in on the server");
            Assert.IsFalse(_capture.HeldForSignIn);
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "the finalize");
            Assert.IsFalse(_capture.LastFinalizeFailed, _capture.Status);
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized);
            CollectionAssert.AreEqual(Enumerable.Range(0, _capture.Gate.NextIndex).ToArray(), Held(session), "every keyframe taken is on the server");
            Assert.AreEqual(0, _capture.WaitingKeyframes);
            Assert.AreEqual(1, prompts, "nothing more was refused");
        }

        [UnityTest]
        public IEnumerator KeyframesRefusedForWantOfASignIn_AskForItOnce_AndGoUpOnceSignedIn()
        {
            // Kept for the sign-in a server asks for (401), the keyframes were tried again every WaitingRetrySeconds while
            // the capture was idle, and each 401 opened the app's sign-in page again (review of 2026-12-02). Now the tries
            // wait until the token changes.
            ScanCapture.WaitingRetrySecondsForTests = 0.2f;
            string token = "a-session-token";
            _server.RequiredToken = token;
            int prompts = 0;
            ScanServerClient client = ClientFor(_server, () => token);
            client.Unauthorized += _ => prompts++;
            Assert.IsTrue(_capture.SetClient(client));
            yield return Recording();
            string session = _capture.SessionId;

            // The server no longer takes that token (its sign-ins were reset): the keyframes are kept, and the walk goes on.
            _server.RequiredToken = "the-next-session-token";
            yield return WalkUntil(() => _capture.Gate.Waiting >= 1, 20f, "a keyframe kept for want of a sign-in");
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "the stop");
            StringAssert.StartsWith("not finalized yet: ", _capture.Status);
            StringAssert.Contains("once the server takes your sign-in", _capture.Status);
            int waiting = _capture.WaitingKeyframes;
            Assert.Greater(waiting, 0);
            Assert.Greater(prompts, 0, "the refusal asked for the sign-in");

            // Ten idle tries' time with the same token: nothing is sent, so the sign-in page is not opened again.
            int promptsAtStop = prompts;
            int requestsAtStop = _server.Authorizations.Length;
            yield return new WaitForSecondsRealtime(2f);
            Assert.AreEqual(promptsAtStop, prompts, "the sign-in is not asked for again while nothing has changed");
            Assert.AreEqual(requestsAtStop, _server.Authorizations.Length, "no keyframe is tried with the token refused");
            Assert.AreEqual(waiting, _capture.WaitingKeyframes, "none is lost");

            // A sign-in: the next try sends them with the new token, then finalizes the scan.
            token = "the-next-session-token";
            yield return Until(() => !_capture.LastFinalizeFailed, 20f, "the finalize once signed in");
            int taken = _capture.Gate.NextIndex;
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized);
            CollectionAssert.AreEqual(Enumerable.Range(0, taken).ToArray(), Held(session), "every keyframe taken is on the server");
            Assert.AreEqual(0, _capture.WaitingKeyframes);
            Assert.AreEqual(promptsAtStop, prompts, "nothing more was refused");
            Assert.IsNull(ScanCapture.Pending.Find(session));
        }

        [UnityTest]
        public IEnumerator ASignIn_SendsTheKeyframesKeptForIt_AndAsksAgainForTheDeletesThatWaitedForIt()
        {
            // The Scan app calls RetryPendingNow once the person signs in. It sent only the finalizes earlier runs left:
            // keyframes kept for want of a sign-in waited for the next idle try, up to WaitingRetrySeconds later, and a
            // withdrawal's deletes refused for one waited for the next launch. Both go at once now, with the new token.
            string token = "a-session-token";
            _server.RequiredToken = token;
            int prompts = 0;
            ScanServerClient client = ClientFor(_server, () => token);
            client.Unauthorized += _ => prompts++;
            Assert.IsTrue(_capture.SetClient(client));
            // An earlier scan on this server, whose withdrawal's delete an earlier run left unconfirmed.
            string withdrawn = null;
            yield return client.CreateSession((r, id) => withdrawn = id);
            Assert.IsNotNull(withdrawn);
            yield return Recording();
            string session = _capture.SessionId;

            // The server no longer takes that token: the keyframes are kept for a sign-in, and the scan waits for them.
            _server.RequiredToken = "the-next-session-token";
            yield return WalkUntil(() => _capture.Gate.Waiting >= 1, 20f, "a keyframe kept for want of a sign-in");
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "the stop");
            StringAssert.Contains("once the server takes your sign-in", _capture.Status);
            Assert.Greater(_capture.WaitingKeyframes, 0);

            // Pointed at the server again, the capture asks for the earlier scan's delete: refused for want of a sign-in.
            ScanCapture.Withdrawals.Put(new PendingDelete
            {
                Owner = ScanQueueOwner.Public, Kind = WithdrawnKind.Session, Name = withdrawn, Server = client.Address, SessionId = withdrawn, SavedAtUtc = DateTime.UtcNow,
            });
            Assert.IsTrue(_capture.SetClient(client));
            yield return Until(() => PendingWithdrawalStore.WaitsForSignIn(ScanCapture.Withdrawals.All().FirstOrDefault()), 10f,
                               "the delete refused for want of a sign-in");

            // With the same token nothing more is asked: each refusal could open the sign-in page again.
            int requests = _server.Authorizations.Length;
            yield return new WaitForSecondsRealtime(1f);
            Assert.AreEqual(requests, _server.Authorizations.Length, "nothing is sent with the token refused");
            Assert.IsEmpty(_server.Deleted);

            // The person signs in. The idle tries are WaitingRetrySeconds apart: all goes long before the next.
            token = "the-next-session-token";
            int promptsAtSignIn = prompts;
            _capture.RetryPendingNow();
            yield return Until(() => !_capture.LastFinalizeFailed && ScanCapture.Withdrawals.All().Count == 0, 10f,
                               "the kept keyframes, the finalize and the delete, once signed in");
            int taken = _capture.Gate.NextIndex;
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized);
            CollectionAssert.AreEqual(Enumerable.Range(0, taken).ToArray(), Held(session), "every keyframe taken is on the server");
            CollectionAssert.AreEqual(new[] { withdrawn }, _server.Deleted, "the delete that waited for the sign-in is confirmed");
            Assert.AreEqual(0, _capture.WaitingKeyframes);
            Assert.IsNull(ScanCapture.Pending.Find(session));
            Assert.AreEqual(promptsAtSignIn, prompts, "nothing more was refused");
        }

        [UnityTest]
        public IEnumerator StartWhileAStoppedScansKeyframesLand_Waits_AndThatScanIsFinalizedFirst()
        {
            // Start while a stopped scan's kept keyframes went up began a new scan over them: its uploads overlapped theirs
            // on one client, and the stopped scan, its keyframes all gone, was left unfinalized until the next launch
            // (review of 2026-12-02). While they land on the server, Start now waits until they have gone and the scan is
            // finalized, and says how many are left.
            yield return Recording();
            string session = _capture.SessionId;
            string server = _capture.Client.Address;
            yield return LoseTheServer(2);
            yield return StopOffline();
            int sessions = _server.Sessions.Length;

            // The network is back and so is the app: the kept keyframes go up. The server takes the first, and holds the
            // next.
            HoldAfterTheNextKeptKeyframe();
            _server.Offline = false;
            _capture.PauseForTests(true);
            _capture.PauseForTests(false);
            yield return Until(() => _server.HeldKeyframes >= 1, 10f, "a kept keyframe landed, and the next on its way");
            int left = _capture.QueueForTests.Count(server, session);
            Assert.Greater(left, 0);
            _capture.StartScan();
            Assert.AreEqual(ScanCapture.Phase.Idle, _capture.CurrentPhase, "no new scan while they land");
            StringAssert.Contains("an earlier scan is still being sent to the server (" + left + (left == 1 ? " keyframe" : " keyframes") +
                                  " to go)", _capture.Status);

            _server.HoldKeyframes = false;
            yield return Until(() => !_capture.LastFinalizeFailed, 20f, "the stopped scan's finalize");
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized);
            Assert.AreEqual(0, _capture.WaitingKeyframes);
            Assert.IsNull(ScanCapture.Pending.Find(session));
            Assert.AreEqual(sessions, _server.Sessions.Length, "no session was opened meanwhile");

            _capture.StartScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the next scan, once that one has gone");
        }

        [UnityTest]
        public IEnumerator AnEarlierScansKeyframesLanding_HoldBackResaveAndStart()
        {
            // Sending a scan again with changes (ResaveScan) could start while an earlier scan's kept keyframes went up on
            // the same client (review of 2026-12-02). It waits for them now, and so does Start while they land.
            _capture.Finisher = new NoModelFinisher();
            yield return Recording();
            string earlier = _capture.SessionId;
            yield return LoseTheServer(2);
            yield return StopOffline();

            // A second scan once the server answers, finalized at its Stop. The first one's keyframes still wait on the
            // device: an idle capture tries them a while later.
            _server.Offline = false;
            _capture.StartScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the second session to open");
            string later = _capture.SessionId;
            yield return WalkUntil(() => _server.Keyframes.Any(k => k.SessionId == later), 20f, "a keyframe of the second scan");
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, "the second scan's finalize");
            CollectionAssert.AreEqual(new[] { later }, _server.Finalized);
            Assert.IsTrue(_capture.CanResave, "the second scan can be sent again with changes");
            Assert.Greater(_capture.WaitingKeyframes, 0, "the first one's still wait");

            // The app comes back: the first scan's keyframes go up. The server takes one of them, and holds the next.
            HoldAfterTheNextKeptKeyframe();
            _capture.PauseForTests(true);
            _capture.PauseForTests(false);
            yield return Until(() => _server.HeldKeyframes >= 1, 10f, "the first scan's keyframes landing, one on its way");
            Assert.IsFalse(_capture.CanResave, "no resave while they go up");
            _capture.StartScan();
            Assert.AreEqual(ScanCapture.Phase.Idle, _capture.CurrentPhase, "nor a new scan while they land");
            StringAssert.Contains("an earlier scan is still being sent to the server", _capture.Status);

            _server.HoldKeyframes = false;
            yield return Until(() => _server.Finalized.Contains(earlier) && _capture.CanResave, 20f, "the first scan's finalize");
            Assert.AreEqual(0, _capture.WaitingKeyframes);
        }

        [UnityTest]
        public IEnumerator IdleTries_BeginAnIntervalAfterTheLastEnded_AndStartGoesToAnotherServer_WhileTheFirstIsDown()
        {
            // A try against a server that does not answer (about a minute: three attempts of 20 s) outlasted the interval
            // between idle tries, which was timed from the try's start, so the next began at once; and Start, refused while
            // a try ran, was refused almost all the time, even once another server was set (review of 2026-12-02). The next
            // try now begins an interval after the last ended, and Start stops a try that lands nothing.
            const float interval = 0.2f;
            ScanCapture.WaitingRetrySecondsForTests = interval;
            List<Try> tries = RecordTries(_capture);
            yield return Recording();
            string session = _capture.SessionId;
            string first = _capture.Client.Address;
            yield return LoseTheServer(1);
            yield return StopOffline();
            int kept = _capture.QueueForTests.Count(first, session);
            Assert.Greater(kept, 0);

            // The server answers again but holds the kept keyframe: the try goes on past the interval.
            _server.HoldKeyframes = true;
            _server.Offline = false;
            yield return Until(() => _server.HeldKeyframes >= 1, 15f, "a kept keyframe held at the server");
            int held = tries.Count;
            Assert.IsTrue(tries[held - 1].Started && tries[held - 1].Server == first, "the held keyframe's try is under way");
            yield return new WaitForSecondsRealtime(3 * interval);
            Assert.AreEqual(held, tries.Count, "no other try begins while it runs");

            // The server goes: the held keyframe gets no answer, nor do its next attempts, and the try ends.
            _server.Offline = true;
            yield return Until(() => tries.Count >= held + 2, 20f, "the held try to end, and the next to begin");
            Try ended = tries[held], next = tries[held + 1];
            Assert.IsFalse(ended.Started, "the held try ended");
            Assert.IsTrue(next.Started, "then the next began");
            Assert.GreaterOrEqual(next.At - ended.At, interval - 0.01, "an interval after the last try ended, not at once");
            Assert.AreEqual(kept, _capture.QueueForTests.Count(first, session), "the kept keyframe still waits");

            // Another server in Settings, with the first still down: Start opens a session there while a try on the first
            // is under way.
            var second = new MockScanServer();
            _others.Add(second);
            Assert.IsTrue(_capture.SetClient(ClientFor(second)), "the server can change while the capture is idle");
            yield return Until(() => Trying(tries, first), 10f, "a try on the first server under way");
            _capture.StartScan();
            Assert.AreNotEqual(ScanCapture.Phase.Idle, _capture.CurrentPhase, "Start does not wait for a try on another server");
            StringAssert.DoesNotContain("an earlier scan is still being sent", _capture.Status);
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "a session on the second server");
            CollectionAssert.AreEqual(new[] { _capture.SessionId }, second.Sessions);
            yield return Until(() => !Trying(tries, first), 10f, "the try on the first server to stop");
            Assert.AreEqual(kept, _capture.QueueForTests.Count(first, session), "the first server's scan still waits on the device");
            Assert.IsNotNull(ScanCapture.Pending.Find(session), "and to be finalized there");
            Assert.IsEmpty(_server.Finalized);
        }

        [UnityTest]
        public IEnumerator StartWhileAKeptKeyframeGetsNoAnswer_StopsTheTry_AndBothScansAreFinalized()
        {
            // A try whose keyframe gets no answer lands nothing, so Start stops it rather than wait out its attempts. The
            // keyframe cut off stays kept, and goes up once the new scan has ended, before the earlier scan's finalize.
            ScanCapture.WaitingRetrySecondsForTests = 0.2f;
            yield return Recording();
            string earlier = _capture.SessionId;
            string server = _capture.Client.Address;
            yield return LoseTheServer(1);
            yield return StopOffline();
            int taken = _capture.Gate.NextIndex;
            int kept = _capture.QueueForTests.Count(server, earlier);

            // The server answers again, but the kept keyframe's answer does not come.
            _server.HoldKeyframes = true;
            _server.Offline = false;
            yield return Until(() => _server.HeldKeyframes >= 1, 15f, "a kept keyframe whose answer does not come");
            _capture.StartScan();
            Assert.AreNotEqual(ScanCapture.Phase.Idle, _capture.CurrentPhase, "Start does not wait for a try that lands nothing");
            StringAssert.DoesNotContain("an earlier scan is still being sent", _capture.Status);

            // The server lets the held keyframe go: it answers one request at a time, so the new session waited for it.
            _server.HoldKeyframes = false;
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the new scan");
            string later = _capture.SessionId;
            Assert.AreEqual(kept, _capture.QueueForTests.Count(server, earlier), "the keyframe cut off is still kept");
            yield return WalkUntil(() => _server.Keyframes.Any(k => k.SessionId == later), 20f, "a keyframe of the new scan");
            _capture.StopScan();
            // Its record goes once the finalize's answer is back, after the server has it.
            yield return Until(() => ScanCapture.Pending.Find(earlier) == null, 30f, "the earlier scan's finalize, after the new one's");
            CollectionAssert.AreEqual(new[] { later, earlier }, _server.Finalized);
            CollectionAssert.AreEqual(Enumerable.Range(0, taken).ToArray(), Held(earlier), "every keyframe of the earlier scan is on the server");
            string[] calls = _server.Authorizations.Select(a => a.Key).ToArray();
            int lastKept = Array.LastIndexOf(calls, "POST /sessions/" + earlier + "/keyframes");
            Assert.Greater(lastKept, Array.IndexOf(calls, "POST /sessions/" + later + "/finalize"), "sent again once the new scan ended");
            Assert.Greater(Array.IndexOf(calls, "POST /sessions/" + earlier + "/finalize"), lastKept, "and before its scan's finalize");
            Assert.AreEqual(0, _capture.WaitingKeyframes);
        }

        [UnityTest]
        public IEnumerator StartAsAStoppedScansLastKeptKeyframeLands_StillFinalizesThatScan()
        {
            // Start stops a try's uploads, not a finalize that is due. Pressed as the last kept keyframe lands, before the
            // finalize goes, the new scan starts and the stopped scan is finalized all the same, not at the next launch.
            yield return Recording();
            string earlier = _capture.SessionId;
            string server = _capture.Client.Address;
            yield return LoseTheServer(1);
            yield return StopOffline();
            bool pressed = false;
            ScanCapture.Phase phaseAtStart = ScanCapture.Phase.Idle;
            _capture.KeptKeyframeLandedForTests += () =>
            {
                if (pressed || _capture.QueueForTests.Count(server, earlier) > 0) return;
                pressed = true;
                _capture.StartScan();
                phaseAtStart = _capture.CurrentPhase;
            };

            _server.Offline = false;
            _capture.PauseForTests(true);
            _capture.PauseForTests(false);
            yield return Until(() => pressed, 15f, "the last kept keyframe to land");
            Assert.AreNotEqual(ScanCapture.Phase.Idle, phaseAtStart, "nothing was left to land, so Start did not wait");
            // Nothing is left for the next launch: the record goes once the finalize's answer is back.
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording && ScanCapture.Pending.Find(earlier) == null, 20f,
                               "the new scan, and the stopped scan's finalize");
            CollectionAssert.AreEqual(new[] { earlier }, _server.Finalized);
            string[] calls = _server.Authorizations.Select(a => a.Key).ToArray();
            Assert.Greater(Array.IndexOf(calls, "POST /sessions/" + earlier + "/finalize"),
                           Array.LastIndexOf(calls, "POST /sessions/" + earlier + "/keyframes"), "after its keyframes");
            Assert.AreEqual(0, _capture.QueueForTests.Count(server, earlier));
        }

        [UnityTest]
        public IEnumerator CancelUploads_AbortsEveryUploadOnItsWay_NotOnlyTheLastOneSent()
        {
            // The client kept only the last upload it sent, so a cancel (a withdrawal, Stop's drain running out) missed
            // another still on its way on the same client (review of 2026-12-02). The server holds the first here, and the
            // second waits behind it.
            ScanServerClient client = ClientFor(_server);
            string session = null;
            yield return client.CreateSession((r, id) => session = id);
            Assert.IsNotNull(session);
            _server.HoldKeyframes = true;
            var ended = new List<ApiResult>();
            byte[] jpeg = { 0xFF, 0xD8, 0xFF, 0xD9 };
            _capture.StartCoroutine(client.UploadKeyframe(session, 0, jpeg, "{\"index\":0}", ended.Add));
            yield return Until(() => _server.HeldKeyframes == 1, 10f, "the first upload at the server");
            _capture.StartCoroutine(client.UploadKeyframe(session, 1, jpeg, "{\"index\":1}", ended.Add));
            yield return Until(() => client.RequestsInFlight == 2, 5f, "both uploads on their way");

            client.CancelUploads();
            yield return Until(() => ended.Count == 2, 5f, "both uploads to end, while the server still holds the first");
            Assert.IsTrue(ended.All(r => !r.Ok && r.Status == 0), string.Join("; ", ended.Select(r => r.Describe())));
            yield return Until(() => client.RequestsInFlight == 0, 5f, "nothing left in flight");
            Assert.IsEmpty(_server.Keyframes, "neither landed");
        }

#if UNITY_EDITOR
        [UnityTest]
        public IEnumerator TheIPhonesThermalState_GoesWithEachKeyframe_OnAndroidsScale()
        {
            // The Editor's stand-in for the iOS plug-in, at "serious". A device reads its own, where its profile says it
            // reads one (CaptureProfile.ThermalState): the Android devices and the iPhone, not the Editor.
            DeviceStatus.ThermalStateForTests = 2;
            DeviceStatus.RefreshNowForTests();
            Assert.IsNull(DeviceStatus.ThermalStatus, "the Editor's profile reads none");

            // An iPhone's capture. Its AR camera gives the Editor no tracked pose to take frames at, so the frame reaches
            // the capture as its frame source hands one over.
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            _capture = NewCapture(ClientFor(_server), CaptureProfile.ForDeviceId("ios"));
            _capture.StartScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the session to open");
            var picture = new PinholeIntrinsics(500, 500, 320, 240, 640, 480);
            _capture.FrameForTests(new CapturedFrame(FrameEncoderTests.BlankJpeg(),
                                                     FrameIntrinsics.FromPinhole(picture, 640, 480, IntrinsicsSource.Runtime), picture,
                                                     new PoseF(0.2f, 1.4f, -0.5f, 0f, 0f, 0f, 1f), PoseSource.Camera, 1000.0, 1764324000000L));
            yield return Until(() => _server.Keyframes.Length >= 1, 10f, "the keyframe at the server");
            Assert.IsTrue(JsonText.TryParse(_server.Keyframes[0].Meta, out object parsed, out string error), error);
            var meta = (Dictionary<string, object>)parsed;
            Assert.IsTrue(meta.ContainsKey("thermal"), "the keyframe says how hot the device is");
            var thermal = (Dictionary<string, object>)meta["thermal"];
            Assert.AreEqual(3.0, thermal["status"], "serious is severe on Android's scale");
            Assert.IsFalse(thermal.ContainsKey("headroom"), "iOS gives no headroom");
        }
#endif
    }
}

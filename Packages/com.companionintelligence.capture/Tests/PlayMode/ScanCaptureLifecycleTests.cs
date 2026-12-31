// ScanCapture across the app's lifecycle, in the Editor against MockScanServer: the screen kept on while a scan runs, a
// pause that goes on with the same session or ends the walk, background time for a request in flight, the last
// keyframe's drain at Stop counted on the app's running time, a session the app could not finalize, finalized at the
// next launch (review 2026-12-02, U-01 and U-02) or at a sign-in (review of #44), and a withdrawal's deletes, asked for
// until the server confirms them (C-01). PauseForTests stands in for Unity's OnApplicationPause. The Editor keeps running
// while the app is "away", which a phone does not, so the tests check what is sent rather than what ran meanwhile. They
// are in the iPhone category, as the iPhone review's fixes: tools/gate.sh runs them.

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Companion.Core.Settings;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Companion.Capture.Tests.PlayMode
{
    [Category("iPhone")]
    public class ScanCaptureLifecycleTests
    {
        private MockScanServer _server;
        private Transform _camera;
        private ScanCapture _capture;
        private readonly List<GameObject> _roots = new List<GameObject>();
        private readonly List<int> _sleepTimeouts = new List<int>();

        [SetUp]
        public void SetUp()
        {
            // The sessions not yet finalized are kept in the settings store: memory here, never the Editor's PlayerPrefs.
            ConfigOverrides.Store = new MemorySettingsStore();
            _sleepTimeouts.Clear();
            ScanCapture.SleepTimeoutForTests = timeout => _sleepTimeouts.Add(timeout);
            _server = new MockScanServer();
            _camera = new GameObject("Test camera").transform;
            _capture = NewCapture(ClientFor(_server));
        }

        [TearDown]
        public void TearDown()
        {
            // At once, so no coroutine of theirs writes to the settings store after it is reset.
            foreach (GameObject root in _roots)
            {
                if (root != null) UnityEngine.Object.DestroyImmediate(root);
            }
            _roots.Clear();
            UnityEngine.Object.Destroy(_camera.gameObject);
            _server.Dispose();
            ScanCapture.SleepTimeoutForTests = null;
            BackgroundTask.End();
            ConfigOverrides.ResetToDefaults();
        }

        /// A capture as the app sets one up when it starts: Configure finalizes what an earlier run left.
        private ScanCapture NewCapture(ScanServerClient client)
        {
            var root = new GameObject("Scan test");
            _roots.Add(root);
            var capture = root.AddComponent<ScanCapture>();
            capture.placeholderFrames = true;
            capture.minIntervalSeconds = 0.1f;
            capture.minMoveMetres = 0.05f;
            capture.Configure(CaptureProfile.ForDeviceId("editor"), client, _camera, null);
            return capture;
        }

        private static ScanServerClient ClientFor(MockScanServer server, string token = "") => ClientFor(server, () => token);

        /// A client that reads its token at each request, as the Scan app's does: a sign-in reaches its next request.
        private static ScanServerClient ClientFor(MockScanServer server, Func<string> token)
        {
            ServiceEndpoints endpoints = ServiceEndpoints.CreateEmpty();
            endpoints.SetAssetValue(CompanionService.ScanServer, server.BaseUrl);
            endpoints.devCleartextHosts.Add("127.0.0.1");
            return new ScanServerClient(endpoints.Resolve(CompanionService.ScanServer), token, () => ScanQueueOwner.Public);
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

        private IEnumerator Recording()
        {
            _capture.StartScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the session to open");
        }

        private IEnumerator Idle(string what)
        {
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 20f, what);
        }

        /// Moves the camera 10 cm along +Z (Unity) every frame until the server holds `keyframes` keyframes.
        private IEnumerator Walk(int keyframes)
        {
            yield return WalkUntil(() => _server.Keyframes.Length >= keyframes, keyframes + " keyframes");
        }

        /// Moves the camera 10 cm along +Z (Unity) every frame until `condition` holds.
        private IEnumerator WalkUntil(Func<bool> condition, string what)
        {
            float deadline = Time.realtimeSinceStartup + 20f;
            while (!condition())
            {
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("timed out waiting for " + what + "; status: " + _capture.Status);
                _camera.position += new Vector3(0f, 0f, 0.1f);
                yield return null;
            }
        }

        /// Moves the camera for `seconds`, whatever is taken.
        private IEnumerator Move(float seconds)
        {
            float until = Time.realtimeSinceStartup + seconds;
            while (Time.realtimeSinceStartup < until)
            {
                _camera.position += new Vector3(0f, 0f, 0.1f);
                yield return null;
            }
        }

        /// Uploads a tiny GLB with a sidecar, then holds its answer until the test lets it go: the scan is being saved.
        private sealed class HeldFinisher : IScanFinisher
        {
            public bool Uploaded;
            public bool Release;
            public string Stored;

            public IEnumerator Finish(string sessionId, ScanServerClient client, Action<ScanFinish> done)
            {
                ApiResult result = default;
                yield return client.UploadScan(new byte[] { 0x67, 0x6C, 0x54, 0x46, 2, 0, 0, 0, 12, 0, 0, 0 }, "quest-scan-held.glb",
                                               "{\"sessionId\":\"" + sessionId + "\"}",
                                               (r, f) =>
                                               {
                                                   result = r;
                                                   Stored = f;
                                               });
                Uploaded = true;
                while (!Release) yield return null;
                done(new ScanFinish { GlbFilename = result.Ok ? Stored : null, DetectionCount = 2, PoseCount = 7 });
            }
        }

        /// Notes when the scan's model would be made, and how many keyframes the server held then; uploads nothing.
        private sealed class CountingFinisher : IScanFinisher
        {
            private readonly MockScanServer _server;
            public bool Started;
            public int KeyframesWhenStarted = -1;

            public CountingFinisher(MockScanServer server)
            {
                _server = server;
            }

            public IEnumerator Finish(string sessionId, ScanServerClient client, Action<ScanFinish> done)
            {
                Started = true;
                KeyframesWhenStarted = _server.Keyframes.Length;
                done(new ScanFinish());
                yield break;
            }
        }

        [UnityTest]
        public IEnumerator TheScreen_StaysOn_FromStartUntilIdle()
        {
            yield return null;
            Assert.IsFalse(_capture.KeepsScreenAwake);
            CollectionAssert.IsEmpty(_sleepTimeouts, "an idle capture leaves the screen to the system's Auto-Lock");

            _capture.StartScan();
            yield return null;
            Assert.IsTrue(_capture.KeepsScreenAwake, "on from Start, while the session opens");
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the session to open");
            yield return Walk(2);
            Assert.IsTrue(_capture.KeepsScreenAwake, "and while the walk records: a locked phone pauses the app");
            CollectionAssert.AreEqual(new[] { SleepTimeout.NeverSleep }, _sleepTimeouts);

            _capture.StopScan();
            yield return Idle("the session to finalize");
            yield return null;
            Assert.IsFalse(_capture.KeepsScreenAwake);
            CollectionAssert.AreEqual(new[] { SleepTimeout.NeverSleep, SleepTimeout.SystemSetting }, _sleepTimeouts,
                                      "the system's setting is back once the capture is idle");
        }

        [UnityTest]
        public IEnumerator AShortPause_GoesOnWithTheSameSession()
        {
            // Control Center for a moment, a notification, a call declined.
            yield return Recording();
            string session = _capture.SessionId;
            yield return Walk(1);

            _capture.PauseForTests(true);
            Assert.IsFalse(_capture.KeepsScreenAwake, "away, the screen may sleep");
            Assert.AreEqual(SleepTimeout.SystemSetting, _sleepTimeouts.Last());
            // A frame taken before the pause may still land; none is taken after it.
            yield return Until(() => !_capture.KeyframeInFlightForTests, 10f, "the keyframe in flight to land");
            int before = _server.Keyframes.Length;
            yield return Move(1.2f);
            Assert.AreEqual(before, _server.Keyframes.Length, "no keyframes while the app is away");
            Assert.AreEqual(ScanCapture.Phase.Recording, _capture.CurrentPhase);

            _capture.PauseForTests(false);
            StringAssert.StartsWith("back after", _capture.Status);
            yield return Walk(before + 2);
            Assert.AreEqual(ScanCapture.Phase.Recording, _capture.CurrentPhase, "the walk goes on");
            Assert.AreEqual(session, _capture.SessionId, "in the same session");
            CollectionAssert.AreEqual(new[] { session }, _server.Sessions);
            Assert.IsTrue(_server.Keyframes.All(k => k.SessionId == session));
            Assert.IsEmpty(_server.Finalized, "nothing is finalized");
            Assert.IsTrue(_capture.KeepsScreenAwake, "and the screen is kept on again");
        }

        [UnityTest]
        public IEnumerator ALongPause_EndsTheWalk_AndTheScanIsSaved()
        {
            _capture.pauseGraceSeconds = 1f;

            // Idle, a pause of any length changes nothing.
            _capture.PauseForTests(true);
            yield return new WaitForSecondsRealtime(1.2f);
            _capture.PauseForTests(false);
            Assert.AreEqual(ScanCapture.Phase.Idle, _capture.CurrentPhase);
            Assert.IsEmpty(_server.Sessions);

            yield return Recording();
            string session = _capture.SessionId;
            yield return Walk(1);
            _capture.PauseForTests(true);
            yield return new WaitForSecondsRealtime(1.5f);
            Assert.AreEqual(ScanCapture.Phase.Recording, _capture.CurrentPhase, "it ends when the app is back: on a phone nothing runs while away");
            _capture.PauseForTests(false);
            StringAssert.Contains("longer than a scan waits (1 s)", _capture.Status);
            yield return Idle("the walk to be finalized");
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized, "saved with the frames it sent");
            Assert.IsFalse(_capture.LastFinalizeFailed);
            Assert.IsEmpty(ScanCapture.Pending.All(), "nothing is left for the next launch");
        }

        [UnityTest]
        public IEnumerator APauseForThePermissionDialog_LeavesTheStartGoing()
        {
            // Android pauses the app while its permission dialog is up, and iOS while its camera alert is: before the walk
            // records. The grant still opens the session, and a walk that began meanwhile does not end for the time the
            // dialog took. The Editor runs on while "away", so here the session opens before the app is back. (A phone's
            // profile tracks only in an AR session, so this walk takes no keyframes in the Editor.)
            _capture.pauseGraceSeconds = 0.2f;
            _capture.Configure(CaptureProfile.ForDeviceId("android"), ClientFor(_server), _camera, null);
            _capture.StartScan();
            Assert.AreNotEqual(ScanCapture.Phase.Recording, _capture.CurrentPhase);
            _capture.PauseForTests(true);
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the session to open");
            string session = _capture.SessionId;
            yield return new WaitForSecondsRealtime(0.5f);
            _capture.PauseForTests(false);
            yield return new WaitForSecondsRealtime(0.3f);
            Assert.AreEqual(ScanCapture.Phase.Recording, _capture.CurrentPhase, "the walk goes on");
            Assert.AreEqual(session, _capture.SessionId);
            CollectionAssert.AreEqual(new[] { session }, _server.Sessions);
            Assert.IsEmpty(_server.Finalized);
            Assert.IsTrue(_capture.KeepsScreenAwake, "and the screen is kept on");
        }

        [UnityTest]
        public IEnumerator ARequestInFlight_GetsBackgroundTime_WhileTheAppIsAway()
        {
            _capture.PauseForTests(true);
            Assert.IsFalse(BackgroundTask.IsHeld, "an idle capture asks for none");
            _capture.PauseForTests(false);

            var finisher = new HeldFinisher();
            _capture.Finisher = finisher;
            yield return Recording();
            string session = _capture.SessionId;
            yield return Walk(1);
            _capture.StopScan();
            yield return Until(() => finisher.Uploaded, 20f, "the scan's upload");
            Assert.AreEqual(PendingStage.Finishing, ScanCapture.Pending.Find(session).Stage, "what is left if the app is cut off now");

            _capture.PauseForTests(true); // the Home gesture while the scan is being saved
            Assert.IsTrue(BackgroundTask.IsHeld, "the scan's requests get background time");
            _capture.PauseForTests(false);
            Assert.IsFalse(BackgroundTask.IsHeld, "given back when the app is back");

            finisher.Release = true;
            yield return Idle("the session to finalize");
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized);
            StringAssert.Contains(finisher.Stored, _server.FinalizeBodies[0]);
            Assert.IsNull(ScanCapture.Pending.Find(session), "finalized: nothing left for the next launch");
        }

        [UnityTest]
        public IEnumerator ARequestOnTheCapturesClient_GetsBackgroundTime_WhicheverCodeSentIt()
        {
            // The Scan app sends through the capture's client too (a scan saved again with changes, its tags). The
            // client counts what it has in flight, so those requests get background time while the capture itself is
            // idle.
            ScanServerClient client = _capture.Client;
            string session = null;
            yield return client.CreateSession((r, id) => session = id);
            Assert.IsNotNull(session);
            yield return Until(() => client.RequestsInFlight == 0, 5f, "the answered request to end");

            _server.HoldKeyframes = true;
            bool answered = false;
            _capture.StartCoroutine(client.UploadKeyframe(session, 0, new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }, "{\"index\":0}",
                                                          _ => answered = true));
            yield return Until(() => _server.HeldKeyframes == 1, 10f, "the keyframe to reach the server");
            Assert.AreEqual(ScanCapture.Phase.Idle, _capture.CurrentPhase);
            Assert.AreEqual(1, client.RequestsInFlight);
            _capture.PauseForTests(true);
            Assert.IsTrue(BackgroundTask.IsHeld, "a request the capture did not send gets background time too");
            _capture.PauseForTests(false);
            Assert.IsFalse(BackgroundTask.IsHeld);

            _server.HoldKeyframes = false;
            yield return Until(() => answered && client.RequestsInFlight == 0, 10f, "the answer");
            _capture.PauseForTests(true);
            Assert.IsFalse(BackgroundTask.IsHeld, "with nothing in flight, none is asked for");
            _capture.PauseForTests(false);
        }

        [UnityTest]
        public IEnumerator TheLastKeyframesDrain_DoesNotRunOut_WhileTheAppIsAway()
        {
            // Stop gives the keyframe in flight UploadPolicy.DrainSeconds to land, on the app's running time: a phone
            // suspended right after Stop has the rest of it when the app is back. On the player's own clock the drain
            // would run out while away, and the keyframe would be cancelled and the scan saved without it.
            var finisher = new CountingFinisher(_server);
            _capture.Finisher = finisher;
            _server.HoldKeyframes = true;
            yield return Recording();
            string session = _capture.SessionId;
            yield return WalkUntil(() => _server.HeldKeyframes == 1, "a keyframe whose answer has not come back");
            _capture.StopScan();
            _capture.PauseForTests(true); // the Home gesture right after Stop
            yield return new WaitForSecondsRealtime(UploadPolicy.DrainSeconds + 1f);
            Assert.IsTrue(_capture.KeyframeInFlightForTests, "the keyframe is not cancelled while the app is away");
            Assert.IsFalse(finisher.Started, "and the scan's model waits for it");

            _capture.PauseForTests(false);
            _server.HoldKeyframes = false;
            yield return Idle("the session to finalize");
            Assert.AreEqual(1, finisher.KeyframesWhenStarted, "the keyframe landed before the scan's model was made");
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized);
            StringAssert.Contains("1 keyframes sent", _capture.Status);
        }

        [UnityTest]
        public IEnumerator AScanCutOffByTheSystem_IsFinalizedAtTheNextLaunch()
        {
            yield return Recording();
            string session = _capture.SessionId;
            yield return Walk(2);
            Assert.AreEqual(PendingStage.Recording, ScanCapture.Pending.Find(session).Stage, "kept while it records");

            // iOS ends the app in the background: nothing more runs, and nothing is finalized.
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            yield return null;
            Assert.IsEmpty(_server.Finalized);

            ScanCapture next = NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Pending.All().Count == 0, 10f, "the finalize at the next launch");
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized);
            CollectionAssert.AreEqual(new[] { "{}" }, _server.FinalizeBodies, "cut off before its model: the finalize names none");
            StringAssert.Contains("finalized now: session " + session, next.Status);
            Assert.AreEqual(ScanCapture.Phase.Idle, next.CurrentPhase);
            Assert.IsFalse(next.LastFinalizeFailed, "an earlier run's scan is not this run's last");
        }

        [UnityTest]
        public IEnumerator AFinalizeAnsweredByA404ThatIsNotTheServers_IsSentAgain()
        {
            // Something else at the address answers 404: only the server's own "Session not found" says it is gone.
            _server.FailNextFinalizes(1, 404);
            yield return Recording();
            string session = _capture.SessionId;
            yield return Walk(1);
            _capture.StopScan();
            yield return Idle("the finalize to fail");
            StringAssert.EndsWith("; the app tries again when it next starts", _capture.Status);
            Assert.IsNotNull(ScanCapture.Pending.Find(session));

            // The next launch meets the same.
            string finalize = "POST /sessions/" + session + "/finalize";
            _server.FailNextFinalizes(1, 404);
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            ScanCapture next = NewCapture(ClientFor(_server));
            yield return Until(() => _server.Authorizations.Count(a => a.Key == finalize) == 2 && !next.IsSendingKept, 10f,
                               "the finalize at the next launch");
            Assert.IsNotNull(ScanCapture.Pending.Find(session), "still to be finalized");

            // The one after that meets the server.
            UnityEngine.Object.DestroyImmediate(next.gameObject);
            NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Pending.Find(session) == null, 10f, "the finalize at the launch after");
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized);
        }

        [UnityTest]
        public IEnumerator AFinalizeSomethingElseAnswers_IsSentAgain_WithoutUsingUpATry()
        {
            // A sign-in page's 200 counted as finalized, and the server never was asked again.
            yield return Recording();
            string session = _capture.SessionId;
            yield return Walk(1);
            string finalize = "POST /sessions/" + session + "/finalize";
            _server.AnswerAs(MockScanServer.SignInPage, call => call == finalize);
            _capture.StopScan();
            yield return Idle("the finalize to be answered");
            Assert.IsTrue(_capture.LastFinalizeFailed);
            StringAssert.Contains("is this the Scan server's address?", _capture.Status);
            StringAssert.EndsWith("; the app tries again when it next starts", _capture.Status);
            Assert.IsNotNull(ScanCapture.Pending.Find(session), "the session is still to be finalized");

            // Each launch meets another such answer.
            ScanCapture next = _capture;
            foreach (MockScanServer.Stranger stranger in MockScanServer.Strangers.Append(MockScanServer.WebFront))
            {
                _server.AnswerAs(stranger, call => call == finalize);
                int before = _server.Authorizations.Count(a => a.Key == finalize);
                UnityEngine.Object.DestroyImmediate(next.gameObject);
                next = NewCapture(ClientFor(_server));
                yield return Until(() => _server.Authorizations.Count(a => a.Key == finalize) == before + 1 && !next.IsSendingKept, 10f,
                                   "the finalize at a launch");
                PendingFinalize pending = ScanCapture.Pending.Find(session);
                Assert.IsNotNull(pending, "still to be finalized, answered " + stranger);
                Assert.AreEqual(0, pending.Attempts, "and no try is used up, answered " + stranger);
            }

            // The one after that meets the server.
            _server.AnswerAs(null);
            UnityEngine.Object.DestroyImmediate(next.gameObject);
            NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Pending.Find(session) == null, 10f, "the finalize at the launch after");
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized);
        }

        [UnityTest]
        public IEnumerator AFinalizeThatFails_IsSentAgainAtTheNextLaunch_NamingItsModel()
        {
            var finisher = new HeldFinisher();
            _capture.Finisher = finisher;
            yield return Recording();
            string session = _capture.SessionId;
            yield return Walk(1);
            _capture.StopScan();
            yield return Until(() => finisher.Uploaded, 20f, "the scan's upload");

            // The finalize is refused for a sign-in, as a server whose sign-in has lapsed answers.
            _server.RequiredToken = "token-1";
            finisher.Release = true;
            yield return Idle("the finalize to fail");
            Assert.IsTrue(_capture.LastFinalizeFailed);
            StringAssert.Contains("the app tries again when it next starts", _capture.Status);
            Assert.IsEmpty(_server.Finalized);
            PendingFinalize pending = ScanCapture.Pending.Find(session);
            Assert.AreEqual(PendingStage.Finalizing, pending.Stage);
            Assert.AreEqual(finisher.Stored, pending.GlbFilename);
            Assert.AreEqual(0, pending.Attempts, "waiting for a sign-in uses none of its tries");

            // The next launch, signed in: the same finalize goes again, naming the model.
            ScanCapture next = NewCapture(ClientFor(_server, "token-1"));
            yield return Until(() => ScanCapture.Pending.All().Count == 0, 10f, "the finalize at the next launch");
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized);
            Assert.IsTrue(JsonText.TryParse(_server.FinalizeBodies.Single(), out object body, out string error), error);
            var finalize = (Dictionary<string, object>)body;
            Assert.AreEqual(finisher.Stored, finalize["glbFilename"]);
            Assert.AreEqual(2.0, finalize["detectionCount"]);
            Assert.AreEqual(7.0, finalize["poseCount"]);
            StringAssert.Contains("finalized now: session " + session, next.Status);
        }

        [UnityTest]
        public IEnumerator AFinalizeThatLandsLater_LeavesNothingForTheNextLaunch_WhicheverCodeSentIt()
        {
            // Stop's finalize failed, so the record names the model Stop uploaded. The session finalized later naming
            // another copy of its scan (the Scan app saving changes) supersedes it: the next launch must not send the
            // old finalize over it, naming a copy that may be deleted by then. A later finalize that fails changes
            // nothing.
            var finisher = new HeldFinisher();
            _capture.Finisher = finisher;
            yield return Recording();
            string session = _capture.SessionId;
            yield return Walk(1);
            _capture.StopScan();
            yield return Until(() => finisher.Uploaded, 20f, "the scan's upload");
            _server.RequiredToken = "token-1";
            finisher.Release = true;
            yield return Idle("the finalize to fail");
            Assert.AreEqual(finisher.Stored, ScanCapture.Pending.Find(session).GlbFilename);

            const string newCopy = "1764324999_quest-scan-changed.glb";
            ApiResult refused = default;
            yield return _capture.Client.FinalizeSession(session, ScanServer.FinalizeJson(newCopy, 2, 7), r => refused = r);
            Assert.AreEqual(401, refused.Status);
            Assert.AreEqual(finisher.Stored, ScanCapture.Pending.Find(session).GlbFilename, "a finalize that fails keeps the record");

            ApiResult landed = default;
            yield return ClientFor(_server, "token-1").FinalizeSession(session, ScanServer.FinalizeJson(newCopy, 2, 7), r => landed = r);
            Assert.IsTrue(landed.Ok, landed.Describe());
            Assert.IsNull(ScanCapture.Pending.Find(session), "one that lands, from any client of that server, forgets it");

            NewCapture(ClientFor(_server, "token-1"));
            yield return new WaitForSecondsRealtime(0.3f);
            Assert.AreEqual(1, _server.FinalizeBodies.Length, "the next launch sends no finalize");
            StringAssert.Contains(newCopy, _server.FinalizeBodies[0]);
        }

        [UnityTest]
        public IEnumerator ASessionTheServerNoLongerHas_IsForgotten([Values] bool changes)
        {
            ScanCapture.Pending.Put(new PendingFinalize
            {
                Owner = ScanQueueOwner.Public, SessionId = "sess-gone", Server = ClientFor(_server).Address, SavedAtUtc = DateTime.UtcNow,
                Named = changes ? "first.glb" : null, GlbFilename = changes ? "changed.glb" : null,
            });
            ScanCapture next = NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Pending.All().Count == 0, 10f, "the record to go");
            Assert.IsTrue(_server.Authorizations.Any(a => a.Key == "POST /sessions/sess-gone/finalize"), "the finalize was sent");
            Assert.IsEmpty(_server.Finalized, "and answered 404: nothing to finalize");
            Assert.AreEqual((changes ? "the changes to a scan from last time (session sess-gone) were uploaded, but "
                                     : "a scan from last time (session sess-gone) could not be finalized: ") + "the session is no longer on the server", next.Status);
        }

        [UnityTest]
        public IEnumerator ASessionOnAnotherServer_WaitsForThatServer()
        {
            var other = new MockScanServer();
            try
            {
                ScanCapture.Pending.Put(new PendingFinalize { Owner = ScanQueueOwner.Public, SessionId = "sess-elsewhere", Server = ClientFor(other).Address, SavedAtUtc = DateTime.UtcNow });
                ScanCapture next = NewCapture(ClientFor(_server));
                yield return new WaitForSecondsRealtime(0.5f);
                Assert.IsNotNull(ScanCapture.Pending.Find("sess-elsewhere"), "kept while the settings name another server");
                Assert.IsFalse(_server.Authorizations.Any(a => a.Key.Contains("sess-elsewhere")), "never sent to another server");
                Assert.IsEmpty(other.Authorizations, "nor to its own, which the settings do not name");

                Assert.IsTrue(next.SetClient(ClientFor(other)), "the settings name its server again");
                yield return Until(() => ScanCapture.Pending.Find("sess-elsewhere") == null, 10f, "the finalize on its own server");
                Assert.IsTrue(other.Authorizations.Any(a => a.Key == "POST /sessions/sess-elsewhere/finalize"));
            }
            finally
            {
                other.Dispose();
            }
        }

        [UnityTest]
        public IEnumerator ARetryDuringARun_LeavesThatRunsOwnScanAndItsFailedFinalize()
        {
            // This run's scan whose finalize failed waits for the next launch, as its status says. A retry SetClient starts
            // meanwhile finalizes only an earlier run's scan, and this run's failure stays on the status line.
            yield return Recording();
            string own = _capture.SessionId;
            yield return Walk(1);
            _server.RequiredToken = "token-1";
            _capture.StopScan();
            yield return Idle("the finalize to fail");
            Assert.IsTrue(_capture.LastFinalizeFailed);
            string failed = _capture.Status;

            string earlier = null;
            yield return ClientFor(_server, "token-1").CreateSession((r, id) => earlier = id);
            Assert.IsNotNull(earlier, "a session an earlier run left");
            ScanCapture.Pending.Put(new PendingFinalize { Owner = ScanQueueOwner.Public, SessionId = earlier, Server = ClientFor(_server).Address, SavedAtUtc = DateTime.UtcNow });
            Assert.IsTrue(_capture.SetClient(ClientFor(_server, "token-1")), "the settings point the capture at the server again, now with a token");
            yield return Until(() => ScanCapture.Pending.Find(earlier) == null, 10f, "the earlier scan's finalize");
            CollectionAssert.AreEqual(new[] { earlier }, _server.Finalized);
            Assert.IsNotNull(ScanCapture.Pending.Find(own), "this run's own scan waits for the next launch");
            Assert.AreEqual(failed, _capture.Status, "and its failed finalize stays on the status line");
        }

        [UnityTest]
        public IEnumerator RetryPendingNow_AfterASignIn_FinalizesWhatTheLaunchCouldNot()
        {
            // The kept sign-in has lapsed, so the launch's retry is refused (401) and the record waits, using none of its
            // tries. Once the person signs in the Scan app calls RetryPendingNow, as this test does, and the finalize goes
            // with the new token; before, it waited for the next launch (review of #44, 2026-12-02). The Scan app's own
            // part, which sign-in asks for a retry, is ScanSignInRetryTests' and ScanAccountPageTests'.
            _server.RequiredToken = "token-1";
            string earlier = null;
            yield return ClientFor(_server, "token-1").CreateSession((r, id) => earlier = id);
            Assert.IsNotNull(earlier, "a session an earlier run left");
            ScanCapture.Pending.Put(new PendingFinalize { Owner = ScanQueueOwner.Public, SessionId = earlier, Server = ClientFor(_server).Address, SavedAtUtc = DateTime.UtcNow });

            string token = "";
            ScanCapture next = NewCapture(ClientFor(_server, () => token));
            yield return Until(() => next.Status.Contains("(session " + earlier + ") could not be finalized"), 10f, "the launch's retry to be refused");
            StringAssert.Contains("the app tries again at its next launch or sign-in", next.Status);
            Assert.IsEmpty(_server.Finalized);
            Assert.AreEqual(0, ScanCapture.Pending.Find(earlier).Attempts, "waiting for a sign-in uses none of its tries");

            token = "token-1"; // signed in
            next.RetryPendingNow();
            yield return Until(() => ScanCapture.Pending.Find(earlier) == null, 10f, "the finalize after the sign-in");
            CollectionAssert.AreEqual(new[] { earlier }, _server.Finalized);
            StringAssert.Contains("finalized now: session " + earlier, next.Status);
        }

        [UnityTest]
        public IEnumerator ARetryAskedForWhileOneRuns_RunsOnceMore_WhenThatOneEnds()
        {
            // The person signs in while the launch's retry is out: its finalize went without the token and is refused. The
            // retry asked for meanwhile runs when that one ends, with the token; it was dropped before.
            _server.RequiredToken = "token-1";
            string earlier = null;
            yield return ClientFor(_server, "token-1").CreateSession((r, id) => earlier = id);
            Assert.IsNotNull(earlier, "a session an earlier run left");
            ScanCapture.Pending.Put(new PendingFinalize { Owner = ScanQueueOwner.Public, SessionId = earlier, Server = ClientFor(_server).Address, SavedAtUtc = DateTime.UtcNow });

            // The first request goes before the sign-in; every later one carries its token.
            int requests = 0;
            ScanCapture next = NewCapture(ClientFor(_server, () => requests++ == 0 ? "" : "token-1"));
            next.RetryPendingNow(); // Configure's retry is still out: its request cannot be answered within this frame
            yield return Until(() => ScanCapture.Pending.Find(earlier) == null, 10f, "the finalize after the sign-in");
            string route = "POST /sessions/" + earlier + "/finalize";
            CollectionAssert.AreEqual(new[] { null, "Bearer token-1" }, _server.Authorizations.Where(a => a.Key == route).Select(a => a.Value).ToArray());
            CollectionAssert.AreEqual(new[] { earlier }, _server.Finalized);
        }

        [UnityTest]
        public IEnumerator AWithdrawnScan_IsNotFinalizedAtTheNextLaunch()
        {
            yield return Recording();
            string session = _capture.SessionId;
            Assert.IsNotNull(ScanCapture.Pending.Find(session));
            _capture.WithdrawConsent();
            Assert.IsNull(ScanCapture.Pending.Find(session), "withdrawn: never finalized");
            yield return Idle("the withdrawal");
            CollectionAssert.AreEqual(new[] { session }, _server.Deleted);

            NewCapture(ClientFor(_server));
            yield return new WaitForSecondsRealtime(0.3f);
            Assert.IsEmpty(_server.Finalized);
        }

        [UnityTest]
        public IEnumerator AResaveAfterAFinalizeRefusedForASignIn_LeavesNoFinalizeForTheNextLaunch()
        {
            // Stop's finalize is refused for a sign-in, so the record names the model Stop uploaded. Signed in, the changes
            // are sent again: that finalize names the new copy, and the old one is deleted. The next launch must not send
            // the old finalize over it, naming a copy that is gone.
            var finisher = new HeldFinisher();
            _capture.Finisher = finisher;
            yield return Recording();
            string session = _capture.SessionId;
            yield return Walk(1);
            _capture.StopScan();
            yield return Until(() => finisher.Uploaded, 20f, "the scan's upload");
            _server.RequiredToken = "token-1";
            finisher.Release = true;
            yield return Idle("the finalize to fail");
            string old = finisher.Stored;
            Assert.IsTrue(_capture.LastFinalizeFailed);
            Assert.AreEqual(old, ScanCapture.Pending.Find(session).GlbFilename);

            _server.RequiredToken = null; // signed in
            Assert.IsTrue(_capture.CanResave);
            _capture.ResaveScan();
            yield return Until(() => !_capture.IsResaving, 20f, "the scan to be sent again");
            string fresh = finisher.Stored;
            Assert.AreNotEqual(old, fresh, "a new copy");
            StringAssert.Contains("saved in the scan", _capture.Status);
            Assert.IsFalse(_capture.LastFinalizeFailed);
            Assert.IsEmpty(ScanCapture.Pending.All(), "the finalize that landed forgot the record Stop's left");
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized);
            StringAssert.Contains(fresh, _server.FinalizeBodies.Single());
            CollectionAssert.AreEqual(new[] { old }, _server.DeletedScans, "the copy Stop uploaded is deleted");

            NewCapture(ClientFor(_server));
            yield return new WaitForSecondsRealtime(0.3f);
            Assert.AreEqual(1, _server.FinalizeBodies.Length, "the next launch sends no finalize");
            Assert.IsFalse(_server.FinalizeBodies.Any(b => b.Contains(old)), "none naming the deleted copy");
        }

        // A withdrawal's deletes are kept until the server confirms them (200 or 404), and asked again until it does: in
        // this run, and at the next launch (review 2026-12-02, C-01). The app asked once, with 10 s, and forgot the scan
        // whatever the answer, so a withdrawal right after Stop could leave the model on the server.

        [UnityTest]
        public IEnumerator AWithdrawalRightAfterStop_IsConfirmedOnlyOnceTheUploadsJobsHaveEnded()
        {
            // UT-11's second case: Withdraw right after Stop, while the jobs the upload started (optimize, floor plan,
            // place) still work on the scan. The server answers 202 and deletes it all once they have ended.
            var finisher = new HeldFinisher();
            _capture.Finisher = finisher;
            yield return Recording();
            string session = _capture.SessionId;
            yield return Walk(1);
            _server.HoldJobs = true;
            _capture.StopScan();
            yield return Until(() => finisher.Uploaded, 20f, "the scan's upload");

            _capture.WithdrawConsent();
            yield return Idle("the withdrawal");
            CollectionAssert.AreEquivalent(new[] { finisher.Stored, session }, _server.DeletesWaiting,
                                           "the session's delete takes the scan made from it too, which the app cannot name yet");
            finisher.Release = true; // the scan's name comes back after the withdrawal, and it is asked for by name too
            yield return Until(() => ScanCapture.Withdrawals.All().Count == 2 && ScanCapture.Withdrawals.All().All(d => d.LastStatus == 202), 10f,
                               "both deletes to be answered 202");
            CollectionAssert.AreEquivalent(new[] { finisher.Stored, session }, _server.DeletesWaiting);
            Assert.IsEmpty(_server.DeletedScans, "nothing is deleted while the jobs run");
            Assert.IsEmpty(_server.Deleted);
            Assert.AreEqual(2, ScanCapture.Withdrawals.All().Count, "202 confirms nothing: both are kept");
            StringAssert.DoesNotContain("deleted", _capture.Status, "nothing says the scan is deleted yet");
            StringAssert.Contains("a scan's model and a session's frames (the server deletes them once the jobs using them have ended)",
                                  _capture.WithdrawalStatus);
            StringAssert.DoesNotContain("deleted", _capture.WithdrawalStatus);

            yield return new WaitForSecondsRealtime(1.6f);
            Assert.Greater(_server.Authorizations.Count(a => a.Key == "DELETE /sessions/" + session), 1, "asked again while the jobs run");
            Assert.AreEqual(2, ScanCapture.Withdrawals.All().Count);

            _server.HoldJobs = false; // the jobs have ended, and the server deletes what they held
            yield return Until(() => ScanCapture.Withdrawals.All().Count == 0, 10f, "the server to confirm both");
            CollectionAssert.AreEqual(new[] { finisher.Stored }, _server.DeletedScans, "no model or sidecar is left");
            CollectionAssert.AreEqual(new[] { session }, _server.Deleted, "and no frames");
            yield return Until(() => _capture.Status.Contains("confirms now"), 5f, "the status to say so");
            StringAssert.Contains("the withdrawn scan's frames and model are deleted", _capture.Status);
            Assert.IsNull(_capture.WithdrawalStatus, "Settings say nothing more");
            Assert.IsEmpty(_server.Finalized, "a withdrawn session is not finalized");
        }

        [UnityTest]
        public IEnumerator AWithdrawalRefusedWhileAJobRuns_IsAskedAgainUntilItGoesThrough()
        {
            // A Scan server from before 2026-12-02 answers 409 while a job works on the scan, and deletes nothing.
            var finisher = new HeldFinisher { Release = true };
            _capture.Finisher = finisher;
            yield return Recording();
            string session = _capture.SessionId;
            yield return Walk(1);
            _capture.StopScan();
            yield return Idle("the scan to upload and finalize");
            string glb = finisher.Stored;

            _server.RefuseNextDeletes(3);
            _capture.WithdrawConsent();
            yield return Idle("the withdrawal");
            StringAssert.Contains("has not confirmed the delete yet", _capture.Status);
            StringAssert.Contains("HTTP 409", _capture.Status);
            Assert.IsNull(_capture.LastGlbFilename, "a withdrawn scan is not this run's scan any more");

            yield return Until(() => ScanCapture.Withdrawals.All().Count == 0, 10f, "the deletes to go through");
            CollectionAssert.AreEqual(new[] { glb }, _server.DeletedScans);
            CollectionAssert.AreEqual(new[] { session }, _server.Deleted);
            Assert.AreEqual(5, _server.Authorizations.Count(a => a.Key.StartsWith("DELETE ", StringComparison.Ordinal)),
                            "both refused, then the scan refused and the frames deleted with the scan made from them, then the scan found gone");
            yield return Until(() => _capture.Status.Contains("confirms now"), 5f, "the status to say so");
            StringAssert.Contains("the withdrawn scan's frames and model are deleted", _capture.Status);
        }

        [UnityTest]
        public IEnumerator AServerWithoutTheSessionDeleteRoute_IsNotReportedAsDeleted()
        {
            // A server from before DELETE /sessions/:id answers it 404, as any route it does not have, and deletes nothing:
            // nothing is said to be deleted, and the delete is kept for a server that can.
            var finisher = new HeldFinisher { Release = true };
            _capture.Finisher = finisher;
            yield return Recording();
            string session = _capture.SessionId;
            yield return Walk(1);
            _capture.StopScan();
            yield return Idle("the scan to upload and finalize");

            _server.NoSessionDeleteRoute = true;
            var said = new List<string>();
            _capture.Changed += () => said.Add(_capture.Status);
            _capture.WithdrawConsent();
            yield return Idle("the withdrawal");
            CollectionAssert.AreEqual(new[] { finisher.Stored }, _server.DeletedScans, "the scan goes by its name");
            Assert.IsEmpty(_server.Deleted, "and no frames");

            // Not asked again and again meanwhile: the same server would only answer the same.
            yield return new WaitForSecondsRealtime(3f);
            Assert.AreEqual(1, _server.Authorizations.Count(a => a.Key == "DELETE /sessions/" + session));
            Assert.AreEqual(session, ScanCapture.Withdrawals.All().Single().Name, "kept");
            StringAssert.Contains("has not confirmed the delete yet", _capture.Status);
            StringAssert.Contains("not the delete's own", _capture.Status);
            StringAssert.Contains("a session's frames (the answer was not the delete's own", _capture.WithdrawalStatus);
            foreach (string line in said) StringAssert.DoesNotContain("deleted", line);
            StringAssert.DoesNotContain("deleted", _capture.WithdrawalStatus);

            // The server updated, and the app started again: asked once more, and confirmed.
            _server.NoSessionDeleteRoute = false;
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            ScanCapture next = NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Withdrawals.All().Count == 0, 10f, "the delete at the next launch");
            CollectionAssert.AreEqual(new[] { session }, _server.Deleted);
            yield return Until(() => next.Status.Contains("confirms now"), 5f, "the status to say so");
        }

        [UnityTest]
        public IEnumerator AWithdrawalSomethingElseAnswers_IsKept_UntilTheServerConfirmsIt()
        {
            // A file server with the address answers a delete 405, another server 400. Either was taken for the Scan server's
            // refusal, and the withdrawal forgotten with the scan still on the server.
            var finisher = new HeldFinisher { Release = true };
            _capture.Finisher = finisher;
            yield return Recording();
            string session = _capture.SessionId;
            yield return Walk(1);
            _capture.StopScan();
            yield return Idle("the scan to upload and finalize");

            _server.AnswerAs(MockScanServer.FileServer);
            _capture.WithdrawConsent();
            yield return Idle("the withdrawal");
            StringAssert.Contains("has not confirmed the delete yet", _capture.Status);
            StringAssert.Contains("not the delete's own (HTTP 405)", _capture.Status);
            int first = Deletes();
            yield return new WaitForSecondsRealtime(1.2f); // longer than the wait before a delete is asked again
            Assert.AreEqual(first, Deletes(), "while the app runs, the same answer would only come back");
            foreach (MockScanServer.Stranger stranger in MockScanServer.Strangers)
            {
                _server.AnswerAs(stranger);
                int asked = Deletes();
                _capture.RetryPendingNow(); // a sign-in asks again
                yield return Until(() => Deletes() == asked + 2, 10f, "the scan's delete and the session's, answered " + stranger);
                yield return new WaitForSecondsRealtime(0.2f); // the answer back
                Assert.AreEqual(2, ScanCapture.Withdrawals.All().Count, "both kept after " + stranger);
            }

            _server.AnswerAs(null);
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Withdrawals.All().Count == 0, 10f, "the deletes at the next launch");
            CollectionAssert.AreEqual(new[] { finisher.Stored }, _server.DeletedScans);
            CollectionAssert.AreEqual(new[] { session }, _server.Deleted);
        }

        private int Deletes() => _server.Authorizations.Count(a => a.Key.StartsWith("DELETE ", StringComparison.Ordinal));

        [UnityTest]
        public IEnumerator AWithdrawalSomethingElseAnswers_IsAskedAgain_WhenTheAppIsBack()
        {
            // While the app runs the same answer would only come back, so the delete is not asked over and over: it goes again
            // when the person comes back to the app, which says so.
            yield return Recording();
            string session = _capture.SessionId;
            yield return Walk(1);
            _server.AnswerAs(MockScanServer.FileServer);
            _capture.WithdrawConsent();
            yield return Idle("the withdrawal");
            const string again = "asks again when you come back to it, when you sign in, or when it next starts.";
            StringAssert.Contains(again, _capture.Status);
            StringAssert.EndsWith(again, _capture.WithdrawalStatus);
            int asked = Deletes();
            yield return new WaitForSecondsRealtime(1.2f); // longer than the wait before a delete is asked again
            Assert.AreEqual(asked, Deletes());

            // Back, with that still at the address: asked once more, and kept.
            _capture.PauseForTests(true);
            _capture.PauseForTests(false);
            yield return Until(() => Deletes() == asked + 1, 10f, "the delete as the app is back");
            yield return new WaitForSecondsRealtime(1.2f);
            Assert.AreEqual(asked + 1, Deletes(), "once");
            Assert.AreEqual(session, ScanCapture.Withdrawals.All().Single().Name);

            // Back again, and the server is there.
            _server.AnswerAs(null);
            _capture.PauseForTests(true);
            _capture.PauseForTests(false);
            yield return Until(() => ScanCapture.Withdrawals.All().Count == 0, 10f, "the delete, with the server back");
            CollectionAssert.AreEqual(new[] { session }, _server.Deleted);
            Assert.IsNull(_capture.WithdrawalStatus);
        }

        [UnityTest]
        public IEnumerator AReturnThatFindsNoServer_LeavesBothDeletesToTheNextAsk()
        {
            // Each delete was answered by something else, so it waits for the person to come back. What they start ends at the
            // first delete that gets no answer, and the other was not asked for again until they came back once more.
            UseAServerThatCanGoOffline();
            var finisher = new HeldFinisher { Release = true };
            _capture.Finisher = finisher;
            yield return Recording();
            string session = _capture.SessionId;
            yield return Walk(1);
            _capture.StopScan();
            yield return Idle("the scan to upload and finalize");
            _server.AnswerAs(MockScanServer.FileServer);
            _capture.WithdrawConsent();
            yield return Idle("the withdrawal");
            List<PendingDelete> kept = ScanCapture.Withdrawals.All();
            Assert.AreEqual(2, kept.Count);
            Assert.IsTrue(kept.TrueForAll(PendingWithdrawalStore.AskedLater));

            _server.AnswerAs(null);
            _server.Offline = true;
            int unanswered = _server.Unanswered;
            _capture.PauseForTests(true);
            _capture.PauseForTests(false);
            yield return Until(() => _server.Unanswered > unanswered, 10f, "the first delete as the app is back");
            yield return Until(() => ScanCapture.Withdrawals.All().Exists(d => d.LastStatus == 0), 10f, "it to get no answer");
            _server.Offline = false;
            yield return Until(() => ScanCapture.Withdrawals.All().Count == 0, 20f, "both, once the server answers");
            CollectionAssert.AreEqual(new[] { finisher.Stored }, _server.DeletedScans);
            CollectionAssert.AreEqual(new[] { session }, _server.Deleted);
        }

        [UnityTest]
        public IEnumerator ADeleteTheServerHasTaken_KeepsThatAnswer_WhenAnotherGetsNone()
        {
            // Settings say why each is not confirmed. This one waits for a job on the server, and was not asked for just now.
            UseAServerThatCanGoOffline();
            _capture.Finisher = new HeldFinisher { Release = true };
            yield return Recording();
            string frames = "DELETE /sessions/" + _capture.SessionId;
            yield return Walk(1);
            _capture.StopScan();
            yield return Idle("the scan to upload and finalize");
            _server.HoldJobs = true;
            _server.AnswerAs(MockScanServer.FileServer, call => call.StartsWith("DELETE /scans/", StringComparison.Ordinal));
            _capture.WithdrawConsent();
            yield return Idle("the withdrawal");
            int Asked() => _server.Authorizations.Count(a => a.Key == frames);
            long? Answer(WithdrawnKind kind) => ScanCapture.Withdrawals.All().Find(d => d.Kind == kind).LastStatus;
            int asked = Asked();
            // Answered too: the app waits a second or more before it asks again, so nothing is on its way as the server goes away.
            yield return Until(() => Asked() > asked && _capture.Client.RequestsInFlight == 0, 10f, "the frames' delete again, and its answer");
            Assert.AreEqual(202, Answer(WithdrawnKind.Session));

            _server.Offline = true;
            _capture.PauseForTests(true);
            _capture.PauseForTests(false);
            yield return Until(() => Answer(WithdrawnKind.Scan) == 0, 10f, "the model's delete to get no answer, as the app is back");
            Assert.AreEqual(202, Answer(WithdrawnKind.Session));

            _server.AnswerAs(null);
            _server.HoldJobs = false;
            _server.Offline = false;
            yield return Until(() => ScanCapture.Withdrawals.All().Count == 0, 20f, "both, once the server answers");
        }

        [UnityTest]
        public IEnumerator AWithdrawalOnAServerTheAppLeft_ThatItStillAsks_SaysSo()
        {
            yield return Recording();
            yield return Walk(1);
            _capture.StopScan();
            yield return Idle("the scan to be finalized");
            var other = new MockScanServer();
            try
            {
                Assert.IsTrue(_capture.SetClient(ClientFor(other)));
                _server.HoldJobs = true; // each delete is taken (202), and done once the jobs have ended
                _capture.WithdrawConsent();
                yield return Idle("the withdrawal");
                const string again = "asks again until the server confirms, and after a restart once it is pointed at that server.";
                StringAssert.Contains(again, _capture.Status);
                StringAssert.EndsWith("The app " + again, _capture.WithdrawalStatus);

                _server.HoldJobs = false;
                yield return Until(() => ScanCapture.Withdrawals.All().Count == 0, 20f, "the server to confirm both, asked by itself");
                Assert.IsNull(_capture.WithdrawalStatus);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(_capture.gameObject);
                other.Dispose();
            }
        }

        [UnityTest]
        public IEnumerator AWithdrawalOnAServerTheAppLeft_SaysThatItIsAskedAgainOnlyThere()
        {
            // A stopped scan is withdrawn on the server it ran on, whichever the settings name by then. A launch, a sign-in and
            // the app coming back ask only the one they name, and the status promised those.
            yield return Recording();
            string session = _capture.SessionId;
            yield return Walk(1);
            _capture.StopScan();
            yield return Idle("the scan to be finalized");
            var other = new MockScanServer();
            try
            {
                Assert.IsTrue(_capture.SetClient(ClientFor(other)));
                _server.AnswerAs(MockScanServer.FileServer);
                _capture.WithdrawConsent();
                yield return Idle("the withdrawal");
                StringAssert.Contains("asks again once it is pointed at that server.", _capture.Status);
                StringAssert.EndsWith("The app asks again once it is pointed at that server.", _capture.WithdrawalStatus);

                _server.AnswerAs(null);
                int asked = Deletes();
                _capture.PauseForTests(true);
                _capture.PauseForTests(false);
                _capture.RetryPendingNow(); // as a sign-in does
                yield return new WaitForSecondsRealtime(1.2f);
                Assert.AreEqual(asked, Deletes(), "the settings name another server");
                Assert.IsFalse(other.Authorizations.Any(a => a.Key.StartsWith("DELETE ", StringComparison.Ordinal)), "which never hears of it");

                Assert.IsTrue(_capture.SetClient(ClientFor(_server)));
                yield return Until(() => ScanCapture.Withdrawals.All().Count == 0, 10f, "the delete once they name that one again");
                CollectionAssert.AreEqual(new[] { session }, _server.Deleted);
            }
            finally
            {
                other.Dispose();
            }
        }

        [UnityTest]
        public IEnumerator TheServerSetAgain_AsksForTheDeletesThatWait_WhileAnotherIsAskedForAllTheWhile()
        {
            _capture.Finisher = new HeldFinisher { Release = true };
            yield return Recording();
            string frames = "DELETE /sessions/" + _capture.SessionId;
            yield return Walk(1);
            _capture.StopScan();
            yield return Idle("the scan to upload and finalize");
            _server.HoldJobs = true; // the model's delete is asked for until its jobs have ended
            _server.AnswerAs(MockScanServer.FileServer, call => call == frames);
            _capture.WithdrawConsent();
            yield return Idle("the withdrawal");
            int Asked() => _server.Authorizations.Count(a => a.Key == frames);
            int asked = Asked(), all = Deletes();
            yield return Until(() => Deletes() > all, 10f, "the model's delete again");
            Assert.AreEqual(asked, Asked(), "the frames' waits");

            _server.AnswerAs(null);
            Assert.IsTrue(_capture.SetClient(ClientFor(_server)));
            yield return Until(() => Asked() > asked, 10f, "the frames' delete, with the server set again");
            _server.HoldJobs = false;
            yield return Until(() => ScanCapture.Withdrawals.All().Count == 0, 20f, "both deletes");
        }

        [UnityTest]
        public IEnumerator ASessionDeleteThatSaysNothingOfScans_SaysOnlyTheFramesAreGone()
        {
            // A server from before ?withScans=1 deletes a session's frames and keeps the scans made from it, and its answer
            // names none: the frames are said to be gone, a model is not, and the delete is not asked again.
            yield return Recording();
            string session = _capture.SessionId;
            yield return Walk(1);
            _server.SessionDeleteWithoutScans = true;
            _capture.WithdrawConsent();
            yield return Idle("the withdrawal");
            CollectionAssert.AreEqual(new[] { session }, _server.Deleted);
            StringAssert.Contains("the session's frames are deleted on the server", _capture.Status);
            StringAssert.Contains("too old to say whether a model made from them is left", _capture.Status);
            Assert.IsEmpty(ScanCapture.Withdrawals.All(), "the same server would answer the same again");
            Assert.IsNull(_capture.WithdrawalStatus);
        }

        [UnityTest]
        public IEnumerator ASessionDeleteThatSaysNothingOfScans_AskedAgain_SaysTheSame()
        {
            yield return Recording();
            string session = _capture.SessionId;
            yield return Walk(1);
            _server.SessionDeleteWithoutScans = true;
            _server.RefuseNextDeletes(1);
            _capture.WithdrawConsent();
            yield return Idle("the withdrawal");
            StringAssert.Contains("HTTP 409", _capture.Status);
            yield return Until(() => _capture.Status.Contains("too old to say"), 10f, "the delete asked again");
            CollectionAssert.AreEqual(new[] { session }, _server.Deleted);
            StringAssert.DoesNotContain("model are deleted", _capture.Status);
            Assert.IsEmpty(ScanCapture.Withdrawals.All());
        }

        [UnityTest]
        public IEnumerator AWithdrawalAsTheScansReplyComes_DeletesTheScanTheServerStored()
        {
            // Withdraw as the scan's upload lands: the server has stored the scan, and the reply that names it is on its way.
            // Aborted now, the upload would leave the scan on the server with no name to delete it by. It is let finish, the
            // deletes wait for it, and the scan goes by the name the reply brings (review 2026-12-02, C-01).
            var finisher = new HeldFinisher { Release = true };
            _capture.Finisher = finisher;
            yield return Recording();
            string session = _capture.SessionId;
            yield return Walk(1);
            _server.HoldUploadReplies = true;
            _capture.StopScan();
            yield return Until(() => _server.HeldUploadReplies == 1, 20f, "the scan to be stored");
            string stored = _server.Uploads.Single().StoredName;
            ScanServerClient client = _capture.Client;
            yield return Until(() => client.ScanUploadLanding, 5f, "the upload's body to be all sent");

            _capture.WithdrawConsent();
            yield return new WaitForSecondsRealtime(0.3f);
            Assert.AreEqual(ScanCapture.Phase.Withdrawing, _capture.CurrentPhase);
            Assert.AreEqual(1, client.RequestsInFlight, "the upload, and no delete before its reply has come");

            _server.HoldUploadReplies = false; // the reply comes, naming the scan
            yield return Idle("the withdrawal");
            yield return Until(() => ScanCapture.Withdrawals.All().Count == 0, 10f, "the server to confirm the deletes");
            Assert.AreEqual(stored, finisher.Stored, "the upload was not aborted: its reply named the scan");
            Assert.IsTrue(_server.Authorizations.Any(a => a.Key == "DELETE /scans/" + stored), "which was asked for by that name");
            CollectionAssert.AreEqual(new[] { stored }, _server.DeletedScans, "no model or sidecar is left");
            CollectionAssert.AreEqual(new[] { session }, _server.Deleted, "and no frames");
            Assert.IsEmpty(_server.Finalized, "a withdrawn session is not finalized");
        }

        /// Puts the test on a server that can go offline (MockScanServer.Offline), with a capture pointed at it.
        private void UseAServerThatCanGoOffline()
        {
            _server.Dispose();
            _server = new MockScanServer(canGoOffline: true);
            _capture = NewCapture(ClientFor(_server));
        }

        [UnityTest]
        public IEnumerator AWithdrawalWhileOffline_GoesThrough_WhenTheServerAnswersAgain()
        {
            UseAServerThatCanGoOffline();
            yield return Recording();
            string session = _capture.SessionId;
            yield return Walk(1);

            _server.Offline = true; // the phone loses the network
            _capture.WithdrawConsent();
            yield return Idle("the withdrawal");
            StringAssert.Contains("has not confirmed the delete yet", _capture.Status);
            StringAssert.Contains("no response", _capture.Status);
            StringAssert.DoesNotContain("deleted", _capture.Status);
            Assert.IsTrue(ScanCapture.Withdrawals.All().Any(d => d.Name == session), "kept until the server confirms it");

            yield return new WaitForSecondsRealtime(1f);
            Assert.Greater(_server.Unanswered, 1, "and asked again meanwhile");
            StringAssert.Contains("a session's frames (no answer from the server)", _capture.WithdrawalStatus);
            Assert.IsEmpty(_server.Deleted);

            _server.Offline = false;
            yield return Until(() => ScanCapture.Withdrawals.All().Count == 0, 10f, "the delete once the server answers");
            CollectionAssert.AreEqual(new[] { session }, _server.Deleted);
            yield return Until(() => _capture.Status.Contains("confirms now"), 5f, "the status to say so");
            StringAssert.Contains("the withdrawn scan's frames are deleted", _capture.Status);
            Assert.IsNull(_capture.WithdrawalStatus, "Settings say nothing more");
            Assert.IsEmpty(_server.Finalized, "a withdrawn session is not finalized");
        }

        [UnityTest]
        public IEnumerator AWithdrawalWhileOffline_IsSentAtTheNextLaunch()
        {
            UseAServerThatCanGoOffline();
            var finisher = new HeldFinisher { Release = true };
            _capture.Finisher = finisher;
            yield return Recording();
            string session = _capture.SessionId;
            yield return Walk(1);
            _capture.StopScan();
            yield return Idle("the scan to upload and finalize");
            string glb = finisher.Stored;

            _server.Offline = true;
            _capture.WithdrawConsent();
            yield return Idle("the withdrawal");
            Assert.Greater(_server.Unanswered, 0);
            CollectionAssert.AreEquivalent(new[] { glb, session }, ScanCapture.Withdrawals.All().Select(d => d.Name), "both kept");

            // iOS ends the app before the network is back: nothing more runs.
            UnityEngine.Object.DestroyImmediate(_capture.gameObject);
            yield return null;
            _server.Offline = false;
            Assert.IsEmpty(_server.DeletedScans);
            Assert.IsEmpty(_server.Deleted);

            ScanCapture next = NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Withdrawals.All().Count == 0, 10f, "the deletes at the next launch");
            CollectionAssert.AreEqual(new[] { glb }, _server.DeletedScans);
            CollectionAssert.AreEqual(new[] { session }, _server.Deleted);
            yield return Until(() => next.Status.Contains("confirms now"), 5f, "the status to say so");
            StringAssert.Contains("the withdrawn scan's frames and model are deleted", next.Status);
            Assert.IsNull(next.WithdrawalStatus);
            Assert.AreEqual(1, _server.FinalizeBodies.Length, "Stop's finalize, and none since");
        }

        [UnityTest]
        public IEnumerator AWithdrawalWhoseScansReplyIsLost_DeletesTheScanWithTheSession()
        {
            // As above, but the reply never comes: the network goes as it is sent. The server has stored the scan, and the
            // app has no name to delete it by, so the session's delete takes the scans made from the session too (DELETE
            // /sessions/:id?withScans=1; review 2026-12-02, C-01).
            UseAServerThatCanGoOffline();
            var finisher = new HeldFinisher { Release = true };
            _capture.Finisher = finisher;
            yield return Recording();
            string session = _capture.SessionId;
            yield return Walk(1);
            _server.HoldUploadReplies = true;
            _capture.StopScan();
            yield return Until(() => _server.HeldUploadReplies == 1, 20f, "the scan to be stored");
            string stored = _server.Uploads.Single().StoredName;
            ScanServerClient client = _capture.Client;
            yield return Until(() => client.ScanUploadLanding, 5f, "the upload's body to be all sent");

            _capture.WithdrawConsent();
            _server.Offline = true; // the reply is lost
            yield return Until(() => finisher.Uploaded, 10f, "the upload to end");
            Assert.IsNull(finisher.Stored, "no name came back");
            _server.HoldUploadReplies = false; // the reply goes nowhere: its connection is gone
            _server.Offline = false;

            yield return Until(() => ScanCapture.Withdrawals.All().Count == 0, 20f, "the server to confirm the delete");
            CollectionAssert.AreEqual(new[] { stored }, _server.DeletedScans, "the scan the server stored is deleted all the same");
            CollectionAssert.AreEqual(new[] { session }, _server.Deleted, "and the session's frames");
            Assert.IsTrue(_server.Authorizations.Any(a => a.Key == "DELETE /sessions/" + session));
            Assert.IsFalse(_server.Authorizations.Any(a => a.Key.StartsWith("DELETE /scans/", StringComparison.Ordinal)),
                           "by the session's delete: there was no name to ask for");
            Assert.IsEmpty(_server.Finalized, "a withdrawn session is not finalized");
        }

        [UnityTest]
        public IEnumerator ADeleteOnAnotherServer_WaitsForThatServer()
        {
            var other = new MockScanServer();
            try
            {
                string session = null;
                yield return ClientFor(other).CreateSession((r, id) => session = id);
                Assert.IsNotNull(session);
                ScanCapture.Withdrawals.Put(new PendingDelete
                {
                    Owner = ScanQueueOwner.Public, Kind = WithdrawnKind.Session, Name = session, Server = ClientFor(other).Address, SessionId = session, SavedAtUtc = DateTime.UtcNow,
                });
                ScanCapture next = NewCapture(ClientFor(_server));
                yield return new WaitForSecondsRealtime(0.5f);
                Assert.AreEqual(1, ScanCapture.Withdrawals.All().Count, "kept while the settings name another server");
                Assert.IsFalse(_server.Authorizations.Any(a => a.Key.StartsWith("DELETE ", StringComparison.Ordinal)), "never sent to another server");
                Assert.IsFalse(other.Authorizations.Any(a => a.Key.StartsWith("DELETE ", StringComparison.Ordinal)),
                               "nor to its own, which the settings do not name");
                StringAssert.Contains("The app asks again once it is pointed at that server.", next.WithdrawalStatus);

                Assert.IsTrue(next.SetClient(ClientFor(other)), "the settings name its server again");
                yield return Until(() => ScanCapture.Withdrawals.All().Count == 0, 10f, "the delete on its own server");
                CollectionAssert.AreEqual(new[] { session }, other.Deleted);
            }
            finally
            {
                other.Dispose();
            }
        }

        [UnityTest]
        public IEnumerator AFinalizeLeftBesideAWithdrawal_IsNeverSent()
        {
            // Whatever record of a finalize was left, a withdrawn session is not finalized: the withdrawal wins.
            string session = null;
            yield return ClientFor(_server).CreateSession((r, id) => session = id);
            string server = ClientFor(_server).Address;
            ScanCapture.Pending.Put(new PendingFinalize { Owner = ScanQueueOwner.Public, SessionId = session, Server = server, SavedAtUtc = DateTime.UtcNow });
            ScanCapture.Withdrawals.Put(new PendingDelete
            {
                Owner = ScanQueueOwner.Public, Kind = WithdrawnKind.Session, Name = session, Server = server, SessionId = session, SavedAtUtc = DateTime.UtcNow,
            });

            NewCapture(ClientFor(_server));
            yield return Until(() => ScanCapture.Withdrawals.All().Count == 0, 10f, "the withdrawal's delete");
            yield return new WaitForSecondsRealtime(0.3f);
            CollectionAssert.AreEqual(new[] { session }, _server.Deleted);
            Assert.IsNull(ScanCapture.Pending.Find(session), "the finalize's record is dropped");
            Assert.IsFalse(_server.Authorizations.Any(a => a.Key == "POST /sessions/" + session + "/finalize"), "and never sent");
        }

        /// A file on a full disk: every write fails.
        private sealed class FullDisk : MemoryStream
        {
            public override void Write(byte[] buffer, int offset, int count) => throw new IOException("Disk full");
            public override void Write(ReadOnlySpan<byte> buffer) => throw new IOException("Disk full");
        }

        [UnityTest]
        public IEnumerator WithTheStorageFull_AScanKeptOnTheDevice_StillEnds_AndWithdrawDeletesIt([Values("Stop", "Withdraw", "a pose")] string after)
        {
            // Each try to close the recording failed: Stop never ended, and Withdraw stopped before it deleted anything.
            string root = Path.Combine(Path.GetTempPath(), "companion-scan-full-" + Guid.NewGuid().ToString("N"));
            ScanCapture.SessionsRootForTests = root;
            _capture.placeholderFrames = false;
            _capture.Configure(CaptureProfile.ForDeviceId("pico4pro"), ClientFor(_server), _camera, null);
            yield return Recording();
            const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
            var recorder = (LocalSessionRecorder)typeof(ScanCapture).GetField("_local", Private).GetValue(_capture);
            FieldInfo poses = typeof(LocalSessionRecorder).GetField("_poses", Private);
            ((StreamWriter)poses.GetValue(recorder)).Dispose();
            poses.SetValue(recorder, new StreamWriter(new FullDisk()));
            string folder = recorder.Folder;
            try
            {
                recorder.Append("{}");
                if (after == "a pose")
                {
                    for (int i = 0; i < 40; i++) recorder.Append("{}"); // written to the file every 20
                }
                else if (after == "Stop") _capture.StopScan();
                if (after != "Withdraw")
                {
                    yield return Idle("the scan to end");
                    StringAssert.Contains("is the device's storage full?", _capture.Status);
                }
                Assert.IsTrue(Directory.Exists(folder));
                _capture.WithdrawConsent();
                yield return Idle("the withdrawal");
                Assert.IsFalse(Directory.Exists(folder));
                Assert.AreEqual("consent withdrawn: the recording on the device is deleted", _capture.Status);
            }
            finally
            {
                ScanCapture.SessionsRootForTests = null;
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }
    }
}

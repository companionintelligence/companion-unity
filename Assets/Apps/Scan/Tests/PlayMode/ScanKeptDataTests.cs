using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Companion.Capture;
using Companion.Capture.Tests.PlayMode;
using Companion.Core.Devices;
using Companion.Core.Settings;
using Companion.Core.XR;
using Companion.Perception;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Companion.Apps.Scan.Tests.PlayMode
{
    /// <summary>
    /// What the scan app keeps on the device for its Scan server: it is held only for a server the person withdrew from, a
    /// tag changed while some of it is going up is not lost, and what an earlier run left is sent once at launch. The app's
    /// own scene as the Editor, with generated frames, against MockScanServer on a loopback port; the scans' folders and
    /// queued keyframes are in a temporary folder.
    /// </summary>
    public class ScanKeptDataTests : InputTestFixture
    {
        private MockScanServer _server;
        private string _root;
        private string _queueBefore;

        public override void Setup()
        {
            base.Setup();
            _root = Path.Combine(Path.GetTempPath(), "companion-scan-kept-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            DetectionPinner.SessionsRootForTests = _root;
            _queueBefore = ScanCapture.QueueFolderForTests;
            ScanCapture.QueueFolderForTests = Path.Combine(_root, KeyframeQueue.FolderName);
            ScanCapture.SleepTimeoutForTests = _ => { };
            ScanCapture.WaitingRetrySecondsForTests = 600f; // only the test asks again
            _server = new MockScanServer();
        }

        public override void TearDown()
        {
            ScanTestScene.Unload();
            ScanCapture.WaitingRetrySecondsForTests = null;
            ScanCapture.SleepTimeoutForTests = null;
            ScanCapture.QueueFolderForTests = _queueBefore;
            DetectionPinner.SessionsRootForTests = null;
            _server.Dispose();
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
            base.TearDown();
        }

        [UnityTest]
        public IEnumerator WhatWaitsOnTheDevice_GoesOnlyWhileTheYesHolds()
        {
            yield return LoadScanner();
            ScanApp app = ScanTestScene.App();
            string server = app.Capture.ServerAddress;
            Assert.IsTrue(app.Capture.SendingAllowed(server));
            ScanConsent.Withdraw(server);
            Assert.IsFalse(app.Capture.SendingAllowed(server));
        }

        [UnityTest]
        public IEnumerator AllowingAnotherServer_HoldsNothingBack_FromTheFirstOne()
        {
            yield return LoadScanner();
            ScanApp app = ScanTestScene.App();
            string first = app.Capture.ServerAddress;
            _server.FailNextScanUploads(UploadPolicy.Attempts); // Stop's upload fails: the model waits for this server
            string session = null;
            yield return RecordAndStop(app, s => session = s);
            Assert.IsNotNull(ScanCapture.Pending.Find(session)?.ModelFile);

            using (var other = new MockScanServer())
            {
                Point(app, other);
                ScanConsent.Grant(app.Capture.ServerAddress);
                Assert.IsTrue(app.Capture.SendingAllowed(first), "nobody withdrew from the first server");

                Point(app, _server); // back to it, without being asked again
                app.Capture.RetryPendingNow();
                yield return Until(() => ScanCapture.Pending.Find(session) == null, "the model to go up and the session to be finalized");
                Assert.AreEqual(1, _server.Uploads.Length);
                CollectionAssert.AreEqual(new[] { session }, _server.Finalized);
                Assert.IsEmpty(other.UploadKeys);
            }
        }

        [UnityTest]
        public IEnumerator Withdraw_AlsoHoldsTheServerTheWithdrawnScanRanOn()
        {
            yield return LoadScanner();
            ScanApp app = ScanTestScene.App();
            string ranOn = app.Capture.ServerAddress;
            yield return RecordAndStop(app, _ => { });

            using (var other = new MockScanServer())
            {
                Point(app, other); // Settings name another server now
                string named = app.Capture.ServerAddress;
                PressWithdraw(app);
                Assert.IsTrue(ScanConsent.IsHeld(named), "the server the settings name");
                Assert.IsTrue(ScanConsent.IsHeld(ranOn), "and the one the withdrawn scan ran on");
                yield return Until(() => app.Capture.CurrentPhase == ScanCapture.Phase.Idle, "the withdrawal");
            }
        }

        [UnityTest]
        public IEnumerator Withdraw_OfAScanStillStarting_AsksAgain_AndTheEarlierScanIsStillSent()
        {
            yield return LoadWithTheServerTyped();
            ScanApp app = ScanTestScene.App();
            app.Pinner.detect = false;
            string server = app.Capture.ServerAddress;
            ScanConsent.Grant(server);
            _server.FailNextScanUploads(UploadPolicy.Attempts); // Stop's upload fails
            string earlier = null;
            yield return RecordAndStop(app, s => earlier = s);

            _server.HoldSessions = true; // the next session does not open yet
            app.Capture.StartScan();
            yield return Until(() => _server.HeldSessions == 1, "the next session to be opened");
            PressWithdraw(app);
            _server.HoldSessions = false;
            yield return Until(() => app.Capture.CurrentPhase == ScanCapture.Phase.Idle && _server.Deleted.Length == 1 &&
                                     !app.Capture.CancelledStartEnding,
                               "the cancelled scan's session to be deleted, and its start to end");

            Assert.IsFalse(ScanConsent.IsHeld(server), "only the new scan was called off");
            Tap(app, "Main", "Start");
            Assert.AreEqual("Consent", app.Page, "and the next Start asks again");

            app.Capture.RetryPendingNow();
            yield return Until(() => ScanCapture.Pending.Find(earlier) == null, "the earlier scan's model, then its finalize");
            CollectionAssert.AreEqual(new[] { earlier }, _server.Finalized);
        }

        [UnityTest]
        public IEnumerator Withdraw_OfAScanStartedByAllow_KeepsAnEarlierWithdrawalsHold()
        {
            yield return LoadWithTheServerTyped();
            ScanApp app = ScanTestScene.App();
            app.Pinner.detect = false;
            string server = app.Capture.ServerAddress;
            ScanConsent.Grant(server);
            _server.FailNextScanUploads(UploadPolicy.Attempts); // Stop's upload fails
            string earlier = null;
            yield return RecordAndStop(app, s => earlier = s);
            ScanConsent.Withdraw(server); // an earlier Withdraw holds what waits

            _server.HoldSessions = true; // the next session does not open yet
            Tap(app, "Main", "Start");
            Assert.AreEqual("Consent", app.Page);
            Tap(app, "Consent", "Allow");
            yield return Until(() => _server.HeldSessions == 1, "the next session to be opened");
            PressWithdraw(app);
            _server.HoldSessions = false;
            yield return Until(() => app.Capture.CurrentPhase == ScanCapture.Phase.Idle && _server.Deleted.Length == 1 &&
                                     !app.Capture.CancelledStartEnding,
                               "the cancelled scan's session to be deleted, and its start to end");

            Assert.IsTrue(ScanConsent.IsHeld(server), "the Allow that was taken back released nothing");
            app.Capture.RetryPendingNow();
            yield return new WaitForSecondsRealtime(1f);
            Assert.IsEmpty(_server.Uploads, "the earlier scan's model stays on the device");
            Assert.IsEmpty(_server.Finalized);
            Assert.IsNotNull(ScanCapture.Pending.Find(earlier)?.ModelFile);
        }

        [UnityTest]
        public IEnumerator Withdraw_AfterTheAllowedScanRecorded_HoldsNothingAgain()
        {
            yield return LoadWithTheServerTyped();
            ScanApp app = ScanTestScene.App();
            app.Pinner.detect = false;
            string server = app.Capture.ServerAddress;
            ScanConsent.Withdraw(server); // held

            Tap(app, "Main", "Start");
            Tap(app, "Consent", "Allow");
            yield return Until(() => app.Capture.CurrentPhase == ScanCapture.Phase.Recording, "the allowed scan to record");
            app.Capture.StopScan();
            yield return Until(() => app.Capture.CurrentPhase == ScanCapture.Phase.Idle, "the scan to be stopped", 30f);

            _server.HoldSessions = true; // the next session does not open yet
            Tap(app, "Main", "Start");
            yield return Until(() => _server.HeldSessions == 1, "the next session to be opened");
            PressWithdraw(app);
            _server.HoldSessions = false;
            yield return Until(() => app.Capture.CurrentPhase == ScanCapture.Phase.Idle && !app.Capture.CancelledStartEnding,
                               "the cancelled start to end");

            Assert.IsFalse(ScanConsent.IsHeld(server), "the Allow was used by the scan it recorded");
        }

        [UnityTest]
        public IEnumerator Allow_GivesWhatWasHeldItsWholeTimeAgain()
        {
            yield return LoadWithTheServerTyped();
            ScanApp app = ScanTestScene.App();
            app.Pinner.detect = false;
            string server = app.Capture.ServerAddress;
            ScanConsent.Grant(server);
            _server.FailNextScanUploads(UploadPolicy.Attempts); // Stop's upload fails
            string earlier = null;
            yield return RecordAndStop(app, s => earlier = s);
            ScanConsent.Withdraw(server);
            PendingFinalize held = ScanCapture.Pending.Find(earlier);
            held.SavedAtUtc = DateTime.UtcNow.AddDays(-20); // held for longer than a record is kept
            ScanCapture.Pending.Put(held);

            _server.HoldSessions = true; // the scan the Allow starts records nothing yet
            Tap(app, "Main", "Start");
            Tap(app, "Consent", "Allow");

            Assert.Less((DateTime.UtcNow - ScanCapture.Pending.Find(earlier).SavedAtUtc).TotalDays, 1.0);
            _server.HoldSessions = false;
            yield return Until(() => app.Capture.CurrentPhase == ScanCapture.Phase.Recording, "the allowed scan to record");
        }

        [UnityTest]
        public IEnumerator ATagDeletedWhileTheModelIsSentAgain_IsTakenOutOfTheScanAfterIt()
        {
            yield return LoadScanner();
            ScanApp app = ScanTestScene.App();
            _server.FailNextScanUploads(UploadPolicy.Attempts); // Stop's upload fails
            string chair = null;
            yield return RecordAndStop(app, _ => { }, () => chair = app.Pinner.AddManualTag("chair", new Vector3(0f, 0f, 1f), Vector3.up));

            _server.HoldUploadReplies = true;
            app.Capture.RetryPendingNow(); // the app's own try at the model
            yield return Until(() => _server.HeldUploadReplies == 1, "the model to land");
            DeleteTag(app, chair);
            yield return Until(() => app.Status.Notice.Contains("go to the server once what waits on it has gone up"),
                               "the panel to say the change goes later");
            _server.HoldUploadReplies = false;

            yield return Until(() => _server.Finalized.Length == 1 && !app.Capture.IsSendingKept, "the change to follow", 30f);
            Assert.AreEqual(2, _server.Uploads.Length);
            string changed = _server.Uploads[1].StoredName;
            Assert.AreEqual(changed, app.Capture.LastGlbFilename);
            AssertNames(_server.FinalizeBodies.Single(), changed);
            StringAssert.DoesNotContain("\"chair\"", _server.Uploads[1].Metadata);
            CollectionAssert.AreEqual(new[] { _server.Uploads[0].StoredName }, _server.DeletedScans);
            Assert.IsFalse(app.Pinner.HasUnsavedEdits);
        }

        [UnityTest]
        public IEnumerator ATagDeletedWhileTheModelIsSentAgain_AndANewScanStartedAtOnce_StillReachesTheServer()
        {
            yield return LoadScanner();
            ScanApp app = ScanTestScene.App();
            _server.FailNextScanUploads(UploadPolicy.Attempts); // Stop's upload fails
            string first = null, chair = null;
            yield return RecordAndStop(app, s => first = s,
                                       () => chair = app.Pinner.AddManualTag("chair", new Vector3(0f, 0f, 1f), Vector3.up));

            _server.HoldUploadReplies = true;
            app.Capture.RetryPendingNow();
            yield return Until(() => _server.HeldUploadReplies == 1, "the model to land");
            DeleteTag(app, chair);
            app.Capture.StartScan(); // at once: the new scan does not wait, and takes the tag book with it
            Assert.AreNotEqual(ScanCapture.Phase.Idle, app.Capture.CurrentPhase);
            _server.HoldUploadReplies = false;
            yield return Until(() => app.Capture.CurrentPhase == ScanCapture.Phase.Recording, "the next session to open");
            string later = app.Capture.SessionId;
            yield return Walk(app, later);
            app.Capture.StopScan();

            yield return Until(() => app.Capture.CurrentPhase == ScanCapture.Phase.Idle && ScanCapture.Pending.Find(first) == null &&
                                     _server.DeletedScans.Length > 0,
                               "the new scan, then the first one's change", 30f);
            MockScanServer.Upload[] ofFirst = UploadsOf(first);
            Assert.AreEqual(2, ofFirst.Length);
            StringAssert.Contains("\"chair\"", ofFirst[0].Metadata);
            StringAssert.DoesNotContain("\"chair\"", ofFirst[1].Metadata);
            AssertNames(FinalizeBodyOf(first), ofFirst[1].StoredName);
            CollectionAssert.AreEqual(new[] { ofFirst[0].StoredName }, _server.DeletedScans, "the older copy goes");
        }

        [UnityTest]
        public IEnumerator ATagDeletedWhileKeptDataGoesUp_ThenTheAppEnds_IsSentAtTheNextLaunch()
        {
            yield return LoadScanner();
            ScanApp app = ScanTestScene.App();
            _server.FailNextScanUploads(UploadPolicy.Attempts); // Stop's upload fails
            string session = null, chair = null;
            yield return RecordAndStop(app, s => session = s,
                                       () => chair = app.Pinner.AddManualTag("chair", new Vector3(0f, 0f, 1f), Vector3.up));

            _server.HoldUploadReplies = true;
            app.Capture.RetryPendingNow();
            yield return Until(() => _server.HeldUploadReplies == 1, "the model to land");
            DeleteTag(app, chair);
            Action<MemorySettingsStore> settings = EndTheApp(); // its upload's reply not yet back
            _server.HoldUploadReplies = false;

            yield return LoadScanner(settings);
            yield return Until(() => ScanCapture.Pending.Find(session) == null, "the change, then the finalize", 30f);
            MockScanServer.Upload changed = UploadsOf(session).Last();
            StringAssert.DoesNotContain("\"chair\"", changed.Metadata);
            AssertNames(FinalizeBodyOf(session), changed.StoredName);
        }

        [UnityTest]
        public IEnumerator ATagDeletedWhileKeyframesWait_ThenTheAppEnds_IsSentAtTheNextLaunch()
        {
            // Between two tries nothing is going up, and the scan is not sent again before its keyframes: the change was in
            // memory only.
            yield return LoadScanner();
            ScanApp app = ScanTestScene.App();
            string session = null, chair = null;
            yield return StopWithAKeyframeWaiting(app, s => session = s,
                                                  () => chair = app.Pinner.AddManualTag("chair", new Vector3(0f, 0f, 1f), Vector3.up));
            string first = UploadsOf(session).Single().StoredName;
            Assert.IsFalse(app.Capture.IsSendingKept);
            Assert.IsFalse(app.Capture.CanResave);

            DeleteTag(app, chair);
            Assert.IsNotNull(ScanCapture.Pending.Find(session).ModelFile, "the changed scan is owed to the server");
            Action<MemorySettingsStore> settings = EndTheApp();
            _server.FailNextKeyframes(0); // the server takes them again

            yield return LoadScanner(settings);
            yield return Until(() => _server.DeletedScans.Length > 0, "the keyframe, the change, the finalize, then the first copy's delete", 30f);
            MockScanServer.Upload changed = UploadsOf(session).Last();
            StringAssert.DoesNotContain("\"chair\"", changed.Metadata);
            AssertNames(FinalizeBodyOf(session), changed.StoredName);
            CollectionAssert.AreEqual(new[] { first }, _server.DeletedScans);
            Assert.IsNull(ScanCapture.Pending.Find(session));
        }

        [UnityTest]
        public IEnumerator ATagDeletedWhileKeyframesWait_SaysWhenTheChangeGoes_AndGoesWithThem()
        {
            yield return LoadScanner();
            ScanApp app = ScanTestScene.App();
            string session = null, chair = null;
            yield return StopWithAKeyframeWaiting(app, s => session = s,
                                                  () => chair = app.Pinner.AddManualTag("chair", new Vector3(0f, 0f, 1f), Vector3.up));

            DeleteTag(app, chair);
            yield return Until(() => app.Status.Notice.Contains("go to the server once what waits on it has gone up"),
                               "the panel to say the change goes later");
            yield return Until(() => !app.Capture.IsSendingKept, "the try the change brings to fail");
            _server.FailNextKeyframes(0);
            app.Capture.RetryPendingNow();

            yield return Until(() => ScanCapture.Pending.Find(session) == null, "the keyframe, the change, then the finalize", 30f);
            MockScanServer.Upload changed = UploadsOf(session).Last();
            StringAssert.DoesNotContain("\"chair\"", changed.Metadata);
            AssertNames(FinalizeBodyOf(session), changed.StoredName);
            Assert.IsFalse(app.Pinner.HasUnsavedEdits, "nothing is left for the person to send");
        }

        [UnityTest]
        public IEnumerator ATagDeletedWhileItsServerIsHeld_GoesOnceSendingIsAllowedAgain()
        {
            yield return LoadScanner();
            ScanApp app = ScanTestScene.App();
            string session = null, chair = null;
            yield return RecordAndStop(app, s => session = s, () => chair = app.Pinner.AddManualTag("chair", new Vector3(0f, 0f, 1f), Vector3.up));
            string first = UploadsOf(session).Single().StoredName;

            ScanConsent.Hold(app.Capture.ServerAddress);
            DeleteTag(app, chair);
            yield return Until(() => app.Status.Notice.Contains("go to the server once you allow sending to it again"),
                               "the panel to say the change waits for the person");
            Assert.IsNotNull(ScanCapture.Pending.Find(session)?.ModelFile, "the changed scan is owed to the server");
            yield return new WaitForSecondsRealtime(1.5f); // longer than an idle capture takes to look for what waits
            Assert.AreEqual(1, _server.UploadKeys.Length, "and stays on the device meanwhile");

            ScanConsent.Grant(app.Capture.ServerAddress);
            yield return Until(() => _server.DeletedScans.Length > 0, "the change, its finalize, then the first copy's delete", 30f);
            MockScanServer.Upload changed = UploadsOf(session).Last();
            StringAssert.DoesNotContain("\"chair\"", changed.Metadata);
            AssertNames(_server.FinalizeBodies.Last(), changed.StoredName);
            CollectionAssert.AreEqual(new[] { first }, _server.DeletedScans);
        }

        [UnityTest]
        public IEnumerator ATagDeletedFromAFinishedScan_WhoseFinalizeFails_IsInTheScanAfterTheNextLaunch()
        {
            yield return LoadScanner();
            ScanApp app = ScanTestScene.App();
            string session = null, chair = null;
            yield return RecordAndStop(app, s => session = s, () => chair = app.Pinner.AddManualTag("chair", new Vector3(0f, 0f, 1f), Vector3.up));
            string first = UploadsOf(session).Single().StoredName;

            _server.FailNextFinalizes(1);
            DeleteTag(app, chair);
            yield return Until(() => UploadsOf(session).Length == 2 && !app.Capture.IsResaving, "the change to go up, and its finalize to fail");
            Action<MemorySettingsStore> settings = EndTheApp();

            yield return LoadScanner(settings);
            yield return Until(() => _server.DeletedScans.Length > 0, "the finalize, then the first copy's delete", 30f);
            MockScanServer.Upload changed = UploadsOf(session).Last();
            StringAssert.DoesNotContain("\"chair\"", changed.Metadata);
            AssertNames(_server.FinalizeBodies.Last(), changed.StoredName);
            CollectionAssert.AreEqual(new[] { first }, _server.DeletedScans);
            Assert.AreEqual(2, UploadsOf(session).Length, "nothing is uploaded again");
            Assert.IsNull(ScanCapture.Pending.Find(session));
        }

        [UnityTest]
        public IEnumerator AFinalizeAnEarlierRunLeft_IsSentOnce_AtLaunch()
        {
            string session = _server.PlantSession();
            _server.FailNextFinalizes(10);
            yield return LoadWithTheServerTyped(_ => ScanCapture.Pending.Put(new PendingFinalize
            {
                SessionId = session, Server = ClientFor(_server).Address, Stage = PendingStage.Finalizing, SavedAtUtc = DateTime.UtcNow,
            }));

            yield return Until(() => ScanCapture.Pending.Find(session)?.Attempts > 0, "the launch's finalize");
            yield return new WaitForSecondsRealtime(2f); // a second pass would follow at once
            Assert.AreEqual(1, ScanCapture.Pending.Find(session).Attempts);
            Assert.AreEqual(1, _server.Authorizations.Count(a => a.Key == "POST /sessions/" + session + "/finalize"));
        }

        /// The app's scene as the Editor, pointed at the mock server, with the person's yes for it. No server is typed in
        /// Settings, which would come before the mock's address.
        private IEnumerator LoadScanner(Action<MemorySettingsStore> prepare = null)
        {
            yield return ScanTestScene.Load(CompanionDevice.Editor, null, prepare);
            yield return ScanTestScene.WaitForButton("Start");
            ScanApp app = ScanTestScene.App();
            app.Pinner.detect = false; // no frame goes to a vision model
            Point(app, _server);
            ScanConsent.Grant(app.Capture.ServerAddress);
        }

        /// The app's scene as the Editor with the mock server typed as its Scan server in Settings, as a person sets one, so
        /// that its launch and its Start use it. The committed endpoints allow no cleartext host, so the app is given a copy
        /// that allows the loopback's, before it starts.
        private IEnumerator LoadWithTheServerTyped(Action<MemorySettingsStore> prepare = null)
        {
            UnityAction<Scene, LoadSceneMode> allowLoopback = (scene, mode) =>
            {
                ScanApp app = UnityEngine.Object.FindAnyObjectByType<ScanApp>();
                if (app == null) return;
                ServiceEndpoints endpoints = UnityEngine.Object.Instantiate(app.endpoints);
                endpoints.devCleartextHosts.Add("127.0.0.1");
                app.endpoints = endpoints;
            };
            SceneManager.sceneLoaded += allowLoopback;
            try
            {
                yield return ScanTestScene.Load(CompanionDevice.Editor, _server.BaseUrl, prepare);
            }
            finally
            {
                SceneManager.sceneLoaded -= allowLoopback;
            }
            yield return ScanTestScene.WaitForButton("Start");
        }

        private static ScanServerClient ClientFor(MockScanServer server)
        {
            ServiceEndpoints endpoints = ServiceEndpoints.CreateEmpty();
            endpoints.SetAssetValue(CompanionService.ScanServer, server.BaseUrl);
            endpoints.devCleartextHosts.Add("127.0.0.1");
            return new ScanServerClient(endpoints.Resolve(CompanionService.ScanServer), () => "");
        }

        /// Points the app's capture at <paramref name="server"/>, as Settings do with a typed address.
        private static void Point(ScanApp app, MockScanServer server) => Assert.IsTrue(app.Capture.SetClient(ClientFor(server)));

        /// Records a short walk, runs <paramref name="during"/> while it records, and stops it: its session id.
        private IEnumerator RecordAndStop(ScanApp app, Action<string> done, Action during = null)
        {
            app.Capture.StartScan();
            yield return Until(() => app.Capture.CurrentPhase == ScanCapture.Phase.Recording, "the session to open");
            string session = app.Capture.SessionId;
            during?.Invoke();
            yield return Walk(app, session);
            app.Capture.StopScan();
            yield return Until(() => app.Capture.CurrentPhase == ScanCapture.Phase.Idle, "the scan to be stopped", 30f);
            done(session);
        }

        /// Records a short walk, runs <paramref name="during"/> while it records, and stops it once the server has stopped
        /// taking keyframes: at least one waits on the device, and the scan's model is up. Its session id.
        private IEnumerator StopWithAKeyframeWaiting(ScanApp app, Action<string> done, Action during)
        {
            app.Capture.StartScan();
            yield return Until(() => app.Capture.CurrentPhase == ScanCapture.Phase.Recording, "the session to open");
            string session = app.Capture.SessionId;
            during();
            yield return Walk(app, session);
            _server.FailNextKeyframes(1000);
            Transform camera = CompanionRig.Instance.Camera.transform;
            yield return Until(() =>
            {
                camera.position += new Vector3(0f, 0f, 0.1f);
                return app.Capture.WaitingKeyframes > 0;
            }, "a keyframe kept on the device");
            app.Capture.StopScan();
            yield return Until(() => app.Capture.CurrentPhase == ScanCapture.Phase.Idle, "the scan to be stopped", 40f);
            Assert.Greater(app.Capture.WaitingKeyframes, 0);
            done(session);
        }

        /// The app ends, wherever it is: what its settings hold, to give the next launch (LoadScanner).
        private static Action<MemorySettingsStore> EndTheApp()
        {
            Dictionary<string, string> settings = ScanTestScene.Settings.Keys.ToDictionary(k => k, k => ScanTestScene.Settings.GetString(k));
            ScanTestScene.Unload();
            return store =>
            {
                foreach (KeyValuePair<string, string> pair in settings) store.SetString(pair.Key, pair.Value);
            };
        }

        /// Moves the camera until the server holds a keyframe of <paramref name="session"/>.
        private IEnumerator Walk(ScanApp app, string session)
        {
            Transform camera = CompanionRig.Instance.Camera.transform;
            yield return Until(() =>
            {
                camera.position += new Vector3(0f, 0f, 0.1f);
                return _server.Keyframes.Any(k => k.SessionId == session);
            }, "a keyframe; status: " + app.Capture.Status);
        }

        private MockScanServer.Upload[] UploadsOf(string session) =>
            _server.Uploads.Where(u => JsonText.TryGetString(u.Metadata ?? "", "sessionId", out string named) && named == session).ToArray();

        private string FinalizeBodyOf(string session) => _server.FinalizeBodies[Array.IndexOf(_server.Finalized, session)];

        private static void AssertNames(string finalizeBody, string glbFilename)
        {
            Assert.IsTrue(JsonText.TryGetString(finalizeBody, "glbFilename", out string named), finalizeBody);
            Assert.AreEqual(glbFilename, named);
        }

        private static void DeleteTag(ScanApp app, string tag)
        {
            app.ShowTagForTests(tag);
            Tap(app, "Tag", "Delete");
            Tap(app, "Tag", "Delete"); // the second press deletes
        }

        private static void PressWithdraw(ScanApp app)
        {
            Tap(app, "Main", "Withdraw");
            Tap(app, "Main", "Withdraw"); // the second press withdraws
        }

        private static void Tap(ScanApp app, string page, string button) =>
            app.ButtonsByPage()[page].Single(b => b.name == button).onClick.Invoke();

        private static IEnumerator Until(Func<bool> condition, string what, float seconds = 20f)
        {
            float deadline = Time.realtimeSinceStartup + seconds;
            while (!condition())
            {
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("timed out waiting for " + what);
                yield return null;
            }
        }
    }
}

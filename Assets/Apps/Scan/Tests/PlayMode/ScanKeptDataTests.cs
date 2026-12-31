using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Companion.Capture;
using Companion.Capture.Tests.PlayMode;
using Companion.Core.Auth;
using Companion.Core.Devices;
using Companion.Core.Net;
using Companion.Core.Settings;
using Companion.Core.Tests.PlayMode;
using Companion.Core.UI;
using Companion.Core.XR;
using Companion.Perception;
using Companion.Perception.Scene;
using Companion.Perception.Tagging;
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
        private ScreenTestSurface _surface;

        public override void Setup()
        {
            base.Setup();
            _root = Path.Combine(Path.GetTempPath(), "companion-scan-kept-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            DetectionPinner.SessionsRootForTests = _root;
            ScanCapture.SessionsRootForTests = _root;
            _queueBefore = ScanCapture.QueueFolderForTests;
            ScanCapture.QueueFolderForTests = Path.Combine(_root, KeyframeQueue.FolderName);
            ScanCapture.SleepTimeoutForTests = _ => { };
            ScanCapture.WaitingRetrySecondsForTests = 600f; // only the test asks again
            _server = new MockScanServer();
        }

        public override void TearDown()
        {
            ScanTestScene.Unload();
            WorldUi.ScreenForTests = null;
            _surface?.Release();
            _surface = null;
            ScanCapture.WaitingRetrySecondsForTests = null;
            ScanCapture.SleepTimeoutForTests = null;
            ScanCapture.QueueFolderForTests = _queueBefore;
            DetectionPinner.SessionsRootForTests = null;
            ScanCapture.SessionsRootForTests = null;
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
        public IEnumerator AScanWithoutAPhoto_IsNotCalledSaved()
        {
            yield return LoadScanner();
            ScanApp app = ScanTestScene.App();
            void StopAtOnce()
            {
                if (app.Capture.CurrentPhase == ScanCapture.Phase.Recording) app.Capture.StopScan();
            }
            app.Capture.Changed += StopAtOnce;
            app.Capture.StartScan();
            yield return Until(() => app.Pinner.Export == DetectionPinner.ExportStep.Uploaded && app.Capture.CurrentPhase == ScanCapture.Phase.Idle,
                               "the scan to be stopped", 30f);
            app.Capture.Changed -= StopAtOnce;
            Assert.AreEqual(0, app.Capture.Gate.Sent, "the scan has no photo");
            Assert.AreEqual(0, app.Capture.Gate.Waiting);
            app.NoticeForTests(null);
            Assert.AreEqual("NO PHOTOS", app.Status.Badge);
            Assert.AreEqual("no photos in this scan", app.Status.Value(ScanStatusView.Upload));
            StringAssert.Contains(ScanApp.EmptyScanMessage, app.Status.Notice);
            CollectionAssert.DoesNotContain(app.Feedback.History, ScanCue.ScanUploaded, "no sound of success");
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
            // Held for longer than a record waits for a server that does not answer.
            held.SavedAtUtc = DateTime.UtcNow.AddDays(-PendingFinalizeStore.MaxUnansweredDays - 6);
            ScanCapture.Pending.Put(held);

            _server.HoldSessions = true; // the scan the Allow starts records nothing yet
            Tap(app, "Main", "Start");
            Tap(app, "Consent", "Allow");

            Assert.Less((DateTime.UtcNow - ScanCapture.Pending.Find(earlier).SavedAtUtc).TotalDays, 1.0);
            _server.HoldSessions = false;
            yield return Until(() => app.Capture.CurrentPhase == ScanCapture.Phase.Recording, "the allowed scan to record");
        }

        [UnityTest]
        public IEnumerator SigningIn_LeavesAWaitingScanItsTypedServer_AndItGoesThere()
        {
            // It was held as another account's scan, though the server and its key were the same, for as long as the person
            // stayed signed in.
            yield return LoadWithTheServerTyped();
            ScanApp app = ScanTestScene.App();
            app.Pinner.detect = false;
            ScanConsent.Grant(app.Capture.ServerAddress);
            _server.FailNextScanUploads(UploadPolicy.Attempts); // Stop's upload fails: the scan waits
            string session = null;
            yield return RecordAndStop(app, s => session = s);
            Assert.IsNotNull(ScanCapture.Pending.Find(session));

            yield return SignIn(app);
            yield return Until(() => ScanCapture.Pending.Find(session) == null, "the waiting scan to go to its server", 30f);
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized);
            Assert.IsNull(app.Capture.HeldUploads);
        }

        [UnityTest]
        public IEnumerator Withdraw_AfterSigningIn_DeletesTheScanOnItsTypedServer()
        {
            // It said so, and had sent the server nothing.
            yield return LoadWithTheServerTyped();
            ScanApp app = ScanTestScene.App();
            app.Pinner.detect = false;
            ScanConsent.Grant(app.Capture.ServerAddress);
            string session = null;
            yield return RecordAndStop(app, s => session = s);
            string model = UploadsOf(session).Single().StoredName;

            yield return SignIn(app);
            PressWithdraw(app);
            yield return Until(() => app.Capture.CurrentPhase == ScanCapture.Phase.Idle, "the withdrawal");
            CollectionAssert.AreEqual(new[] { session }, _server.Deleted);
            CollectionAssert.AreEqual(new[] { model }, _server.DeletedScans);
            yield return Until(() => Message(app) == "consent withdrawn: the session's frames and the scan's model are deleted on the server",
                               "the panel to say so; it says " + Message(app), 2f);
        }

        [UnityTest]
        public IEnumerator AfterARelaunch_WithdrawStopsWhatWaits_AndDeletesItOnTheDeviceAndTheServer()
        {
            yield return LoadWithTheServerTyped();
            ScanApp app = ScanTestScene.App();
            app.Pinner.detect = false;
            string server = app.Capture.ServerAddress;
            ScanConsent.Grant(server);
            _server.FailNextScanUploads(1000); // the scan's model waits on the device
            string session = null;
            yield return RecordAndStop(app, s => session = s);
            string folder = Path.Combine(_root, session);
            Assert.IsTrue(Directory.Exists(folder));

            yield return LoadWithTheServerTyped(EndTheApp());
            app = ScanTestScene.App();
            yield return Until(() => !app.Capture.IsSendingKept, "the launch's try to fail", 30f);
            Assert.IsNotNull(ScanCapture.Pending.Find(session)?.ModelFile);
            UnityEngine.UI.Button withdraw = app.ButtonsByPage()["Main"].Single(b => b.name == "Withdraw");
            Assert.IsTrue(withdraw.interactable, "it can be withdrawn while the app still sends it");
            Tap(app, "Main", "Withdraw");
            StringAssert.Contains("for the scan of ", Message(app), "no scan is on screen, so the panel says which one goes");
            Tap(app, "Main", "Withdraw");
            Assert.IsTrue(ScanConsent.IsHeld(server));
            Assert.IsNull(ScanCapture.Pending.Find(session));
            yield return Until(() => app.Capture.CurrentPhase == ScanCapture.Phase.Idle, "the withdrawal");
            CollectionAssert.AreEqual(new[] { session }, _server.Deleted);
            Assert.IsFalse(Directory.Exists(folder), "its files on the device are gone too");
            Assert.IsEmpty(_server.Uploads);
            Assert.IsEmpty(_server.Finalized);
            yield return Until(() => !withdraw.interactable, "Withdraw to have nothing left", 2f);
        }

        [UnityTest]
        public IEnumerator WhileAScanIsHeld_ARefusedStart_AndARefusedDelete_AreStillSaid()
        {
            // The held scan's line stood in their place.
            yield return LoadWithTheServerTyped(_ => ScanCapture.Pending.Put(HeldScan("sess-held")));
            ScanApp app = ScanTestScene.App();
            app.Pinner.detect = false;
            ScanConsent.Grant(app.Capture.ServerAddress);
            Assert.IsNotNull(app.Capture.HeldUploads);
            var refusal = new MockScanServer.Stranger(400, "{\"error\":\"Not today\"}", "application/json");
            _server.AnswerAs(refusal, call => call == "POST /sessions");
            Tap(app, "Main", "Start");
            yield return Until(() => app.Capture.Status.StartsWith("could not open a session"), "Start to be refused");
            yield return Until(() => app.Status.Notice.Contains("could not open a session"), "the panel to say why; it says " + Message(app), 2f);
            StringAssert.Contains(app.Capture.HeldUploads, app.Status.Notice);

            _server.AnswerAs(null);
            yield return RecordAndStop(app, _ => { });
            _server.AnswerAs(refusal, call => call.StartsWith("DELETE "));
            PressWithdraw(app);
            yield return Until(() => app.Capture.CurrentPhase == ScanCapture.Phase.Idle, "the withdrawal");
            yield return Until(() => app.Status.Notice.Contains("the server refused the delete of"), "the panel to say so; it says " + Message(app), 2f);
        }

        [UnityTest]
        public IEnumerator ScansHeldOnTheDevice_AreCountedInSettings_AndCanBeDeletedThere()
        {
            // Nothing in the app deleted them, and eight of them refused every new scan.
            const string held = "sess-held";
            string folder = Path.Combine(_root, held);
            yield return LoadWithTheServerTyped(_ =>
            {
                PendingFinalize scan = HeldScan(held);
                var queue = new KeyframeQueue(ScanCapture.QueueFolderForTests);
                Assert.IsTrue(queue.TryAdd(scan.Server, held, 0, new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }, "{\"index\":0}", null, out string why), why);
                scan.QueuedFrames = 1;
                scan.ModelFile = "scan.glb";
                ScanCapture.Pending.Put(scan);
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "scan.glb"), "glTF");
            });
            ScanApp app = ScanTestScene.App();
            app.Pinner.detect = false;
            ScanConsent.Grant(app.Capture.ServerAddress);
            string last = null;
            yield return RecordAndStop(app, s => last = s);
            Assert.IsNotNull(app.Capture.HeldUploads);
            app.ShowForTests("Settings");
            yield return Until(() => app.Panel.Body.text.Contains("1 scan"), "Settings to count it", 2f);
            StringAssert.DoesNotContain(held, app.Panel.Body.text, "it may be another person's");

            UnityEngine.UI.Button delete = app.ButtonsByPage()["Settings"].SingleOrDefault(b => b.name == "DeleteHeld");
            Assert.IsNotNull(delete, "a button that deletes held scans");
            Assert.IsTrue(delete.gameObject.activeInHierarchy);
            delete.onClick.Invoke();
            Assert.IsNotNull(ScanCapture.Pending.Find(held), "the first press only asks");
            delete.onClick.Invoke();
            Assert.IsNull(ScanCapture.Pending.Find(held));
            Assert.AreEqual(0, new KeyframeQueue(ScanCapture.QueueFolderForTests).Count());
            Assert.IsFalse(Directory.Exists(folder));
            Assert.IsNull(app.Capture.HeldUploads);
            // It may be another person's: no server is asked to delete it, now or later.
            Assert.IsEmpty(ScanCapture.Withdrawals.All());
            yield return Until(() => !delete.gameObject.activeInHierarchy, "the button to go with the last held scan", 2f);

            Assert.IsTrue(app.Capture.CanWithdraw, "the last scan is as it was");
            Assert.AreEqual(last, app.Capture.SessionId);
            Assert.IsEmpty(_server.Deleted);
        }

        /// Each start uses the typed server until the Portal has said where the account's is, and the account's own scans
        /// count as held meanwhile: one of 91 days lost its record and its photos there, untried.
        [UnityTest]
        public IEnumerator AHeldScan_IsNotGivenUpForItsAge_UntilTheServerOfTheSignInKeptIsFound([Values] bool thePortalAnswers)
        {
            yield return LoadWithTheSignInKept(() =>
            {
                foreach (PendingFinalize scan in new[] { ScanOfTheAccount("sess-own", 91), HeldScan("sess-other") })
                {
                    var queue = new KeyframeQueue(ScanCapture.QueueFolderForTests);
                    Assert.IsTrue(queue.TryAdd(scan.Server, scan.SessionId, 0, new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }, "{\"index\":0}", null, out string why), why);
                    scan.QueuedFrames = 1;
                    scan.SavedAtUtc = DateTime.UtcNow.AddDays(-91);
                    ScanCapture.Pending.Put(scan);
                }
            }, thePortalAnswers ? null : FakePortal.NoAnswer());
            ScanApp app = ScanTestScene.App();
            void AssertBothKept(string when)
            {
                CollectionAssert.AreEquivalent(new[] { "sess-own", "sess-other" }, ScanCapture.Pending.All().Select(s => s.SessionId), when);
                Assert.AreEqual(2, new KeyframeQueue(ScanCapture.QueueFolderForTests).Count(), when);
            }
            AssertBothKept("while the server is looked up");
            // The retry on the account's server says what it gave up before it tries what is left.
            PendingFinalize own = null;
            app.Capture.Changed += () =>
            {
                if (app.Capture.ServerAddress == PortalWithScanServers.Server && ScanCapture.Pending.Find("sess-other") == null)
                    own = own ?? ScanCapture.Pending.Find("sess-own");
            };
            ScanTestScene.ScanServers.ReleaseLookups();
            if (!thePortalAnswers)
            {
                yield return Until(() => app.AccountServerProblemForTests != null, "the look-up to fail");
                app.Capture.RetryPendingNow();
                yield return Until(() => !app.Capture.IsSendingKept, "the retry to end");
                AssertBothKept("while the Portal does not answer");
                app.LookupTimePassesForTests(ScanApp.LookupAgainFirstSeconds);
            }
            yield return Until(() => app.ScanServerFromAccountForTests, "the account's Scan server");
            Assert.IsNotNull(own, "this account's scan is left for its try");
            Assert.IsNull(ScanCapture.Pending.Find("sess-other"), "the rule holds again for a scan that is not this account's");
        }

        /// The panel asked about one scan, and the second press deleted another one, on the server found meanwhile.
        [UnityTest]
        public IEnumerator Withdraw_AsksAgain_WhenTheAccountsServerIsFoundBetweenItsPresses()
        {
            PendingFinalize typed = ScanOfTheAccount("sess-typed", 3), own = ScanOfTheAccount("sess-own", 1);
            typed.Owner = ScanQueueOwner.Public;
            typed.Server = ScanTestScene.TestServer;
            yield return LoadWithTheSignInKept(() =>
            {
                ScanCapture.Withdrawable.Put(typed);
                ScanCapture.Withdrawable.Put(own);
            });
            ScanApp app = ScanTestScene.App();
            Tap(app, "Main", "Withdraw");
            Assert.IsTrue(app.WithdrawArmedForTests);
            Assert.AreEqual(ScanApp.WithdrawArmedEarlierNotice(typed.StartedAtUtc), Message(app));

            ScanTestScene.ScanServers.ReleaseLookups();
            yield return Until(() => app.ScanServerFromAccountForTests, "the account's Scan server", 3f);
            Assert.IsFalse(app.WithdrawArmedForTests, "another server puts it back");
            Tap(app, "Main", "Withdraw");
            Assert.IsEmpty(ScanCapture.Withdrawals.All(), "nothing is deleted that the panel did not name");
            Assert.AreEqual(ScanApp.WithdrawArmedEarlierNotice(own.StartedAtUtc), Message(app), "it names the scan it is for now");
        }

        [UnityTest]
        public IEnumerator Withdraw_AsksAgain_WhenItWouldDeleteAnotherScanThanItNamed()
        {
            PendingFinalize named = HeldScan("sess-named"), other = HeldScan("sess-before");
            yield return LoadWithTheServerTyped();
            ScanApp app = ScanTestScene.App();
            foreach (PendingFinalize scan in new[] { named, other })
            {
                scan.Owner = ScanQueueOwner.Public;
                scan.Server = app.Capture.ServerAddress;
                scan.StartedAtUtc = DateTime.UtcNow.AddDays(scan == named ? -1 : -3);
                ScanCapture.Withdrawable.Put(scan);
            }
            Tap(app, "Main", "Withdraw");
            ScanCapture.Withdrawable.Remove("sess-named"); // as when it is withdrawn from elsewhere
            Tap(app, "Main", "Withdraw");
            Assert.IsEmpty(ScanCapture.Withdrawals.All());
            Assert.IsNotNull(ScanCapture.Withdrawable.Find("sess-before"));
            Assert.IsTrue(app.WithdrawArmedForTests);
            Assert.AreEqual(ScanApp.WithdrawArmedEarlierNotice(other.StartedAtUtc), Message(app));
            Tap(app, "Main", "Withdraw");
            yield return Until(() => app.Capture.CurrentPhase == ScanCapture.Phase.Idle, "the withdrawal");
            Assert.IsNull(ScanCapture.Withdrawable.Find("sess-before"), "asked for by name, it goes");
        }

        [UnityTest]
        public IEnumerator DeleteHeld_AsksAgain_WhenTheServerChanges_OrMoreIsHeldByTheSecondPress()
        {
            yield return LoadWithTheServerTyped(_ => ScanCapture.Pending.Put(HeldScan("sess-held")));
            ScanApp app = ScanTestScene.App();
            app.ShowForTests("Settings");
            yield return Until(() => app.ButtonsByPage()["Settings"].Any(b => b.name == "DeleteHeld"), "Delete held", 2f);
            IconButton delete = app.ButtonsByPage()["Settings"].Single(b => b.name == "DeleteHeld").GetComponent<IconButton>();
            Tap(app, "Settings", "DeleteHeld");
            Assert.AreEqual(ScanApp.ConfirmDeleteHeldLabel, delete.Label.text);

            ScanCapture.Pending.Put(HeldScan("sess-later"));
            Tap(app, "Settings", "DeleteHeld");
            Assert.AreEqual(2, ScanCapture.Pending.All().Count, "it asked about one of them");
            StringAssert.Contains("This deletes 2 held scans from this device", app.Panel.Body.text);

            // The account's Scan server takes the typed one's place.
            ScanTestScene.ScanServers.Apps.Add(PortalWithScanServers.App(PortalWithScanServers.Server));
            ScanTestScene.Portal.PickedMemory = PortalWithScanServers.Device;
            app.Account.SignIn.Begin();
            yield return Until(() => app.Account.SignIn.State == DeviceSignInState.ShowingCode, "the code");
            ScanTestScene.ScanServers.HoldLookups = true;
            ScanTestScene.Portal.Approve();
            yield return Until(() => ScanTestScene.ScanServers.HeldLookups > 0, "the look-up");
            app.ShowForTests("Settings");
            Tap(app, "Settings", "DeleteHeld");
            Assert.AreEqual(ScanApp.ConfirmDeleteHeldLabel, delete.Label.text);
            ScanTestScene.ScanServers.ReleaseLookups();
            yield return Until(() => app.ScanServerFromAccountForTests, "the account's Scan server", 3f);
            Assert.AreEqual("Delete held", delete.Label.text);
            Tap(app, "Settings", "DeleteHeld");
            Assert.AreEqual(2, ScanCapture.Pending.All().Count, "the first press for this server only asks");
            Tap(app, "Settings", "DeleteHeld");
            Assert.IsEmpty(ScanCapture.Pending.All());
        }

        [UnityTest]
        public IEnumerator WhatEarlierVersionsKept_ForTheTypedServer_StillGoesThere()
        {
            yield return LoadWithTheServerTyped();
            ScanApp app = ScanTestScene.App();
            app.Pinner.detect = false;
            string server = app.Capture.ServerAddress;
            ScanConsent.Grant(server);
            yield return SignIn(app);
            // Until 2026-12-29 nothing noted an owner, and then the account signed in was part of it for two days.
            PortalSignIn portal = app.Account.Portal;
            string account = ScanQueueOwner.Portal(portal.Origin, portal.Subject, "direct." + ScanQueueOwner.Configured(""));
            var scans = new List<string>();
            var withdrawn = new List<string>();
            foreach (string owner in new[] { null, account })
            {
                scans.Add(_server.PlantSession());
                ScanCapture.Pending.Put(new PendingFinalize
                {
                    Owner = owner, SessionId = scans.Last(), Server = server, Stage = PendingStage.Finalizing, SavedAtUtc = DateTime.UtcNow,
                });
                withdrawn.Add(_server.PlantSession());
                ScanCapture.Withdrawals.Put(new PendingDelete
                {
                    Owner = owner, Kind = WithdrawnKind.Session, Name = withdrawn.Last(), SessionId = withdrawn.Last(), Server = server, SavedAtUtc = DateTime.UtcNow,
                });
            }
            Assert.IsNull(app.Capture.HeldUploads);

            app.Capture.RetryPendingNow();
            yield return Until(() => ScanCapture.Pending.All().Count == 0 && ScanCapture.Withdrawals.All().Count == 0, "all of it to go", 30f);
            CollectionAssert.AreEquivalent(scans, _server.Finalized);
            CollectionAssert.AreEquivalent(withdrawn, _server.Deleted);
            Assert.IsNull(app.Capture.WithdrawalStatus);
        }

        [UnityTest]
        public IEnumerator DeleteHeld_CoversNoOtherButton_AndThePageStillShowsItsText(
            [Values("desktop", "Quest", "Aura", "phone upright", "phone sideways")] string on, [Values] bool detect)
        {
            const int Long = ScreenTestSurface.PhoneLongSide, Short = ScreenTestSurface.PhoneShortSide;
            if (on.StartsWith("phone"))
            {
                bool upright = on == "phone upright";
                WorldUi.ScreenForTests = _surface = new ScreenTestSurface(upright ? Short : Long, upright ? Long : Short, ScreenTestSurface.PhonePixelsPerDp);
            }
            CompanionDevice device = on == "desktop" ? CompanionDevice.Editor : on == "Quest" ? CompanionDevice.Quest3
                : on == "Aura" ? CompanionDevice.XrealAura : CompanionDevice.AndroidPhone;
            yield return ScanTestScene.Load(device, ScanTestScene.TestServer, _ => ScanCapture.Pending.Put(HeldScan("sess-another-person")));
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            app.Pinner.backend = detect ? DetectionPinner.Backend.Detect : DetectionPinner.Backend.Infer;
            string page = on == "Quest" || on == "Aura" ? "Connection" : "Settings"; // a wrist's Settings page has no text
            UnityEngine.UI.Button[] Shown() => app.ButtonsByPage()[page].Where(b => b.gameObject.activeInHierarchy).ToArray();
            app.ShowForTests(page);
            yield return null;
            string[] without = Shown().Where(b => b.name != "DeleteHeld").Select(b => b.name).ToArray();
            PendingFinalize typed = HeldScan("sess-held");
            typed.Owner = ScanQueueOwner.Public; // for another Scan server
            ScanCapture.Pending.Put(typed);
            app.ShowForTests(page);
            yield return Until(() => app.Panel.Body.text.Contains("made for another Scan server"), "the panel's own refresh");
            Canvas.ForceUpdateCanvases();

            UnityEngine.UI.Button[] shown = Shown();
            Assert.AreEqual(1, shown.Count(b => b.name == "DeleteHeld"), string.Join(", ", shown.Select(b => b.name)));
            CollectionAssert.IsSubsetOf(without, shown.Select(b => b.name).ToArray());
            RectTransform content = app.Panel.Content;
            Rect Box(Component c)
            {
                var t = (RectTransform)c.transform;
                Vector2 a = content.InverseTransformPoint(t.TransformPoint(t.rect.min)), b = content.InverseTransformPoint(t.TransformPoint(t.rect.max));
                return Rect.MinMaxRect(a.x, a.y, b.x, b.y);
            }
            for (int i = 0; i < shown.Length; i++)
            {
                Rect box = Box(shown[i]);
                Assert.GreaterOrEqual(box.xMin, content.rect.xMin - 0.5f, shown[i].name);
                Assert.LessOrEqual(box.xMax, content.rect.xMax + 0.5f, shown[i].name);
                for (int j = 0; j < i; j++) Assert.IsFalse(box.Overlaps(Box(shown[j])), shown[i].name + " covers " + shown[j].name);
                if (shown[i].name == "DeleteHeld") ScanTestScene.AssertAllShown(shown[i].GetComponent<IconButton>().Label);
            }
            StringAssert.Contains("1 scan made with a Companion Account", app.Panel.Body.text);
            StringAssert.Contains("1 scan made for another Scan server", app.Panel.Body.text);
            ScanTestScene.AssertAllShown(app.Panel.Body);

            // Moving to another page puts the first press back.
            UnityEngine.UI.Button delete = shown.Single(b => b.name == "DeleteHeld");
            delete.onClick.Invoke();
            StringAssert.Contains("This deletes 2 held scans from this device", app.Panel.Body.text);
            ScanTestScene.AssertAllShown(app.Panel.Body);
            ScanTestScene.AssertAllShown(delete.GetComponent<IconButton>().Label);
            app.ShowForTests("Main");
            app.ShowForTests(page);
            Assert.AreEqual("Delete held", delete.GetComponent<IconButton>().Label.text);
            Assert.AreEqual(2, ScanCapture.Pending.All().Count);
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
            yield return Until(() => !app.Status.Notice.Contains("your changes are kept on this device"),
                               "the panel to stop saying that they wait", 2f);
        }

        [UnityTest]
        public IEnumerator ATagDeletedWhileKeyframesWait_ThatTheDeviceCannotKeep_SaysSo_AndGoesWithTheNextChange()
        {
            yield return LoadScanner();
            ScanApp app = ScanTestScene.App();
            string session = null, chair = null, table = null;
            yield return StopWithAKeyframeWaiting(app, s => session = s, () =>
            {
                chair = app.Pinner.AddManualTag("chair", new Vector3(0f, 0f, 1f), Vector3.up);
                table = app.Pinner.AddManualTag("table", new Vector3(1f, 0f, 1f), Vector3.up);
            });

            // The scans' folder cannot be written: it is below a file.
            string file = Path.Combine(_root, "not-a-folder");
            File.WriteAllText(file, "");
            DetectionPinner.SessionsRootForTests = Path.Combine(file, "scans");
            DeleteTag(app, chair);
            yield return Until(() => app.Status.Notice.Contains("your changes are not saved yet"), "the panel to say so", 2f);
            Assert.IsNull(ScanCapture.Pending.Find(session).ModelFile, "nothing is owed that the app could not read again");
            Assert.IsTrue(app.Pinner.HasUnsavedEdits);

            DetectionPinner.SessionsRootForTests = _root;
            DeleteTag(app, table);
            string owed = ScanCapture.Pending.Find(session).ModelFile;
            Assert.IsNotNull(owed, "both changes are owed to the server");
            Assert.IsTrue(app.Pinner.TryRead(session, owed, out _, out string sidecar));
            StringAssert.DoesNotContain("\"chair\"", sidecar);
            StringAssert.DoesNotContain("\"table\"", sidecar);
        }

        [UnityTest]
        public IEnumerator ATagDeletedWhileItsServerIsHeld_GoesOnceSendingIsAllowedAgain()
        {
            // No button holds a server whose last scan can still be changed: Withdraw holds it, and then the last scan is the
            // withdrawn one. The app keeps to its answer all the same.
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
            Assert.AreEqual("CHANGES WAIT", app.Status.Badge, "the scan itself is saved");
            Assert.AreEqual(StatusTone.Busy, app.Status.BadgeTone);
            Assert.AreEqual("saved; last changes not sent yet", app.Status.Value(ScanStatusView.Upload));

            ScanConsent.Grant(app.Capture.ServerAddress);
            yield return Until(() => _server.DeletedScans.Length > 0, "the change, its finalize, then the first copy's delete", 30f);
            MockScanServer.Upload changed = UploadsOf(session).Last();
            StringAssert.DoesNotContain("\"chair\"", changed.Metadata);
            AssertNames(_server.FinalizeBodies.Last(), changed.StoredName);
            CollectionAssert.AreEqual(new[] { first }, _server.DeletedScans);
            yield return Until(() => app.Status.Badge == "SAVED" && app.Status.Notice.StartsWith("your changes are saved in the scan"),
                               "the panel to say that the changes are saved; it says " + app.Status.Badge + ": " + app.Status.Notice, 2f);
        }

        [UnityTest]
        public IEnumerator AChangeTheServerWillNotTake_IsNotShownAsSaved_AndGoesWithTheNextChange([Values] bool keptFirst)
        {
            yield return LoadScanner();
            ScanApp app = ScanTestScene.App();
            string session = null, chair = null, table = null;
            yield return RecordAndStop(app, s => session = s, () =>
            {
                chair = app.Pinner.AddManualTag("chair", new Vector3(0f, 0f, 1f), Vector3.up);
                table = app.Pinner.AddManualTag("table", new Vector3(1f, 0f, 1f), Vector3.up);
            });

            if (keptFirst) ScanConsent.Hold(app.Capture.ServerAddress); // so the change is kept on the device
            else _server.ScanUploadStatus = 413; // refused as it is sent
            DeleteTag(app, chair);
            if (keptFirst)
            {
                Assert.IsNotNull(ScanCapture.Pending.Find(session)?.ModelFile);
                _server.ScanUploadStatus = 413;
                ScanConsent.Grant(app.Capture.ServerAddress);
            }
            yield return Until(() => !app.Capture.IsResaving && ScanCapture.Pending.Find(session) == null, "the change to be given up", 30f);
            yield return Until(() => app.Status.Badge == "NOT UPDATED", "the badge to say so; it says " + app.Status.Badge, 2f);
            Assert.AreEqual(StatusTone.Bad, app.Status.BadgeTone);
            Assert.AreEqual("saved; last changes not in it", app.Status.Value(ScanStatusView.Upload));
            app.ShowTagForTests(table);
            yield return new WaitForSecondsRealtime(1f); // longer than the panel takes to show it
            Assert.AreEqual("NOT UPDATED", app.Status.Badge, "where the next change is made too");

            _server.ScanUploadStatus = 0;
            DeleteTag(app, table);
            yield return Until(() => _server.DeletedScans.Length > 0, "both changes, their finalize, then the first copy's delete", 30f);
            MockScanServer.Upload changed = UploadsOf(session).Last();
            StringAssert.DoesNotContain("\"chair\"", changed.Metadata);
            StringAssert.DoesNotContain("\"table\"", changed.Metadata);
            AssertNames(LastFinalizeBodyOf(session), changed.StoredName);
            yield return Until(() => app.Status.Badge == "SAVED", "the badge to say that they are saved", 2f);
        }

        [UnityTest]
        public IEnumerator AScanTheServerRefusedAtStop_IsNotShownAsSaved_WhileItsChangedModelWaits()
        {
            yield return LoadScanner();
            ScanApp app = ScanTestScene.App();
            _server.ScanUploadStatus = 413; // so the session is finalized without a model
            string session = null, chair = null;
            yield return RecordAndStop(app, s => session = s, () => chair = app.Pinner.AddManualTag("chair", new Vector3(0f, 0f, 1f), Vector3.up));
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized);

            _server.ScanUploadStatus = 0;
            _server.FailNextScanUploads(UploadPolicy.Attempts);
            DeleteTag(app, chair);
            yield return Until(() => !app.Capture.IsResaving && ScanCapture.Pending.Find(session)?.ModelFile != null, "the scan's upload to fail", 30f);
            yield return new WaitForSecondsRealtime(1f); // longer than the panel takes to show it
            Assert.AreEqual("NOT SAVED", app.Status.Badge);
            StringAssert.DoesNotContain("saved", app.Status.Value(ScanStatusView.Upload));
        }

        [UnityTest]
        public IEnumerator AChangeRefusedWhileATagsPageIsOpen_IsShownAsLeftOut([Values] bool kept)
        {
            yield return LoadScanner();
            ScanApp app = ScanTestScene.App();
            string session = null, chair = null, table = null;
            yield return RecordAndStop(app, s => session = s, () =>
            {
                chair = app.Pinner.AddManualTag("chair", new Vector3(0f, 0f, 1f), Vector3.up);
                table = app.Pinner.AddManualTag("table", new Vector3(1f, 0f, 1f), Vector3.up);
            });
            _server.ScanUploadStatus = 413;
            if (kept) ScanConsent.Hold(app.Capture.ServerAddress); // so the change waits on the device
            DeleteTag(app, chair);
            Assert.AreEqual(!kept, app.Capture.IsResaving);
            app.ShowTagForTests(table);
            if (kept)
            {
                yield return Until(() => app.Status.Badge == "CHANGES WAIT", "the badge to say that the change waits", 2f);
                ScanConsent.Grant(app.Capture.ServerAddress);
            }
            yield return Until(() => !app.Capture.IsResaving && ScanCapture.Pending.Find(session) == null, "the change to be refused", 30f);
            yield return new WaitForSecondsRealtime(1f); // longer than the panel takes to show it
            Assert.AreEqual("NOT UPDATED", app.Status.Badge);
            Assert.IsTrue(app.Pinner.Rename(table, "desk"));
            yield return new WaitForSecondsRealtime(1f);
            Assert.AreEqual("NOT UPDATED", app.Status.Badge, "whatever else is changed there");
        }

        [UnityTest]
        public IEnumerator AChangeStillAtItsTagsPage_IsNotShownAsLeftOut([Values] bool afterOneThatWaits)
        {
            yield return LoadScanner();
            ScanApp app = ScanTestScene.App();
            string session = null, chair = null, table = null;
            yield return RecordAndStop(app, s => session = s, () =>
            {
                chair = app.Pinner.AddManualTag("chair", new Vector3(0f, 0f, 1f), Vector3.up);
                table = app.Pinner.AddManualTag("table", new Vector3(1f, 0f, 1f), Vector3.up);
            });
            yield return Until(() => app.Status.Badge == "SAVED", "the badge to say that the scan is saved", 2f);

            if (afterOneThatWaits)
            {
                ScanConsent.Hold(app.Capture.ServerAddress);
                DeleteTag(app, table); // so it is kept on the device
            }
            app.ShowTagForTests(chair);
            Assert.IsTrue(app.Pinner.Rename(chair, "armchair"));
            if (afterOneThatWaits)
            {
                yield return Until(() => app.Status.Badge == "CHANGES WAIT", "the badge to say that the change waits", 2f);
                ScanConsent.Grant(app.Capture.ServerAddress);
                yield return Until(() => ScanCapture.Pending.Find(session) == null, "that one to go up", 30f);
                Assert.AreEqual(2, UploadsOf(session).Length);
            }
            yield return new WaitForSecondsRealtime(1f); // longer than the panel takes to show it
            Assert.IsTrue(app.Pinner.HasUnsavedEdits);
            Assert.AreEqual("SAVED", app.Status.Badge, "it goes when the page closes");
        }

        [UnityTest]
        public IEnumerator ARoomObjectsPageLeftOpenOverAScan_DoesNotMakeThatReadAsLeftOut()
        {
            yield return LoadScanner();
            ScanApp app = ScanTestScene.App();
            app.Pinner.Book.SetVolume("volume-1", "table", "TABLE", new OrientedBox(new Vec3(0, 0.4, 1), Quat.Identity, new Vec3(1, 0.8, 0.6)), 0);
            yield return RecordAndStop(app, _ => { }, () => app.Pinner.AddManualTag("chair", new Vector3(0f, 0f, 1f), Vector3.up));
            yield return Until(() => app.Status.Badge == "SAVED", "the badge to say that the first scan is saved", 2f);
            Assert.Greater(app.Pinner.EditCount, 0);

            _server.HoldSessions = true; // the page is opened before the next scan records
            app.Capture.StartScan();
            app.ShowTagForTests(TagBook.VolumeKey("volume-1"));
            _server.HoldSessions = false;
            yield return Until(() => app.Capture.CurrentPhase == ScanCapture.Phase.Recording, "the session to open");
            yield return Walk(app, app.Capture.SessionId);
            app.Capture.StopScan(); // as a scan that reaches its most keyframes stops, with the page open
            yield return Until(() => app.Capture.CurrentPhase == ScanCapture.Phase.Idle, "the scan to be stopped", 30f);
            yield return new WaitForSecondsRealtime(1f); // longer than the panel takes to show it
            Assert.AreEqual("Tag", app.Page);
            Assert.AreEqual("SAVED", app.Status.Badge);
        }

        [UnityTest]
        public IEnumerator AScanTheServerRefusesTwice_IsNotSaidToGoLater()
        {
            yield return LoadScanner();
            ScanApp app = ScanTestScene.App();
            string session = null, chair = null;
            yield return StopWithAKeyframeWaiting(app, s => session = s, () =>
            {
                chair = app.Pinner.AddManualTag("chair", new Vector3(0f, 0f, 1f), Vector3.up);
                _server.ScanUploadStatus = 413; // Stop's upload is refused
            });
            yield return Until(() => app.Status.Value(ScanStatusView.Upload) == "not finalized", "the row to say so", 2f);

            DeleteTag(app, chair); // kept on the device, as the keyframe goes first
            Assert.IsNotNull(ScanCapture.Pending.Find(session)?.ModelFile);
            _server.FailNextKeyframes(0);
            app.Capture.RetryPendingNow();
            yield return Until(() => ScanCapture.Pending.Find(session) == null, "the keyframe, the refusal, then the finalize", 30f);
            yield return new WaitForSecondsRealtime(1f); // longer than the panel takes to show it
            StringAssert.EndsWith("; the scan's model could not be sent, and stays on this device", Message(app));
            Assert.AreEqual("NOT SAVED", app.Status.Badge);
            StringAssert.StartsWith("the scan's model was not uploaded: ", app.Status.Value(ScanStatusView.Upload));
        }

        [UnityTest]
        public IEnumerator DoneWithNothingChanged_WhileAChangeGoesUp_LeavesNoPromiseToSendMore()
        {
            yield return LoadScanner();
            ScanApp app = ScanTestScene.App();
            string chair = null, table = null;
            yield return RecordAndStop(app, _ => { }, () =>
            {
                chair = app.Pinner.AddManualTag("chair", new Vector3(0f, 0f, 1f), Vector3.up);
                table = app.Pinner.AddManualTag("table", new Vector3(1f, 0f, 1f), Vector3.up);
            });

            _server.HoldUploadReplies = true;
            DeleteTag(app, chair);
            yield return Until(() => _server.HeldUploadReplies == 1, "the change to go up");
            app.ShowTagForTests(table);
            Tap(app, "Tag", "Done");
            yield return Until(() => Message(app) == "your changes will be sent when the scan has finished saving", "the panel to say so", 2f);
            _server.HoldUploadReplies = false;
            yield return Until(() => !app.Capture.IsResaving, "the change's finalize");
            yield return Until(() => Message(app) == "your changes are saved in the scan", "the panel to say that; it says " + Message(app), 2f);
            Assert.AreEqual(2, _server.Uploads.Length, "nothing more was sent");
        }

        [UnityTest]
        public IEnumerator AChangeMadeAsTheOneBeforeItIsFinalized_IsNotShownAsSaved_WhileItGoesUp()
        {
            yield return LoadScanner();
            ScanApp app = ScanTestScene.App();
            string session = null, chair = null, table = null;
            yield return RecordAndStop(app, s => session = s, () =>
            {
                chair = app.Pinner.AddManualTag("chair", new Vector3(0f, 0f, 1f), Vector3.up);
                table = app.Pinner.AddManualTag("table", new Vector3(1f, 0f, 1f), Vector3.up);
            });
            yield return DeleteTagWhileUploadsFail(app, session, chair);

            _server.HoldScanDeletes = true;
            app.Capture.RetryPendingNow();
            yield return Until(() => _server.HeldScanDeletes == 1, "the change, its finalize, then the first copy's delete");
            DeleteTag(app, table);
            _server.HoldUploadReplies = true;
            _server.HoldScanDeletes = false;
            yield return Until(() => _server.HeldUploadReplies == 1, "the second change to go up");
            yield return new WaitForSecondsRealtime(1f); // longer than the panel takes to show it
            StringAssert.StartsWith("your last changes are kept on this device, and go to the server next", Message(app));
            Assert.AreEqual("CHANGES WAIT", app.Status.Badge);

            _server.HoldUploadReplies = false;
            yield return Until(() => Message(app) == "your changes are saved in the scan", "the panel to say that; it says " + Message(app), 30f);
            yield return Until(() => app.Status.Badge == "SAVED", "the badge to say so", 2f);
        }

        [UnityTest]
        public IEnumerator AChangeMadeWhileAnotherGoesUp_CountsFromWhenItWasMade()
        {
            // It goes only after the other, and the app can be away for hours meanwhile.
            yield return LoadScanner();
            ScanApp app = ScanTestScene.App();
            string session = null, chair = null, table = null;
            yield return RecordAndStop(app, s => session = s, () =>
            {
                chair = app.Pinner.AddManualTag("chair", new Vector3(0f, 0f, 1f), Vector3.up);
                table = app.Pinner.AddManualTag("table", new Vector3(1f, 0f, 1f), Vector3.up);
            });

            _server.HoldUploadReplies = true;
            DeleteTag(app, chair);
            yield return Until(() => _server.HeldUploadReplies == 1, "the first change to go up");
            DeleteTag(app, table);
            DateTime made = DateTime.UtcNow;
            yield return new WaitForSecondsRealtime(1.5f);
            _server.HoldScanDeletes = true;
            _server.HoldUploadReplies = false;
            yield return Until(() => _server.HeldScanDeletes == 1, "its finalize, then the first copy's delete");
            _server.FailNextFinalizes(1);
            _server.HoldScanDeletes = false;
            yield return Until(() => UploadsOf(session).Length == 3 && !app.Capture.IsResaving, "the second change to go up, and its finalize to fail", 30f);
            Assert.LessOrEqual(ScanCapture.Pending.Find(session).ChangedAtUtc.Value, made);
        }

        [UnityTest]
        public IEnumerator AKeptChange_WhatHoldsIt_IsWhatThePanelSays()
        {
            yield return LoadScanner();
            ScanApp app = ScanTestScene.App();
            string token = "";
            Assert.IsTrue(app.Capture.SetClient(ClientFor(_server, () => token)));
            string session = null, chair = null;
            yield return StopWithAKeyframeWaiting(app, s => session = s,
                                                  () => chair = app.Pinner.AddManualTag("chair", new Vector3(0f, 0f, 1f), Vector3.up));
            _server.RequiredToken = "a-session-token"; // the server asks for a sign-in, and the keyframe waits for that
            app.Capture.RetryPendingNow();
            yield return Until(() => app.Capture.ResaveAwaitsSignIn && !app.Capture.IsSendingKept, "the keyframe to be refused");
            DeleteTag(app, chair);
            yield return Until(() => Message(app) == "your changes are kept on this device, and go to the server once you sign in",
                               "the panel to say so", 2f);

            // Signed in, the keyframe goes up, and the change's own upload fails: what the capture says of it shows.
            token = "a-session-token";
            _server.FailNextKeyframes(0);
            _server.FailNextScanUploads(UploadPolicy.Attempts);
            app.Capture.RetryPendingNow();
            yield return Until(() => app.Capture.WaitingKeyframes == 0 && !app.Capture.IsSendingKept, "the keyframe, then the change's send to fail", 30f);
            Assert.IsNotNull(ScanCapture.Pending.Find(session)?.ModelFile);
            yield return Until(() => app.Status.Notice.StartsWith("not finalized yet: the scan's model waits on this device for the server ("),
                               "the panel to say so", 2f);
        }

        [UnityTest]
        public IEnumerator AChangeOwedAsALaterScanIsWithdrawn_GoesOnceThePersonAllowsSendingAgain()
        {
            yield return LoadWithTheServerTyped();
            ScanApp app = ScanTestScene.App();
            app.Pinner.detect = false;
            string server = app.Capture.ServerAddress;
            ScanConsent.Grant(server);
            string earlier = null, chair = null;
            yield return RecordAndStop(app, s => earlier = s, () => chair = app.Pinner.AddManualTag("chair", new Vector3(0f, 0f, 1f), Vector3.up));
            string first = UploadsOf(earlier).Single().StoredName;
            yield return DeleteTagWhileUploadsFail(app, earlier, chair);

            // The next scan is withdrawn as it records. That holds all that waits for the server, the earlier scan's change too.
            app.Capture.StartScan();
            yield return Until(() => app.Capture.CurrentPhase == ScanCapture.Phase.Recording, "the next session to open");
            string withdrawn = app.Capture.SessionId;
            PressWithdraw(app);
            yield return Until(() => app.Capture.CurrentPhase == ScanCapture.Phase.Idle && _server.Deleted.Contains(withdrawn), "the withdrawal");
            Assert.IsTrue(ScanConsent.IsHeld(server));
            app.Capture.RetryPendingNow();
            yield return new WaitForSecondsRealtime(1f);
            Assert.AreEqual(1, UploadsOf(earlier).Length, "it stays on the device");
            Assert.IsNotNull(ScanCapture.Pending.Find(earlier)?.ModelFile);

            // Start asks again, and the person allows it.
            Tap(app, "Main", "Start");
            Assert.AreEqual("Consent", app.Page);
            Tap(app, "Consent", "Allow");
            yield return Until(() => app.Capture.CurrentPhase == ScanCapture.Phase.Recording, "the allowed scan to record");
            yield return Walk(app, app.Capture.SessionId);
            app.Capture.StopScan();
            yield return Until(() => app.Capture.CurrentPhase == ScanCapture.Phase.Idle, "the scan to be stopped", 30f);
            app.Capture.RetryPendingNow();
            yield return Until(() => _server.DeletedScans.Length > 0, "the change, its finalize, then the first copy's delete", 30f);
            MockScanServer.Upload changed = UploadsOf(earlier).Last();
            StringAssert.DoesNotContain("\"chair\"", changed.Metadata);
            AssertNames(LastFinalizeBodyOf(earlier), changed.StoredName);
            CollectionAssert.AreEqual(new[] { first }, _server.DeletedScans);
            Assert.IsNull(ScanCapture.Pending.Find(earlier));
        }

        [UnityTest]
        public IEnumerator AScanRecordedWhileAnEarlierOnesChangeIsOwed_LeavesEachItsOwnTags()
        {
            yield return LoadScanner();
            ScanApp app = ScanTestScene.App();
            string earlier = null, chair = null;
            yield return RecordAndStop(app, s => earlier = s, () => chair = app.Pinner.AddManualTag("chair", new Vector3(0f, 0f, 1f), Vector3.up));
            string first = UploadsOf(earlier).Single().StoredName;
            yield return DeleteTagWhileUploadsFail(app, earlier, chair);

            string later = null;
            yield return RecordAndStop(app, s => later = s, () => app.Pinner.AddManualTag("lamp", new Vector3(0f, 0f, 1f), Vector3.up));
            app.Capture.RetryPendingNow();
            yield return Until(() => _server.DeletedScans.Length > 0, "the earlier scan's change, its finalize, then its first copy's delete", 30f);
            MockScanServer.Upload changed = UploadsOf(earlier).Last(), ofLater = UploadsOf(later).Single();
            StringAssert.DoesNotContain("\"chair\"", changed.Metadata);
            StringAssert.DoesNotContain("\"lamp\"", changed.Metadata);
            AssertNames(LastFinalizeBodyOf(earlier), changed.StoredName);
            CollectionAssert.AreEqual(new[] { first }, _server.DeletedScans);
            StringAssert.Contains("\"lamp\"", ofLater.Metadata);
            AssertNames(LastFinalizeBodyOf(later), ofLater.StoredName);
            Assert.AreEqual(ofLater.StoredName, app.Capture.LastGlbFilename);
        }

        [UnityTest]
        public IEnumerator ATagRenamedOnItsPage_AsTheSignInPageTakesItsPlace_StillReachesTheScan()
        {
            // The change goes when the person presses Done on the tag's page. The sign-in page the server asks for comes in its
            // place, so nobody does, and the next Start dropped the change.
            yield return LoadWithTheServerTyped();
            ScanApp app = ScanTestScene.App();
            app.Pinner.detect = false;
            ScanConsent.Grant(app.Capture.ServerAddress);
            string session = null, chair = null;
            yield return RecordAndStop(app, s => session = s, () => chair = app.Pinner.AddManualTag("chair", new Vector3(0f, 0f, 1f), Vector3.up));

            app.ShowTagForTests(chair);
            Assert.IsTrue(app.Pinner.Rename(chair, "stool"));
            _server.HoldUploadReplies = true;
            app.UnauthorizedForTests();
            yield return Until(() => app.Page == "Account", "the sign-in page", 5f);
            yield return Until(() => _server.HeldUploadReplies == 1, "the change to go up");
            Assert.IsNotNull(ScanCapture.Pending.Find(session)?.ModelFile, "owed until the server has it");
            _server.HoldUploadReplies = false;
            yield return Until(() => ScanCapture.Pending.Find(session) == null, "the change's finalize");
            MockScanServer.Upload changed = UploadsOf(session).Last();
            StringAssert.Contains("\"stool\"", changed.Metadata);
            AssertNames(LastFinalizeBodyOf(session), changed.StoredName);
            Assert.IsFalse(app.Pinner.HasUnsavedEdits);
        }

        [UnityTest]
        public IEnumerator ATagRenamedOnItsPage_WhileAnotherChangeGoesUp_FollowsIt_ThoughTheSignInPageTakesItsPlace()
        {
            yield return LoadWithTheServerTyped();
            ScanApp app = ScanTestScene.App();
            app.Pinner.detect = false;
            ScanConsent.Grant(app.Capture.ServerAddress);
            string session = null, chair = null, table = null;
            yield return RecordAndStop(app, s => session = s, () =>
            {
                chair = app.Pinner.AddManualTag("chair", new Vector3(0f, 0f, 1f), Vector3.up);
                table = app.Pinner.AddManualTag("table", new Vector3(1f, 0f, 1f), Vector3.up);
            });

            _server.HoldUploadReplies = true;
            DeleteTag(app, chair);
            yield return Until(() => _server.HeldUploadReplies == 1, "the first change to go up");
            app.ShowTagForTests(table);
            Assert.IsTrue(app.Pinner.Rename(table, "desk"));
            app.UnauthorizedForTests();
            yield return Until(() => app.Page == "Account", "the sign-in page", 5f);
            Assert.IsTrue(app.Capture.IsResaving, "with the first change still on its way");
            _server.HoldUploadReplies = false;

            yield return Until(() => UploadsOf(session).Length == 3 && !app.Capture.IsResaving && ScanCapture.Pending.Find(session) == null,
                               "the second change after it", 30f);
            MockScanServer.Upload changed = UploadsOf(session).Last();
            StringAssert.Contains("\"desk\"", changed.Metadata);
            StringAssert.DoesNotContain("\"chair\"", changed.Metadata);
            AssertNames(LastFinalizeBodyOf(session), changed.StoredName);
            Assert.IsFalse(app.Pinner.HasUnsavedEdits);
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
            yield return Until(() => app.Status.Badge == "CHANGES WAIT", "the badge; it says " + app.Status.Badge, 2f);
            Assert.AreEqual(StatusTone.Busy, app.Status.BadgeTone, "the scan itself is saved");
            Assert.AreEqual("saved; last changes not in it yet", app.Status.Value(ScanStatusView.Upload));
            StringAssert.EndsWith("; the app tries again when it next starts", Message(app));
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
        public IEnumerator AChangeNotYetInAScan_OnAServerTheAppLeft_SaysWhichStartSendsItAgain()
        {
            yield return LoadScanner();
            ScanApp app = ScanTestScene.App();
            string chair = null;
            yield return RecordAndStop(app, _ => { }, () => chair = app.Pinner.AddManualTag("chair", new Vector3(0f, 0f, 1f), Vector3.up));
            using (var other = new MockScanServer())
            {
                Point(app, other);
                _server.FailNextFinalizes(1);
                DeleteTag(app, chair);
                yield return Until(() => app.Capture.LastChangesWait && !app.Capture.IsResaving, "the change to go up, and its finalize to fail");
                yield return Until(() => app.Status.Badge == "CHANGES WAIT", "the badge", 2f);
                StringAssert.EndsWith("; the app tries again when it next starts, pointed at that server", Message(app));
            }
        }

        [UnityTest]
        public IEnumerator WhatALaunchGivesUp_IsSaidOnAPhoneToo()
        {
            const string session = "sess-test-old";
            // For a server the app has left, so that no try of it can be made: given up as soon as the app starts.
            yield return ScanTestScene.Load(CompanionDevice.AndroidPhone, ScanTestScene.TestServer, _ => ScanCapture.Pending.Put(new PendingFinalize
            {
                Owner = ScanQueueOwner.Public, SessionId = session, Server = "https://elsewhere.example.org:5173", Named = "first.glb", GlbFilename = "first.glb",
                ModelFile = "changed.glb", SavedAtUtc = DateTime.UtcNow.AddDays(-PendingFinalizeStore.MaxUnansweredDays - 1),
            }));
            yield return ScanTestScene.WaitForButton("Start");
            ScanApp app = ScanTestScene.App();
            Assert.IsNull(ScanCapture.Pending.Find(session), "given up before the panel was there");
            StringAssert.StartsWith("the changes to a scan from last time (session " + session + ") could not be sent (", app.Dock.MessageText);
            Assert.IsTrue(app.Dock.MessageShown);
        }

        [UnityTest]
        public IEnumerator WhatAChangeOfServerGivesUp_IsSaid_WhereTheChangeIsMade(
            [Values(CompanionDevice.AndroidPhone, CompanionDevice.Quest3)] CompanionDevice device)
        {
            // The app's own notice, "the Scan server is set", was shown in its place everywhere.
            if (device == CompanionDevice.AndroidPhone) // a phone's own screen, held sideways: its Settings page is short
            {
                WorldUi.ScreenForTests = _surface = new ScreenTestSurface(ScreenTestSurface.PhoneLongSide, ScreenTestSurface.PhoneShortSide,
                                                                          ScreenTestSurface.PhonePixelsPerDp, default);
            }
            yield return ScanTestScene.Load(device, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Start");
            ScanApp app = ScanTestScene.App();
            const string session = "sess-test-old";
            // For the server the person is about to leave, and past the longest wait by then.
            ScanCapture.Pending.Put(new PendingFinalize
            {
                Owner = ScanQueueOwner.Public, SessionId = session, Server = app.Capture.ServerAddress, Stage = PendingStage.Finalizing,
                SavedAtUtc = DateTime.UtcNow.AddDays(-PendingFinalizeStore.MaxUnansweredDays - 1),
            });
            app.ShowForTests("Settings");
            app.KeyboardStandInForTests = true;
            ScanTestScene.FindButton("EditServer").onClick.Invoke();
            app.TypeForTests("https://other.example.org:5173");
            yield return null;

            Assert.IsNull(ScanCapture.Pending.Find(session));
            string givenUp = "a scan from last time (session " + session + ") could not be finalized (waited too long, or failed too often); given up";
            StringAssert.Contains(givenUp, app.Panel.Body.text);
            StringAssert.Contains("the Scan server is set", app.Panel.Body.text);
            ScanTestScene.AssertSettingsShown(app);
            ScanTestScene.FindButton("Back").onClick.Invoke();
            yield return null;
            string said = app.Dock != null ? app.Dock.MessageText : app.Status.Notice;
            StringAssert.StartsWith(givenUp + "; the Scan server is set", said);
            // A headset's main page holds it whole; a phone's dock shows its start, and its Status page the rest.
            if (app.Dock == null) ScanTestScene.AssertAllShown(GameObject.Find("Notice").GetComponent<UnityEngine.UI.Text>());
        }

        [UnityTest]
        public IEnumerator AGiveUp_LeavesWhyAnAddressIsRefused_OnAHandPanelsSettings()
        {
            // The give-up, above the notice, pushed it off the page.
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Start");
            ScanApp app = ScanTestScene.App();
            string session = "sess-" + Guid.NewGuid(); // as long as the Scan server's ids
            const string left = "http://127.0.0.1:9/";
            var queue = new KeyframeQueue(ScanCapture.QueueFolderForTests);
            for (int index = 0; index < 12; index++)
            {
                Assert.IsTrue(queue.TryAdd(left, session, index, new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }, "{\"index\":" + index + "}", null,
                                           out string why), why);
            }
            // For a server the app does not point at, and past the longest wait.
            ScanCapture.Pending.Put(new PendingFinalize
            {
                Owner = ScanQueueOwner.Public, SessionId = session, Server = left, Stage = PendingStage.Finalizing, QueuedFrames = 12,
                SavedAtUtc = DateTime.UtcNow.AddDays(-PendingFinalizeStore.MaxUnansweredDays - 1),
            });
            app.Capture.RetryPendingNow();
            yield return Until(() => ScanCapture.Pending.Find(session) == null, "the record to be given up");

            app.ShowForTests("Settings");
            app.KeyboardStandInForTests = true;
            ScanTestScene.FindButton("EditServer").onClick.Invoke();
            app.TypeForTests("http://example.org:5173");
            yield return null;

            StringAssert.Contains("uses plain http://", app.Panel.Body.text);
            ScanTestScene.AssertSettingsShown(app);
            // Last on the page: were it still too long, it is the give-up that would be cut.
            StringAssert.EndsWith("and the 12 keyframes it kept on this device are deleted", app.Panel.Body.text.TrimEnd());
        }

        [UnityTest]
        public IEnumerator AFinalizeAnEarlierRunLeft_IsSentOnce_AtLaunch()
        {
            string session = _server.PlantSession();
            _server.FailNextFinalizes(10);
            yield return LoadWithTheServerTyped(_ => ScanCapture.Pending.Put(new PendingFinalize
            {
                Owner = ScanQueueOwner.Public, SessionId = session, Server = ClientFor(_server).Address, Stage = PendingStage.Finalizing, SavedAtUtc = DateTime.UtcNow,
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

        private static ScanServerClient ClientFor(MockScanServer server, Func<string> token = null)
        {
            ServiceEndpoints endpoints = ServiceEndpoints.CreateEmpty();
            endpoints.SetAssetValue(CompanionService.ScanServer, server.BaseUrl);
            endpoints.devCleartextHosts.Add("127.0.0.1");
            // The refused upload and its retry in this fixture belong to one subject through token renewal.
            return new ScanServerClient(endpoints.Resolve(CompanionService.ScanServer), token ?? (() => ""),
                () => token == null ? ScanQueueOwner.Public : "same-test-account");
        }

        /// A scan another account left on the device, for a server of its own.
        private static PendingFinalize HeldScan(string session) => new PendingFinalize
        {
            Owner = ScanQueueOwner.Portal("https://portal.example.org", "someone-else", "urn:ci:device:other"), SessionId = session,
            Server = "https://elsewhere.example.org:5173", Stage = PendingStage.Finalizing, SavedAtUtc = DateTime.UtcNow,
        };

        /// A start with a typed server and a sign-in kept from an earlier run, whose Scan server the Portal lists. The look-up
        /// waits for ReleaseLookups, and gets <paramref name="first"/> the first time when given.
        private static IEnumerator LoadWithTheSignInKept(Action prepare, HttpReply first = null)
        {
            EndpointUrl.TryParse(ScanTestScene.TestPortal, out EndpointUrl portalUrl, out _);
            string kept = FakePortal.Jwt("{\"sub\":\"user-1\",\"aud\":[\"" + DeviceClientIds.Scan + "\",\"" + PortalSignIn.MemoryAudiencePrefix +
                                         PortalWithScanServers.Device + "\"],\"azp\":\"" + DeviceClientIds.Scan + "\",\"email\":\"someone@example.org\"," +
                                         "\"email_verified\":true}");
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer,
                settings =>
                {
                    SettingsSignInStore.For(settings, DeviceClientIds.Scan, portalUrl).Session = new ShellSession
                    {
                        token = kept, refreshToken = "kept-refresh-for-tests", scope = PortalSignIn.DefaultScope,
                        expiresAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 3600 * 1000L,
                    };
                    prepare();
                },
                portal =>
                {
                    portal.AcceptedToken = kept;
                    portal.HoldLookups = true;
                    if (first != null) portal.Replies.Enqueue(first);
                    portal.Apps.Add(PortalWithScanServers.App(PortalWithScanServers.Server));
                });
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            Assert.IsTrue(app.Account.Portal.HasSession);
            Assert.IsFalse(app.ScanServerFromAccountForTests, "the typed server, while the look-up is out");
        }

        /// A scan LoadWithTheSignInKept's account left on the device, begun <paramref name="days"/> ago.
        private static PendingFinalize ScanOfTheAccount(string session, int days) => new PendingFinalize
        {
            Owner = ScanQueueOwner.Portal(ScanTestScene.TestPortal, "user-1", PortalSignIn.MemoryAudiencePrefix + PortalWithScanServers.Device),
            SessionId = session, Server = PortalWithScanServers.Server, Stage = PendingStage.Finalizing,
            SavedAtUtc = DateTime.UtcNow.AddDays(-days), StartedAtUtc = DateTime.UtcNow.AddDays(-days),
        };

        /// Signs in to a Companion Account that has no Scan server, as the person does: the typed one stays in use.
        private static IEnumerator SignIn(ScanApp app)
        {
            ScanTestScene.Portal.PickedMemory = PortalWithScanServers.Device;
            app.Account.SignIn.Begin();
            yield return Until(() => app.Account.SignIn.State == DeviceSignInState.ShowingCode, "the code");
            ScanTestScene.Portal.Approve();
            yield return Until(() => app.Account.SignIn.State == DeviceSignInState.SignedIn && app.AccountServerProblemForTests != null, "the sign-in");
            Assert.IsFalse(app.ScanServerFromAccountForTests);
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

        private string LastFinalizeBodyOf(string session) => _server.FinalizeBodies[Array.LastIndexOf(_server.Finalized, session)];

        private static void AssertNames(string finalizeBody, string glbFilename)
        {
            Assert.IsTrue(JsonText.TryGetString(finalizeBody, "glbFilename", out string named), finalizeBody);
            Assert.AreEqual(glbFilename, named);
        }

        /// The panel's latest message, without the line on tags below it, nor the carriage return its line ends with on Windows.
        private static string Message(ScanApp app) => app.Status.Notice.Split('\n')[0].TrimEnd('\r');

        private static void DeleteTag(ScanApp app, string tag)
        {
            app.ShowTagForTests(tag);
            Tap(app, "Tag", "Delete");
            Tap(app, "Tag", "Delete"); // the second press deletes
        }

        /// Deletes a tag of the finished scan <paramref name="session"/> while the server takes no scan: the changed scan is
        /// owed to it.
        private IEnumerator DeleteTagWhileUploadsFail(ScanApp app, string session, string tag)
        {
            _server.FailNextScanUploads(UploadPolicy.Attempts);
            DeleteTag(app, tag);
            yield return Until(() => !app.Capture.IsResaving && ScanCapture.Pending.Find(session)?.ModelFile != null, "the change's upload to fail", 30f);
            Assert.AreEqual(1, UploadsOf(session).Length);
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

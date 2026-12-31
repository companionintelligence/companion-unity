// The sessions a run could not finalize, kept for the next launch (PendingFinalizeStore). LastFinalizeFailed lived in
// memory only, so a scan cut off by iOS stayed open on the server (review 2026-12-02, U-02).

using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace Companion.Capture.Tests
{
    public class PendingFinalizeTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc);
        private const string Server = "https://scan.example.org:5173/";
        private const string Elsewhere = "https://other.example.org/";
        /// A failure in the Scan server's own words (PendingVerdict.TryAgain).
        private const string OwnFailure = "{\"error\":\"Internal server error\"}";

        private string _text;
        private int _writes;
        private PendingFinalizeStore _store;

        [SetUp]
        public void SetUp()
        {
            _text = null;
            _writes = 0;
            _store = new PendingFinalizeStore(() => _text, text =>
            {
                _text = text;
                _writes++;
            });
        }

        private static PendingFinalize Scan(string sessionId, PendingStage stage = PendingStage.Recording, DateTime? savedAt = null)
        {
            return new PendingFinalize { SessionId = sessionId, Server = Server, Stage = stage, SavedAtUtc = savedAt ?? T0 };
        }

        [Test]
        public void WhenAScanBegan_SurvivesARestart_AndAnOlderRecordDoesNotSay()
        {
            PendingFinalize scan = Scan("sess-1");
            scan.StartedAtUtc = T0.AddMinutes(-5);
            _store.Put(scan);
            _store.Put(Scan("sess-old"));
            var reopened = new PendingFinalizeStore(() => _text, value => _text = value);
            Assert.AreEqual(T0.AddMinutes(-5), reopened.Find("sess-1").StartedAtUtc);
            Assert.IsNull(reopened.Find("sess-old").StartedAtUtc);
            Assert.AreEqual(T0, reopened.Find("sess-old").SavedAtUtc);
        }

        [Test]
        public void TheNewestScan_IsTheOneThatBeganLast()
        {
            PendingFinalize Began(string id, int hour, int saved)
            {
                PendingFinalize scan = Scan(id, savedAt: T0.AddHours(saved));
                if (hour > 0) scan.StartedAtUtc = T0.AddHours(hour);
                return scan;
            }
            Assert.IsNull(PendingFinalizeStore.Newest(new PendingFinalize[0]));
            // A try of the first one wrote its record last.
            Assert.AreEqual("second", PendingFinalizeStore.Newest(new[] { Began("first", 1, 9), Began("second", 2, 3) }).SessionId);
            // An earlier version's record does not say when its scan began: that one is older.
            Assert.AreEqual("first", PendingFinalizeStore.Newest(new[] { Began("first", 1, 1), Began("old", 0, 9) }).SessionId);
            Assert.AreEqual("later", PendingFinalizeStore.Newest(new[] { Began("later", 0, 5), Began("old", 0, 4) }).SessionId);
        }

        [Test]
        public void EveryCopyTheServerMayHave_IsNamedOnce()
        {
            PendingFinalize scan = Scan("sess-1");
            Assert.IsEmpty(scan.Copies);
            scan.Named = "";
            Assert.IsEmpty(scan.Copies, "its session names none");
            scan.Replaced = new List<string> { "a.glb", "b.glb" };
            scan.Named = "b.glb";
            scan.GlbFilename = "c.glb";
            CollectionAssert.AreEqual(new[] { "a.glb", "b.glb", "c.glb" }, scan.Copies);
        }

        [Test]
        public void AScanHeldForAnotherSignIn_EndsByItsAge_OnAnyServer_AndNotByItsTries()
        {
            string Owner(string id) => ScanQueueOwner.Portal("https://portal.example", id, "device");
            void Put(string id, int days, int attempts, string server)
            {
                PendingFinalize scan = Scan(id, savedAt: T0.AddDays(-days));
                scan.Owner = Owner("another");
                scan.Server = server;
                scan.Attempts = attempts;
                _store.Put(scan);
            }
            Put("tried", 1, PendingFinalizeStore.MaxAttempts, Server);
            Put("waits", PendingFinalizeStore.MaxUnansweredDays, 0, Server);
            Put("old", PendingFinalizeStore.MaxUnansweredDays + 1, 0, Server);
            Put("old-elsewhere", PendingFinalizeStore.MaxUnansweredDays + 1, 0, Elsewhere);
            Func<PendingFinalize, bool> mine = scan => scan.Owner == Owner("in use");
            Assert.IsEmpty(_store.Prune(T0, Server, eligible: mine));
            List<PendingFinalize> dropped = _store.Prune(T0, Server, eligible: mine, held: scan => !mine(scan));
            CollectionAssert.AreEquivalent(new[] { "old", "old-elsewhere" }, dropped.ConvertAll(scan => scan.SessionId));
            CollectionAssert.AreEquivalent(new[] { "tried", "waits" }, _store.All().ConvertAll(scan => scan.SessionId));
        }

        [Test]
        public void HeldScans_AreCounted_WithWhatSendsThem_AndNobodyIsNamed()
        {
            string Account(string id) => ScanQueueOwner.Portal("https://portal.example", id, "device");
            Assert.IsNull(ScanQueueOwner.HeldLine(0));
            Assert.AreEqual("1 scan is held on this device: see Settings.", ScanQueueOwner.HeldLine(1));
            Assert.AreEqual("3 scans are held on this device: see Settings.", ScanQueueOwner.HeldLine(3));
            Assert.IsNull(ScanQueueOwner.DescribeHeld(new string[0], ScanQueueOwner.Public));

            string typed = ScanQueueOwner.Configured("a-token");
            foreach (string inUse in new[] { Account("in use"), null }) // null: its sign-in is not there yet
            {
                Assert.AreEqual("1 scan made with a Companion Account: sent once that account is signed in here and the same Scan server is found.\n" +
                                "2 scans made without a Companion Account: sign out, with the same Scan server set, to send them.\n" +
                                "1 scan from an earlier version, which noted no account: sign out, with the same Scan server set, to send it.",
                                ScanQueueOwner.DescribeHeld(new[] { ScanQueueOwner.Public, Account("another"), typed, null }, inUse));
            }
            Assert.AreEqual("1 scan made with a Companion Account: sent once that account is signed in here and the same Scan server is found.\n" +
                            "2 scans made for another Scan server or access token: set that one again, to send them.",
                            ScanQueueOwner.DescribeHeld(new[] { typed, Account("another"), null }, ScanQueueOwner.Public));
        }

        [Test]
        public void OwnerSurvivesRestart_AndNobodyMayClaimAnOlderRecord()
        {
            string Original(string id) => ScanQueueOwner.Portal("https://portal.example", id, "device");
            PendingFinalize saved = Scan("active");
            saved.Owner = Original("first");
            _store.Put(saved);
            _store.Put(Scan("legacy"));
            var reopened = new PendingFinalizeStore(() => _text, value => _text = value);
            Assert.IsFalse(_text.Contains("first"));
            PendingFinalize active = reopened.Find("active");
            Assert.IsTrue(active.CanResume(Server, Original("first")));
            Assert.IsFalse(active.CanResume(Elsewhere, Original("first")));
            Assert.IsFalse(active.CanResume(Server, Original("second")));
            Assert.IsFalse(active.CanResume(Server, ScanQueueOwner.Portal("https://elsewhere.example", "first", "device")));
            Assert.IsFalse(active.CanResume(Server, ScanQueueOwner.Portal("https://portal.example", "first", "other")));
            Assert.IsFalse(active.CanResume(Server, ScanQueueOwner.Public));
            Assert.IsNull(Original(null));
            Assert.IsNull(Original("  "));
            Assert.IsFalse(reopened.Find("legacy").CanResume(Server, null));
            Assert.IsFalse(reopened.Find("legacy").CanResume(Server, ScanQueueOwner.Public));
            var conflict = Scan("legacy");
            conflict.Owner = Original("second");
            reopened.Put(conflict);
            Assert.IsNull(reopened.Find("legacy").Owner);
            Assert.IsFalse(reopened.CanBegin(Original("second"), "active"));
            Assert.IsEmpty(reopened.Prune(T0.AddYears(2), Elsewhere, eligible: row => row.Owner == Original("second")));
            Assert.AreEqual(2, reopened.All().Count);
        }

        [Test]
        public void FullQueue_ProtectsAnotherSubjectFromAnUnrelatedNewWalk()
        {
            string first = ScanQueueOwner.Configured("first-secret");
            string second = ScanQueueOwner.Configured("second-secret");
            for (int i = 0; i < PendingFinalizeStore.MaxScans; i++)
            {
                var scan = Scan("scan-" + i);
                scan.Owner = first;
                _store.Put(scan);
            }
            Assert.IsFalse(_text.Contains("first-secret"));
            Assert.IsTrue(_store.CanBegin(first));
            Assert.IsFalse(_store.CanBegin(second));
            var extra = Scan("new");
            extra.Owner = second;
            _store.Put(extra);
            Assert.IsNull(_store.Find("new"));
            Assert.IsNotNull(_store.Find("scan-0"));
        }

        [Test]
        public void FullQueue_SameOwnerEvenAcrossServers_CannotEvictFramesOrModels()
        {
            string owner = ScanQueueOwner.Public;
            for (int i = 0; i < PendingFinalizeStore.MaxScans; i++)
            {
                var scan = Scan("pending-" + i);
                scan.Owner = owner;
                scan.Server = i == 0 ? Elsewhere : Server;
                if (i % 2 == 0) scan.QueuedFrames = 1;
                else scan.ModelFile = "model-" + i + ".glb";
                _store.Put(scan);
            }
            int before = _writes;
            var next = Scan("new");
            next.Owner = owner;
            _store.Put(next);
            Assert.AreEqual(before, _writes);
            Assert.IsFalse(_store.CanBegin(owner));
            Assert.IsFalse(_store.CanBegin(owner, next.SessionId));

            // A retry can still checkpoint an existing slot and free capacity.
            PendingFinalize first = _store.Find("pending-0");
            first.QueuedFrames = 0;
            _store.Put(first);
            Assert.IsTrue(_store.CanBegin(owner));
            _store.Put(next);
            Assert.IsNull(_store.Find(first.SessionId));
            Assert.IsNotNull(_store.Find(next.SessionId));
            Assert.IsNotNull(_store.Find("pending-1"));
        }

        [Test]
        public void FullQueue_AnotherOwnerEmptyRecordCannotMakeRoomForMine()
        {
            string owner = ScanQueueOwner.Public;
            for (int i = 0; i < PendingFinalizeStore.MaxScans; i++)
            {
                var scan = Scan("pending-" + i);
                scan.Owner = i == 0 ? owner : "different-owner";
                scan.QueuedFrames = i == 0 ? 1 : 0;
                _store.Put(scan);
            }
            Assert.IsFalse(_store.CanBegin(owner));
            var next = Scan("new");
            next.Owner = owner;
            _store.Put(next);
            Assert.IsNull(_store.Find(next.SessionId));
            Assert.AreEqual(1, _store.Find("pending-0").QueuedFrames);
        }

        [Test]
        public void AScan_RoundTripsThroughItsText()
        {
            var scan = new PendingFinalize
            {
                SessionId = "sess-\"1\"",
                Server = Server,
                Stage = PendingStage.Finalizing,
                GlbFilename = "1764324000_quest-scan.glb",
                DetectionCount = 2,
                PoseCount = 7,
                SavedAtUtc = T0.AddTicks(1234567),
                Attempts = 3,
                Replaced = new List<string> { "1764323000_quest-scan.glb", "1764323500_quest-scan.glb" },
                ChangedAtUtc = T0.AddTicks(7654321),
                Named = "1764323000_quest-scan.glb",
            };
            List<PendingFinalize> read = PendingFinalizeStore.Parse(PendingFinalizeStore.ToJson(new[] { scan }));
            Assert.AreEqual(1, read.Count);
            PendingFinalize back = read[0];
            Assert.AreEqual(scan.SessionId, back.SessionId);
            Assert.AreEqual(Server, back.Server);
            Assert.AreEqual(PendingStage.Finalizing, back.Stage);
            Assert.AreEqual(scan.GlbFilename, back.GlbFilename);
            Assert.AreEqual(2, back.DetectionCount);
            Assert.AreEqual(7, back.PoseCount);
            Assert.AreEqual(scan.SavedAtUtc, back.SavedAtUtc);
            Assert.AreEqual(DateTimeKind.Utc, back.SavedAtUtc.Kind);
            Assert.AreEqual(3, back.Attempts);
            CollectionAssert.AreEqual(scan.Replaced, back.Replaced);
            Assert.AreEqual(scan.ChangedAtUtc, back.ChangedAtUtc);
            Assert.AreEqual(scan.Named, back.Named);
            Assert.AreEqual("{\"glbFilename\":\"1764324000_quest-scan.glb\",\"detectionCount\":2,\"poseCount\":7}", back.FinalizeJson,
                            "the finalize names the model and its counts, as Stop would have sent them");
        }

        [Test]
        public void AScanCutOffBeforeItsModel_SendsTheEmptyFinalize()
        {
            List<PendingFinalize> read = PendingFinalizeStore.Parse(PendingFinalizeStore.ToJson(new[] { Scan("sess-1", PendingStage.Finishing) }));
            Assert.AreEqual(PendingStage.Finishing, read[0].Stage);
            Assert.IsNull(read[0].GlbFilename);
            Assert.IsNull(read[0].DetectionCount);
            Assert.IsNull(read[0].PoseCount);
            Assert.AreEqual("{}", read[0].FinalizeJson);
        }

        [Test]
        public void Put_KeepsOneRecordPerSession_TheNewestLast()
        {
            _store.Put(Scan("sess-1"));
            _store.Put(Scan("sess-2"));
            _store.Put(Scan("sess-1", PendingStage.Finalizing));
            List<PendingFinalize> all = _store.All();
            CollectionAssert.AreEqual(new[] { "sess-2", "sess-1" }, all.ConvertAll(s => s.SessionId));
            Assert.AreEqual(PendingStage.Finalizing, _store.Find("sess-1").Stage);
            Assert.IsNull(_store.Find("sess-3"));
        }

        [Test]
        public void Put_KeepsTheNewestEight()
        {
            for (int i = 1; i <= PendingFinalizeStore.MaxScans + 2; i++) _store.Put(Scan("sess-" + i));
            List<PendingFinalize> all = _store.All();
            Assert.AreEqual(PendingFinalizeStore.MaxScans, all.Count);
            Assert.AreEqual("sess-3", all[0].SessionId, "the two written longest ago are dropped");
            Assert.AreEqual("sess-10", all[all.Count - 1].SessionId);
        }

        [Test]
        public void Put_PastTheCap_KeepsTheSessionsThatOweAModel()
        {
            PendingFinalize owing = Scan("sess-1");
            owing.ModelFile = "quest-scan-1.glb";
            _store.Put(owing);
            for (int i = 2; i <= PendingFinalizeStore.MaxScans + 1; i++) _store.Put(Scan("sess-" + i));
            Assert.AreEqual(PendingFinalizeStore.MaxScans, _store.All().Count);
            Assert.IsNotNull(_store.Find("sess-1"), "the oldest owes a model, so it stays");
            Assert.IsNull(_store.Find("sess-2"), "the oldest that owes none is dropped instead");
        }

        [Test]
        public void Put_WithEverySessionOwingAModel_RefusesTheNewRecord()
        {
            for (int i = 1; i <= PendingFinalizeStore.MaxScans; i++)
            {
                PendingFinalize owing = Scan("sess-" + i);
                owing.ModelFile = "quest-scan-" + i + ".glb";
                _store.Put(owing);
            }
            _store.Put(Scan("sess-new"));
            Assert.AreEqual(PendingFinalizeStore.MaxScans, _store.All().Count);
            Assert.IsNotNull(_store.Find("sess-1"));
            Assert.IsNull(_store.Find("sess-new"), "no pending model may be evicted");
        }

        [Test]
        public void Put_PastTheCap_KeepsTheSessionsWithKeyframesWaiting()
        {
            PendingFinalize waiting = Scan("sess-1");
            waiting.QueuedFrames = 3;
            _store.Put(waiting);
            for (int i = 2; i <= PendingFinalizeStore.MaxScans + 1; i++) _store.Put(Scan("sess-" + i));
            Assert.AreEqual(PendingFinalizeStore.MaxScans, _store.All().Count);
            Assert.IsNotNull(_store.Find("sess-1"), "the oldest has keyframes waiting, so it stays");
            Assert.IsNull(_store.Find("sess-2"), "the oldest with nothing waiting is dropped instead");
        }

        [Test]
        public void AModelEverySendFails_IsGivenUp_AndItsSessionKeptToBeFinalized()
        {
            PendingFinalize owing = Scan("sess-1", PendingStage.Finalizing);
            owing.GlbFilename = "1764324000_quest-scan.glb"; // the earlier copy the server has
            owing.ModelFile = "quest-scan.glb";
            _store.Put(owing);
            for (int i = 1; i < PendingFinalizeStore.MaxAttempts; i++) Assert.IsTrue(_store.SettleModel("sess-1", T0), "send " + i);
            Assert.IsFalse(_store.SettleModel("sess-1", T0.AddHours(1)), "the last one gives the model up");

            PendingFinalize kept = _store.Find("sess-1");
            Assert.IsNull(kept.ModelFile);
            Assert.AreEqual(0, kept.Attempts, "the finalize has tries of its own");
            Assert.AreEqual(T0.AddHours(1), kept.SavedAtUtc);
            Assert.AreEqual("{\"glbFilename\":\"1764324000_quest-scan.glb\"}", kept.FinalizeJson, "naming the earlier copy");
            int writes = _writes;
            Assert.IsFalse(_store.SettleModel("sess-1", T0), "none owed any more");
            Assert.IsFalse(_store.ForgetModel("sess-1", T0));
            Assert.IsFalse(_store.ForgetModel("sess-9", T0));
            Assert.AreEqual(writes, _writes);
        }

        [Test]
        public void Prune_GivesUpAnOldOrWornOutModel_ButNotItsSession()
        {
            PendingFinalize old = Scan("old", savedAt: T0.AddDays(-(PendingFinalizeStore.MaxUnansweredDays + 1)));
            old.ModelFile = "quest-scan-1.glb";
            _store.Put(old);
            PendingFinalize worn = Scan("worn");
            worn.ModelFile = "quest-scan-2.glb";
            worn.Attempts = PendingFinalizeStore.MaxAttempts;
            _store.Put(worn);
            _store.Put(Scan("plain", savedAt: T0.AddDays(-(PendingFinalizeStore.MaxUnansweredDays + 1))));

            var given = new List<PendingFinalize>();
            CollectionAssert.AreEqual(new[] { "plain" }, _store.Prune(T0, Elsewhere, given).ConvertAll(s => s.SessionId));
            CollectionAssert.AreEquivalent(new[] { "old", "worn" }, given.ConvertAll(s => s.SessionId));
            foreach (PendingFinalize kept in _store.All())
            {
                Assert.IsNull(kept.ModelFile, kept.SessionId);
                Assert.AreEqual(0, kept.Attempts, kept.SessionId);
                Assert.AreEqual(T0, kept.SavedAtUtc, kept.SessionId);
            }
            Assert.AreEqual(2, _store.All().Count);
            Assert.IsEmpty(_store.Prune(T0, Elsewhere), "nothing more to give up");
        }

        [Test]
        public void AModelStillOwed_RoundTripsAsAFileName_AndARecordWithoutOneOwesNone()
        {
            PendingFinalize scan = Scan("sess-1", PendingStage.Finalizing);
            scan.ModelFile = "quest-scan-2026-12-09T10-00-00.glb";
            string json = PendingFinalizeStore.ToJson(new[] { scan });
            StringAssert.Contains("\"model\":\"quest-scan-2026-12-09T10-00-00.glb\"", json);
            Assert.AreEqual(scan.ModelFile, PendingFinalizeStore.Parse(json)[0].ModelFile);
            Assert.AreEqual("{}", PendingFinalizeStore.Parse(json)[0].FinalizeJson, "an owed model is not named before the server holds it");

            StringAssert.DoesNotContain("\"model\"", PendingFinalizeStore.ToJson(new[] { Scan("sess-2") }), "a record from before reads the same");
            Assert.IsNull(PendingFinalizeStore.Parse("[{\"sessionId\":\"s\",\"server\":\"https://a/\"}]")[0].ModelFile);
        }

        [Test]
        public void WhatTheSessionNames_RoundTrips_AndNoneIsNotTheSameAsNeverFinalized()
        {
            PendingFinalize none = Scan("sess-1", PendingStage.Finalizing);
            none.Named = "";
            Assert.AreEqual("", PendingFinalizeStore.Parse(PendingFinalizeStore.ToJson(new[] { none }))[0].Named, "finalized, naming no copy");

            PendingFinalize before = PendingFinalizeStore.Parse("[{\"sessionId\":\"s\",\"server\":\"https://a/\",\"glbFilename\":\"a.glb\"}]")[0];
            Assert.IsNull(before.Named, "a record from before does not say");
            Assert.IsNull(before.ChangedAtUtc);
            Assert.IsFalse(before.NothingLeft, "so its finalize is still sent");
            string damaged = "[{\"sessionId\":\"s\",\"server\":\"https://a/\",\"named\":\"../a.glb\",\"changedAt\":\"soon\"}]";
            Assert.IsNull(PendingFinalizeStore.Parse(damaged)[0].Named, "only a GLB's file name is kept");
            Assert.AreEqual(DateTime.MinValue, PendingFinalizeStore.Parse(damaged)[0].ChangedAtUtc, "long ago");
        }

        /// A finished scan, finalized naming <paramref name="named"/>, whose changed copy waits on the device.
        private static PendingFinalize Changed(string sessionId, string named, string glbFilename)
        {
            PendingFinalize scan = Scan(sessionId, PendingStage.Finalizing);
            scan.Named = named;
            scan.GlbFilename = glbFilename;
            scan.ModelFile = "quest-scan-changed.glb";
            return scan;
        }

        [Test]
        public void AChangedCopyGivenUp_LeavesAFinalizedSessionAsItIs()
        {
            // Finalizing it again would name the same copy with the counts of the one given up.
            _store.Put(Changed("refused", "a.glb", "a.glb"));
            Assert.IsTrue(_store.ForgetModel("refused", T0));
            Assert.IsNull(_store.Find("refused"), "refused: nothing is left to do");

            _store.Put(Changed("failed", "a.glb", "a.glb"));
            for (int i = 1; i < PendingFinalizeStore.MaxAttempts; i++) Assert.IsTrue(_store.SettleModel("failed", T0), "send " + i);
            Assert.IsFalse(_store.SettleModel("failed", T0));
            Assert.IsNull(_store.Find("failed"), "failed too often");

            _store.Put(Changed("old", "", null)); // finalized without a model
            var given = new List<PendingFinalize>();
            Assert.IsEmpty(_store.Prune(T0.AddDays(PendingFinalizeStore.MaxUnansweredDays + 1), null, given));
            CollectionAssert.AreEqual(new[] { "old" }, given.ConvertAll(s => s.SessionId));
            Assert.IsNull(_store.Find("old"), "waited too long");

            _store.Put(Changed("uploaded", "a.glb", "b.glb"));
            Assert.IsTrue(_store.ForgetModel("uploaded", T0));
            Assert.AreEqual("{\"glbFilename\":\"b.glb\"}", _store.Find("uploaded").FinalizeJson,
                            "an earlier change is on the server and the session does not name it yet: that is still to be done");
        }

        [TestCase(null)]
        [TestCase("a.glb")]
        public void TheObjectCountOfAModelGivenUp_IsNotSentWithAnEarlierCopy(string named)
        {
            // The record's count is of the newest model. How many objects the copy it still names has is not known here.
            PendingFinalize scan = Changed("sess-1", named, "b.glb");
            scan.DetectionCount = 9;
            scan.PoseCount = 31;
            _store.Put(scan);
            Assert.IsTrue(_store.ForgetModel("sess-1", T0));
            Assert.AreEqual("{\"glbFilename\":\"b.glb\",\"poseCount\":31}", _store.Find("sess-1").FinalizeJson);
        }

        [Test]
        public void TheCountsOfAScanWithNoCopyOnTheServer_StayItsOwn()
        {
            PendingFinalize scan = Changed("sess-1", null, null);
            scan.DetectionCount = 9;
            scan.PoseCount = 31;
            _store.Put(scan);
            Assert.IsTrue(_store.ForgetModel("sess-1", T0));
            Assert.AreEqual("{\"detectionCount\":9,\"poseCount\":31}", _store.Find("sess-1").FinalizeJson);
        }

        [TestCase(null, false)] // not finalized yet
        [TestCase("", false)] // finalized without a model: the server has no scan to change
        [TestCase("a.glb", true)]
        public void OnlyASessionThatNamesACopy_HasChangesWaiting(string named, bool changes)
        {
            _store.Put(Changed("sess-1", named, named));
            Assert.AreEqual(changes, _store.Find("sess-1").HasChanges);
        }

        [TestCase("../quest-scan.glb")]
        [TestCase("scans/quest-scan.glb")]
        [TestCase("..\\quest-scan.glb")]
        [TestCase("/var/mobile/quest-scan.glb")]
        [TestCase("quest-scan.json")]
        [TestCase("..")]
        public void AModelThatIsNotAGlbsFileName_IsNotRead(string name)
        {
            PendingFinalize scan = Scan("sess-1");
            scan.ModelFile = name;
            Assert.IsNull(PendingFinalizeStore.Parse(PendingFinalizeStore.ToJson(new[] { scan }))[0].ModelFile);
        }

        [Test]
        public void Put_IgnoresARecordWithoutASessionOrAServer()
        {
            _store.Put(null);
            _store.Put(new PendingFinalize { SessionId = "", Server = Server });
            _store.Put(new PendingFinalize { SessionId = "sess-1", Server = null });
            Assert.AreEqual(0, _writes);
            Assert.IsEmpty(_store.All());
        }

        [Test]
        public void Remove_ForgetsOneSession_AndTheLastOneClearsTheText()
        {
            _store.Put(Scan("sess-1"));
            _store.Put(Scan("sess-2"));
            Assert.IsTrue(_store.Remove("sess-1"));
            Assert.IsFalse(_store.Remove("sess-1"), "already gone");
            CollectionAssert.AreEqual(new[] { "sess-2" }, _store.All().ConvertAll(s => s.SessionId));
            Assert.IsTrue(_store.Remove("sess-2"));
            Assert.AreEqual("", _text, "nothing pending: the setting is removed");
        }

        [Test]
        public void Remove_OnAServer_ForgetsOnlyThatServersSession()
        {
            // A session the server no longer has is forgotten on that server only.
            _store.Put(Scan("sess-1"));
            Assert.IsFalse(_store.Remove("sess-1", "https://other.example.org/"), "the same id on another server is another session");
            Assert.IsNotNull(_store.Find("sess-1"));
            Assert.IsTrue(_store.Remove("sess-1", Server));
            Assert.IsNull(_store.Find("sess-1"));
        }

        [Test]
        public void Finalized_ForgetsTheSession_UnlessItStillOwesAModel()
        {
            // A finalize that lands forgets its session on the server it landed on (ScanServerClient.FinalizeSession),
            // but not a copy of its scan kept while it was on its way, which is still to be sent.
            PendingFinalize owing = Scan("sess-1", PendingStage.Finalizing);
            owing.ModelFile = "quest-scan-2026-11-28T10-15-30.glb";
            _store.Put(owing);
            _store.Put(Scan("sess-2", PendingStage.Finalizing));

            Assert.IsFalse(_store.Finalized("sess-1", Server, "a.glb"));
            Assert.AreEqual(owing.ModelFile, _store.Find("sess-1").ModelFile);
            Assert.AreEqual("a.glb", _store.Find("sess-1").Named, "the record knows that the session is finalized now");
            Assert.IsFalse(_store.Finalized("sess-1", Server, null));
            Assert.AreEqual("", _store.Find("sess-1").Named, "naming no copy");
            Assert.IsFalse(_store.Finalized("sess-2", "https://other.example.org/", null), "the same id on another server is another session");
            Assert.IsTrue(_store.Finalized("sess-2", Server, null));
            Assert.IsNull(_store.Find("sess-2"));
        }

        private const string Refusal = "{\"error\":\"Invalid session id\"}";
        private const string SessionNotFound = "{\"error\":\"Session not found\"}";

        [TestCase(true, 200L, "{}", ExpectedResult = PendingVerdict.Done)]
        [TestCase(false, 404L, SessionNotFound, ExpectedResult = PendingVerdict.Gone)]
        [TestCase(false, 400L, Refusal, ExpectedResult = PendingVerdict.Refused)]
        [TestCase(false, 409L, Refusal, ExpectedResult = PendingVerdict.Refused)]
        [TestCase(false, 500L, Refusal, ExpectedResult = PendingVerdict.TryAgain)]
        [TestCase(false, 503L, Refusal, ExpectedResult = PendingVerdict.TryAgain)]
        [TestCase(false, 408L, Refusal, ExpectedResult = PendingVerdict.TryAgain)]
        [TestCase(false, 429L, Refusal, ExpectedResult = PendingVerdict.TryAgain)]
        [TestCase(false, 0L, null, ExpectedResult = PendingVerdict.Waiting)]
        [TestCase(false, 401L, Refusal, ExpectedResult = PendingVerdict.Waiting)]
        [TestCase(false, 403L, Refusal, ExpectedResult = PendingVerdict.Waiting)]
        // Not the server's own: a sign-in page's 200 (the client says it is not ok), a proxy's or another server's refusal.
        [TestCase(false, 200L, "<!doctype html><html></html>", ExpectedResult = PendingVerdict.Waiting)]
        [TestCase(false, 404L, "404 page not found", ExpectedResult = PendingVerdict.Waiting)]
        [TestCase(false, 404L, "{\"error\":\"Not Found\",\"statusCode\":404}", ExpectedResult = PendingVerdict.Waiting)]
        [TestCase(false, 400L, "<h1>400 Bad Request</h1>", ExpectedResult = PendingVerdict.Waiting)]
        [TestCase(false, 405L, Refusal, ExpectedResult = PendingVerdict.Waiting)]
        [TestCase(false, 421L, Refusal, ExpectedResult = PendingVerdict.Waiting)]
        // Its web front, or a proxy, while the server itself is down; a file server asked to POST.
        [TestCase(false, 502L, "", ExpectedResult = PendingVerdict.Waiting)]
        [TestCase(false, 503L, null, ExpectedResult = PendingVerdict.Waiting)]
        [TestCase(false, 504L, "<h1>504 Gateway Time-out</h1>", ExpectedResult = PendingVerdict.Waiting)]
        [TestCase(false, 501L, "<h1>Error response</h1>", ExpectedResult = PendingVerdict.Waiting)]
        [TestCase(false, 408L, "", ExpectedResult = PendingVerdict.Waiting)]
        public PendingVerdict AFinalizeAnswer_SaysWhetherToTryAgain(bool ok, long status, string body)
        {
            return PendingFinalizeStore.Verdict(ok, status, body);
        }

        [TestCase(0L)]
        [TestCase(-1L)]
        [TestCase(200L)]
        [TestCase(401L)]
        [TestCase(403L)]
        [TestCase(404L)]
        [TestCase(502L)]
        public void NoAnswerOrASignInOrAStrangersAnswer_KeepsTheSession_WithoutUsingUpATry(long status)
        {
            // Every launch retries (review 2026-12-02), and so does every sign-in in the Scan app
            // (ScanCapture.RetryPendingNow, review of #44): a phone opened again and again away from the server's
            // network, or before its person signs in, must not use up the tries. Only age gives the session up, and only
            // past MaxUnansweredDays: these say nothing of it.
            _store.Put(Scan("sess-1"));
            int writes = _writes;
            for (int i = 0; i < PendingFinalizeStore.MaxAttempts + 2; i++)
            {
                Assert.IsTrue(_store.Settle("sess-1", PendingFinalizeStore.Verdict(false, status, "<html></html>")), "launch " + (i + 1));
            }
            Assert.AreEqual(0, _store.Find("sess-1").Attempts);
            Assert.IsFalse(_store.GiveUpAfterTry("sess-1", false, status, "<html></html>", T0.AddDays(PendingFinalizeStore.MaxAgeDays + 1)));
            Assert.AreEqual(writes, _writes, "kept as it was");
            Assert.IsEmpty(_store.Prune(T0.AddDays(PendingFinalizeStore.MaxUnansweredDays), null));
            CollectionAssert.AreEqual(new[] { "sess-1" },
                                      _store.Prune(T0.AddDays(PendingFinalizeStore.MaxUnansweredDays + 1), null).ConvertAll(s => s.SessionId));
        }

        [Test]
        public void TheCopiesAFinalizeReplaced_AreTakenOnce_AndNeverTheOneItNamed()
        {
            PendingFinalize scan = Scan("sess-1", PendingStage.Finalizing);
            scan.GlbFilename = "c.glb";
            scan.Replaced = new List<string> { "a.glb", "b.glb", "c.glb" };
            scan.ChangedAtUtc = T0;
            _store.Put(scan);

            CollectionAssert.IsEmpty(_store.TakeReplaced("sess-1", Server, null, out _), "a finalize naming no copy replaces none");
            CollectionAssert.IsEmpty(_store.TakeReplaced("sess-1", "https://other.example.org/", "c.glb", out _), "another server's");
            CollectionAssert.AreEqual(new[] { "a.glb", "b.glb" }, _store.TakeReplaced("sess-1", Server, "c.glb", out DateTime? changed));
            Assert.AreEqual(T0, changed);
            CollectionAssert.IsEmpty(_store.TakeReplaced("sess-1", Server, "c.glb", out _), "taken");
            Assert.IsNotNull(_store.Find("sess-1"), "forgetting the session is Finalized's to do");

            string damaged = "[{\"sessionId\":\"sess-2\",\"server\":\"" + Server + "\",\"replaced\":[\"../a.glb\",7]}]";
            Assert.IsNull(PendingFinalizeStore.Parse(damaged)[0].Replaced, "only a GLB's file name is kept");
        }

        [TestCase(0, true)]
        [TestCase(PendingFinalizeStore.ReplaceMinutes, true)]
        [TestCase(PendingFinalizeStore.ReplaceMinutes + 1, false)]
        [TestCase(3 * 24 * 60, false)]
        [TestCase(-(PendingFinalizeStore.ReplaceMinutes + 1), false)] // the device's clock was set back meanwhile
        [TestCase(null, false)] // a record from before does not say when
        public void AnEarlierCopy_IsDeletedOnlySoonAfterTheChangeThatReplacesIt(int? minutesAgo, bool deleted)
        {
            // Deleting it deletes what was done with it on the server since, and a change can wait on the device for days.
            PendingFinalize scan = Scan("sess-1", PendingStage.Finalizing);
            scan.GlbFilename = "b.glb";
            scan.Replaced = new List<string> { "a.glb" };
            scan.ChangedAtUtc = minutesAgo.HasValue ? T0.AddMinutes(-minutesAgo.Value) : (DateTime?)null;
            _store.Put(scan);

            CollectionAssert.AreEqual(new[] { "a.glb" }, _store.TakeReplaced("sess-1", Server, "b.glb", out DateTime? changed));
            Assert.AreEqual(deleted, PendingFinalizeStore.MayReplace(changed, T0));
            Assert.IsNull(_store.Find("sess-1").Replaced, "either way the record is done with it");
        }

        [Test]
        public void AChangeGivenUp_LeavesNoWordOnWhenTheOneBeforeItWasMade()
        {
            PendingFinalize scan = Scan("sess-1", PendingStage.Finalizing);
            scan.Named = "a.glb";
            scan.GlbFilename = "b.glb"; // an earlier change, which the session does not name yet
            scan.Replaced = new List<string> { "a.glb" };
            scan.ModelFile = "quest-scan-3.glb";
            scan.ChangedAtUtc = T0; // the later one's
            _store.Put(scan);

            Assert.IsTrue(_store.ForgetModel("sess-1", T0));
            CollectionAssert.AreEqual(new[] { "a.glb" }, _store.TakeReplaced("sess-1", Server, "b.glb", out DateTime? changed));
            Assert.IsFalse(PendingFinalizeStore.MayReplace(changed, T0), "so the copy that one replaced stays");
        }

        [Test]
        public void ASessionHeldFromItsServer_DoesNotAge()
        {
            DateTime old = T0.AddDays(-PendingFinalizeStore.MaxUnansweredDays - 6);
            _store.Put(Scan("sess-held", savedAt: old));
            PendingFinalize elsewhere = Scan("sess-other", savedAt: old);
            elsewhere.Server = Elsewhere;
            _store.Put(elsewhere);

            _store.Defer(server => server == Server, T0);

            Assert.AreEqual(T0, _store.Find("sess-held").SavedAtUtc);
            CollectionAssert.AreEqual(new[] { "sess-other" }, _store.Prune(T0, null).ConvertAll(s => s.SessionId));
            Assert.IsNotNull(_store.Find("sess-held"), "its time to go up starts when it may");
            int writes = _writes;
            _store.Defer(server => server == Server, T0.AddHours(23));
            Assert.AreEqual(writes, _writes, "written at most once a day");
        }

        [Test]
        public void ATryAgain_KeepsTheSession_UntilItsLastAttempt()
        {
            // The server answered that the finalize failed (5xx, 408, 429): each such answer uses up a try.
            _store.Put(Scan("sess-1"));
            for (int i = 1; i < PendingFinalizeStore.MaxAttempts; i++)
            {
                Assert.IsTrue(_store.Settle("sess-1", PendingVerdict.TryAgain), "attempt " + i);
                Assert.AreEqual(i, _store.Find("sess-1").Attempts);
            }
            Assert.IsFalse(_store.Settle("sess-1", PendingVerdict.TryAgain), "the last attempt gives it up");
            Assert.IsNull(_store.Find("sess-1"));
        }

        [TestCase(PendingVerdict.Done)]
        [TestCase(PendingVerdict.Gone)]
        [TestCase(PendingVerdict.Refused)]
        public void AnyOtherAnswer_ForgetsTheSession(PendingVerdict verdict)
        {
            _store.Put(Scan("sess-1"));
            _store.Put(Scan("sess-2"));
            Assert.IsFalse(_store.Settle("sess-1", verdict));
            CollectionAssert.AreEqual(new[] { "sess-2" }, _store.All().ConvertAll(s => s.SessionId));
        }

        [Test]
        public void SettlingASessionNotPending_ChangesNothing()
        {
            _store.Put(Scan("sess-1"));
            int writes = _writes;
            Assert.IsFalse(_store.Settle("sess-9", PendingVerdict.TryAgain));
            Assert.AreEqual(writes, _writes);
        }

        [Test]
        public void Prune_GivesUpOldAndWornOutSessions()
        {
            _store.Put(Scan("fresh", savedAt: T0.AddDays(-1)));
            _store.Put(Scan("waiting", savedAt: T0.AddDays(-(PendingFinalizeStore.MaxUnansweredDays))));
            _store.Put(Scan("old", savedAt: T0.AddDays(-(PendingFinalizeStore.MaxUnansweredDays + 1))));
            PendingFinalize worn = Scan("worn");
            worn.Attempts = PendingFinalizeStore.MaxAttempts;
            _store.Put(worn);

            List<PendingFinalize> dropped = _store.Prune(T0, Elsewhere);
            CollectionAssert.AreEquivalent(new[] { "old", "worn" }, dropped.ConvertAll(s => s.SessionId));
            CollectionAssert.AreEqual(new[] { "fresh", "waiting" }, _store.All().ConvertAll(s => s.SessionId));
            int writes = _writes;
            Assert.IsEmpty(_store.Prune(T0, Elsewhere), "nothing more to drop");
            Assert.AreEqual(writes, _writes, "and nothing written");
        }

        [Test]
        public void Prune_LeavesWhatWaitsForTheServerATryGoesTo_HoweverOld()
        {
            // It is tried first (GiveUpAfterTry), and what waits for another server cannot be.
            _store.Put(Scan("sess-here", savedAt: T0.AddDays(-10 * PendingFinalizeStore.MaxUnansweredDays)));
            PendingFinalize model = Scan("sess-model", savedAt: T0.AddDays(-10 * PendingFinalizeStore.MaxUnansweredDays));
            model.ModelFile = "quest-scan.glb";
            _store.Put(model);
            int writes = _writes;
            var given = new List<PendingFinalize>();
            Assert.IsEmpty(_store.Prune(T0, Server, given));
            Assert.IsEmpty(given);
            Assert.AreEqual(writes, _writes);
        }

        [TestCase(500L)]
        [TestCase(503L)]
        [TestCase(408L)]
        [TestCase(429L)]
        public void TheServersOwnFailure_GivesUpNoSessionForItsAge(long status)
        {
            // It uses up a try instead: one failure of a full disk must not delete what waited.
            _store.Put(Scan("sess-1", PendingStage.Finalizing, T0.AddDays(-10 * PendingFinalizeStore.MaxUnansweredDays)));
            int writes = _writes;
            Assert.IsFalse(_store.GiveUpAfterTry("sess-1", false, status, OwnFailure, T0));
            Assert.AreEqual(writes, _writes);
        }

        [TestCase(500L)]
        [TestCase(503L)]
        [TestCase(408L)]
        [TestCase(429L)]
        public void PastMaxAgeDays_TheServersFailureOfItsKeyframes_UsesUpATry(long status)
        {
            _store.Put(Scan("sess-1", PendingStage.Finalizing, T0.AddDays(-PendingFinalizeStore.MaxAgeDays)));
            _store.Put(Scan("sess-2", PendingStage.Finalizing, T0.AddDays(-(PendingFinalizeStore.MaxAgeDays + 1))));
            int writes = _writes;
            Assert.IsFalse(_store.SettleKeyframes("sess-1", false, status, OwnFailure, T0, out bool last), "not more than MaxAgeDays yet");
            Assert.IsFalse(last);
            Assert.AreEqual(writes, _writes);
            Assert.IsTrue(_store.SettleKeyframes("sess-2", false, status, OwnFailure, T0, out last));
            Assert.IsFalse(last, "the first of its tries");
            Assert.AreEqual(1, _store.Find("sess-2").Attempts);
            Assert.AreEqual(T0.AddDays(-(PendingFinalizeStore.MaxAgeDays + 1)), _store.Find("sess-2").SavedAtUtc, "it is as old as before");
        }

        [Test]
        public void TheLastFailureOfItsKeyframes_GivesUpTheSession_OrTheModelAloneWhileItOwesOne()
        {
            DateTime old = T0.AddDays(-(PendingFinalizeStore.MaxAgeDays + 1));
            PendingFinalize plain = Scan("sess-1", PendingStage.Finalizing, old);
            plain.Attempts = PendingFinalizeStore.MaxAttempts - 1;
            plain.QueuedFrames = 2;
            _store.Put(plain);
            PendingFinalize owing = Scan("sess-2", PendingStage.Finalizing, old);
            owing.ModelFile = "quest-scan.glb";
            owing.Attempts = PendingFinalizeStore.MaxAttempts - 1;
            owing.QueuedFrames = 2;
            _store.Put(owing);

            Assert.IsTrue(_store.SettleKeyframes("sess-1", false, 500, OwnFailure, T0, out bool last));
            Assert.IsTrue(last);
            Assert.IsNull(_store.Find("sess-1"));
            Assert.IsTrue(_store.SettleKeyframes("sess-2", false, 500, OwnFailure, T0, out last));
            Assert.IsTrue(last);
            PendingFinalize kept = _store.Find("sess-2");
            Assert.IsNull(kept.ModelFile, "the model alone, as at a launch");
            Assert.AreEqual(2, kept.QueuedFrames);
            Assert.AreEqual(0, kept.Attempts, "its keyframes have their tries again");
            Assert.AreEqual(T0, kept.SavedAtUtc, "and as long again");
            Assert.IsFalse(_store.SettleKeyframes("sess-9", false, 500, OwnFailure, T0, out last), "not pending");
        }

        [Test]
        public void NineFailuresOfItsKeyframes_KeepTheSession_AndTheTenthEndsIt()
        {
            PendingFinalize scan = Scan("sess-1", PendingStage.Finalizing, T0.AddDays(-(PendingFinalizeStore.MaxAgeDays + 1)));
            scan.QueuedFrames = 2;
            _store.Put(scan);
            for (int i = 1; i < PendingFinalizeStore.MaxAttempts; i++)
            {
                Assert.IsTrue(_store.SettleKeyframes("sess-1", false, 500, OwnFailure, T0, out bool last), "failure " + i);
                Assert.IsFalse(last, "failure " + i);
                Assert.AreEqual(i, _store.Find("sess-1").Attempts);
            }
            Assert.IsTrue(_store.SettleKeyframes("sess-1", false, 500, OwnFailure, T0, out bool theLast));
            Assert.IsTrue(theLast);
            Assert.IsNull(_store.Find("sess-1"));
        }

        [Test]
        public void SetQueued_SomeGoingUp_StartsTheTriesAgain()
        {
            PendingFinalize scan = Scan("sess-1", PendingStage.Finalizing);
            scan.Attempts = PendingFinalizeStore.MaxAttempts - 1;
            scan.QueuedFrames = 3;
            _store.Put(scan);
            _store.SetQueued("sess-1", Server, 2, T0.AddDays(1));
            Assert.AreEqual(0, _store.Find("sess-1").Attempts);
        }

        [Test]
        public void AModelGivenUp_LeavesNoUploadCutOff()
        {
            // A finalize after it said the model's upload was cut off, so it named none: the app had given the model up.
            PendingFinalize cut = Scan("sess-1", PendingStage.Finishing, T0.AddDays(-(PendingFinalizeStore.MaxUnansweredDays + 1)));
            cut.ModelFile = "quest-scan.glb";
            _store.Put(cut);
            var given = new List<PendingFinalize>();
            Assert.IsEmpty(_store.Prune(T0, Elsewhere, given));
            Assert.AreEqual(1, given.Count);
            Assert.AreEqual(PendingStage.Finalizing, _store.Find("sess-1").Stage);
        }

        [TestCase(0L, null)]
        [TestCase(200L, "<!doctype html><title>Sign in</title>")]
        [TestCase(401L, OwnFailure)]
        [TestCase(400L, "{\"error\":\"Missing image field\"}")]
        [TestCase(502L, "")]
        [TestCase(511L, "<title>Network Authentication Required</title>")]
        public void OnlyTheServersOwnFailureOfItsKeyframes_UsesUpATry(long status, string body)
        {
            PendingFinalize worn = Scan("sess-1", PendingStage.Finalizing, T0.AddDays(-10 * PendingFinalizeStore.MaxUnansweredDays));
            worn.Attempts = PendingFinalizeStore.MaxAttempts - 1;
            _store.Put(worn);
            int writes = _writes;
            Assert.IsFalse(_store.SettleKeyframes("sess-1", false, status, body, T0, out bool last));
            Assert.IsFalse(last);
            Assert.IsFalse(_store.SettleKeyframes("sess-1", true, 200, "{}", T0, out last), "nor does a send that got through");
            Assert.AreEqual(writes, _writes);
        }

        [Test]
        public void SetQueued_StartsTheTriesAgain_WhenFewerWait()
        {
            PendingFinalize scan = Scan("sess-1", PendingStage.Finalizing);
            scan.Attempts = PendingFinalizeStore.MaxAttempts - 1;
            scan.QueuedFrames = 3;
            _store.Put(scan);
            _store.SetQueued("sess-1", Server, 3, T0.AddDays(1));
            _store.SetQueued("sess-1", Server, 4, T0.AddDays(1));
            Assert.AreEqual(PendingFinalizeStore.MaxAttempts - 1, _store.Find("sess-1").Attempts, "no fewer wait: nothing got anywhere");

            _store.SetQueued("sess-1", Server, 0, T0.AddDays(1));
            Assert.AreEqual(0, _store.Find("sess-1").Attempts);
            Assert.IsTrue(_store.Settle("sess-1", PendingVerdict.TryAgain), "so the finalize has all its tries");
        }

        [TestCase(0L, null)]
        [TestCase(408L, "")]
        [TestCase(429L, "<h1>429 Too Many Requests</h1>")]
        [TestCase(502L, "")]
        [TestCase(503L, null)]
        [TestCase(504L, "<h1>504 Gateway Time-out</h1>")]
        public void NoAnswerOrAWebFrontsWhileTheServerIsDown_GivesUpOnlyPastMaxUnansweredDays(long status, string body)
        {
            DateTime saved = T0.AddDays(-PendingFinalizeStore.MaxUnansweredDays);
            _store.Put(Scan("sess-1", PendingStage.Finalizing, saved));
            int writes = _writes;
            Assert.IsFalse(_store.GiveUpAfterTry("sess-1", false, status, body, T0));
            Assert.AreEqual(writes, _writes);
            Assert.IsTrue(_store.GiveUpAfterTry("sess-1", false, status, body, T0.AddDays(1)));
            Assert.IsEmpty(_store.All());
        }

        [TestCase(200L, "<!doctype html><title>Sign in</title>")]
        [TestCase(302L, "")]
        [TestCase(400L, "<h1>400 Bad Request</h1>")]
        [TestCase(404L, "404 page not found")]
        [TestCase(405L, "<h1>405 Not Allowed</h1>")]
        [TestCase(413L, "<h1>413 Request Entity Too Large</h1>")]
        [TestCase(421L, "{\"error\":\"This server does not answer to that name\"}")]
        [TestCase(511L, "<title>Network Authentication Required</title>")]
        public void SomethingElsesPage_NeverGivesUpASession(long status, string body)
        {
            _store.Put(Scan("sess-1", PendingStage.Finalizing, T0.AddDays(-10 * PendingFinalizeStore.MaxUnansweredDays)));
            int writes = _writes;
            Assert.IsFalse(_store.GiveUpAfterTry("sess-1", false, status, body, T0));
            Assert.AreEqual(writes, _writes);
        }

        [TestCase(401L)]
        [TestCase(403L)]
        public void ASignIn_NeverGivesUpASession_NorDoesASendThatGotThrough(long status)
        {
            // The person can sign in, however long after.
            _store.Put(Scan("sess-1", PendingStage.Finalizing, T0.AddDays(-10 * PendingFinalizeStore.MaxUnansweredDays)));
            int writes = _writes;
            Assert.IsFalse(_store.GiveUpAfterTry("sess-1", false, status, OwnFailure, T0));
            Assert.IsFalse(_store.GiveUpAfterTry("sess-1", true, 200, "{}", T0));
            Assert.IsFalse(_store.GiveUpAfterTry("sess-9", false, 0, null, T0), "not pending");
            Assert.AreEqual(writes, _writes);
        }

        [Test]
        public void PastMaxUnansweredDays_NoAnswerGivesUpAnOwedModelAlone()
        {
            DateTime old = T0.AddDays(-(PendingFinalizeStore.MaxUnansweredDays + 1));
            PendingFinalize owing = Scan("sess-1", PendingStage.Finalizing, old);
            owing.ModelFile = "quest-scan.glb";
            owing.Attempts = 3;
            _store.Put(owing);
            PendingFinalize behind = Scan("sess-2", PendingStage.Finalizing, old); // its model goes after its frames
            behind.ModelFile = "quest-scan.glb";
            behind.QueuedFrames = 2;
            _store.Put(behind);

            Assert.IsTrue(_store.GiveUpAfterTry("sess-1", false, 0, null, T0));
            PendingFinalize kept = _store.Find("sess-1");
            Assert.IsNull(kept.ModelFile);
            Assert.AreEqual(0, kept.Attempts, "the finalize has tries of its own");
            Assert.AreEqual(T0, kept.SavedAtUtc, "and as long again");

            Assert.IsTrue(_store.GiveUpAfterTry("sess-2", false, 502, "", T0));
            Assert.IsNull(_store.Find("sess-2").ModelFile, "the model alone, as before");
            Assert.AreEqual(2, _store.Find("sess-2").QueuedFrames);

            PendingFinalize changed = Scan("sess-3", PendingStage.Finalizing, old);
            changed.Named = "a.glb";
            changed.GlbFilename = "a.glb";
            changed.ModelFile = "quest-scan-changed.glb";
            _store.Put(changed);
            Assert.IsTrue(_store.GiveUpAfterTry("sess-3", false, 0, null, T0));
            Assert.IsNull(_store.Find("sess-3"), "a finalized session with its change given up has nothing left to do");
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("not json")]
        [TestCase("{\"sessionId\":\"sess-1\"}")]
        [TestCase("[1,\"x\",null]")]
        [TestCase("[{\"sessionId\":\"\",\"server\":\"https://a/\"},{\"sessionId\":\"sess-1\"}]")]
        public void DamagedText_ReadsAsNoSessions(string text)
        {
            Assert.IsEmpty(PendingFinalizeStore.Parse(text));
        }

        [Test]
        public void AnEntryWithAnUnknownStageOrNoDate_IsFinalizedNamingNoModel_ThenGivenUp()
        {
            List<PendingFinalize> read = PendingFinalizeStore.Parse("[{\"sessionId\":\"sess-1\",\"server\":\"https://a/\",\"stage\":\"exploded\",\"attempts\":-2}]");
            Assert.AreEqual(1, read.Count);
            Assert.AreEqual(PendingStage.Recording, read[0].Stage);
            Assert.AreEqual(0, read[0].Attempts);
            Assert.AreEqual(DateTime.MinValue, read[0].SavedAtUtc, "no date: long ago");
            _text = "[{\"sessionId\":\"sess-1\",\"server\":\"https://a/\"}]";
            Assert.IsEmpty(_store.Prune(T0, "https://a/"), "tried first on its own server");
            Assert.AreEqual(1, _store.Prune(T0, null).Count);
        }

        // Keyframes still waiting on the device (KeyframeQueue) are part of a pending scan: its finalize waits for them
        // (review 2026-12-02, U-12).

        [Test]
        public void TheKeyframesStillWaiting_RoundTripThroughTheText_AndNoneIsLeftOut()
        {
            PendingFinalize scan = Scan("sess-1", PendingStage.Finalizing);
            scan.QueuedFrames = 12;
            string json = PendingFinalizeStore.ToJson(new[] { scan });
            StringAssert.Contains("\"queued\":12", json);
            Assert.AreEqual(12, PendingFinalizeStore.Parse(json)[0].QueuedFrames);

            string none = PendingFinalizeStore.ToJson(new[] { Scan("sess-2") });
            StringAssert.DoesNotContain("queued", none, "a record from before the queue reads the same");
            Assert.AreEqual(0, PendingFinalizeStore.Parse(none)[0].QueuedFrames);
            Assert.AreEqual(0, PendingFinalizeStore.Parse("[{\"sessionId\":\"s\",\"server\":\"https://a/\",\"queued\":-4}]")[0].QueuedFrames);
        }

        [Test]
        public void SetQueued_CountsTheWaitingKeyframes_AndKeepsTheSessionFromAgeingOut()
        {
            _store.Put(Scan("sess-1", PendingStage.Finalizing, T0.AddDays(-(PendingFinalizeStore.MaxAgeDays - 1))));
            _store.Put(Scan("sess-2", PendingStage.Finalizing, T0.AddDays(-(PendingFinalizeStore.MaxAgeDays - 1)))); // none go up
            DateTime later = T0.AddDays(2);
            Assert.IsTrue(_store.SetQueued("sess-1", Server, 5, later));
            PendingFinalize scan = _store.Find("sess-1");
            Assert.AreEqual(5, scan.QueuedFrames);
            Assert.AreEqual(later, scan.SavedAtUtc, "keyframes going up count as the session's own work");
            Assert.IsFalse(_store.SettleKeyframes("sess-1", false, 503, OwnFailure, later, out _), "so no try is used up while they go");
            Assert.IsTrue(_store.SettleKeyframes("sess-2", false, 503, OwnFailure, later, out _), "one that got nowhere uses one");

            int writes = _writes;
            Assert.IsTrue(_store.SetQueued("sess-1", Server, 5, later.AddHours(1)));
            Assert.AreEqual(writes, _writes, "the same count writes nothing");
            Assert.IsTrue(_store.SetQueued("sess-1", Server, -3, later));
            Assert.AreEqual(0, _store.Find("sess-1").QueuedFrames);

            Assert.IsFalse(_store.SetQueued("sess-9", Server, 2, later), "not pending");
            Assert.IsFalse(_store.SetQueued("sess-1", "https://other.example.org/", 2, later), "another server's session");
            Assert.AreEqual(0, _store.Find("sess-1").QueuedFrames);
        }
    }
}

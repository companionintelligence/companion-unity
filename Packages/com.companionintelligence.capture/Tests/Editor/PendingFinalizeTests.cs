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
            // A finalize that lands forgets its session on the server it landed on (ScanServerClient.FinalizeSession).
            _store.Put(Scan("sess-1"));
            Assert.IsFalse(_store.Remove("sess-1", "https://other.example.org/"), "the same id on another server is another session");
            Assert.IsNotNull(_store.Find("sess-1"));
            Assert.IsTrue(_store.Remove("sess-1", Server));
            Assert.IsNull(_store.Find("sess-1"));
        }

        [TestCase(true, 200L, ExpectedResult = PendingVerdict.Done)]
        [TestCase(false, 404L, ExpectedResult = PendingVerdict.Gone)]
        [TestCase(false, 400L, ExpectedResult = PendingVerdict.Refused)]
        [TestCase(false, 409L, ExpectedResult = PendingVerdict.Refused)]
        [TestCase(false, 500L, ExpectedResult = PendingVerdict.TryAgain)]
        [TestCase(false, 503L, ExpectedResult = PendingVerdict.TryAgain)]
        [TestCase(false, 408L, ExpectedResult = PendingVerdict.TryAgain)]
        [TestCase(false, 429L, ExpectedResult = PendingVerdict.TryAgain)]
        [TestCase(false, 0L, ExpectedResult = PendingVerdict.Waiting)]
        [TestCase(false, 401L, ExpectedResult = PendingVerdict.Waiting)]
        [TestCase(false, 403L, ExpectedResult = PendingVerdict.Waiting)]
        public PendingVerdict AFinalizeAnswer_SaysWhetherToTryAgain(bool ok, long status)
        {
            return PendingFinalizeStore.Verdict(ok, status);
        }

        [TestCase(0L)]
        [TestCase(401L)]
        [TestCase(403L)]
        public void NoAnswerOrASignIn_KeepsTheSession_WithoutUsingUpATry(long status)
        {
            // Every launch retries (review 2026-12-02), and so does every sign-in in the Scan app
            // (ScanCapture.RetryPendingNow, review of #44): a phone opened again and again away from the server's
            // network, or before its person signs in, must not use up the tries. Only age gives the session up.
            _store.Put(Scan("sess-1"));
            int writes = _writes;
            for (int i = 0; i < PendingFinalizeStore.MaxAttempts + 2; i++)
            {
                Assert.IsTrue(_store.Settle("sess-1", PendingFinalizeStore.Verdict(false, status)), "launch " + (i + 1));
            }
            Assert.AreEqual(0, _store.Find("sess-1").Attempts);
            Assert.AreEqual(writes, _writes, "kept as it was");
            Assert.IsEmpty(_store.Prune(T0.AddDays(PendingFinalizeStore.MaxAgeDays)));
            CollectionAssert.AreEqual(new[] { "sess-1" }, _store.Prune(T0.AddDays(PendingFinalizeStore.MaxAgeDays + 1)).ConvertAll(s => s.SessionId));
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
            _store.Put(Scan("old", savedAt: T0.AddDays(-(PendingFinalizeStore.MaxAgeDays + 1))));
            PendingFinalize worn = Scan("worn");
            worn.Attempts = PendingFinalizeStore.MaxAttempts;
            _store.Put(worn);

            List<PendingFinalize> dropped = _store.Prune(T0);
            CollectionAssert.AreEquivalent(new[] { "old", "worn" }, dropped.ConvertAll(s => s.SessionId));
            CollectionAssert.AreEqual(new[] { "fresh" }, _store.All().ConvertAll(s => s.SessionId));
            int writes = _writes;
            Assert.IsEmpty(_store.Prune(T0), "nothing more to drop");
            Assert.AreEqual(writes, _writes, "and nothing written");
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
            Assert.AreEqual(DateTime.MinValue, read[0].SavedAtUtc, "no date: the next prune gives it up");
            _text = "[{\"sessionId\":\"sess-1\",\"server\":\"https://a/\"}]";
            Assert.AreEqual(1, _store.Prune(T0).Count);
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
            DateTime later = T0.AddDays(2);
            Assert.IsTrue(_store.SetQueued("sess-1", Server, 5, later));
            PendingFinalize scan = _store.Find("sess-1");
            Assert.AreEqual(5, scan.QueuedFrames);
            Assert.AreEqual(later, scan.SavedAtUtc, "keyframes going up count as the session's own work");
            Assert.IsEmpty(_store.Prune(later), "so it is not given up while they go");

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

// The deletes a withdrawal asked for and the server has not confirmed, kept until it does (PendingWithdrawalStore). Unity
// asked once, with 10 s, and forgot the scan whatever the answer: a withdrawal right after Stop met the upload's jobs, and
// the model stayed on the server although the consent promises it is deleted (review 2026-12-02, C-01).

using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace Companion.Capture.Tests
{
    public class PendingWithdrawalTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc);
        private const string Server = "https://scan.example.org:5173/";
        private const string Other = "https://other.example.org/";

        private string _text;
        private int _writes;
        private PendingWithdrawalStore _store;

        [SetUp]
        public void SetUp()
        {
            _text = null;
            _writes = 0;
            _store = new PendingWithdrawalStore(() => _text, text =>
            {
                _text = text;
                _writes++;
            });
        }

        private static PendingDelete Scan(string name, string server = Server, string sessionId = "sess-1") =>
            new PendingDelete { Kind = WithdrawnKind.Scan, Name = name, Server = server, SessionId = sessionId, SavedAtUtc = T0 };

        private static PendingDelete Session(string sessionId, string server = Server) =>
            new PendingDelete { Kind = WithdrawnKind.Session, Name = sessionId, Server = server, SessionId = sessionId, SavedAtUtc = T0 };

        [Test]
        public void AConfirmedDeleteOnlySettlesTheOriginalAccount()
        {
            var first = Session("session");
            first.Owner = ScanQueueOwner.Configured("first-token");
            var other = Session("session");
            other.Owner = ScanQueueOwner.Configured("second-token");
            _store.Put(first);
            _store.Put(other);
            Assert.AreEqual(2, _store.All().Count);
            _store.Settle(other, DeleteVerdict.Done, 200);
            Assert.AreEqual(first.Owner, _store.All()[0].Owner);
            Assert.IsFalse(_text.Contains("first-token"));
        }

        [Test]
        public void ADelete_RoundTripsThroughItsText()
        {
            var delete = new PendingDelete
            {
                Kind = WithdrawnKind.Scan,
                Name = "1764324000_ios-scan-\"1\".glb",
                Server = Server,
                SessionId = "sess-1",
                SavedAtUtc = T0.AddTicks(1234567),
                LastStatus = 202,
            };
            List<PendingDelete> read = PendingWithdrawalStore.Parse(PendingWithdrawalStore.ToJson(new[] { delete, Session("sess-1") }));
            Assert.AreEqual(2, read.Count);
            PendingDelete back = read[0];
            Assert.AreEqual(WithdrawnKind.Scan, back.Kind);
            Assert.AreEqual(delete.Name, back.Name);
            Assert.AreEqual(Server, back.Server);
            Assert.AreEqual("sess-1", back.SessionId);
            Assert.AreEqual(delete.SavedAtUtc, back.SavedAtUtc);
            Assert.AreEqual(DateTimeKind.Utc, back.SavedAtUtc.Kind);
            Assert.AreEqual(202, back.LastStatus);
            Assert.AreEqual(WithdrawnKind.Session, read[1].Kind);
            Assert.IsNull(read[1].LastStatus, "not asked yet");
        }

        [Test]
        public void Put_KeepsOneRecordPerDelete_TheNewestLast()
        {
            _store.Put(Scan("a.glb"));
            _store.Put(Session("sess-1"));
            _store.Put(Scan("a.glb", Other));
            PendingDelete again = Scan("a.glb");
            again.LastStatus = 0;
            _store.Put(again);
            List<PendingDelete> all = _store.All();
            Assert.AreEqual(3, all.Count, "the same name on another server is another delete");
            Assert.AreEqual(Other, all[1].Server);
            Assert.AreEqual("a.glb", all[2].Name);
            Assert.AreEqual(0, all[2].LastStatus);
        }

        [Test]
        public void Put_IgnoresADeleteWithoutANameOrAServer()
        {
            _store.Put(null);
            _store.Put(new PendingDelete { Kind = WithdrawnKind.Session, Name = "", Server = Server });
            _store.Put(new PendingDelete { Kind = WithdrawnKind.Scan, Name = "a.glb", Server = null });
            Assert.AreEqual(0, _writes);
            Assert.IsEmpty(_store.All());
        }

        [Test]
        public void Put_PastTheLimit_DropsTheOldest_AndSaysWhich()
        {
            for (int i = 1; i <= PendingWithdrawalStore.MaxDeletes; i++) Assert.IsEmpty(_store.Put(Session("sess-" + i)));
            List<PendingDelete> dropped = _store.Put(Session("sess-new"));
            CollectionAssert.AreEqual(new[] { "sess-1" }, dropped.ConvertAll(d => d.Name), "the caller logs what is no longer asked");
            Assert.AreEqual(PendingWithdrawalStore.MaxDeletes, _store.All().Count);
            Assert.AreEqual("sess-new", _store.All()[PendingWithdrawalStore.MaxDeletes - 1].Name);
        }

        [Test]
        public void On_ListsOneServersDeletes_ScansBeforeFrames()
        {
            // A scan's delete takes the sessions only it names, so the scans go first, as Withdraw always sent them.
            _store.Put(Session("sess-1"));
            _store.Put(Scan("a.glb"));
            _store.Put(Scan("b.glb", Other));
            _store.Put(Scan("older.glb"));
            CollectionAssert.AreEqual(new[] { "a.glb", "older.glb", "sess-1" }, _store.On(Server).ConvertAll(d => d.Name));
            CollectionAssert.AreEqual(new[] { "b.glb" }, _store.On(Other).ConvertAll(d => d.Name));
            Assert.IsTrue(_store.HasSession("sess-1", Server));
            Assert.IsTrue(_store.HasSession("sess-1", Other), "b.glb belongs to sess-1 too");
            Assert.IsFalse(_store.HasSession("sess-2", Server));
            Assert.IsFalse(_store.HasSession(null, Server));
        }

        private const string ScanDeleted = @"{""ok"":true,""filename"":""a.glb"",""keyframes"":0}";
        private const string ScanNotFound = @"{""error"":""Scan not found""}";
        private const string SessionDeleted = @"{""ok"":true,""sessionId"":""sess-1"",""bytes"":9,""scans"":[]}";
        private const string FramesDeleted = @"{""ok"":true,""sessionId"":""sess-1"",""bytes"":9}";
        private const string SessionNotFound = @"{""error"":""Session not found""}";
        private const string Pending = @"{""ok"":true,""pending"":true}";
        private const string InvalidName = @"{""error"":""Invalid filename""}";

        [TestCase(WithdrawnKind.Scan, true, 200L, ScanDeleted, ExpectedResult = DeleteVerdict.Done)]
        [TestCase(WithdrawnKind.Scan, false, 404L, ScanNotFound, ExpectedResult = DeleteVerdict.Done)]
        [TestCase(WithdrawnKind.Session, true, 200L, SessionDeleted, ExpectedResult = DeleteVerdict.Done)]
        [TestCase(WithdrawnKind.Session, false, 404L, SessionNotFound, ExpectedResult = DeleteVerdict.Done)]
        // A session's delete answered without `scans` (a server from before they went with it): the frames only.
        [TestCase(WithdrawnKind.Session, true, 200L, FramesDeleted, ExpectedResult = DeleteVerdict.FramesOnly)]
        // Not the delete route's own answers: a server without the route, a web front, another route's 404.
        [TestCase(WithdrawnKind.Scan, true, 200L, "", ExpectedResult = DeleteVerdict.Unconfirmed)]
        [TestCase(WithdrawnKind.Scan, true, 200L, "<!doctype html><html></html>", ExpectedResult = DeleteVerdict.Unconfirmed)]
        [TestCase(WithdrawnKind.Session, true, 204L, "", ExpectedResult = DeleteVerdict.Unconfirmed)]
        [TestCase(WithdrawnKind.Session, true, 200L, null, ExpectedResult = DeleteVerdict.Unconfirmed)]
        [TestCase(WithdrawnKind.Scan, false, 404L, "404 Not Found", ExpectedResult = DeleteVerdict.Unconfirmed)]
        [TestCase(WithdrawnKind.Session, false, 404L, "404 Not Found", ExpectedResult = DeleteVerdict.Unconfirmed)]
        [TestCase(WithdrawnKind.Scan, false, 404L, SessionNotFound, ExpectedResult = DeleteVerdict.Unconfirmed)]
        [TestCase(WithdrawnKind.Session, false, 404L, ScanNotFound, ExpectedResult = DeleteVerdict.Unconfirmed)]
        [TestCase(WithdrawnKind.Scan, true, 200L, @"{""ok"":true}", ExpectedResult = DeleteVerdict.Unconfirmed)]
        [TestCase(WithdrawnKind.Scan, true, 200L, @"{""ok"":false,""filename"":""a.glb""}", ExpectedResult = DeleteVerdict.Unconfirmed)]
        [TestCase(WithdrawnKind.Scan, true, 202L, Pending, ExpectedResult = DeleteVerdict.Accepted)]
        [TestCase(WithdrawnKind.Session, true, 202L, "", ExpectedResult = DeleteVerdict.Accepted)]
        [TestCase(WithdrawnKind.Scan, false, 0L, null, ExpectedResult = DeleteVerdict.TryAgain)]
        [TestCase(WithdrawnKind.Session, false, 408L, "", ExpectedResult = DeleteVerdict.TryAgain)]
        [TestCase(WithdrawnKind.Scan, false, 409L, "", ExpectedResult = DeleteVerdict.TryAgain)]
        [TestCase(WithdrawnKind.Session, false, 429L, "", ExpectedResult = DeleteVerdict.TryAgain)]
        [TestCase(WithdrawnKind.Scan, false, 500L, "", ExpectedResult = DeleteVerdict.TryAgain)]
        [TestCase(WithdrawnKind.Session, false, 503L, "", ExpectedResult = DeleteVerdict.TryAgain)]
        [TestCase(WithdrawnKind.Scan, false, 401L, "", ExpectedResult = DeleteVerdict.Waiting)]
        [TestCase(WithdrawnKind.Session, false, 403L, "", ExpectedResult = DeleteVerdict.Waiting)]
        [TestCase(WithdrawnKind.Scan, false, 400L, InvalidName, ExpectedResult = DeleteVerdict.Refused)]
        [TestCase(WithdrawnKind.Session, false, 400L, @"{""error"":""Invalid session id""}", ExpectedResult = DeleteVerdict.Refused)]
        // Nor is a 4xx without the server's `error`, a 405 (which it never answers) or its 421 to a host name it does not
        // take: something else may have the address.
        [TestCase(WithdrawnKind.Scan, false, 400L, "", ExpectedResult = DeleteVerdict.Unconfirmed)]
        [TestCase(WithdrawnKind.Session, false, 400L, "<h1>400 Bad Request</h1>", ExpectedResult = DeleteVerdict.Unconfirmed)]
        [TestCase(WithdrawnKind.Scan, false, 405L, "<h1>405 Not Allowed</h1>", ExpectedResult = DeleteVerdict.Unconfirmed)]
        [TestCase(WithdrawnKind.Session, false, 405L, @"{""error"":""Method Not Allowed""}", ExpectedResult = DeleteVerdict.Unconfirmed)]
        [TestCase(WithdrawnKind.Session, false, 421L, @"{""error"":""This server does not answer to that name""}", ExpectedResult = DeleteVerdict.Unconfirmed)]
        public DeleteVerdict ADeleteAnswer_SaysWhetherItIsGone(WithdrawnKind kind, bool ok, long status, string body)
        {
            // 202 is a success to UnityWebRequest, but the scan is still on the server until its jobs end: only the delete
            // route's own 200 or 404 confirm it. A server from before 2026-12-02 answered 409 while a job ran on the scan:
            // it goes through later.
            return PendingWithdrawalStore.Verdict(kind, ok, status, body);
        }

        [TestCase(DeleteVerdict.Done)]
        [TestCase(DeleteVerdict.Refused)]
        public void AConfirmedOrRefusedDelete_IsForgotten(DeleteVerdict verdict)
        {
            _store.Put(Scan("a.glb"));
            _store.Put(Session("sess-1"));
            Assert.IsFalse(_store.Settle(Scan("a.glb"), verdict, verdict == DeleteVerdict.Done ? 200 : 400));
            CollectionAssert.AreEqual(new[] { "sess-1" }, _store.All().ConvertAll(d => d.Name));
            Assert.IsFalse(_store.Settle(Session("sess-1"), DeleteVerdict.Done, 404));
            Assert.AreEqual("", _text, "nothing left: the setting is removed");
        }

        [Test]
        public void ASessionsFramesDeletedAlone_IsForgotten()
        {
            // Asked again, the same server would answer the same, so it is not kept to ask.
            _store.Put(Session("sess-1"));
            Assert.IsFalse(_store.Settle(Session("sess-1"), DeleteVerdict.FramesOnly, 200));
            Assert.AreEqual("", _text);
        }

        [Test]
        public void ThatAModelMayBeLeft_IsKeptWithTheSessionsOtherDeletes()
        {
            // The session's delete was answered without saying (FramesOnly): what is confirmed of the session later, at a
            // later launch too, still says so.
            _store.Put(Scan("a.glb"));
            _store.Put(Scan("b.glb", sessionId: "sess-2"));
            _store.Put(Scan("c.glb", Other));
            _store.MarkModelMayBeLeft("sess-1", Server);

            List<PendingDelete> kept = _store.All();
            CollectionAssert.AreEqual(new[] { true, false, false }, kept.ConvertAll(d => d.ModelMayBeLeft),
                                      "this session's, on this server");
            _store.Settle(Scan("a.glb"), DeleteVerdict.TryAgain, 503);
            Assert.IsTrue(_store.All()[0].ModelMayBeLeft, "and it stays through a later answer");
        }

        [TestCase(DeleteVerdict.Accepted, 202L)]
        [TestCase(DeleteVerdict.TryAgain, 0L)]
        [TestCase(DeleteVerdict.TryAgain, 409L)]
        [TestCase(DeleteVerdict.TryAgain, 503L)]
        [TestCase(DeleteVerdict.Waiting, 401L)]
        [TestCase(DeleteVerdict.Unconfirmed, 200L)]
        [TestCase(DeleteVerdict.Unconfirmed, 204L)]
        [TestCase(DeleteVerdict.Unconfirmed, 404L)]
        [TestCase(DeleteVerdict.Unconfirmed, 400L)]
        [TestCase(DeleteVerdict.Unconfirmed, 405L)]
        [TestCase(DeleteVerdict.Unconfirmed, 421L)]
        [TestCase(DeleteVerdict.TryAgain, 408L)]
        [TestCase(DeleteVerdict.TryAgain, 429L)]
        [TestCase(DeleteVerdict.Waiting, 403L)]
        public void AnyOtherAnswer_KeepsTheDelete_WithItsStatus(DeleteVerdict verdict, long status)
        {
            // Never given up for the number of asks or its age: the withdrawal is a promise, and only the server ends it.
            _store.Put(Scan("a.glb"));
            for (int i = 0; i < 50; i++) Assert.IsTrue(_store.Settle(Scan("a.glb"), verdict, status), "ask " + (i + 1));
            Assert.AreEqual(status, _store.All()[0].LastStatus);
            Assert.AreEqual(verdict == DeleteVerdict.Waiting, PendingWithdrawalStore.WaitsForSignIn(_store.All()[0]));
            Assert.AreEqual(verdict == DeleteVerdict.Unconfirmed, PendingWithdrawalStore.IsUnconfirmed(_store.All()[0]));
            Assert.AreEqual(2, _writes, "kept, then its first answer: the same answer again writes nothing (PlayerPrefs on a device)");
        }

        [Test]
        public void NoAnswer_IsKeptAsStatusZero_HoweverTheRequestGaveIt()
        {
            // UnityWebRequest may give -1 for a request that got no answer.
            _store.Put(Scan("a.glb"));
            Assert.AreEqual(DeleteVerdict.TryAgain, PendingWithdrawalStore.Verdict(WithdrawnKind.Scan, false, -1, null));
            Assert.IsTrue(_store.Settle(Scan("a.glb"), DeleteVerdict.TryAgain, -1));
            Assert.AreEqual(0L, _store.All()[0].LastStatus);
            StringAssert.Contains("(no answer from the server)", PendingWithdrawalStore.Describe(_store.All(), Server));
        }

        [Test]
        public void SettlingADeleteNotKept_ChangesNothing()
        {
            _store.Put(Scan("a.glb"));
            int writes = _writes;
            Assert.IsFalse(_store.Settle(Scan("a.glb", Other), DeleteVerdict.TryAgain, 0));
            Assert.IsFalse(_store.Settle(Session("a.glb"), DeleteVerdict.Done, 200), "a session of that name is another delete");
            Assert.IsFalse(_store.Settle(null, DeleteVerdict.Done, 200));
            Assert.AreEqual(writes, _writes);
        }

        [Test]
        public void TheWaitBetweenAsks_Doubles_UpToAMinute()
        {
            Assert.AreEqual(0.5f, PendingWithdrawalStore.RetrySeconds(0));
            Assert.AreEqual(1f, PendingWithdrawalStore.RetrySeconds(1));
            Assert.AreEqual(32f, PendingWithdrawalStore.RetrySeconds(6));
            Assert.AreEqual(PendingWithdrawalStore.MaxRetrySeconds, PendingWithdrawalStore.RetrySeconds(7));
            Assert.AreEqual(PendingWithdrawalStore.MaxRetrySeconds, PendingWithdrawalStore.RetrySeconds(1000));
        }

        [Test]
        public void ADelete_WaitsLongerThanTheServerWaitsForItsJobs()
        {
            // The server asks the jobs on the scan to stop and waits 5 s for them (it waited up to 15 s for the upload's
            // optimize job before 2026-12-02) before it answers; the other session requests' 10 s gave up first.
            Assert.GreaterOrEqual(UploadPolicy.DeleteTimeoutSeconds, 30);
            Assert.Greater(UploadPolicy.DeleteTimeoutSeconds, UploadPolicy.ControlTimeoutSeconds);
        }

        [Test]
        public void Settings_SayNothing_WhenNothingWaits()
        {
            Assert.IsNull(PendingWithdrawalStore.Describe(new PendingDelete[0], Server));
            Assert.IsNull(PendingWithdrawalStore.Describe(null, Server));
        }

        [Test]
        public void Settings_OnlyCountTheDeletesOfAnotherSignIn_ByScan()
        {
            Assert.IsNull(PendingWithdrawalStore.DescribeHeld(new PendingDelete[0]));
            PendingDelete session = Session("sess-1"), model = Scan("a.glb");
            model.SessionId = "sess-1";
            session.Owner = model.Owner = ScanQueueOwner.Configured("a-token");
            string one = PendingWithdrawalStore.DescribeHeld(new[] { session, model });
            Assert.AreEqual("Withdrawal not confirmed yet for 1 scan made with another sign-in or Scan server. The app asks for the delete once " +
                            "that is in use again.", one);
            StringAssert.StartsWith("Withdrawal not confirmed yet for 2 scans made with",
                                    PendingWithdrawalStore.DescribeHeld(new[] { session, model, Session("sess-2") }));
        }

        [Test]
        public void Settings_SayWhatWaits_AndWhy_ButNeverThatItIsDeleted()
        {
            PendingDelete scan = Scan("a.glb");
            scan.LastStatus = 202;
            PendingDelete session = Session("sess-1");
            session.LastStatus = 202;
            string line = PendingWithdrawalStore.Describe(new[] { scan, session }, Server);
            Assert.AreEqual("Withdrawal not confirmed yet on " + Server + ": a scan's model and a session's frames (the server deletes them " +
                            "once the jobs using them have ended). The app asks again until the server confirms, also after a restart.", line);

            session.LastStatus = 0;
            scan.LastStatus = 0;
            StringAssert.Contains("(no answer from the server)", PendingWithdrawalStore.Describe(new[] { scan, session }, Server));
            session.LastStatus = 401;
            StringAssert.Contains("(the server asks for a sign-in)", PendingWithdrawalStore.Describe(new[] { scan, session }, Server));
            session.LastStatus = 404;
            string unconfirmed = PendingWithdrawalStore.Describe(new[] { scan, session }, Server);
            StringAssert.Contains("(the answer was not the delete's own: an old server, or something else at its address)", unconfirmed);
            StringAssert.DoesNotContain("deleted", unconfirmed);
            Assert.IsFalse(PendingWithdrawalStore.IsUnconfirmed(Session("sess-2")), "not asked yet");
            StringAssert.Contains("(not asked yet)", PendingWithdrawalStore.Describe(new[] { Session("sess-2") }, Server));
            PendingDelete busy = Scan("b.glb");
            busy.LastStatus = 409;
            StringAssert.Contains("2 scan models (the server answered HTTP 409)", PendingWithdrawalStore.Describe(new[] { busy, Scan("c.glb") }, Server));

            string two = PendingWithdrawalStore.Describe(new[] { scan, Session("sess-2", Other) }, Server);
            string[] lines = two.Split('\n');
            Assert.AreEqual(2, lines.Length, "a line per server");
            StringAssert.StartsWith("Withdrawal not confirmed yet on " + Other + ": a session's frames", lines[1]);
            StringAssert.EndsWith("The app asks again once it is pointed at that server.", lines[1]);
            foreach (string text in new[] { line, two }) StringAssert.DoesNotContain("deleted", text);
        }

        [TestCase(200L)]
        [TestCase(404L)]
        [TestCase(405L)]
        [TestCase(421L)]
        [TestCase(401L)]
        public void Settings_SayWhenADeleteIsAskedAgain_ThatIsNotAskedOverAndOver(long status)
        {
            // A sign-in's refusal, or an answer that was not the delete's own: asked over and over, it would only come back.
            PendingDelete session = Session("sess-1");
            session.LastStatus = status;
            Assert.IsTrue(PendingWithdrawalStore.AskedLater(session));
            StringAssert.EndsWith("The app asks again when you come back to it, when you sign in, or when it next starts.",
                                  PendingWithdrawalStore.Describe(new[] { session }, Server));

            PendingDelete scan = Scan("a.glb");
            scan.LastStatus = 202;
            Assert.IsFalse(PendingWithdrawalStore.AskedLater(scan));
            StringAssert.EndsWith("The app asks again until the server confirms, also after a restart.",
                                  PendingWithdrawalStore.Describe(new[] { scan }, Server), "this one is asked for all the while");
            foreach (PendingDelete[] both in new[] { new[] { session, scan }, new[] { scan, session } })
            {
                StringAssert.EndsWith("The app asks again when you come back to it, when you sign in, or when it next starts.",
                                      PendingWithdrawalStore.Describe(both, Server), "the other is not, and only then are both asked for");
            }
            foreach (PendingDelete delete in new[] { session, scan })
            {
                StringAssert.EndsWith("The app asks again once it is pointed at that server.",
                                      PendingWithdrawalStore.Describe(new[] { delete }, Other), "the app points at another server");
                StringAssert.EndsWith(delete == session ? "The app asks again once it is pointed at that server."
                                          : "The app asks again until the server confirms, and after a restart once it is pointed at that server.",
                                      PendingWithdrawalStore.Describe(new[] { delete }, Other, server => server == Server), "and still asks this one");
            }
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("not json")]
        [TestCase("{\"kind\":\"scan\",\"name\":\"a.glb\",\"server\":\"https://a/\"}")]
        [TestCase("[1,\"x\",null]")]
        [TestCase("[{\"kind\":\"scan\",\"name\":\"\",\"server\":\"https://a/\"},{\"kind\":\"session\",\"name\":\"sess-1\"}]")]
        [TestCase("[{\"kind\":\"model\",\"name\":\"a.glb\",\"server\":\"https://a/\"},{\"name\":\"b.glb\",\"server\":\"https://a/\"}]")]
        public void DamagedText_ReadsAsNoDeletes(string text)
        {
            Assert.IsEmpty(PendingWithdrawalStore.Parse(text));
        }

        [Test]
        public void AnEntryWithNoDateOrAnOddStatus_IsStillAsked()
        {
            List<PendingDelete> read = PendingWithdrawalStore.Parse(
                "[{\"kind\":\"session\",\"name\":\"sess-1\",\"server\":\"https://a/\",\"lastStatus\":-3}]");
            Assert.AreEqual(1, read.Count);
            Assert.AreEqual(DateTime.MinValue, read[0].SavedAtUtc);
            Assert.IsNull(read[0].LastStatus);
            Assert.IsNull(read[0].SessionId);
        }
    }
}

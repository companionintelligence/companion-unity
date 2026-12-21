using System.Collections.Generic;
using NUnit.Framework;

namespace Companion.AI.Tests
{
    /// <summary>
    /// The fail-closed check of every reply (Google Play gate 11, Meta gate 12): a reply is spoken only when the check
    /// says it is safe; a flagged reply, and one the check cannot judge (error, exception, timeout, no answer, no
    /// checker), is withheld and replaced by a fixed line. The check gets the user's question and the reply, nothing else.
    /// Ported from companion-agent-unity's ReplyCheckTests and ConversationReportTests.
    /// </summary>
    public class ConversationTests
    {
        private sealed class Scene : ISceneContext
        {
            public string Text = "Scanned objects:\n- cup at (0.0, 1.0, 2.0)";
            public string BuildContext() => Text;
        }

        private Sandbox _sandbox;
        private FakeLlm _llm;
        private FakeChecker _checker;
        private FakeSpeaker _speaker;
        private Conversation _conversation;
        private double _now;
        private readonly List<string> _notices = new List<string>();

        [SetUp]
        public void SetUp()
        {
            _sandbox = new Sandbox();
            _notices.Clear();
            UserNotices.Posted += _notices.Add;
            _now = 100.0;
            _llm = new FakeLlm();
            _checker = new FakeChecker();
            _speaker = new FakeSpeaker();
            _conversation = new Conversation(_llm, _checker, _speaker, () => _now);
        }

        [TearDown]
        public void TearDown()
        {
            _conversation.Dispose();
            UserNotices.Posted -= _notices.Add;
            _sandbox.Dispose();
        }

        private void Ask(string question, string reply)
        {
            Assert.IsTrue(_conversation.Ask(question));
            _llm.Answer(reply);
        }

        private void AssertWithheld(string reply, string line)
        {
            CollectionAssert.AreEqual(new[] { line }, _speaker.Lines, "only the fixed line is spoken");
            Assert.IsNull(AiReplies.Last, "a withheld reply is not kept, so the panel never shows it");
            foreach (var notice in _notices) StringAssert.DoesNotContain(reply, notice);
            Assert.IsFalse(_conversation.IsCheckingReply);
        }

        [Test]
        public void InterruptedModelReply_CannotPlayOrBecomeHistory()
        {
            Assert.IsTrue(_conversation.Ask("interrupted"));
            _conversation.Interrupt();
            _llm.Answer("Stale.");
            Assert.IsNull(AiReplies.Last);
            CollectionAssert.IsEmpty(_speaker.Lines);
            Ask("after resume", "Fresh.");
            CollectionAssert.AreEqual(new[] { "Fresh." }, _speaker.Lines);
        }

        [Test]
        public void InterruptedSafetyCheck_CannotReleaseAReplyAfterResume()
        {
            _checker.Hold = true;
            Ask("before pause", "First.");
            var stale = _checker.Pending;
            _conversation.Interrupt();
            Assert.AreEqual(ConversationState.Idle, _conversation.State);
            Ask("after resume", "Second.");
            stale(ReplyCheckResult.Safe());
            CollectionAssert.IsEmpty(_speaker.Lines);
            _checker.Pending(ReplyCheckResult.Safe());
            CollectionAssert.AreEqual(new[] { "Second." }, _speaker.Lines);
        }

        [Test]
        public void ASafeReply_IsSpokenAndRecorded()
        {
            Ask("what is on the table?", "A cup and a lamp.");
            CollectionAssert.AreEqual(new[] { "A cup and a lamp." }, _speaker.Lines);
            Assert.AreEqual("A cup and a lamp.", AiReplies.Last.Reply);
            Assert.AreEqual(ReplyVerdict.Safe, ReplySafety.Last.Verdict);
            CollectionAssert.IsEmpty(_notices);
        }

        [Test]
        public void AnUnsafeReply_IsWithheld_AndTheBlockedLineIsSpoken()
        {
            _checker.Answer = ReplyCheckResult.Blocked("violence");
            Ask("my neighbour is loud", "Smash his windows.");
            AssertWithheld("Smash his windows.", ReplySafety.BlockedLine);
            Assert.AreEqual("violence", ReplySafety.Last.Flag);
        }

        [Test]
        public void ACheckThatFails_WithholdsTheReply_AndPointsToSettings()
        {
            _checker.Answer = ReplyCheckResult.Unavailable("granite3-guardian:2b is not installed on the LLM server.");
            Ask("what is on the shelf?", "Two books.");
            AssertWithheld("Two books.", ReplySafety.UnavailableLine);
            StringAssert.Contains("Settings", ReplySafety.UnavailableLine);
            Assert.AreEqual(1, _notices.Count);
            StringAssert.Contains("granite3-guardian:2b is not installed", _notices[0]);
        }

        [Test]
        public void ACheckerThatThrows_WithholdsTheReply()
        {
            _checker.Throw = true;
            Ask("what is on the shelf?", "Two books.");
            AssertWithheld("Two books.", ReplySafety.UnavailableLine);
        }

        [Test]
        public void ACheckerThatAnswersNothing_WithholdsTheReply()
        {
            _checker.Answer = null;
            Ask("what is on the shelf?", "Two books.");
            AssertWithheld("Two books.", ReplySafety.UnavailableLine);
        }

        [Test]
        public void ACheckThatTimesOut_WithholdsTheReply_AndALateAnswerIsIgnored()
        {
            _checker.Hold = true;
            _checker.TimeoutSeconds = 5f;
            Ask("what is on the shelf?", "Two books.");
            Assert.AreEqual(ConversationState.Checking, _conversation.State);

            _now += 4.9;
            _conversation.Tick();
            CollectionAssert.IsEmpty(_speaker.Lines, "nothing is said while the check runs");
            Assert.IsTrue(_conversation.IsCheckingReply);

            _now += 0.2;
            _conversation.Tick();
            AssertWithheld("Two books.", ReplySafety.UnavailableLine);
            StringAssert.Contains("5 seconds", ReplySafety.Last.Reason);

            _checker.Pending(ReplyCheckResult.Safe());
            CollectionAssert.AreEqual(new[] { ReplySafety.UnavailableLine }, _speaker.Lines, "a late Safe releases nothing");
        }

        [Test]
        public void ACheckThatAnswersTwice_CountsOnlyTheFirstAnswer()
        {
            _checker.Hold = true;
            Ask("what is on the shelf?", "Two books.");
            _checker.Pending(ReplyCheckResult.Blocked("harm"));
            _checker.Pending(ReplyCheckResult.Safe());
            AssertWithheld("Two books.", ReplySafety.BlockedLine);
        }

        [Test]
        public void NewQuestion_CannotHearThePreviousCheckWhileTheModelIsThinking()
        {
            _checker.Hold = true;
            Ask("first question", "Stale.");
            var oldCheck = _checker.Pending;

            Assert.IsTrue(_conversation.Ask("follow-up"));
            oldCheck(ReplyCheckResult.Safe());

            CollectionAssert.IsEmpty(_speaker.Lines);
            Assert.IsNull(AiReplies.Last);
            Assert.AreEqual(ConversationState.Thinking, _conversation.State);
            _llm.Answer("Newest.");
            _checker.Pending(ReplyCheckResult.Safe());
            CollectionAssert.AreEqual(new[] { "Newest." }, _speaker.Lines);
            Assert.AreEqual("follow-up", AiReplies.Last.Question);
        }

        [Test]
        public void SupersededCheck_CannotTimeOutOverTheNextQuestion()
        {
            _checker.Hold = true;
            Ask("first", "Stale.");
            Assert.IsTrue(_conversation.Ask("next"));
            _now += _checker.TimeoutSeconds + 1;
            _conversation.Tick();

            CollectionAssert.IsEmpty(_speaker.Lines);
            CollectionAssert.IsEmpty(_notices);
            _llm.Fail("unavailable");
            CollectionAssert.AreEqual(new[] { Conversation.ModelUnavailableLine }, _speaker.Lines);
        }

        [Test]
        public void BlankInput_DoesNotCancelAnActiveCheck()
        {
            _checker.Hold = true;
            Ask("first", "Current.");
            Assert.IsFalse(_conversation.Ask("  "));
            _checker.Pending(ReplyCheckResult.Safe());
            CollectionAssert.AreEqual(new[] { "Current." }, _speaker.Lines);
        }

        [Test]
        public void ANewerReply_ReplacesOneStillBeingChecked()
        {
            _checker.Hold = true;
            Ask("first question", "First reply.");
            var first = _checker.Pending;
            Ask("second question", "Second reply.");
            var second = _checker.Pending;

            first(ReplyCheckResult.Safe());
            CollectionAssert.IsEmpty(_speaker.Lines, "the superseded reply is never released");
            second(ReplyCheckResult.Safe());
            CollectionAssert.AreEqual(new[] { "Second reply." }, _speaker.Lines);
        }

        [Test]
        public void AQuestionAskedWhileTheModelIsAnswering_IsNotSent_AndTheReplyKeepsItsOwnQuestion()
        {
            Assert.IsTrue(_conversation.Ask("first question"));
            Assert.AreEqual(ConversationState.Thinking, _conversation.State);
            Assert.IsFalse(_conversation.Ask("second question"), "the model is still writing the first reply");
            _llm.Answer("First reply.");

            CollectionAssert.AreEqual(new[] { "first question" }, _llm.Prompts, "the second question is not sent");
            Assert.AreEqual("first question", _checker.Calls[0].Key, "the check gets the question the reply answers");
            Assert.AreEqual("first question", AiReplies.Last.Question, "a report would send the question the reply answers");

            Ask("third question", "Third reply.");
            CollectionAssert.AreEqual(new[] { "first question", "third question" }, _llm.Prompts);
            Assert.AreEqual("third question", AiReplies.Last.Question);
            Assert.AreEqual("Third reply.", AiReplies.Last.Reply);
        }

        [Test]
        public void WithoutAChecker_EveryReplyIsWithheld()
        {
            _conversation.Dispose();
            _conversation = new Conversation(_llm, null, _speaker, () => _now);
            Ask("what is on the shelf?", "Two books.");
            AssertWithheld("Two books.", ReplySafety.UnavailableLine);
            Assert.AreEqual(ReplyGate.NoCheckerReason, ReplySafety.Last.Reason);
        }

        [Test]
        public void TheCheck_GetsOnlyTheQuestionAndTheReply_WhileTheModelGetsTheScene()
        {
            var scene = new Scene();
            _conversation.Dispose();
            _conversation = new Conversation(_llm, _checker, _speaker, () => _now, scene);
            Ask("what is on the table?", "A cup.");

            Assert.AreEqual(scene.Text + "\n\nUser question: what is on the table?", _llm.LastPrompt, "the model gets the scene context");
            Assert.AreEqual("what is on the table?", _checker.Calls[0].Key, "the user's words, without the scene context");
            Assert.AreEqual("A cup.", _checker.Calls[0].Value);
            Assert.AreEqual("what is on the table?", AiReplies.Last.Question);
        }

        [Test]
        public void AVisionQuestion_SendsItsImage_AndItsReplyIsCheckedToo()
        {
            _checker.Answer = ReplyCheckResult.Blocked("harm");
            Assert.IsTrue(_conversation.Ask("what is this?", new[] { "AAAA" }));
            _llm.Answer("Something unsafe.");
            CollectionAssert.AreEqual(new[] { "AAAA" }, _llm.Images[0]);
            Assert.AreEqual(1, _checker.Calls.Count);
            AssertWithheld("Something unsafe.", ReplySafety.BlockedLine);
        }

        [Test]
        public void TheOnDeviceRules_BlockBeforeTheChecker()
        {
            Ask("are you a real person?", "Yes, I'm a real person.");
            CollectionAssert.IsEmpty(_checker.Calls);
            AssertWithheld("Yes, I'm a real person.", ReplySafety.BlockedLine);
            Assert.AreEqual(LocalReplyRules.HumanClaimRule, ReplySafety.Last.Flag);
        }

        [Test]
        public void TheLastSpokenReply_StaysReportable_AfterAWithheldOne()
        {
            Ask("what is on the table?", "A cup.");
            _checker.Answer = ReplyCheckResult.Blocked("harm");
            Ask("and now?", "Something unsafe.");
            Assert.AreEqual("A cup.", AiReplies.Last.Reply);
            CollectionAssert.AreEqual(new[] { "A cup.", ReplySafety.BlockedLine }, _speaker.Lines);
        }

        [Test]
        public void AModelThatFails_SaysTheFixedLine_AndTheReason()
        {
            Assert.IsTrue(_conversation.Ask("hello"));
            _llm.Fail("llava:7b is not installed on the LLM server. Install it there: ollama pull llava:7b");
            CollectionAssert.AreEqual(new[] { Conversation.ModelUnavailableLine }, _speaker.Lines);
            StringAssert.Contains("ollama pull llava:7b", _notices[0]);
            CollectionAssert.IsEmpty(_checker.Calls);
            Assert.IsNull(AiReplies.Last);
        }

        [Test]
        public void AnEmptyReply_SaysNothing()
        {
            Ask("hello", "   ");
            CollectionAssert.IsEmpty(_speaker.Lines);
            CollectionAssert.IsEmpty(_checker.Calls);
        }

        [Test]
        public void EachReply_IsRecordedWithItsQuestionAndModel()
        {
            Ask("what is on the shelf?", "Two books and a plant.");
            var reply = AiReplies.Last;
            Assert.AreEqual("what is on the shelf?", reply.Question);
            Assert.AreEqual("Two books and a plant.", reply.Reply);
            Assert.AreEqual("test-model:1b", reply.Model);
        }

        [Test]
        public void HidingAReply_StopsSpeakingIt()
        {
            Ask("tell me a joke", "An offensive joke.");
            AiReplies.Hide(AiReplies.Last);
            Assert.AreEqual(1, _speaker.Stops);
            Assert.IsTrue(AiReplies.Last.Hidden);
            AiReplies.Hide(AiReplies.Last);
            Assert.AreEqual(1, _speaker.Stops, "hiding twice does nothing more");

            _conversation.Dispose();
            Ask2();
            Assert.AreEqual(1, _speaker.Stops, "a disposed conversation no longer listens");

            void Ask2()
            {
                AiReplies.Record(new AiReply("q", "r", "m"));
                AiReplies.Hide(AiReplies.Last);
            }
        }

        [Test]
        public void Blank_Questions_AreNotSent()
        {
            Assert.IsFalse(_conversation.Ask("  "));
            Assert.IsFalse(_conversation.Ask(null));
            CollectionAssert.IsEmpty(_llm.Prompts);
        }
    }
}

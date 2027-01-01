using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace Companion.AI.Tests
{
    /// <summary>
    /// A language model server that cannot be reached at the start is asked again, with growing pauses and when the person
    /// comes back to the app, until its models are loaded (on a Quest 3 on 2026-12-30 it was asked once, and the panel said
    /// "not ready" from then on). The clock is the test's.
    /// </summary>
    public class WarmUpRetryTests
    {
        private const string Down = "the LLM server could not be reached.";

        private double _now;
        private List<Action<string>> _tries;
        private int _changes;
        private WarmUpRetry _warmUp;

        [SetUp]
        public void SetUp()
        {
            _now = 100;
            _tries = new List<Action<string>>();
            _changes = 0;
            _warmUp = new WarmUpRetry(_tries.Add, () => _now);
            _warmUp.Changed += () => _changes++;
        }

        [Test]
        public void SpeechStartsOneLoadAndKeepsTheLatestSuccessfulAnswerFresh()
        {
            _warmUp.Tick();
            _warmUp.Hurry(true);
            Assert.IsEmpty(_tries);
            _warmUp.OnSpeech();
            Assert.IsTrue(_warmUp.IsFirstTry);
            _warmUp.OnSpeech();
            Assert.AreEqual(1, _tries.Count);
            _tries.Single()(null);
            _now += 230;
            _warmUp.Answered(_warmUp.Server);
            _now += 239;
            _warmUp.OnSpeech();
            Assert.AreEqual(1, _tries.Count);
            _now += 1;
            _warmUp.OnSpeech();
            Assert.AreEqual(2, _tries.Count);
            _warmUp.Answered(_warmUp.Server);
            _tries.Last()(Down);
            Assert.IsNull(_warmUp.Problem, "a late hint must not override a checked answer");
        }

        [Test]
        public void SpeechCannotBypassTheBackoffOnAnUnreachableServer()
        {
            _warmUp.OnSpeech();
            _tries.Single()(Down);
            _warmUp.OnSpeech();
            Assert.AreEqual(1, _tries.Count);
            _now += 5;
            _warmUp.Tick();
            Assert.AreEqual(2, _tries.Count);
        }

        [Test]
        public void AFailedTry_IsRepeated_WithGrowingPauses_UntilTheServerAnswers()
        {
            _warmUp.Restart();
            foreach (double pause in new double[] { 5, 10, 20, 40, 60, 60 })
            {
                int before = _tries.Count;
                _tries.Last()(Down);
                Assert.AreEqual(Down, _warmUp.Problem);
                _now += pause - 0.1;
                _warmUp.Tick();
                Assert.AreEqual(before, _tries.Count, "not before " + pause + " s");
                _now += 0.1;
                _warmUp.Tick();
                Assert.AreEqual(before + 1, _tries.Count, "after " + pause + " s");
                _warmUp.Tick();
                Assert.AreEqual(before + 1, _tries.Count, "one try at a time");
                Assert.AreEqual(Down, _warmUp.Problem, "the reason stays on the panel meanwhile");
            }
            Assert.AreEqual(2, _changes, "the first try, and one reason: the same one again is no news");

            _tries.Last()(null);
            Assert.IsNull(_warmUp.Problem);
            Assert.AreEqual(3, _changes);
            _now += 1000;
            _warmUp.Tick();
            _warmUp.Hurry(true);
            Assert.AreEqual(7, _tries.Count, "both models are loaded: nothing more is asked");
        }

        [Test]
        public void TheFirstTry_IsKnownAsSuch_UntilItIsAnswered()
        {
            Assert.AreEqual(WarmUpRetry.NotYet, _warmUp.Problem);
            Assert.IsFalse(_warmUp.IsFirstTry, "nothing is out yet");
            _warmUp.Restart();
            Assert.IsTrue(_warmUp.IsFirstTry);
            Assert.AreEqual(1, _changes, "the panel can say that the models are being loaded");
            _tries[0](Down);
            Assert.IsFalse(_warmUp.IsFirstTry);
            _now += 5;
            _warmUp.Tick();
            Assert.IsFalse(_warmUp.IsFirstTry, "a repeated try keeps the reason on the panel");
        }

        [Test]
        public void ComingBackToTheApp_TriesAFailedServerAtOnce()
        {
            _warmUp.Hurry(false);
            Assert.AreEqual(0, _tries.Count, "nothing has been tried, so nothing is repeated");
            _warmUp.Restart();
            _warmUp.Hurry(false);
            Assert.AreEqual(1, _tries.Count, "the first try is still out");
            _tries[0](Down);
            _now += 5;
            _warmUp.Tick();
            _tries[1](Down);

            _warmUp.Hurry(false);
            Assert.AreEqual(3, _tries.Count);
            _tries[2](Down);
            _now += 5;
            _warmUp.Tick();
            Assert.AreEqual(4, _tries.Count, "and the pauses start again from the shortest");
        }

        [Test]
        public void AfterSleep_ATryThatWasOut_IsReplaced()
        {
            _warmUp.Restart();
            _warmUp.Hurry(true);
            Assert.AreEqual(2, _tries.Count, "its connection went with the sleep");
            _tries[0](Down);
            Assert.AreEqual(WarmUpRetry.NotYet, _warmUp.Problem, "what comes of it no longer counts");
            _tries[1](null);
            Assert.IsNull(_warmUp.Problem);
        }

        [Test]
        public void ANewServer_IsTriedAtOnce_AndTheOldOnesAnswerDropped()
        {
            _warmUp.Restart();
            _tries[0](Down);
            _now += 5;
            _warmUp.Tick();
            _warmUp.Restart();
            Assert.AreEqual(3, _tries.Count);
            Assert.AreEqual(WarmUpRetry.NotYet, _warmUp.Problem);
            Assert.IsTrue(_warmUp.IsFirstTry);
            _tries[1](null);
            Assert.AreEqual(WarmUpRetry.NotYet, _warmUp.Problem, "the old server's answer");
            _tries[2]("another reason");
            Assert.AreEqual("another reason", _warmUp.Problem);
        }

        [Test]
        public void ACheckedAnswer_ClearsTheProblem_ForTheServerThatGaveIt()
        {
            _warmUp.Restart();
            _tries[0](Down);
            int server = _warmUp.Server;
            _now += 5;
            _warmUp.Tick();
            _warmUp.Answered(server);
            Assert.IsNull(_warmUp.Problem);
            _tries[1](Down);
            Assert.IsNull(_warmUp.Problem, "the try that was still out has nothing left to say");
            _now += 1000;
            _warmUp.Tick();
            Assert.AreEqual(2, _tries.Count);

            _warmUp.Restart();
            _warmUp.Answered(server);
            Assert.AreEqual(WarmUpRetry.NotYet, _warmUp.Problem, "the last server's answer says nothing about a new one");
        }

        [Test]
        public void ATryThatFailsAtOnce_IsReportedAndRepeated()
        {
            // No address is set: OllamaClient.WarmUp calls back before it returns, and sends nothing.
            int tries = 0;
            var warmUp = new WarmUpRetry(done => { tries++; done("not set up"); }, () => _now);
            var seen = new List<string>();
            warmUp.Changed += () => seen.Add(warmUp.Problem);
            warmUp.Restart();
            CollectionAssert.AreEqual(new[] { "not set up" }, seen);
            _now += 5;
            warmUp.Tick();
            Assert.AreEqual(2, tries);
            CollectionAssert.AreEqual(new[] { "not set up" }, seen);
        }
    }
}

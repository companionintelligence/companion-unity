// The wait for a permission's system prompt (PermissionAsker): what the request waits on while nobody answers, and what
// an answered, timed-out or closed prompt comes to. On an XREAL Aura, a camera prompt nobody saw, and one the system
// closed, were both reported as a refusal (2026-12-03).

using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;

namespace Companion.Capture.Tests
{
    public class PermissionAskerTests
    {
        private const string Camera = CaptureProfile.AndroidCamera;
        private const string Hands = CaptureProfile.AndroidXrHandTracking;

        /// Permissions whose prompts the test answers, on a clock the test moves.
        private sealed class ScriptedPermissions : IPermissionSystem
        {
            public readonly HashSet<string> Granted = new HashSet<string>();
            public readonly List<PermissionPrompt> Prompts = new List<PermissionPrompt>();
            public readonly List<string> Asked = new List<string>();
            /// The next prompts' answer as they are shown, as a permission refused for good answers at once.
            public PromptAnswer AtOnce = PromptAnswer.None;
            public double Now = 100;

            public bool IsGranted(string permission) => Granted.Contains(permission);

            public IPermissionPrompt Ask(string permission)
            {
                var prompt = new PermissionPrompt();
                if (AtOnce != PromptAnswer.None) prompt.Settle(AtOnce);
                Prompts.Add(prompt);
                Asked.Add(permission);
                return prompt;
            }
        }

        private ScriptedPermissions _system;
        private PermissionAsker _asker;
        private PermissionOutcome _outcome;
        private List<string> _waits;

        [SetUp]
        public void SetUp()
        {
            _system = new ScriptedPermissions();
            _asker = new PermissionAsker(_system, () => _system.Now);
            _outcome = null;
            _waits = new List<string>();
        }

        private IEnumerator Request(params string[] permissions)
        {
            _outcome = null;
            return _asker.Request(permissions, o => _outcome = o, _waits.Add);
        }

        [Test]
        public void WhileNobodyHasAnswered_TheRequestWaits_AndSaysWhichPermissionItWaitsFor()
        {
            IEnumerator request = Request(Camera);
            Assert.IsTrue(request.MoveNext(), "waiting");
            CollectionAssert.AreEqual(new[] { Camera }, _waits);
            _system.Now += PermissionAsker.WaitSeconds - 1;
            Assert.IsTrue(request.MoveNext(), "still waiting just before the deadline");
            Assert.IsNull(_outcome);
            Assert.AreEqual(1, _system.Prompts.Count);
            CollectionAssert.AreEqual(new[] { Camera }, _waits, "said once");
        }

        [Test]
        public void AnAllowedPrompt_LeavesNothingMissing()
        {
            IEnumerator request = Request(Camera);
            request.MoveNext();
            _system.Granted.Add(Camera);
            _system.Prompts[0].Settle(PromptAnswer.Allowed);
            Assert.IsFalse(request.MoveNext(), "done");
            Assert.IsTrue(_outcome.AllGranted);
            CollectionAssert.AreEqual(new[] { Camera }, _outcome.Granted);
        }

        [Test]
        public void ARefusedPrompt_IsRefused()
        {
            IEnumerator request = Request(Camera);
            request.MoveNext();
            _system.Prompts[0].Settle(PromptAnswer.Refused);
            Assert.IsFalse(request.MoveNext());
            CollectionAssert.AreEqual(new[] { Camera }, _outcome.Refused);
            Assert.IsEmpty(_outcome.Unanswered);
            Assert.IsFalse(_outcome.AllGranted);
        }

        [Test]
        public void APromptTheSystemClosed_IsUnanswered_NotRefused_AndTheNextRequestAsksAgain()
        {
            IEnumerator request = Request(Camera);
            request.MoveNext();
            _system.Prompts[0].Settle(PromptAnswer.Closed);
            Assert.IsFalse(request.MoveNext());
            CollectionAssert.AreEqual(new[] { Camera }, _outcome.Unanswered);
            Assert.IsEmpty(_outcome.Refused);
            CollectionAssert.AreEqual(new[] { Camera }, _outcome.NotGranted);

            IEnumerator again = Request(Camera);
            Assert.IsTrue(again.MoveNext());
            Assert.AreEqual(2, _system.Prompts.Count, "a new prompt");
        }

        [Test]
        public void ATimedOutPrompt_IsUnanswered_AndTheNextRequestWaitsForIt_RatherThanAskingASecondTime()
        {
            IEnumerator request = Request(Camera);
            request.MoveNext();
            _system.Now += PermissionAsker.WaitSeconds;
            Assert.IsFalse(request.MoveNext(), "the wait ran out");
            CollectionAssert.AreEqual(new[] { Camera }, _outcome.Unanswered);
            Assert.IsEmpty(_outcome.Refused, "nobody said no");

            IEnumerator again = Request(Camera);
            Assert.IsTrue(again.MoveNext(), "waiting again");
            Assert.AreEqual(1, _system.Prompts.Count, "the prompt still open, not a second behind it");
            CollectionAssert.AreEqual(new[] { Camera, Camera }, _waits);

            _system.Granted.Add(Camera);
            _system.Prompts[0].Settle(PromptAnswer.Allowed);
            Assert.IsFalse(again.MoveNext());
            Assert.IsTrue(_outcome.AllGranted);
        }

        [Test]
        public void APromptLeftOpen_EndsTheRequest_SoNothingQueuesBehindIt()
        {
            IEnumerator request = Request(Hands, Camera);
            request.MoveNext();
            _system.Now += PermissionAsker.WaitSeconds;
            Assert.IsFalse(request.MoveNext(), "no second wait");
            CollectionAssert.AreEqual(new[] { Hands, Camera }, _outcome.Unanswered);
            CollectionAssert.AreEqual(new[] { Hands }, _system.Asked, "the camera's would only have queued behind");

            // A later request for the camera is asked for then, behind the one prompt left open.
            IEnumerator camera = Request(Camera);
            Assert.IsTrue(camera.MoveNext());
            CollectionAssert.AreEqual(new[] { Hands, Camera }, _system.Asked);
        }

        [Test]
        public void APromptAnsweredAfterItsRequestGaveUp_IsNotWaitedForAgain()
        {
            IEnumerator request = Request(Camera);
            request.MoveNext();
            _system.Now += PermissionAsker.WaitSeconds;
            request.MoveNext();
            _system.Prompts[0].Settle(PromptAnswer.Refused); // answered while no request waits

            IEnumerator again = Request(Camera);
            Assert.IsTrue(again.MoveNext(), "asked afresh");
            Assert.AreEqual(2, _system.Prompts.Count);
        }

        [Test]
        public void APermissionAllowedElsewhere_WhileItsPromptWaits_EndsTheWait()
        {
            IEnumerator request = Request(Camera);
            request.MoveNext();
            _system.Granted.Add(Camera); // the system's settings, or adb: the prompt has no answer
            _system.Now += PermissionAsker.LookSeconds;
            Assert.IsFalse(request.MoveNext());
            Assert.IsTrue(_outcome.AllGranted);
        }

        [Test]
        public void AGrantedPermission_IsNotAskedFor()
        {
            _system.Granted.Add(Camera);
            Assert.IsFalse(Request(Camera).MoveNext(), "done at once");
            Assert.IsTrue(_outcome.AllGranted);
            Assert.IsEmpty(_system.Prompts);
            Assert.IsEmpty(_waits);
        }

        [Test]
        public void APromptTheSystemAnswersAtOnce_IsNoWait()
        {
            _system.AtOnce = PromptAnswer.Refused; // refused for good: Android shows nothing
            Assert.IsFalse(Request(Camera).MoveNext());
            CollectionAssert.AreEqual(new[] { Camera }, _outcome.Refused);
            Assert.IsEmpty(_waits);
        }

        [Test]
        public void SeveralPermissions_AreAskedOneAtATime()
        {
            IEnumerator request = Request(Camera, Hands);
            request.MoveNext();
            CollectionAssert.AreEqual(new[] { Camera }, _system.Asked);
            _system.Prompts[0].Settle(PromptAnswer.Closed);
            Assert.IsTrue(request.MoveNext(), "on to the next");
            CollectionAssert.AreEqual(new[] { Camera, Hands }, _system.Asked);
            CollectionAssert.AreEqual(new[] { Camera, Hands }, _waits);
            _system.Granted.Add(Hands);
            _system.Prompts[1].Settle(PromptAnswer.Allowed);
            Assert.IsFalse(request.MoveNext());
            CollectionAssert.AreEqual(new[] { Camera }, _outcome.Unanswered);
            CollectionAssert.AreEqual(new[] { Hands }, _outcome.Granted);
            Assert.IsEmpty(_outcome.Refused);
        }

        [Test]
        public void ThePromptMayBeOutOfSight_OnTheAuraOnly()
        {
            StringAssert.Contains("puck's own screen, not in the glasses", CaptureProfile.ForDeviceId("aura").PromptElsewhere);
            foreach (string device in new[] { "quest3", "pico4pro", "android", "ios", "macos", "editor" })
            {
                Assert.IsNull(CaptureProfile.ForDeviceId(device).PromptElsewhere, device);
            }
        }
    }
}

using Companion.AI;
using Companion.Core.XR;
using NUnit.Framework;

namespace Companion.Avatar.Tests
{
    /// <summary>
    /// The main panel's transcript and talk hint. In the Meta XR Simulator run of 2026-12-01 a new question was shown with
    /// the reply to the one before while the companion thought, and a headset was told to hold a grip button whether it
    /// held controllers or tracked hands.
    /// </summary>
    public class AvatarTranscriptTests
    {
        private static readonly AiReply Earlier = new AiReply("What can you help me with?", "I can help you find things in your room.", "test-model");

        [Test]
        public void ANewQuestion_IsNotShownWithTheReplyToTheOneBefore()
        {
            Assert.AreEqual("You: Name one colour.\n", AvatarApp.TranscriptText("Name one colour.", Earlier),
                            "while the companion thinks, the question stands alone");
        }

        [Test]
        public void AReply_IsShownWithTheQuestionItAnswers()
        {
            var reply = new AiReply("Name one colour.", "Blue.", "test-model");
            Assert.AreEqual("You: Name one colour.\nCompanion: Blue.", AvatarApp.TranscriptText("Name one colour.", reply));
            Assert.AreEqual("You: What can you help me with?\nCompanion: I can help you find things in your room.",
                            AvatarApp.TranscriptText("What can you help me with?", Earlier));
        }

        [Test]
        public void AHiddenReply_StaysHidden()
        {
            var reply = new AiReply("Name one colour.", "Something to report.", "test-model");
            AiReplies.Hide(reply);
            Assert.AreEqual("You: Name one colour.\nCompanion: (hidden)", AvatarApp.TranscriptText("Name one colour.", reply));
        }

        [Test]
        public void BeforeAnyQuestion_ThereIsNoTranscript()
        {
            Assert.AreEqual(string.Empty, AvatarApp.TranscriptText(string.Empty, null));
        }

        [Test]
        public void TheTalkHint_NamesTheControlInHand()
        {
            const CompanionRig.HeldInput none = CompanionRig.HeldInput.None, controller = CompanionRig.HeldInput.Controller, hand = CompanionRig.HeldInput.Hand;
            Assert.AreEqual("Hold a grip button and talk.", AvatarApp.HeadsetTalkHint(controller, controller));
            Assert.AreEqual("Hold a grip button and talk.", AvatarApp.HeadsetTalkHint(none, controller));
            string hands = AvatarApp.HeadsetTalkHint(hand, hand);
            StringAssert.DoesNotContain("grip", hands, "tracked hands have no grip button");
            StringAssert.Contains("Hold to talk", hands);
            StringAssert.Contains("pinch", hands);
            Assert.AreEqual(hands, AvatarApp.HeadsetTalkHint(none, hand));
            Assert.AreEqual("Hold a grip button, or Hold to talk, and talk.", AvatarApp.HeadsetTalkHint(none, none), "nothing tracked yet: either");
            Assert.AreEqual("Hold a grip button, or Hold to talk, and talk.", AvatarApp.HeadsetTalkHint(controller, hand), "one of each: either");
        }
    }
}

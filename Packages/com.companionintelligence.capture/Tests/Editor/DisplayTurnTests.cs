// A phone's screen turning mid-scan (review 2026-12-02, U-18 and the epoch it can move on): AR Foundation turns the AR
// camera's pose with the screen, a quarter or half turn about the view axis from one frame to the next, which the epoch
// tracker would take for a tracking jump. For the half second after a turn only a jump in position counts.

using NUnit.Framework;
using static Companion.Capture.Tests.TestMath;

namespace Companion.Capture.Tests
{
    public class DisplayTurnTests
    {
        // The camera's pose turned about its view axis (Unity's camera looks along +z).
        private static PoseF Rolled(double degrees) => AxisAngle(0, 0, 1, degrees);

        [Test]
        public void AQuarterTurnOfTheScreen_KeepsTheEpoch()
        {
            var epochs = new TrackingEpochs();
            epochs.Offer(true, Still(), 0);
            epochs.DisplayTurned(0.005);
            Assert.AreEqual(TrackingVerdict.Accepted, epochs.Offer(true, Rolled(90), 0.011), "portrait to landscape");
            Assert.AreEqual(0, epochs.Current);
        }

        /// The same roll with no turn of the screen is faster than a phone turns: the epoch moves on, as before.
        [Test]
        public void TheSameRollWithoutATurn_MovesTheEpochOn()
        {
            var epochs = new TrackingEpochs();
            epochs.Offer(true, Still(), 0);
            Assert.AreEqual(TrackingVerdict.AcceptedAfterJump, epochs.Offer(true, Rolled(90), 0.011));
            Assert.AreEqual(1, epochs.Current);
        }

        /// One landscape to the other turns the picture half round.
        [Test]
        public void AHalfTurn_KeepsTheEpoch()
        {
            var epochs = new TrackingEpochs();
            epochs.Offer(true, Still(), 0);
            epochs.DisplayTurned(0.005);
            Assert.AreEqual(TrackingVerdict.Accepted, epochs.Offer(true, Rolled(180), 0.011));
            Assert.AreEqual(0, epochs.Current);
        }

        /// The pose may turn a frame or two after the screen says it turned: the half second covers those frames.
        [Test]
        public void ThePoseTurningAFrameLate_KeepsTheEpoch()
        {
            var epochs = new TrackingEpochs();
            epochs.Offer(true, Still(), 0);
            epochs.DisplayTurned(0.005);
            Assert.AreEqual(TrackingVerdict.Accepted, epochs.Offer(true, Still(), 0.011));
            Assert.AreEqual(TrackingVerdict.Accepted, epochs.Offer(true, Still(), 0.022));
            Assert.AreEqual(TrackingVerdict.Accepted, epochs.Offer(true, Rolled(90), 0.033));
            Assert.AreEqual(0, epochs.Current);
        }

        /// A jump in position is a tracking discontinuity whatever the screen does.
        [Test]
        public void AJumpInPosition_AtATurn_StillMovesTheEpochOn()
        {
            var epochs = new TrackingEpochs();
            epochs.Offer(true, Still(), 0);
            epochs.DisplayTurned(0.005);
            Assert.AreEqual(TrackingVerdict.AcceptedAfterJump, epochs.Offer(true, At(0.5f, 0, 0), 0.011));
            Assert.AreEqual(1, epochs.Current);
        }

        /// Half a second after the turn a roll counts again.
        [Test]
        public void AfterHalfASecond_ARollIsAJumpAgain()
        {
            var epochs = new TrackingEpochs();
            Assert.AreEqual(0.5, TrackingEpochs.DisplayTurnSeconds);
            epochs.Offer(true, Still(), 0);
            epochs.DisplayTurned(0);
            epochs.Offer(true, Rolled(90), 0.0625);
            epochs.Offer(true, Rolled(90), 0.4375);
            Assert.AreEqual(TrackingVerdict.Accepted, epochs.Offer(true, Rolled(90), 0.5));
            Assert.AreEqual(TrackingVerdict.AcceptedAfterJump, epochs.Offer(true, Still(), 0.5625));
            Assert.AreEqual(1, epochs.Current);
        }

        [Test]
        public void Reset_ForgetsATurn()
        {
            var epochs = new TrackingEpochs();
            epochs.DisplayTurned(0);
            epochs.Reset();
            epochs.Offer(true, Still(), 0.0625);
            Assert.AreEqual(TrackingVerdict.AcceptedAfterJump, epochs.Offer(true, Rolled(90), 0.125));
        }

        /// Through the gate: the keyframes on both sides of a turn keep one epoch, and the turn itself makes the next
        /// keyframe due once the minimum interval is over.
        [Test]
        public void TheGate_KeepsTheEpochAcrossATurn()
        {
            var gate = new KeyframeGate(new KeyframeSchedule());
            gate.Begin();
            Assert.AreEqual(GateDecision.Capture, gate.Check(0f, false, true, Still()));
            gate.TakeIndex();
            Assert.AreEqual(GateDecision.NotDue, gate.Check(1.25f, false, true, Still()));
            gate.DisplayTurned(1.2578125f);
            Assert.AreEqual(GateDecision.Capture, gate.Check(1.265625f, false, true, Rolled(90)), "turned 90° since the last keyframe");
            Assert.AreEqual(0, gate.Epoch);

            var unturned = new KeyframeGate(new KeyframeSchedule());
            unturned.Begin();
            unturned.Check(0f, false, true, Still());
            unturned.TakeIndex();
            unturned.Check(1.25f, false, true, Still());
            unturned.Check(1.265625f, false, true, Rolled(90));
            Assert.AreEqual(1, unturned.Epoch, "without the turn it is a jump");
        }
    }
}

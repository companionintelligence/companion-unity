// The Aura scaffold's keyframe-trigger checks, one test per check.

using System;
using NUnit.Framework;
using static Companion.Capture.Tests.TestMath;

namespace Companion.Capture.Tests
{
    public class KeyframeScheduleTests
    {
        /// A schedule with test thresholds, primed with a capture at t = 0 while still.
        private static KeyframeSchedule Primed(float min = 0.5f, float max = 2f)
        {
            var schedule = new KeyframeSchedule(min, max, 0.05f, 5f);
            schedule.ShouldCapture(0f, Still());
            return schedule;
        }

        [Test] public void TheFirstCall_Captures() => Assert.IsTrue(new KeyframeSchedule(0.5f, 2f, 0.05f, 5f).ShouldCapture(0f, Still()));
        [Test] public void InsideTheMinimumInterval_NothingIsCaptured_EvenAfterMoving() => Assert.IsFalse(Primed().ShouldCapture(0.2f, At(0.2f, 0, 0)));
        [Test] public void AMoveUnderTheThreshold_DoesNotCapture() => Assert.IsFalse(Primed().ShouldCapture(0.6f, At(0.01f, 0, 0)));
        [Test] public void AMovePastTheThreshold_CapturesOnceTheIntervalHasPassed() => Assert.IsTrue(Primed().ShouldCapture(0.6f, At(0.2f, 0, 0)));
        [Test] public void ATurnUnderTheThreshold_DoesNotCapture() => Assert.IsFalse(Primed().ShouldCapture(0.6f, Yaw(2)));
        [Test] public void ATurnPastTheThreshold_CapturesOnceTheIntervalHasPassed() => Assert.IsTrue(Primed().ShouldCapture(0.6f, Yaw(10)));
        [Test] public void Still_BeforeTheMaximumInterval_DoesNotCapture() => Assert.IsFalse(Primed().ShouldCapture(1.9f, Still()));
        [Test] public void Still_AtTheMaximumInterval_Captures() => Assert.IsTrue(Primed().ShouldCapture(2f, Still()));

        [Test]
        public void Reset_MakesTheNextCallCapture()
        {
            KeyframeSchedule reset = Primed();
            reset.Reset();
            Assert.IsTrue(reset.ShouldCapture(0.1f, Still()));
        }

        [Test]
        public void TheIntervalAndTheThreshold_CountFromTheLastCapture()
        {
            KeyframeSchedule chained = Primed();
            Assert.IsTrue(chained.ShouldCapture(0.6f, At(0.2f, 0, 0)), "a capture at 0.6 s");
            Assert.IsFalse(chained.ShouldCapture(1.0f, At(0.5f, 0, 0)), "the interval counts from the last capture, not from the start");
            Assert.IsTrue(chained.ShouldCapture(1.2f, At(0.5f, 0, 0)), "the threshold counts from the last captured pose");
        }

        [Test]
        public void TheDefaults_AreTheWebClients()
        {
            var defaults = new KeyframeSchedule();
            Assert.IsTrue(defaults.ShouldCapture(0f, Still()), "defaults: the first call captures");
            Assert.IsFalse(defaults.ShouldCapture(1.1f, At(0.5f, 0, 0)), "defaults: 1.1 s is inside the 1.2 s minimum interval");
            Assert.IsFalse(defaults.ShouldCapture(1.3f, At(0.29f, 0, 0)), "defaults: 0.29 m is under the 0.30 m threshold");
            Assert.IsFalse(defaults.ShouldCapture(1.3f, Yaw(19)), "defaults: 19 degrees is under the 20 degree threshold");
            Assert.IsTrue(defaults.ShouldCapture(1.3f, At(0.31f, 0, 0)), "defaults: 0.31 m captures");
        }

        [Test]
        public void ImageCapture_SkipsAQuickSwayButKeepsDistinctViewsAndLaterRevisits()
        {
            var images = new KeyframeSchedule(skipImmediateReturns: true);
            Assert.IsTrue(images.ShouldCapture(0, Still()));
            Assert.IsTrue(images.ShouldCapture(1.3f, At(0.4f, 0, 0)));
            Assert.IsFalse(images.ShouldCapture(2.6f, At(0.01f, 0, 0)));
            Assert.IsTrue(images.ShouldCapture(2.7f, Yaw(10)), "looking elsewhere from A is useful");

            images.Reset();
            Assert.IsTrue(images.ShouldCapture(0, Still()));
            Assert.IsTrue(images.ShouldCapture(1.3f, Yaw(25)));
            Assert.IsFalse(images.ShouldCapture(2.6f, Still()));
            Assert.IsTrue(images.ShouldCapture(3.7f, Still()), "a later return can close a loop");
        }

        [Test]
        public void AMaximumIntervalAndPoseOnlyRecording_KeepTheirSchedule()
        {
            foreach (var schedule in new[] { new KeyframeSchedule(), new KeyframeSchedule(1.2f, 1.3f, skipImmediateReturns: true) })
            {
                Assert.IsTrue(schedule.ShouldCapture(0, Still()));
                Assert.IsTrue(schedule.ShouldCapture(1.3f, Yaw(25)));
                Assert.IsTrue(schedule.ShouldCapture(2.7f, Still()));
            }
        }

        [Test]
        public void TheDefaults_HaveNoMaximumInterval()
        {
            var noMaximum = new KeyframeSchedule();
            noMaximum.ShouldCapture(0f, Still());
            Assert.IsFalse(noMaximum.ShouldCapture(100f, Still()), "the web client has none");
        }

        [Test] public void Distance_IsTheStraightLineMetres() => Assert.IsTrue(Near(KeyframeSchedule.DistanceMetres(Still(), At(0.2f, 0, 0)), 0.2, 1e-5));
        [Test] public void Angle_IsInDegrees() => Assert.IsTrue(Near(KeyframeSchedule.AngleDegrees(Still(), Yaw(90)), 90, 1e-3));

        [Test]
        public void QAndMinusQ_AreTheSameRotation()
        {
            PoseF q = Yaw(30);
            var negated = new PoseF(0, 0, 0, -q.Qx, -q.Qy, -q.Qz, -q.Qw);
            Assert.IsTrue(Near(KeyframeSchedule.AngleDegrees(q, negated), 0, 1e-3));
        }

        [Test] public void ANegativeMinimumInterval_IsRefused() => Assert.Throws<ArgumentOutOfRangeException>(() => new KeyframeSchedule(-1f));
        [Test] public void AMaximumBelowTheMinimum_IsRefused() => Assert.Throws<ArgumentOutOfRangeException>(() => new KeyframeSchedule(2f, 1f));
        [Test] public void ANaNInterval_IsRefused() => Assert.Throws<ArgumentOutOfRangeException>(() => new KeyframeSchedule(float.NaN));
    }
}

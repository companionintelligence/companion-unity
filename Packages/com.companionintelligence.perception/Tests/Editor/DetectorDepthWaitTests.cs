// Which keyframes the detector looks at where keyframes carry a depth map (DetectorDepthWait): one whose map is
// measured, or the one on offer after 15 s without. The times in the first test are a scan's on a Galaxy Tab S9 Ultra on
// 2 Dec: its first two keyframes had no depth, and its third was measured all over.

using System;
using Companion.Perception.Detection;
using NUnit.Framework;

namespace Companion.Perception.Tests
{
    public class DetectorDepthWaitTests
    {
        [Test]
        public void KeyframesWithoutDepth_ArePassedOver_UntilOneIsMeasured()
        {
            var wait = new DetectorDepthWait();
            Assert.IsFalse(wait.ShouldLook(6.1f, true, 0), "the first keyframe: no depth image yet");
            Assert.IsFalse(wait.ShouldLook(9.2f, true, 0), "the second: none either");
            Assert.IsTrue(wait.ShouldLook(10.4f, true, 1.0), "the third: measured all over");
            Assert.AreEqual(2, wait.PassedOver);
            Assert.AreEqual(4.3f, wait.Waited, 1e-4f);
            Assert.IsFalse(wait.RanOut);
        }

        [Test]
        public void AKeyframeWithAMeasuredMap_IsLookedAtAtOnce()
        {
            var wait = new DetectorDepthWait();
            Assert.IsTrue(wait.ShouldLook(1f, true, 1.0));
            Assert.AreEqual(0, wait.PassedOver);
            Assert.AreEqual(0f, wait.Waited);
            Assert.IsFalse(wait.RanOut);
        }

        [Test]
        public void WhereNoDepthIsExpected_TheDetectorNeverWaits()
        {
            var wait = new DetectorDepthWait();
            Assert.IsTrue(wait.ShouldLook(1f, false, 0), "a headset, an iPhone or a scan kept on the device");
            Assert.IsTrue(wait.ShouldLook(3f, false, 0));
            Assert.AreEqual(0, wait.PassedOver);
            Assert.AreEqual(0f, wait.Waited);
        }

        [Test]
        public void AMapLessThanAQuarterMeasured_CountsAsNone()
        {
            var wait = new DetectorDepthWait();
            Assert.IsFalse(wait.ShouldLook(0f, true, 0.2), "a fifth measured");
            Assert.IsTrue(wait.ShouldLook(1f, true, DepthPlacement.MinMeasuredShare), "as much as a box's window needs");
            Assert.AreEqual(1, wait.PassedOver);
        }

        [Test]
        public void AfterFifteenSecondsWithoutDepth_TheDetectorLooksAnyway()
        {
            Assert.AreEqual(15f, DetectorDepthWait.MaxWaitSeconds);
            var wait = new DetectorDepthWait();
            Assert.IsFalse(wait.ShouldLook(2f, true, 0));
            Assert.IsFalse(wait.ShouldLook(16.9f, true, 0));
            Assert.IsTrue(wait.ShouldLook(17f, true, 0), "a blank wall, or a tablet held still");
            Assert.IsTrue(wait.RanOut);
            Assert.AreEqual(15f, wait.Waited, 1e-4f);
            Assert.AreEqual(2, wait.PassedOver);
        }

        [Test]
        public void EachLook_StartsTheWaitAgain()
        {
            var wait = new DetectorDepthWait();
            Assert.IsFalse(wait.ShouldLook(0f, true, 0));
            Assert.IsTrue(wait.ShouldLook(15f, true, 0));
            Assert.IsFalse(wait.ShouldLook(35f, true, 0), "the next look, after the detector's answer, waits anew");
            Assert.IsFalse(wait.ShouldLook(49.9f, true, 0));
            Assert.IsTrue(wait.ShouldLook(50f, true, 0));
            Assert.IsTrue(wait.RanOut);

            Assert.IsTrue(wait.ShouldLook(70f, true, 0.9), "a measured keyframe later on is looked at at once");
            Assert.IsFalse(wait.RanOut);
            Assert.AreEqual(0, wait.PassedOver);
            Assert.AreEqual(0f, wait.Waited);
        }

        [Test]
        public void ANewSession_DoesNotCarryTheLastOnesWait()
        {
            var wait = new DetectorDepthWait();
            Assert.IsFalse(wait.ShouldLook(0f, true, 0));
            wait.Reset();
            Assert.AreEqual(0, wait.PassedOver);
            Assert.IsFalse(wait.ShouldLook(20f, true, 0), "counted from this session's first keyframe, not the last session's");
            Assert.IsTrue(wait.ShouldLook(35f, true, 0));
            Assert.AreEqual(1, wait.PassedOver);
            Assert.AreEqual(15f, wait.Waited, 1e-4f);
        }

        [Test]
        public void WithoutAWait_EveryKeyframeIsLookedAt()
        {
            var wait = new DetectorDepthWait(0f);
            Assert.IsTrue(wait.ShouldLook(0f, true, 0));
            Assert.IsFalse(wait.RanOut);
            Assert.AreEqual(0f, wait.Waited);
        }

        [Test]
        public void BadArguments()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new DetectorDepthWait(-1f));
            Assert.Throws<ArgumentOutOfRangeException>(() => new DetectorDepthWait(float.NaN));
        }
    }
}

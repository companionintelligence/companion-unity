// OrientationSettle: the moment a phone's keyframes wait after it turns (review 2026-12-02, U-18), on a clock the tests
// set by hand. The times are binary fractions, so the half second comes out exact.

using System;
using NUnit.Framework;

namespace Companion.Capture.Tests
{
    public class OrientationSettleTests
    {
        [Test]
        public void TheFirstOrientation_IsSettled()
        {
            var settle = new OrientationSettle();
            Assert.IsNull(settle.Orientation);
            Assert.IsTrue(settle.IsSettled(0));
            Assert.IsTrue(settle.Offer(DisplayOrientation.Portrait, 100));
            Assert.AreEqual(DisplayOrientation.Portrait, settle.Orientation);
            Assert.IsTrue(settle.Offer(DisplayOrientation.Portrait, 100.25));
        }

        [Test]
        public void AfterATurn_KeyframesWaitHalfASecond()
        {
            var settle = new OrientationSettle();
            Assert.AreEqual(0.5, settle.SettleSeconds);
            settle.Offer(DisplayOrientation.Portrait, 10);
            Assert.IsFalse(settle.Offer(DisplayOrientation.LandscapeLeft, 10.25), "the frame it turns on");
            Assert.AreEqual(DisplayOrientation.LandscapeLeft, settle.Orientation);
            Assert.IsFalse(settle.Offer(DisplayOrientation.LandscapeLeft, 10.5));
            Assert.IsFalse(settle.IsSettled(10.625));
            Assert.IsTrue(settle.Offer(DisplayOrientation.LandscapeLeft, 10.75), "half a second after the turn");
            Assert.IsTrue(settle.IsSettled(11));
        }

        /// From one landscape to the other the picture turns half round: that is a turn too.
        [Test]
        public void FromOneLandscapeToTheOther_Waits()
        {
            var settle = new OrientationSettle();
            settle.Offer(DisplayOrientation.LandscapeLeft, 0);
            Assert.IsFalse(settle.Offer(DisplayOrientation.LandscapeRight, 1));
            Assert.IsTrue(settle.Offer(DisplayOrientation.LandscapeRight, 1.5));
        }

        /// A turn back before the wait is over waits from the turn back.
        [Test]
        public void ATurnDuringTheWait_StartsItAgain()
        {
            var settle = new OrientationSettle();
            settle.Offer(DisplayOrientation.Portrait, 0);
            Assert.IsFalse(settle.Offer(DisplayOrientation.LandscapeRight, 1));
            Assert.IsFalse(settle.Offer(DisplayOrientation.Portrait, 1.25));
            Assert.IsFalse(settle.Offer(DisplayOrientation.Portrait, 1.5), "half a second after the first turn, a quarter after the second");
            Assert.IsTrue(settle.Offer(DisplayOrientation.Portrait, 1.75));
        }

        [Test]
        public void WithNoWait_NothingIsHeld()
        {
            var settle = new OrientationSettle(0);
            settle.Offer(DisplayOrientation.Portrait, 0);
            Assert.IsTrue(settle.Offer(DisplayOrientation.LandscapeLeft, 0));
        }

        [TestCase(-0.25)]
        [TestCase(double.NaN)]
        [TestCase(double.PositiveInfinity)]
        public void AWaitThatIsNotATime_IsRefused(double seconds)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new OrientationSettle(seconds));
        }
    }
}

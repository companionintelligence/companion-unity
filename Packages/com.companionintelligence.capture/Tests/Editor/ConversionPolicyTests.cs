// Where a phone's camera image is converted (review 2026-12-02, U-08): off the main thread while that works, on it after
// three failed conversions in a row or where the runtime has no ConvertAsync, and how long a conversion may take, on a
// clock the tests set by hand. The times are binary fractions, so the sums come out exact.

using System;
using NUnit.Framework;

namespace Companion.Capture.Tests
{
    public class ConversionPolicyTests
    {
        [Test]
        public void AScan_StartsOffTheMainThread()
        {
            var policy = new ConversionPolicy();
            Assert.IsTrue(policy.OffMainThread);
            Assert.AreEqual(3, policy.FailuresToFallBack);
            Assert.AreEqual(2.0, policy.TimeoutSeconds);
            Assert.AreEqual(0, policy.FailuresInARow);
        }

        /// A failed conversion, one that took too long and one whose data could not be read all count the same: three in a
        /// row move the conversion to the main thread, and the third says so.
        [Test]
        public void ThreeFailuresInARow_MoveItToTheMainThread()
        {
            var policy = new ConversionPolicy();
            Assert.IsFalse(policy.Failed(), "the runtime said Failed");
            Assert.IsFalse(policy.Failed(), "it took over two seconds");
            Assert.IsTrue(policy.OffMainThread);
            Assert.IsTrue(policy.Failed(), "its data was short");
            Assert.IsFalse(policy.OffMainThread);
            Assert.AreEqual(3, policy.FailuresInARow);
            Assert.IsFalse(policy.Failed(), "said once");
            Assert.IsFalse(policy.OffMainThread);
        }

        /// One that works starts the count again: a failure now and then, as an AR session interruption gives, never
        /// moves the conversion.
        [Test]
        public void AConversionThatWorks_StartsTheCountAgain()
        {
            var policy = new ConversionPolicy();
            for (int i = 0; i < 10; i++)
            {
                policy.Started(i);
                Assert.IsFalse(policy.Failed());
                policy.Started(i + 0.5);
                Assert.IsFalse(policy.Failed());
                policy.Started(i + 0.75);
                policy.Succeeded();
                Assert.AreEqual(0, policy.FailuresInARow);
            }
            Assert.IsTrue(policy.OffMainThread);
        }

        [Test]
        public void ARuntimeWithoutConvertAsync_ConvertsOnTheMainThreadAtOnce()
        {
            var policy = new ConversionPolicy();
            Assert.IsTrue(policy.NotSupported());
            Assert.IsFalse(policy.OffMainThread);
            Assert.IsFalse(policy.NotSupported(), "said once");
        }

        /// At 64 frames a second, a conversion times out on the frame that takes it to two seconds.
        [Test]
        public void AConversion_TimesOutAfterTwoSecondsOfFrames()
        {
            var policy = new ConversionPolicy();
            Assert.IsFalse(policy.TimedOut(5), "none in flight");
            policy.Started(10);
            double now = 10;
            for (int frame = 1; frame < 128; frame++)
            {
                now += 1.0 / 64;
                Assert.IsFalse(policy.TimedOut(now), "frame " + frame);
            }
            Assert.AreEqual(127.0 / 64, policy.Age);
            Assert.IsTrue(policy.TimedOut(now + 1.0 / 64), "two seconds");
        }

        /// Unity's clock goes on while the app is suspended: a conversion asked for just before, and not done at the first
        /// frame after a minute away, has not taken a minute. The gap counts as a quarter of a second.
        [Test]
        public void TimeAway_DoesNotTimeAConversionOut()
        {
            var policy = new ConversionPolicy();
            policy.Started(10);
            Assert.IsFalse(policy.TimedOut(10.25));
            Assert.IsFalse(policy.TimedOut(10.5));
            Assert.AreEqual(0.5, policy.Age);
            Assert.IsFalse(policy.TimedOut(70.5), "the first frame after a minute away");
            Assert.AreEqual(0.75, policy.Age);
            Assert.IsFalse(policy.TimedOut(71.5), "a second stall counts a quarter too");
            Assert.AreEqual(1.0, policy.Age);
            double now = 71.5;
            for (int frame = 0; frame < 63; frame++)
            {
                now += 1.0 / 64;
                Assert.IsFalse(policy.TimedOut(now));
            }
            Assert.IsTrue(policy.TimedOut(now + 1.0 / 64), "a second more of frames");
        }

        [Test]
        public void TheNextConversion_StartsItsOwnTime()
        {
            var policy = new ConversionPolicy();
            policy.Started(0);
            Assert.IsFalse(policy.TimedOut(0.25));
            Assert.IsFalse(policy.TimedOut(0.5));
            Assert.AreEqual(0.5, policy.Age);
            policy.Succeeded();
            Assert.AreEqual(0, policy.Age, "none in flight");
            Assert.IsFalse(policy.TimedOut(100), "none in flight");
            policy.Started(100);
            Assert.AreEqual(0, policy.Age);
            Assert.IsFalse(policy.TimedOut(100.25));
            Assert.AreEqual(0.25, policy.Age);
        }

        [Test]
        public void BadArguments_AreRefused()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new ConversionPolicy(0));
            Assert.Throws<ArgumentOutOfRangeException>(() => new ConversionPolicy(3, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => new ConversionPolicy(3, double.NaN));
            Assert.Throws<ArgumentOutOfRangeException>(() => new ConversionPolicy(3, double.PositiveInfinity));
        }
    }
}

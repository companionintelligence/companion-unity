// The camera configuration a phone scan runs at (review 2026-12-02, U-07): which listed configuration the runtime runs,
// whether ArCpuImageFrameSource keeps it or asks for another before the scan's session opens, the wait for the images
// of one asked for, and keyframes held until the choice is made. The clock is set by hand.

using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace Companion.Capture.Tests
{
    public class CameraConfigurationChoiceTests
    {
        // ARKit's video formats on a recent iPhone, each at 60 fps then 30 fps, as AR Foundation's ARKit provider lists
        // them; the first is its default. Typical, not read from a phone: the package README's device check 22 logs the
        // real list.
        private static readonly List<FrameDimensions> ArKitSizes = new List<FrameDimensions>
        {
            new FrameDimensions(1920, 1440), new FrameDimensions(1920, 1440),
            new FrameDimensions(1920, 1080), new FrameDimensions(1920, 1080),
            new FrameDimensions(1280, 720), new FrameDimensions(1280, 720),
            new FrameDimensions(3840, 2880), new FrameDimensions(3840, 2880),
        };

        private static readonly List<int?> ArKitRates = new List<int?> { 60, 30, 60, 30, 60, 30, 60, 30 };

        // An ARCore phone's CPU image sizes: it starts at 640 x 480, and gives no frame rates.
        private static readonly List<FrameDimensions> ArCoreSizes = new List<FrameDimensions>
        {
            new FrameDimensions(640, 480), new FrameDimensions(1280, 720), new FrameDimensions(1920, 1080), new FrameDimensions(1440, 1080),
        };

        [Test]
        public void TheRunningConfiguration_IsFoundBySizeAndFrameRate()
        {
            Assert.AreEqual(0, FrameSize.RunningIndex(ArKitSizes, ArKitRates, new FrameDimensions(1920, 1440), 60));
            Assert.AreEqual(1, FrameSize.RunningIndex(ArKitSizes, ArKitRates, new FrameDimensions(1920, 1440), 30), "1920 x 1440 at 30 fps");
            Assert.AreEqual(3, FrameSize.RunningIndex(ArKitSizes, ArKitRates, new FrameDimensions(1920, 1080), 30));
        }

        [Test]
        public void ASizeListedOnlyAtAnotherRate_IsFoundByItsSize()
        {
            Assert.AreEqual(0, FrameSize.RunningIndex(ArKitSizes, ArKitRates, new FrameDimensions(1920, 1440), 24), "the first of its size");
            Assert.AreEqual(4, FrameSize.RunningIndex(ArKitSizes, ArKitRates, new FrameDimensions(1280, 720), null), "no rate said");
            Assert.AreEqual(0, FrameSize.RunningIndex(ArCoreSizes, null, new FrameDimensions(640, 480), null), "a runtime that gives no rates");
            Assert.AreEqual(3, FrameSize.RunningIndex(ArCoreSizes, new List<int?> { null, null, null, null }, new FrameDimensions(1440, 1080), null));
        }

        [Test]
        public void AnUnlistedConfiguration_IsNotFound()
        {
            Assert.AreEqual(-1, FrameSize.RunningIndex(ArKitSizes, ArKitRates, new FrameDimensions(1440, 1080), 30));
            Assert.AreEqual(-1, FrameSize.RunningIndex(new List<FrameDimensions>(), null, new FrameDimensions(1920, 1440), 60));
            Assert.AreEqual(-1, FrameSize.RunningIndex(null, null, new FrameDimensions(1920, 1440), 60));
        }

        /// ARKit runs 1920 x 1440 at 30 or 60 fps: that entry is the one kept, so its session is not run again with another
        /// format, and nothing is waited for.
        [TestCase(60, 0)]
        [TestCase(30, 1)]
        public void OnArKit_TheRunningFormatIsKept(int rate, int expected)
        {
            var choice = new CameraConfigurationChoice();
            int current = FrameSize.RunningIndex(ArKitSizes, ArKitRates, new FrameDimensions(1920, 1440), rate);
            Assert.AreEqual(ConfigurationStep.Keep, choice.Choose(ArKitSizes, current, false, FrameSize.MaxLongEdgePx, out int pick));
            Assert.AreEqual(expected, pick);
            Assert.IsTrue(choice.Chosen);
            Assert.IsNull(choice.SwitchingTo);
            Assert.AreEqual(ConfigurationWait.Take, choice.Check(new FrameDimensions(1920, 1440), 0));
        }

        /// When the runtime does not say what it runs, the sensor's 4:3 is asked for: on ARKit its default, so its session
        /// runs again with the format it had.
        [Test]
        public void WhenTheRunningOneIsNotKnown_TheSensorsAspectIsAskedFor()
        {
            var choice = new CameraConfigurationChoice();
            Assert.AreEqual(ConfigurationStep.Switch, choice.Choose(ArKitSizes, -1, true, FrameSize.MaxLongEdgePx, out int pick));
            Assert.AreEqual(0, pick);
            Assert.IsFalse(choice.Chosen, "chosen once the runtime has taken it");
        }

        /// ARCore starts at 640 x 480: 1440 x 1080, the smallest 4:3 that reaches 1280, is asked for, and keyframes wait
        /// until the runtime has taken it.
        [Test]
        public void OnArCore_ALargerImageIsAskedFor()
        {
            var choice = new CameraConfigurationChoice();
            Assert.AreEqual(ConfigurationStep.Switch, choice.Choose(ArCoreSizes, 0, true, FrameSize.MaxLongEdgePx, out int pick));
            Assert.AreEqual(3, pick);
            Assert.IsFalse(choice.Chosen);
            choice.Asked(ArCoreSizes[pick], 10);
            Assert.IsTrue(choice.Chosen);
            Assert.AreEqual(new FrameDimensions(1440, 1080), choice.SwitchingTo.Value);
            Assert.Throws<InvalidOperationException>(() => choice.Choose(ArCoreSizes, 3, true, FrameSize.MaxLongEdgePx, out _), "chosen once");
        }

        /// A runtime may list its configurations only once its camera runs: keyframes wait, and the list is asked for again,
        /// until the first camera frame; a list still empty then has nothing to choose.
        [Test]
        public void AnEmptyList_IsAskedForAgainUntilTheCameraRuns()
        {
            var choice = new CameraConfigurationChoice();
            Assert.AreEqual(ConfigurationStep.AskAgain, choice.Choose(new List<FrameDimensions>(), -1, false, FrameSize.MaxLongEdgePx, out int pick));
            Assert.AreEqual(-1, pick);
            Assert.IsFalse(choice.Chosen, "keyframes wait");
            Assert.AreEqual(ConfigurationStep.AskAgain, choice.Choose(null, -1, false, FrameSize.MaxLongEdgePx, out _));
            Assert.AreEqual(ConfigurationStep.NoneListed, choice.Choose(new List<FrameDimensions>(), -1, true, FrameSize.MaxLongEdgePx, out pick));
            Assert.AreEqual(-1, pick);
            Assert.IsTrue(choice.Chosen, "keyframes go on at the size the camera gives");
        }

        /// A runtime that lets no configuration be chosen (Meta OpenXR), or refused the one asked for, takes keyframes at
        /// the size it gives.
        [Test]
        public void WithNoChoice_KeyframesGoOn()
        {
            var choice = new CameraConfigurationChoice();
            Assert.IsFalse(choice.Chosen);
            choice.NoChoice();
            Assert.IsTrue(choice.Chosen);
            Assert.AreEqual(ConfigurationWait.Take, choice.Check(new FrameDimensions(1280, 960), 0));
        }

        /// After 640 x 480 was switched to 1440 x 1080, images of the old size are skipped; the first of the new size ends
        /// the wait.
        [Test]
        public void AfterASwitch_OldImagesAreSkippedUntilTheNewSizeComes()
        {
            var choice = new CameraConfigurationChoice();
            choice.Asked(new FrameDimensions(1440, 1080), 10);
            Assert.AreEqual(ConfigurationWait.Skip, choice.Check(new FrameDimensions(640, 480), 10));
            Assert.AreEqual(ConfigurationWait.Skip, choice.Check(new FrameDimensions(640, 480), 11.75));
            Assert.AreEqual(ConfigurationWait.Take, choice.Check(new FrameDimensions(1440, 1080), 11.875), "the new size");
            Assert.IsNull(choice.SwitchingTo);
            Assert.AreEqual(ConfigurationWait.Take, choice.Check(new FrameDimensions(640, 480), 11.9375), "nothing is waited for any more");
        }

        /// When the new size has not come within two seconds, the images that come are taken, once with a warning.
        [Test]
        public void AfterTwoSeconds_TheWaitGivesUp()
        {
            var choice = new CameraConfigurationChoice();
            Assert.AreEqual(2.0, choice.SwitchWaitSeconds);
            choice.Asked(new FrameDimensions(1440, 1080), 10);
            Assert.AreEqual(ConfigurationWait.Skip, choice.Check(new FrameDimensions(640, 480), 11.9375));
            Assert.AreEqual(ConfigurationWait.GaveUp, choice.Check(new FrameDimensions(640, 480), 12));
            Assert.IsNull(choice.SwitchingTo);
            Assert.AreEqual(ConfigurationWait.Take, choice.Check(new FrameDimensions(640, 480), 12.0625), "warned once");
        }

        [TestCase(-1.0)]
        [TestCase(double.NaN)]
        [TestCase(double.PositiveInfinity)]
        public void AWaitThatIsNotATime_IsRefused(double seconds)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new CameraConfigurationChoice(seconds));
        }
    }
}

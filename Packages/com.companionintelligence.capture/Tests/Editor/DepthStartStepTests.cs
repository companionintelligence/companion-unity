// The step at the start of a scan on a phone or tablet (DepthStartStep): the person moves the device until ARCore's depth
// covers a quarter of the view. The times are those of the Galaxy Tab S9 Ultra's scans on 2 Dec: depth 2 to 10 s after Start.

using NUnit.Framework;

namespace Companion.Capture.Tests
{
    public class DepthStartStepTests
    {
        [Test]
        public void TheStep_AsksForMovement_UntilAQuarterOfTheViewIsMeasured()
        {
            var step = new DepthStartStep();
            Assert.AreEqual(DepthStepState.None, step.State, "no step before a scan");
            step.Begin(100f, depthExpected: true);
            Assert.AreEqual(DepthStepState.Moving, step.State);
            Assert.IsTrue(step.Watching);
            Assert.IsNaN(step.ReadyAfter);

            Assert.IsFalse(step.Observe(103f, 0), "no map yet");
            Assert.IsFalse(step.Observe(106f, 0.1), "a tenth is not enough");
            Assert.AreEqual(DepthStepState.Moving, step.State);
            Assert.AreEqual(0.1, step.Share, 1e-9);

            Assert.IsTrue(step.Observe(109.2f, FrameDepth.ReadyShare), "a quarter is");
            Assert.AreEqual(DepthStepState.Ready, step.State);
            Assert.AreEqual(9.2f, step.ReadyAfter, 1e-3);
            Assert.IsFalse(step.Watching);
            Assert.IsFalse(step.Observe(110f, 0), "a Ready step no longer looks");
            Assert.AreEqual(DepthStepState.Ready, step.State);
        }

        [Test]
        public void WithoutDepthAfterFifteenSeconds_TheStepSaysItIsSlow_AndStillWatches()
        {
            var step = new DepthStartStep();
            step.Begin(0f, depthExpected: true);
            Assert.IsFalse(step.Observe(14.9f, 0));
            Assert.IsTrue(step.Observe(DepthStartStep.SlowAfterSeconds, 0.05));
            Assert.AreEqual(DepthStepState.Slow, step.State);
            Assert.IsTrue(step.Watching);
            Assert.IsFalse(step.Observe(20f, 0.2), "Slow is said once");

            Assert.IsTrue(step.Observe(22.5f, 0.9), "depth that comes late still counts");
            Assert.AreEqual(DepthStepState.Ready, step.State);
            Assert.AreEqual(22.5f, step.ReadyAfter, 1e-3);
        }

        [Test]
        public void WhereKeyframesCarryNoDepth_ThereIsNoStep()
        {
            var step = new DepthStartStep();
            step.Begin(5f, depthExpected: false);
            Assert.AreEqual(DepthStepState.None, step.State);
            Assert.IsFalse(step.Watching);
            Assert.IsFalse(step.Observe(30f, 1), "a headset's scan never asks for movement");
            Assert.AreEqual(DepthStepState.None, step.State);
        }

        [Test]
        public void EachScan_StartsTheStepAgain_AndStopEndsIt()
        {
            var step = new DepthStartStep();
            step.Begin(0f, depthExpected: true);
            step.Observe(4f, 0.8);
            Assert.AreEqual(DepthStepState.Ready, step.State);
            step.End();
            Assert.AreEqual(DepthStepState.None, step.State);

            step.Begin(60f, depthExpected: true);
            Assert.AreEqual(DepthStepState.Moving, step.State, "the next scan asks again: its depth starts again too");
            Assert.AreEqual(0, step.Share);
            Assert.IsNaN(step.ReadyAfter);
            Assert.IsFalse(step.Observe(70f, 0), "the 15 s count from this scan's Start, not the last one's");
            Assert.AreEqual(DepthStepState.Moving, step.State);
        }

        [Test]
        public void ANonsenseShare_CountsAsNone_AndAShareStaysWithinOne()
        {
            var step = new DepthStartStep();
            step.Begin(0f, depthExpected: true);
            Assert.IsFalse(step.Observe(1f, double.NaN));
            Assert.AreEqual(0, step.Share);
            Assert.IsFalse(step.Observe(2f, -3));
            Assert.AreEqual(0, step.Share);
            Assert.IsTrue(step.Observe(3f, 7));
            Assert.AreEqual(1, step.Share);
        }
    }
}

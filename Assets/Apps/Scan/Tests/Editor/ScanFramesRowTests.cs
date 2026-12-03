using NUnit.Framework;

namespace Companion.Apps.Scan.Tests
{
    /// The keyframes row while a scan records (ScanApp.RecordingFramesLine): it asks the person to walk only while walking
    /// can still bring keyframes, and says when the camera started but gives no image (Meta XR Simulator, 2026-12-01: a
    /// whole scan sent nothing under "walk slowly, look around").
    public class ScanFramesRowTests
    {
        [Test]
        public void AtTheStart_ItAsksToWalk()
        {
            Assert.IsFalse(ScanApp.CameraGivesNoFrames(unavailableSinceLastFrame: 0, secondsSinceLastFrame: 0.2f));
            Assert.AreEqual("0 sent · walk slowly, look around", ScanApp.RecordingFramesLine(0, 0, noCameraFrames: false));
        }

        [Test]
        public void ACameraThatGivesNoImage_IsNamed_InsteadOfAskingToWalk()
        {
            Assert.IsTrue(ScanApp.CameraGivesNoFrames(unavailableSinceLastFrame: 40, secondsSinceLastFrame: ScanApp.CameraSilentSeconds));
            Assert.AreEqual("0 sent · no camera frames", ScanApp.RecordingFramesLine(0, 0, noCameraFrames: true));
            Assert.AreEqual("12 sent · 1 failed · no camera frames", ScanApp.RecordingFramesLine(12, 1, noCameraFrames: true),
                            "a camera that stops mid-scan too");
        }

        [Test]
        public void ACameraWarmingUp_IsNotNamedAtOnce()
        {
            Assert.IsFalse(ScanApp.CameraGivesNoFrames(unavailableSinceLastFrame: 40, secondsSinceLastFrame: ScanApp.CameraSilentSeconds - 0.5f),
                           "a camera may miss a few frames before its first image");
        }

        [Test]
        public void StandingStill_IsNotACameraThatGivesNothing()
        {
            // No keyframe is due while the person stands still, so none is missed, however long it lasts.
            Assert.IsFalse(ScanApp.CameraGivesNoFrames(unavailableSinceLastFrame: 0, secondsSinceLastFrame: 60f));
            Assert.AreEqual("5 sent", ScanApp.RecordingFramesLine(5, 0, noCameraFrames: false));
        }

        [Test]
        public void KeyframesWaitingOnTheDevice_AreCountedApartFromThoseLost()
        {
            // A keyframe whose upload failed waits on the device to be sent again (review 2026-12-02, U-12): the gate
            // counts it in Failed and in Waiting until it is sent.
            Assert.AreEqual("12 sent · 2 waiting · 1 failed", ScanApp.RecordingFramesLine(12, 3, 2, noCameraFrames: false));
            Assert.AreEqual("12 sent · 2 waiting", ScanApp.RecordingFramesLine(12, 2, 2, noCameraFrames: false));
            Assert.AreEqual("0 sent · 1 waiting", ScanApp.RecordingFramesLine(0, 1, 1, noCameraFrames: false),
                            "a server out of reach from the first keyframe: walking on is no help to it");
            Assert.AreEqual("4 sent · 1 waiting · no camera frames", ScanApp.RecordingFramesLine(4, 1, 1, noCameraFrames: true));
            Assert.AreEqual("7 sent · 3 waiting", ScanApp.FramesCounts(7, 3, 3), "the row once the scan is stopped");
        }
    }
}

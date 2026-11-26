// The Aura scaffold's frame-orientation checks, and the two row orders the sources hand over: a top-down CPU image and
// bottom-up WebCamTexture rows. Each source is simulated from a known upright picture, and its frame must come back as
// that picture.

using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace Companion.Capture.Tests
{
    public class FrameOrientationTests
    {
        // A frame 2 pixels wide and 3 tall, reading 0..5 row by row from the top:
        //   0 1
        //   2 3
        //   4 5
        private static readonly int[] Frame = { 0, 1, 2, 3, 4, 5 };

        private static void AssertFrame(int[] expected, int expectedWidth, int expectedHeight, int[] actual, int width, int height, string what)
        {
            Assert.AreEqual(expectedWidth, width, what + ": width");
            Assert.AreEqual(expectedHeight, height, what + ": height");
            CollectionAssert.AreEqual(expected, actual, what);
        }

        [Test]
        public void ZeroDegrees_WithNoFlip_IsTheIdentity()
        {
            int[] upright = FrameOrientation.Upright(Frame, 2, 3, 0, false, out int w, out int h);
            AssertFrame(Frame, 2, 3, upright, w, h, "identity");
        }

        [Test]
        public void NinetyDegreesClockwise_TurnsTheColumnsIntoRows_BottomPixelFirst()
        {
            int[] upright = FrameOrientation.Upright(Frame, 2, 3, 90, false, out int w, out int h);
            AssertFrame(new[] { 4, 2, 0, 5, 3, 1 }, 3, 2, upright, w, h, "90");
        }

        [Test]
        public void OneEightyDegrees_ReversesThePixels()
        {
            int[] upright = FrameOrientation.Upright(Frame, 2, 3, 180, false, out int w, out int h);
            AssertFrame(new[] { 5, 4, 3, 2, 1, 0 }, 2, 3, upright, w, h, "180");
        }

        [Test]
        public void TwoSeventyDegreesClockwise_IsNinetyAnticlockwise()
        {
            int[] upright = FrameOrientation.Upright(Frame, 2, 3, 270, false, out int w, out int h);
            AssertFrame(new[] { 1, 3, 5, 0, 2, 4 }, 3, 2, upright, w, h, "270");
        }

        [Test]
        public void AVerticalMirror_ReversesTheRows()
        {
            int[] upright = FrameOrientation.Upright(Frame, 2, 3, 0, true, out int w, out int h);
            AssertFrame(new[] { 4, 5, 2, 3, 0, 1 }, 2, 3, upright, w, h, "mirror");
        }

        [Test]
        public void ARotationThatIsNotAMultipleOfNinety_IsRefused()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => FrameOrientation.Upright(Frame, 2, 3, 45, false, out _, out _));
        }

        [Test]
        public void ALengthThatDoesNotMatchTheSize_IsRefused()
        {
            Assert.Throws<ArgumentException>(() => FrameOrientation.Upright(Frame, 2, 2, 0, false, out _, out _));
        }

        // ── The two sources ────────────────────────────────────────────────────

        // An upright picture 3 wide and 2 tall, top-down: what the camera saw.
        private static readonly int[] Picture = { 10, 11, 12, 13, 14, 15 };
        private const int PictureWidth = 3;
        private const int PictureHeight = 2;

        private static int[] Reverse(int[] rows, int width, int height)
        {
            return FrameOrientation.Upright(rows, width, height, 0, true, out _, out _);
        }

        private static IEnumerable<TestCaseData> TextureCases()
        {
            foreach (int angle in new[] { 0, 90, 180, 270 })
            {
                foreach (bool mirrored in new[] { false, true })
                {
                    yield return new TestCaseData(angle, mirrored).SetName("WebCamTexture_" + angle + (mirrored ? "_Mirrored" : ""));
                }
            }
        }

        /// A WebCamTexture whose texture, shown as stored, needs `angle` clockwise (after a vertical mirror when
        /// `mirrored`) to be upright, read bottom-up as GetPixels32 reads it: its frame comes back as the picture.
        [TestCaseSource(nameof(TextureCases))]
        public void TextureRows_ComeBackAsThePicture(int angle, bool mirrored)
        {
            // The texture as shown: the picture turned back by the angle, then mirrored if the device says so.
            int[] turnedBack = FrameOrientation.Upright(Picture, PictureWidth, PictureHeight, -angle, false, out int tw, out int th);
            int[] shown = FrameOrientation.Upright(turnedBack, tw, th, 0, mirrored, out _, out _);
            int[] bottomUp = Reverse(shown, tw, th);

            int[] rows = FrameOrientation.TextureRowsUpright(bottomUp, tw, th, angle, mirrored, out int w, out int h);
            AssertFrame(Picture, PictureWidth, PictureHeight, Reverse(rows, w, h), w, h, "upright");
        }

        /// What the Aura scaffold did (Upright with the angle as given, on bottom-up rows) turned a quarter-turned,
        /// unmirrored texture the wrong way.
        [Test]
        public void TheScaffoldsCall_TurnedAQuarterTurnTheWrongWay()
        {
            int[] turnedBack = FrameOrientation.Upright(Picture, PictureWidth, PictureHeight, -90, false, out int tw, out int th);
            int[] bottomUp = Reverse(turnedBack, tw, th);
            int[] old = FrameOrientation.Upright(bottomUp, tw, th, 90, false, out int w, out int h);
            CollectionAssert.AreNotEqual(Picture, Reverse(old, w, h));
        }

        [TestCase(0)]
        [TestCase(90)]
        [TestCase(180)]
        [TestCase(270)]
        public void ACpuImage_ComesBackAsThePicture_InTextureRows(int angle)
        {
            // The sensor image: the picture turned back by the angle the phone's orientation needs.
            int[] sensor = FrameOrientation.Upright(Picture, PictureWidth, PictureHeight, -angle, false, out int sw, out int sh);
            int[] rows = FrameOrientation.TopDownToTextureRows(sensor, sw, sh, angle, out int w, out int h);
            AssertFrame(Picture, PictureWidth, PictureHeight, Reverse(rows, w, h), w, h, "upright");
        }

        [TestCase(DisplayOrientation.LandscapeLeft, 0)]
        [TestCase(DisplayOrientation.Portrait, 90)]
        [TestCase(DisplayOrientation.LandscapeRight, 180)]
        [TestCase(DisplayOrientation.PortraitUpsideDown, 270)]
        public void APhonesCpuImage_IsTurnedForTheWayThePhoneIsHeld(DisplayOrientation orientation, int degrees)
        {
            Assert.AreEqual(degrees, FrameOrientation.CpuImageRotationDegrees(orientation));
        }
    }
}

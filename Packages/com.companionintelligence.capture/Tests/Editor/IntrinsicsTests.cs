// Pinhole intrinsics, and Camera2's mapping to a stream, ported from Companion-Scan meta/ (CoordinateConversionsTest.kt)
// and android-xr/probe (CameraIntrinsicsTest.kt) with their numbers: the Aura's camera 0 among them.

using System;
using NUnit.Framework;

namespace Companion.Capture.Tests
{
    public class PinholeIntrinsicsTests
    {
        [Test]
        public void FovY_ComesFromFy()
        {
            Assert.AreEqual(90.0, new PinholeIntrinsics(480, 480, 640, 480, 1280, 960).FovYDegrees, 1e-9);
            PinholeIntrinsics half = new PinholeIntrinsics(480, 480, 640, 480, 1280, 960).ScaledTo(640, 480);
            Assert.AreEqual(240.0, half.Fy, 1e-9);
            Assert.AreEqual(90.0, half.FovYDegrees, 1e-9);
        }

        [Test]
        public void FromFovY_IsCentredWithSquarePixels()
        {
            PinholeIntrinsics k = PinholeIntrinsics.FromFovY(60, 1280, 720);
            Assert.AreEqual(60.0, k.FovYDegrees, 1e-9);
            Assert.AreEqual(k.Fx, k.Fy, 0.0);
            Assert.AreEqual(640.0, k.Cx, 0.0);
            Assert.AreEqual(360.0, k.Cy, 0.0);
            Assert.Throws<ArgumentOutOfRangeException>(() => PinholeIntrinsics.FromFovY(0, 10, 10));
            Assert.Throws<ArgumentOutOfRangeException>(() => PinholeIntrinsics.FromFovY(60, 0, 10));
        }

        [Test]
        public void Validity()
        {
            Assert.IsTrue(new PinholeIntrinsics(500, 500, 320, 240, 640, 480).IsValid);
            Assert.IsFalse(new PinholeIntrinsics(0, 500, 320, 240, 640, 480).IsValid, "no focal length");
            Assert.IsFalse(new PinholeIntrinsics(500, double.PositiveInfinity, 320, 240, 640, 480).IsValid, "infinite focal length");
            Assert.IsFalse(new PinholeIntrinsics(500, 500, double.NaN, 240, 640, 480).IsValid, "NaN principal point");
            Assert.IsFalse(new PinholeIntrinsics(500, 500, 320, 240, 0, 480).IsValid, "no size");
        }

        /// Turning the image moves every projected point the way FrameOrientation moves the pixels: (u, v) goes to
        /// (H - v, u) for a quarter turn clockwise. The turned intrinsics must project the turned camera's point there.
        [TestCase(90)]
        [TestCase(180)]
        [TestCase(270)]
        [TestCase(0)]
        [TestCase(-90)]
        public void ATurnedImage_HasTurnedIntrinsics(int degrees)
        {
            var k = new PinholeIntrinsics(1000, 990, 650, 350, 1280, 720);
            PinholeIntrinsics turned = k.Rotated(degrees);
            var random = new Random(degrees + 1000);
            for (int i = 0; i < 50; i++)
            {
                double x = random.NextDouble() * 2 - 1;
                double y = random.NextDouble() * 2 - 1;
                double z = 0.5 + random.NextDouble() * 3;
                double u = k.Fx * x / z + k.Cx;
                double v = k.Fy * y / z + k.Cy;

                double expectedU, expectedV, tx, ty;
                switch (((degrees % 360) + 360) % 360)
                {
                    case 90: expectedU = k.Height - v; expectedV = u; tx = -y; ty = x; break;
                    case 180: expectedU = k.Width - u; expectedV = k.Height - v; tx = -x; ty = -y; break;
                    case 270: expectedU = v; expectedV = k.Width - u; tx = y; ty = -x; break;
                    default: expectedU = u; expectedV = v; tx = x; ty = y; break;
                }
                Assert.AreEqual(expectedU, turned.Fx * tx / z + turned.Cx, 1e-9, "u");
                Assert.AreEqual(expectedV, turned.Fy * ty / z + turned.Cy, 1e-9, "v");
            }
            bool quarter = degrees % 180 != 0;
            Assert.AreEqual(quarter ? k.Height : k.Width, turned.Width);
            Assert.AreEqual(quarter ? k.Width : k.Height, turned.Height);
        }

        /// The same rule as FrameOrientation.Upright: the centre of pixel (x, y) of the source lands on the centre of the
        /// pixel the turned frame puts it in.
        [TestCase(90)]
        [TestCase(180)]
        [TestCase(270)]
        public void TurnedIntrinsics_AgreeWithTurnedPixels(int degrees)
        {
            const int w = 4;
            const int h = 3;
            var ids = new int[w * h];
            for (int i = 0; i < ids.Length; i++) ids[i] = i;
            int[] turned = FrameOrientation.Upright(ids, w, h, degrees, false, out int tw, out int th);
            // A camera whose principal point sits on pixel (x, y)'s centre; turned, it must sit on that pixel's new centre.
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    PinholeIntrinsics k = new PinholeIntrinsics(10, 10, x + 0.5, y + 0.5, w, h).Rotated(degrees);
                    int at = Array.IndexOf(turned, y * w + x);
                    Assert.AreEqual(at % tw + 0.5, k.Cx, 1e-12, "cx of pixel " + x + "," + y);
                    Assert.AreEqual(at / tw + 0.5, k.Cy, 1e-12, "cy of pixel " + x + "," + y);
                }
            }
        }

        [Test]
        public void ARotationThatIsNotAQuarterTurn_IsRefused()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new PinholeIntrinsics(1, 1, 1, 1, 2, 2).Rotated(45));
        }
    }

    public class Camera2IntrinsicsTests
    {
        private static readonly PixelRect AuraActive = new PixelRect(0, 0, 1920, 1080);

        [Test]
        public void ASquareArray_IsCentreCroppedToFourByThree()
        {
            PinholeIntrinsics k = Camera2Intrinsics.ForStream(new[] { 500f, 500f, 640f, 640f, 0f }, new PixelRect(0, 0, 1280, 1280),
                                                              new PixelRect(0, 0, 1280, 1280), 1280, 960);
            Assert.AreEqual(500.0, k.Fx, 1e-9);
            Assert.AreEqual(500.0, k.Fy, 1e-9);
            Assert.AreEqual(640.0, k.Cx, 1e-9);
            Assert.AreEqual(480.0, k.Cy, 1e-9);
            Assert.AreEqual(1280, k.Width);
            Assert.AreEqual(960, k.Height);
        }

        [Test]
        public void ASameAspectStream_IsOnlyScaled()
        {
            PinholeIntrinsics k = Camera2Intrinsics.ForStream(new[] { 800f, 810f, 641f, 479f, 0.5f }, new PixelRect(0, 0, 1280, 960),
                                                              new PixelRect(0, 0, 1280, 960), 640, 480);
            Assert.AreEqual(400.0, k.Fx, 1e-9);
            Assert.AreEqual(405.0, k.Fy, 1e-9);
            Assert.AreEqual(320.5, k.Cx, 1e-9);
            Assert.AreEqual(239.5, k.Cy, 1e-9);
        }

        [Test]
        public void ThePreCorrectionOffset_IsRemoved()
        {
            PinholeIntrinsics k = Camera2Intrinsics.ForStream(new[] { 600f, 600f, 648f, 488f, 0f }, new PixelRect(0, 0, 1296, 976),
                                                              new PixelRect(8, 8, 1288, 968), 1280, 960);
            Assert.AreEqual(640.0, k.Cx, 1e-9);
            Assert.AreEqual(480.0, k.Cy, 1e-9);
        }

        [Test]
        public void AWideArray_IsCroppedAtTheSides()
        {
            PinholeIntrinsics k = Camera2Intrinsics.ForStream(new[] { 500f, 500f, 800f, 480f, 0f }, new PixelRect(0, 0, 1600, 960),
                                                              new PixelRect(0, 0, 1600, 960), 1280, 960);
            Assert.AreEqual(640.0, k.Cx, 1e-9);
            Assert.AreEqual(480.0, k.Cy, 1e-9);
            Assert.AreEqual(500.0, k.Fx, 1e-9);
        }

        [Test]
        public void ForStream_RefusesWhatIsMissing()
        {
            Assert.Throws<ArgumentException>(() => Camera2Intrinsics.ForStream(new[] { 1f, 1f }, AuraActive, AuraActive, 10, 10));
            Assert.Throws<ArgumentOutOfRangeException>(() => Camera2Intrinsics.ForStream(new[] { 1f, 1f, 1f, 1f }, AuraActive, AuraActive, 0, 10));
            Assert.Throws<ArgumentException>(() => Camera2Intrinsics.ForStream(new[] { 1f, 1f, 1f, 1f }, AuraActive, new PixelRect(0, 0, 0, 0), 10, 10));
        }

        private static PinholeIntrinsics Estimate(int width, int height, out double fromWidth, out double fromHeight, out bool square)
        {
            Assert.IsTrue(Camera2Intrinsics.TryEstimateFromFocalLength(2.4f, 3.2f, 2.4f, 1920, 1080, AuraActive, width, height,
                                                                       out PinholeIntrinsics k, out fromWidth, out fromHeight, out square));
            return k;
        }

        [Test]
        public void TheAurasNumbers_GiveAWidthBasedFocalLength()
        {
            PinholeIntrinsics k = Estimate(1920, 1080, out double fromWidth, out double fromHeight, out bool square);
            Assert.AreEqual(1440.0, fromWidth, 1e-3);
            Assert.AreEqual(1080.0, fromHeight, 1e-3);
            Assert.IsFalse(square, "1.667 µm across, 2.222 µm down");
            Assert.AreEqual(1440.0, k.Fx, 1e-3);
            Assert.AreEqual(1440.0, k.Fy, 1e-3);
            Assert.AreEqual(960.0, k.Cx, 1e-9);
            Assert.AreEqual(540.0, k.Cy, 1e-9);
            Assert.AreEqual(41.11, k.FovYDegrees, 0.01);
            Assert.AreEqual(67.38, k.FovXDegrees, 0.01);
        }

        [Test]
        public void ASmallerStream_IsTheActiveArrayScaledOrCropped()
        {
            PinholeIntrinsics scaled = Estimate(1280, 720, out _, out _, out _);
            Assert.AreEqual(960.0, scaled.Fx, 1e-3);
            Assert.AreEqual(640.0, scaled.Cx, 1e-9);
            Assert.AreEqual(360.0, scaled.Cy, 1e-9);
            // 4:3 from a 16:9 array: centre-cropped across, not scaled (the Quest's rule A3).
            PinholeIntrinsics cropped = Estimate(1440, 1080, out _, out _, out _);
            Assert.AreEqual(1440.0, cropped.Fx, 1e-3);
            Assert.AreEqual(720.0, cropped.Cx, 1e-9);
            Assert.AreEqual(540.0, cropped.Cy, 1e-9);
        }

        [Test]
        public void SquarePixels_AreSaidSo()
        {
            Assert.IsTrue(Camera2Intrinsics.TryEstimateFromFocalLength(2.4f, 3.2f, 1.8f, 1920, 1080, AuraActive, 1920, 1080,
                                                                       out _, out double fromWidth, out double fromHeight, out bool square));
            Assert.IsTrue(square);
            Assert.AreEqual(fromWidth, fromHeight, 1e-3);
        }

        [Test]
        public void MissingSizes_GiveNoEstimate()
        {
            Assert.IsFalse(Camera2Intrinsics.TryEstimateFromFocalLength(0f, 3.2f, 2.4f, 1920, 1080, AuraActive, 1920, 1080, out _, out _, out _, out _));
            Assert.IsFalse(Camera2Intrinsics.TryEstimateFromFocalLength(2.4f, 0f, 2.4f, 1920, 1080, AuraActive, 1920, 1080, out _, out _, out _, out _));
            Assert.IsFalse(Camera2Intrinsics.TryEstimateFromFocalLength(2.4f, 3.2f, 2.4f, 0, 1080, AuraActive, 1920, 1080, out _, out _, out _, out _));
            Assert.IsFalse(Camera2Intrinsics.TryEstimateFromFocalLength(2.4f, 3.2f, 2.4f, 1920, 1080, new PixelRect(0, 0, 0, 0), 1920, 1080, out _, out _, out _, out _));
        }

        [Test]
        public void WithNoCalibration_TheEstimateIsChosen()
        {
            IntrinsicsSource source = Camera2Intrinsics.Choose(null, AuraActive, AuraActive, new[] { 2.4f }, 3.2f, 2.4f, 1920, 1080,
                                                               1920, 1080, out PinholeIntrinsics k);
            Assert.AreEqual(IntrinsicsSource.FocalLengthEstimate, source);
            Assert.AreEqual(1440.0, k.Fx, 1e-3);
        }

        [Test]
        public void APlausibleCalibration_IsUsed()
        {
            IntrinsicsSource source = Camera2Intrinsics.Choose(new[] { 1500f, 1500f, 955f, 545f, 0f }, AuraActive, AuraActive,
                                                               new[] { 2.4f }, 3.2f, 2.4f, 1920, 1080, 1280, 720, out PinholeIntrinsics k);
            Assert.AreEqual(IntrinsicsSource.Calibration, source);
            Assert.AreEqual(1000.0, k.Fx, 1e-3);
            Assert.AreEqual(955.0 * 2 / 3, k.Cx, 1e-3);
        }

        /// The Aura's depth camera reports [2.4, 2.4, 0, 0, 0]: its focal length in millimetres, by the look of it.
        [Test]
        public void APlaceholderCalibration_IsNotTakenOnTrust()
        {
            Assert.IsFalse(Camera2Intrinsics.IsPlausible(new[] { 2.4f, 2.4f, 0f, 0f, 0f }, AuraActive));
            Assert.IsFalse(Camera2Intrinsics.IsPlausible(new[] { 1440f, 1440f, 2000f, 540f }, AuraActive), "a principal point outside the array");
            Assert.IsFalse(Camera2Intrinsics.IsPlausible(new[] { 8f, 8f, 960f, 540f }, AuraActive), "a 179° field of view");
            Assert.IsFalse(Camera2Intrinsics.IsPlausible(new[] { 1440f, 1440f }, AuraActive), "too short");
            Assert.IsTrue(Camera2Intrinsics.IsPlausible(new[] { 1440f, 1440f, 960f, 540f, 0f }, AuraActive));
            IntrinsicsSource source = Camera2Intrinsics.Choose(new[] { 2.4f, 2.4f, 0f, 0f, 0f }, AuraActive, AuraActive, new[] { 2.4f },
                                                               3.2f, 2.4f, 1920, 1080, 1920, 1080, out PinholeIntrinsics k);
            Assert.AreEqual(IntrinsicsSource.FocalLengthEstimate, source);
            Assert.AreEqual(1440.0, k.Fx, 1e-3);
        }

        [Test]
        public void WithNothingReported_ThereAreNoIntrinsics()
        {
            Assert.AreEqual(IntrinsicsSource.None, Camera2Intrinsics.Choose(null, null, null, null, 0, 0, 0, 0, 1920, 1080, out _));
            Assert.AreEqual(IntrinsicsSource.None, Camera2Intrinsics.Choose(null, AuraActive, AuraActive, new float[0], 3.2f, 2.4f,
                                                                            1920, 1080, 1920, 1080, out _));
        }
    }
}

// CpuImageFrame: the sizes an AR Foundation CPU image goes through on its way to a keyframe JPEG, and the intrinsics the
// keyframe record carries for it (review 2026-12-02, U-07 and U-19): fx, fy, cx and cy, width and height in the upright
// JPEG's pixels, and sourceWidth and sourceHeight, the camera image's size turned upright. The last test runs a synthetic
// image through FrameResampler, so the pixels and the intrinsics are checked against each other.

using System;
using NUnit.Framework;

namespace Companion.Capture.Tests
{
    public class CpuImageFrameTests
    {
        [Test]
        public void TheJpegHeader_MustMatchTheUprightGridAndContainAScan()
        {
            // An APP segment containing a false SOF, followed by a 640 x 480 single-channel
            // frame header, scan header, one payload byte and EOI. This tests framing only.
            byte[] bytes = {
                0xff, 0xd8, 0xff, 0xe1, 0, 4, 0xff, 0xc0,
                0xff, 0xc0, 0, 11, 8, 1, 224, 2, 128, 1, 1, 0x11, 0,
                0xff, 0xda, 0, 8, 1, 1, 0, 0, 63, 0, 1, 0xff, 0xd9,
            };
            Assert.IsTrue(FrameSize.MatchesJpeg(bytes, 640, 480));
            Assert.IsFalse(FrameSize.MatchesJpeg(bytes, 480, 640));
            Assert.IsFalse(FrameSize.MatchesJpeg(new byte[] { 0xff, 0xd8, 0xff, 0xd9 }, 640, 480));
            for (int length = 0; length < bytes.Length; length++)
            {
                var prefix = new byte[length];
                Array.Copy(bytes, prefix, length);
                Assert.IsFalse(FrameSize.MatchesJpeg(prefix, 640, 480));
            }
            bytes[4] = 0xff;
            Assert.IsFalse(FrameSize.MatchesJpeg(bytes, 640, 480), "segment extends past the image");
        }

        private static void AssertSize(int width, int height, FrameDimensions actual, string what)
        {
            Assert.AreEqual(width + "x" + height, actual.ToString(), what);
        }

        /// ARKit's 4:3 1920 x 1440 on a recent iPhone is converted whole, averaged down to the web client's 1280 x 960
        /// and turned upright for the way the phone is held (FrameOrientation.CpuImageRotationDegrees).
        [TestCase(DisplayOrientation.LandscapeLeft, 1280, 960)]
        [TestCase(DisplayOrientation.Portrait, 960, 1280)]
        [TestCase(DisplayOrientation.LandscapeRight, 1280, 960)]
        [TestCase(DisplayOrientation.PortraitUpsideDown, 960, 1280)]
        public void AnArKitImage_IsConvertedWholeAndScaledToTheWebClientsSize(DisplayOrientation orientation, int width, int height)
        {
            CpuImageFrame frame = CpuImageFrame.For(1920, 1440, FrameOrientation.CpuImageRotationDegrees(orientation));
            AssertSize(1920, 1440, frame.Image, "image");
            AssertSize(1920, 1440, frame.Converted, "converted whole: it is 1.5 times the JPEG");
            AssertSize(1280, 960, frame.Scaled, "scaled");
            AssertSize(width, height, frame.Upright, "the JPEG");
            AssertSize(width * 3 / 2, height * 3 / 2, frame.UprightImage, "the image, upright");
        }

        [Test]
        public void ALargeImage_IsConvertedAtTwiceTheJpeg()
        {
            CpuImageFrame frame = CpuImageFrame.For(3840, 2880, 90);
            AssertSize(2560, 1920, frame.Converted, "converted");
            AssertSize(1280, 960, frame.Scaled, "scaled");
            AssertSize(2880, 3840, frame.UprightImage, "the source size is still the camera image's");
        }

        [Test]
        public void ASmallImage_IsNotScaledUp()
        {
            CpuImageFrame frame = CpuImageFrame.For(640, 480, 0);
            AssertSize(640, 480, frame.Converted, "converted");
            AssertSize(640, 480, frame.Scaled, "scaled");
            AssertSize(640, 480, frame.Upright, "the JPEG");
        }

        [Test]
        public void TheTurn_IsAQuarterTurn()
        {
            Assert.AreEqual(270, CpuImageFrame.For(1920, 1440, -90).RotationDegrees);
            Assert.AreEqual(0, CpuImageFrame.For(1920, 1440, 360).RotationDegrees);
            Assert.Throws<ArgumentOutOfRangeException>(() => CpuImageFrame.For(1920, 1440, 45));
        }

        /// The record of an iPhone keyframe from ARKit's intrinsics for its 1920 x 1440 image (fx 1452, fy 1449, principal
        /// point (955.5, 723), off centre so a wrong turn shows). Scaled by two-thirds to 1280 x 960 they are fx 968,
        /// fy 966, cx 637, cy 482; then turned with the pixels.
        [TestCase(0, 968.0, 966.0, 637.0, 482.0, 1280, 960, 1920, 1440)]
        [TestCase(90, 966.0, 968.0, 960 - 482.0, 637.0, 960, 1280, 1440, 1920)]
        [TestCase(180, 968.0, 966.0, 1280 - 637.0, 960 - 482.0, 1280, 960, 1920, 1440)]
        [TestCase(270, 966.0, 968.0, 482.0, 1280 - 637.0, 960, 1280, 1440, 1920)]
        public void TheRecord_DescribesTheUprightJpeg(int degrees, double fx, double fy, double cx, double cy, int width, int height,
                                                      int sourceWidth, int sourceHeight)
        {
            var runtime = new PinholeIntrinsics(1452.0, 1449.0, 955.5, 723.0, 1920, 1440);
            CpuImageFrame frame = CpuImageFrame.For(1920, 1440, degrees);
            PinholeIntrinsics? jpeg = frame.JpegPinhole(runtime);
            Assert.IsTrue(jpeg.HasValue);
            FrameIntrinsics record = frame.Record(jpeg, 60f);
            Assert.IsTrue(record.HasPinhole);
            Assert.AreEqual(IntrinsicsSource.Runtime, record.Source);
            Assert.AreEqual(fx, record.Fx, 1e-9, "fx");
            Assert.AreEqual(fy, record.Fy, 1e-9, "fy");
            Assert.AreEqual(cx, record.Cx, 1e-9, "cx");
            Assert.AreEqual(cy, record.Cy, 1e-9, "cy");
            Assert.AreEqual(width, record.Width, "width");
            Assert.AreEqual(height, record.Height, "height");
            Assert.AreEqual(sourceWidth, record.SourceWidth, "sourceWidth");
            Assert.AreEqual(sourceHeight, record.SourceHeight, "sourceHeight");
        }

        /// Intrinsics the runtime gives for another size than its image's are rescaled from their own size.
        [Test]
        public void IntrinsicsForAnotherSize_AreRescaledFromIt()
        {
            var runtime = new PinholeIntrinsics(500, 500, 320, 240, 640, 480);
            PinholeIntrinsics jpeg = CpuImageFrame.For(1280, 960, 0).JpegPinhole(runtime).Value;
            Assert.AreEqual(1000.0, jpeg.Fx, 1e-9);
            Assert.AreEqual(640.0, jpeg.Cx, 1e-9);
            Assert.AreEqual(480.0, jpeg.Cy, 1e-9);
            Assert.AreEqual(1280, jpeg.Width);
            Assert.AreEqual(960, jpeg.Height);
        }

        [Test]
        public void WithoutTheRuntimesIntrinsics_TheRecordAssumesAFieldOfView()
        {
            CpuImageFrame frame = CpuImageFrame.For(1920, 1440, 90);
            Assert.IsFalse(frame.JpegPinhole(null).HasValue);
            Assert.IsFalse(frame.JpegPinhole(new PinholeIntrinsics(0, 0, 960, 720, 1920, 1440)).HasValue, "not valid");
            FrameIntrinsics record = frame.Record(null, 60f);
            Assert.IsFalse(record.HasPinhole);
            Assert.AreEqual(IntrinsicsSource.AssumedFieldOfView, record.Source);
            Assert.AreEqual(60f, record.FovYDeg, 1e-6f);
            Assert.AreEqual(960, record.Width);
            Assert.AreEqual(1280, record.Height);
            Assert.AreEqual(1440, record.SourceWidth);
            Assert.AreEqual(1920, record.SourceHeight);
        }

        /// The intrinsics follow the pixels. A bright square centred on the runtime's principal point, averaged down and
        /// turned by FrameResampler, is centred on the JPEG pinhole's principal point, for each way a phone is held.
        [TestCase(0)]
        [TestCase(90)]
        [TestCase(180)]
        [TestCase(270)]
        public void ThePrincipalPoint_FollowsThePixels(int degrees)
        {
            // A 96 x 72 image scaled to a long edge of 64: two-thirds. The square covers x 21 to 27 and y 27 to 33 about
            // (24, 30), off centre, and lands on whole pixels of the scaled frame (x 14 to 18, y 18 to 22).
            CpuImageFrame frame = CpuImageFrame.For(96, 72, degrees, 64);
            AssertSize(96, 72, frame.Converted, "converted");
            AssertSize(64, 48, frame.Scaled, "scaled");
            PinholeIntrinsics jpeg = frame.JpegPinhole(new PinholeIntrinsics(80, 80, 24, 30, 96, 72)).Value;

            var image = new byte[96 * 72 * 4];
            for (int y = 27; y < 33; y++)
            {
                for (int x = 21; x < 27; x++) image[(y * 96 + x) * 4] = 255;
            }
            byte[] rows = new FrameResampler().Resample(image, frame.Converted.Width, frame.Converted.Height, frame.Scaled.Width,
                                                        frame.Scaled.Height, frame.RotationDegrees, out int w, out int h);
            Assert.AreEqual(frame.Upright.Width, w);
            Assert.AreEqual(frame.Upright.Height, h);
            Assert.AreEqual(w, jpeg.Width);
            Assert.AreEqual(h, jpeg.Height);

            // The square's centre in the JPEG, a pixel's centre at +0.5 as the pinhole counts, rows from the top.
            double total = 0;
            double sumX = 0;
            double sumY = 0;
            for (int row = 0; row < h; row++)
            {
                double y = h - 1 - row;
                for (int x = 0; x < w; x++)
                {
                    double value = rows[(row * w + x) * 4];
                    total += value;
                    sumX += (x + 0.5) * value;
                    sumY += (y + 0.5) * value;
                }
            }
            Assert.AreEqual(16 * 255.0, total, 1e-9, "a 4 x 4 square of full red");
            Assert.AreEqual(jpeg.Cx, sumX / total, 1e-9, "cx");
            Assert.AreEqual(jpeg.Cy, sumY / total, 1e-9, "cy");
        }
    }
}

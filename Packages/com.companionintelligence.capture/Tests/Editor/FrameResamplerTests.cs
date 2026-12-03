// FrameResampler on synthetic images: the area average that scales a camera image down for its keyframe JPEG (review
// 2026-12-02, U-19), the turn upright that comes with it, and the buffers it keeps from one keyframe to the next (U-08).

using System;
using NUnit.Framework;

namespace Companion.Capture.Tests
{
    public class FrameResamplerTests
    {
        // An RGBA32 image, rows from the top, whose red is red(x, y), green 7 and blue 9; alpha is left 0, which the
        // resampler writes opaque.
        private static byte[] Image(int width, int height, Func<int, int, int> red)
        {
            var pixels = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int i = (y * width + x) * 4;
                    pixels[i] = (byte)red(x, y);
                    pixels[i + 1] = 7;
                    pixels[i + 2] = 9;
                }
            }
            return pixels;
        }

        // The red at (x, y), from the top left, of an upright frame the resampler gives as rows from the bottom.
        private static int RedAt(byte[] rows, int width, int height, int x, int y)
        {
            return rows[((height - 1 - y) * width + x) * 4];
        }

        [Test]
        public void AnEvenImage_StaysEven()
        {
            byte[] rows = new FrameResampler().Resample(Image(96, 72, (x, y) => 77), 96, 72, 64, 48, 0, out int w, out int h);
            Assert.AreEqual(64, w);
            Assert.AreEqual(48, h);
            for (int i = 0; i < w * h; i++)
            {
                Assert.AreEqual(77, rows[i * 4], "red");
                Assert.AreEqual(7, rows[i * 4 + 1], "green");
                Assert.AreEqual(9, rows[i * 4 + 2], "blue");
                Assert.AreEqual(255, rows[i * 4 + 3], "alpha");
            }
        }

        /// Halved, a checkerboard of single pixels averages to the grey between its squares. Taking the nearest pixel, as
        /// XRCpuImage.Convert's own downscale does, would give all black or all white.
        [Test]
        public void ACheckerboardHalved_AveragesToGrey()
        {
            byte[] rows = new FrameResampler().Resample(Image(8, 8, (x, y) => (x + y) % 2 == 0 ? 0 : 255), 8, 8, 4, 4, 0, out int w, out int h);
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++) Assert.AreEqual(128, RedAt(rows, w, h, x, y), "(" + x + ", " + y + ")");
            }
        }

        /// Three pixels into two: each output pixel is a pixel and a half of the input, the shared middle one weighed half.
        [Test]
        public void ThreeIntoTwo_WeighsEachPixelByTheShareItCovers()
        {
            byte[] rows = new FrameResampler().Resample(Image(3, 1, (x, y) => x * 90), 3, 1, 2, 1, 0, out int w, out int h);
            Assert.AreEqual(2, w);
            Assert.AreEqual(1, h);
            Assert.AreEqual(30, RedAt(rows, w, h, 0, 0), "(0 + 90 / 2) / 1.5");
            Assert.AreEqual(150, RedAt(rows, w, h, 1, 0), "(90 / 2 + 180) / 1.5");
        }

        /// A sharp edge stays where it was: in a frame two-thirds the size it is two-thirds along, and the output pixel
        /// that straddles it is a mix of both sides in the shares it covers.
        [Test]
        public void AnEdge_StaysWhereItWas()
        {
            // Dark left of x = 10 and bright from it, in rows of 15 pixels: scaled to 10, the edge is at 6.67.
            byte[] rows = new FrameResampler().Resample(Image(15, 3, (x, y) => x < 10 ? 0 : 240), 15, 3, 10, 2, 0, out int w, out int h);
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < 6; x++) Assert.AreEqual(0, RedAt(rows, w, h, x, y));
                Assert.AreEqual(80, RedAt(rows, w, h, 6, y), "pixel 6 covers 9 to 10.5 of the row: a third of it bright");
                for (int x = 7; x < w; x++) Assert.AreEqual(240, RedAt(rows, w, h, x, y));
            }
        }

        /// The turn is FrameOrientation's: the same pixels in the same places as TopDownToTextureRows puts them, at the
        /// same size and after scaling down.
        [TestCase(0)]
        [TestCase(90)]
        [TestCase(180)]
        [TestCase(270)]
        [TestCase(-90)]
        public void TheTurn_IsFrameOrientations(int degrees)
        {
            // Five by three, each pixel's red its index times ten.
            const int width = 5;
            const int height = 3;
            byte[] image = Image(width, height, (x, y) => (y * width + x) * 10);
            var indices = new int[width * height];
            for (int i = 0; i < indices.Length; i++) indices[i] = i;
            int[] expected = FrameOrientation.TopDownToTextureRows(indices, width, height, degrees, out int ew, out int eh);

            byte[] rows = new FrameResampler().Resample(image, width, height, width, height, degrees, out int w, out int h);
            Assert.AreEqual(ew, w);
            Assert.AreEqual(eh, h);
            for (int i = 0; i < expected.Length; i++)
            {
                Assert.AreEqual(expected[i] * 10, rows[i * 4], "pixel " + i);
                Assert.AreEqual(255, rows[i * 4 + 3], "alpha");
            }

            // Scaled down: the same as scaling unturned, then turning.
            byte[] big = Image(30, 18, (x, y) => (x * 7 + y * 13) % 256);
            byte[] flat = new FrameResampler().Resample(big, 30, 18, 20, 12, 0, out _, out _);
            var flatTopDown = new int[20 * 12];
            for (int y = 0; y < 12; y++)
            {
                for (int x = 0; x < 20; x++) flatTopDown[y * 20 + x] = RedAt(flat, 20, 12, x, y);
            }
            int[] turned = FrameOrientation.TopDownToTextureRows(flatTopDown, 20, 12, degrees, out int tw, out int th);
            byte[] scaled = new FrameResampler().Resample(big, 30, 18, 20, 12, degrees, out w, out h);
            Assert.AreEqual(tw, w);
            Assert.AreEqual(th, h);
            for (int i = 0; i < turned.Length; i++) Assert.AreEqual(turned[i], scaled[i * 4], "scaled pixel " + i);
        }

        /// A keyframe of the size the last one had makes no buffer and no table: the output array is the same one.
        [Test]
        public void FramesOfOneSize_ReuseTheBufferAndTables()
        {
            var resampler = new FrameResampler();
            byte[] image = Image(96, 72, (x, y) => x + y);
            byte[] first = resampler.Resample(image, 96, 72, 64, 48, 90, out _, out _);
            Assert.AreEqual(3, resampler.Allocations, "the output, and a table for each axis");
            byte[] second = resampler.Resample(image, 96, 72, 64, 48, 270, out _, out _);
            Assert.AreSame(first, second);
            Assert.AreEqual(3, resampler.Allocations);
            resampler.Resample(image, 96, 72, 48, 36, 0, out _, out _);
            Assert.AreEqual(6, resampler.Allocations, "another size makes its own");
            resampler.Resample(image, 96, 72, 96, 72, 0, out _, out _);
            Assert.AreEqual(7, resampler.Allocations, "the same size is only turned: an output, no table");
        }

        [Test]
        public void AReusableBuffer_IsTheSameArrayWhileItsLengthIs()
        {
            var buffer = new ReusableBuffer();
            byte[] a = buffer.Get(16);
            Assert.AreEqual(16, a.Length);
            Assert.AreSame(a, buffer.Get(16));
            Assert.AreEqual(1, buffer.Allocations);
            Assert.AreEqual(32, buffer.Get(32).Length);
            Assert.AreEqual(2, buffer.Allocations);
            Assert.Throws<ArgumentOutOfRangeException>(() => buffer.Get(-1));
        }

        [Test]
        public void WhatCannotBeResampled_IsRefused()
        {
            var resampler = new FrameResampler();
            byte[] image = Image(8, 6, (x, y) => 0);
            Assert.Throws<ArgumentNullException>(() => resampler.Resample(null, 8, 6, 4, 3, 0, out _, out _));
            Assert.Throws<ArgumentException>(() => resampler.Resample(image, 8, 7, 4, 3, 0, out _, out _), "too few pixels");
            Assert.Throws<ArgumentOutOfRangeException>(() => resampler.Resample(image, 8, 6, 16, 12, 0, out _, out _), "scaled up");
            Assert.Throws<ArgumentOutOfRangeException>(() => resampler.Resample(image, 8, 6, 0, 3, 0, out _, out _), "no size");
            Assert.Throws<ArgumentOutOfRangeException>(() => resampler.Resample(image, 8, 6, 4, 3, 45, out _, out _), "not a quarter turn");
        }
    }
}

// FrameEncoder's camera-image path (review 2026-12-02, U-08 and U-19): the RGBA32 bytes an AR Foundation CPU image is
// converted to, averaged down, turned upright and encoded on a worker, in buffers kept from one keyframe to the next.
// The JPEGs are decoded again with Texture2D.LoadImage to see where the picture went. In the iPhone category, as the
// iPhone review's fixes: tools/gate.sh runs them.

using System;
using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Companion.Capture.Tests.PlayMode
{
    [Category("iPhone")]
    public class FrameEncoderTests
    {
        // Mock camera sources use the same JPEG encoder as a real keyframe.
        internal static byte[] BlankJpeg()
        {
            return ImageConversion.EncodeArrayToJPG(new byte[640 * 480 * 4],
                UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_SRGB, 640, 480, 0, FrameSize.JpegQuality);
        }

        // A camera image in four quarters, rows from the top: red top left, green top right, blue bottom left, white
        // bottom right.
        private static void FillQuarters(byte[] pixels, int width, int height)
        {
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    Color32 colour = y < height / 2
                        ? (x < width / 2 ? new Color32(255, 0, 0, 255) : new Color32(0, 255, 0, 255))
                        : (x < width / 2 ? new Color32(0, 0, 255, 255) : new Color32(255, 255, 255, 255));
                    int i = (y * width + x) * 4;
                    pixels[i] = colour.r;
                    pixels[i + 1] = colour.g;
                    pixels[i + 2] = colour.b;
                    pixels[i + 3] = colour.a;
                }
            }
        }

        // Pumps the encoder each frame until `done`, for up to ten seconds.
        private static IEnumerator Until(FrameEncoder encoder, Func<bool> done)
        {
            float deadline = Time.realtimeSinceStartup + 10f;
            while (true)
            {
                encoder.Pump();
                if (done()) yield break;
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("the encoder did not finish");
                yield return null;
            }
        }

        private static void AssertColour(Color expected, Color actual, string where)
        {
            Assert.AreEqual(expected.r, actual.r, 0.1f, where + ": red");
            Assert.AreEqual(expected.g, actual.g, 0.1f, where + ": green");
            Assert.AreEqual(expected.b, actual.b, 0.1f, where + ": blue");
        }

        /// A 128 x 64 image halved and turned a quarter clockwise is a 32 x 64 JPEG, its quarters on whole 16-pixel
        /// blocks, so the JPEG's own blocks blur none of the points looked at.
        [UnityTest]
        public IEnumerator ACameraImage_IsAveragedDownTurnedAndEncoded()
        {
            var encoder = new FrameEncoder();
            byte[] pixels = encoder.PixelBuffer(128, 64);
            FillQuarters(pixels, 128, 64);
            byte[] jpeg = null;
            int width = 0;
            int height = 0;
            string error = "not finished";
            bool finished = false;
            Assert.IsTrue(encoder.TryEncodePixels(pixels, 128, 64, 64, 32, 90, 90, (j, w, h, e) =>
            {
                jpeg = j;
                width = w;
                height = h;
                error = e;
                finished = true;
            }));
            yield return Until(encoder, () => finished);

            Assert.IsNull(error);
            Assert.AreEqual(32, width);
            Assert.AreEqual(64, height);
            Assert.IsTrue(FrameSize.MatchesJpeg(jpeg, width, height));
            Assert.IsFalse(FrameSize.MatchesJpeg(jpeg, height, width));
            var texture = new Texture2D(2, 2);
            try
            {
                Assert.IsTrue(texture.LoadImage(jpeg));
                Assert.AreEqual(32, texture.width);
                Assert.AreEqual(64, texture.height);
                // A quarter turn clockwise takes the image's top left to the JPEG's top right. GetPixel counts rows from
                // the bottom.
                AssertColour(Color.red, texture.GetPixel(24, 48), "top right");
                AssertColour(Color.green, texture.GetPixel(24, 16), "bottom right");
                AssertColour(Color.white, texture.GetPixel(8, 16), "bottom left");
                AssertColour(Color.blue, texture.GetPixel(8, 48), "top left");
            }
            finally
            {
                UnityEngine.Object.Destroy(texture);
            }
        }

        /// The keyframes of a scan are all one size: after the first, they make no buffer and no table, and the camera
        /// image goes into the same array each time.
        [UnityTest]
        public IEnumerator KeyframesOfOneSize_MakeNoNewBuffers()
        {
            var encoder = new FrameEncoder();
            byte[] first = encoder.PixelBuffer(64, 48);
            FillQuarters(first, 64, 48);
            bool finished = false;
            Assert.IsTrue(encoder.TryEncodePixels(first, 64, 48, 32, 24, 0, 80, (j, w, h, e) => finished = true));
            yield return Until(encoder, () => finished);
            int made = encoder.BufferAllocations;
            Assert.AreEqual(4, made, "the camera image's buffer, the upright frame's, and a weight table for each axis");

            for (int i = 0; i < 3; i++)
            {
                byte[] again = encoder.PixelBuffer(64, 48);
                Assert.AreSame(first, again);
                finished = false;
                Assert.IsTrue(encoder.TryEncodePixels(again, 64, 48, 32, 24, 90 * i, 80, (j, w, h, e) => finished = true));
                yield return Until(encoder, () => finished);
            }
            Assert.AreEqual(made, encoder.BufferAllocations);
        }

        /// While the worker reads the buffer nothing may write to it, and one keyframe is encoded at a time.
        [UnityTest]
        public IEnumerator WhileItEncodes_TheBufferIsTheWorkers()
        {
            var encoder = new FrameEncoder();
            byte[] pixels = encoder.PixelBuffer(64, 48);
            bool finished = false;
            Assert.IsTrue(encoder.TryEncodePixels(pixels, 64, 48, 32, 24, 0, 80, (j, w, h, e) => finished = true));
            Assert.IsTrue(encoder.Busy);
            Assert.Throws<InvalidOperationException>(() => encoder.PixelBuffer(64, 48));
            Assert.IsFalse(encoder.TryEncodePixels(pixels, 64, 48, 32, 24, 0, 80, (j, w, h, e) => { }), "one at a time");
            yield return Until(encoder, () => finished);
            Assert.IsFalse(encoder.Busy);
            Assert.AreSame(pixels, encoder.PixelBuffer(64, 48));
        }

        [UnityTest]
        public IEnumerator AFrameThatCannotBeScaled_ComesBackWithAReason()
        {
            var encoder = new FrameEncoder();
            byte[] pixels = encoder.PixelBuffer(8, 8);
            byte[] jpeg = new byte[1];
            string error = null;
            bool finished = false;
            Assert.IsTrue(encoder.TryEncodePixels(pixels, 8, 8, 16, 16, 0, 80, (j, w, h, e) =>
            {
                jpeg = j;
                error = e;
                finished = true;
            }));
            yield return Until(encoder, () => finished);
            Assert.IsNull(jpeg);
            StringAssert.Contains("ArgumentOutOfRangeException", error);
        }
    }
}

using System;
using Companion.Geo.History;
using NUnit.Framework;
using UnityEngine;

namespace Companion.Apps.Compass.Tests
{
    /// <summary>Compass's picture cache: least recently used first out, within its budget, and the sizes pictures are cut to.</summary>
    public class CompassMediaTests
    {
        [Test]
        public void TheCache_LetsTheLeastRecentlyUsedGo_WhenANewPictureWouldGoOverBudget()
        {
            // Three 64 x 64 pictures are 16 KiB each; the budget holds two.
            var media = new CompassMedia(40 * 1024);
            try
            {
                media.Put("a", Picture(64, 64));
                media.Put("b", Picture(64, 64));
                Assert.AreEqual(2, media.Count);
                Assert.AreEqual(2 * 16 * 1024, media.Bytes);

                Assert.IsTrue(media.TryGet("a", out _), "a is used again, so b is now the oldest");
                media.Put("c", Picture(64, 64));
                Assert.AreEqual(2, media.Count);
                Assert.IsTrue(media.Contains("a"));
                Assert.IsFalse(media.Contains("b"), "the least recently used went");
                Assert.IsTrue(media.Contains("c"));
                Assert.LessOrEqual(media.Bytes, media.BudgetBytes);

                // A picture bigger than the whole budget is still kept while it is the one being shown.
                media.Put("huge", Picture(256, 256));
                Assert.AreEqual(1, media.Count);
                Assert.IsTrue(media.TryGet("huge", out Texture2D huge));
                Assert.AreEqual(256, huge.width);
            }
            finally
            {
                media.Clear();
            }
        }

        [Test]
        public void TheDefaultBudget_IsAbout50MB_AndPicturesAreCutTo256And1024()
        {
            Assert.AreEqual(50L * 1024 * 1024, CompassMedia.DefaultBudgetBytes);
            Assert.AreEqual(256, CompassMedia.ThumbnailPixels);
            Assert.AreEqual(1024, CompassMedia.ViewerPixels);
        }

        [Test]
        public void APicture_IsScaledDownToItsSize_KeepingItsShape()
        {
            Texture2D source = Picture(600, 300);
            byte[] png = source.EncodeToPNG();
            UnityEngine.Object.DestroyImmediate(source);

            Texture2D thumbnail = CompassMedia.Decode(png, CompassMedia.ThumbnailPixels);
            Texture2D full = CompassMedia.Decode(png, CompassMedia.ViewerPixels);
            try
            {
                Assert.AreEqual(256, thumbnail.width);
                Assert.AreEqual(128, thumbnail.height);
                Assert.AreEqual(600, full.width, "smaller than the viewer's size: as it is");
                Assert.AreEqual(300, full.height);
                Assert.IsFalse(thumbnail.isReadable, "no copy kept in memory");
                Assert.IsNull(CompassMedia.Decode(new byte[] { 1, 2, 3 }, 256), "not an image");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(thumbnail);
                UnityEngine.Object.DestroyImmediate(full);
            }
        }

        [Test]
        public void AMemoryPicturesKey_NamesTheFile_NotItsSignature()
        {
            var first = new MediaLink("/photos/k1?sig=one", DateTime.UtcNow);
            var second = new MediaLink("/static/photos/k1?sig=two", DateTime.UtcNow);
            Assert.AreEqual(CompassMedia.MemoryKey(first, 256), CompassMedia.MemoryKey(second, 256));
            Assert.AreNotEqual(CompassMedia.MemoryKey(first, 256), CompassMedia.MemoryKey(first, 1024), "each size is its own picture");
        }

        private static Texture2D Picture(int width, int height)
        {
            var t = new Texture2D(width, height, TextureFormat.RGBA32, false);
            var pixels = new Color32[width * height];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = new Color32((byte)(i % 251), (byte)(i % 127), 90, 255);
            t.SetPixels32(pixels);
            t.Apply();
            return t;
        }
    }
}

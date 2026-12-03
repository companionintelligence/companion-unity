using System;
using System.Collections.Generic;
using System.Linq;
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

        // ---- Size and orientation (code review, 2026-12-02) --------------------------------------------------------------

        [Test]
        public void TheHeader_GivesAPngsAndAJpegsSize_AndAJpegsOrientation()
        {
            byte[] png = Encoded(600, 300, jpeg: false);
            Assert.IsTrue(ImageHeader.TryRead(png, out ImageHeader header));
            Assert.AreEqual((600, 300, 1), (header.Width, header.Height, header.Orientation));

            byte[] jpeg = Encoded(40, 20, jpeg: true);
            Assert.IsTrue(ImageHeader.TryRead(jpeg, out header));
            Assert.AreEqual((40, 20, 1), (header.Width, header.Height, header.Orientation), "no EXIF: upright");
            Assert.IsTrue(ImageHeader.TryRead(WithOrientation(jpeg, 6, littleEndian: false), out header));
            Assert.AreEqual((40, 20, 6), (header.Width, header.Height, header.Orientation), "Motorola byte order");
            Assert.IsTrue(ImageHeader.TryRead(WithOrientation(jpeg, 8, littleEndian: true), out header));
            Assert.AreEqual(8, header.Orientation, "Intel byte order");
            Assert.IsTrue(ImageHeader.TryRead(WithOrientation(jpeg, 9, littleEndian: true), out header));
            Assert.AreEqual(1, header.Orientation, "an orientation that is not one is upright");

            Assert.IsFalse(ImageHeader.TryRead(new byte[] { 1, 2, 3, 4, 5 }, out header), "not a picture");
            Assert.IsFalse(ImageHeader.TryRead(jpeg.Take(12).ToArray(), out header), "cut short");
            Assert.AreEqual(1, header.Orientation);
            Assert.IsFalse(ImageHeader.TryRead(null, out _));
        }

        [Test]
        public void EachExifOrientation_TurnsThePixelsAsTheStandardSays()
        {
            // Stored (top row first): A B C / D E F. The upright picture for each orientation, as EXIF 2.3 defines them.
            var expected = new Dictionary<int, string[]>
            {
                { 1, new[] { "ABC", "DEF" } },
                { 2, new[] { "CBA", "FED" } },
                { 3, new[] { "FED", "CBA" } },
                { 4, new[] { "DEF", "ABC" } },
                { 5, new[] { "AD", "BE", "CF" } },
                { 6, new[] { "DA", "EB", "FC" } },
                { 7, new[] { "FC", "EB", "DA" } },
                { 8, new[] { "CF", "BE", "AD" } },
            };
            Color32[] stored = Letters(new[] { "ABC", "DEF" });
            foreach (KeyValuePair<int, string[]> e in expected)
            {
                Color32[] upright = ImageHeader.Upright(stored, 3, 2, e.Key, out int w, out int h);
                Assert.AreEqual(e.Value[0].Length, w, "orientation " + e.Key);
                Assert.AreEqual(e.Value.Length, h, "orientation " + e.Key);
                CollectionAssert.AreEqual(e.Value, Rows(upright, w, h), "orientation " + e.Key);
            }
            Assert.AreSame(stored, ImageHeader.Upright(stored, 3, 2, 0, out _, out _), "no orientation: the same pixels");
        }

        [Test]
        public void APhotoTakenOnItsSide_IsDecodedUpright()
        {
            // Stored 64 x 32, red on its left and blue on its right; EXIF 6 says it is shown turned a quarter clockwise, so
            // the red half is upright's top. Unity's decoder alone left it lying on its side.
            byte[] jpeg = Encoded(64, 32, jpeg: true, halves: true);
            Texture2D turned = CompassMedia.DecodeReadableForTests(WithOrientation(jpeg, 6, littleEndian: true), CompassMedia.ViewerPixels, out string problem);
            Texture2D flipped = CompassMedia.DecodeReadableForTests(WithOrientation(jpeg, 3, littleEndian: false), 16, out _);
            try
            {
                Assert.IsNull(problem);
                Assert.AreEqual((32, 64), (turned.width, turned.height), "its sides swapped");
                Assert.Greater(turned.GetPixel(16, 48).r, 0.8f, "red at the top");
                Assert.Greater(turned.GetPixel(16, 16).b, 0.8f, "blue at the bottom");
                Assert.AreEqual((16, 8), (flipped.width, flipped.height), "scaled down first, then turned");
                Assert.Greater(flipped.GetPixel(3, 4).b, 0.8f, "upside down: blue on the left");
                Assert.Greater(flipped.GetPixel(12, 4).r, 0.8f, "and red on the right");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(turned);
                UnityEngine.Object.DestroyImmediate(flipped);
            }
        }

        [Test]
        public void APictureTooBigToDecodeHere_IsRefusedBeforeItIsDecoded()
        {
            // Only headers: were they decoded, they would fail as "could not be decoded" instead.
            Assert.IsNull(CompassMedia.Decode(PngHeader(7000, 5000), CompassMedia.ViewerPixels, "big", out string problem));
            Assert.AreEqual("the picture is too big to show here (35 MP)", problem);
            Assert.IsNull(CompassMedia.Decode(JpegHeader(8160, 6120), CompassMedia.ViewerPixels, "big", out problem));
            Assert.AreEqual("the picture is too big to show here (50 MP)", problem);
            Assert.IsTrue(ImageHeader.TryRead(PngHeader(6000, 4000), out ImageHeader limit));
            Assert.IsFalse(MediaLinks.TooBigToDecode(limit.Width, limit.Height), "24 MP is still decoded");
            Assert.IsNull(CompassMedia.Decode(new byte[0], 256, "empty", out problem));
            Assert.IsNotNull(problem);
        }

        [Test]
        public void AMemoryPhotoTooBigForTheDevice_SaysItsPreviewIsShown()
        {
            var big = new MemoryEvent("big")
            {
                Media = new MediaLink("/photos/big", DateTime.UtcNow),
                Preview = new MediaLink("/photos/big-preview", DateTime.UtcNow),
                MediaContentType = "image/jpeg",
                MediaWidth = 12000,
                MediaHeight = 9000,
            };
            var media = new CompassMedia();
            StringAssert.EndsWith(PhotoItem.TooBigNote, PhotoItem.FromMemory(big, null, media).Source);
            big.MediaWidth = 4032;
            big.MediaHeight = 3024;
            StringAssert.DoesNotContain("preview", PhotoItem.FromMemory(big, null, media).Source, "a 12 MP photo is shown itself");
        }

        /// <summary>A picture encoded as PNG or JPEG: a pattern, or red on its left half and blue on its right.</summary>
        private static byte[] Encoded(int width, int height, bool jpeg, bool halves = false)
        {
            Texture2D t = Picture(width, height);
            if (halves)
            {
                var pixels = new Color32[width * height];
                for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                    pixels[y * width + x] = x < width / 2 ? new Color32(255, 0, 0, 255) : new Color32(0, 0, 255, 255);
                t.SetPixels32(pixels);
                t.Apply();
            }
            byte[] bytes = jpeg ? t.EncodeToJPG(95) : t.EncodeToPNG();
            UnityEngine.Object.DestroyImmediate(t);
            return bytes;
        }

        /// <summary>
        /// A JPEG with an EXIF segment right after its start: a directory of two entries, a camera make and then the
        /// orientation (a SHORT held in its entry), in either byte order.
        /// </summary>
        private static byte[] WithOrientation(byte[] jpeg, int orientation, bool littleEndian)
        {
            var tiff = new List<byte>();
            void U16(int v)
            {
                if (littleEndian) tiff.AddRange(new[] { (byte)v, (byte)(v >> 8) });
                else tiff.AddRange(new[] { (byte)(v >> 8), (byte)v });
            }
            void U32(int v)
            {
                if (littleEndian) tiff.AddRange(new[] { (byte)v, (byte)(v >> 8), (byte)(v >> 16), (byte)(v >> 24) });
                else tiff.AddRange(new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v });
            }
            tiff.Add(littleEndian ? (byte)'I' : (byte)'M');
            tiff.Add(littleEndian ? (byte)'I' : (byte)'M');
            U16(42);
            U32(8);
            U16(2);
            U16(0x010F); U16(2); U32(4); U32(0x00414243);
            U16(0x0112); U16(3); U32(1); U16(orientation); U16(0);
            U32(0);
            var segment = new List<byte> { (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0 };
            segment.AddRange(tiff);
            int length = segment.Count + 2;
            var file = new List<byte> { 0xFF, 0xD8, 0xFF, 0xE1, (byte)(length >> 8), (byte)length };
            file.AddRange(segment);
            file.AddRange(jpeg.Skip(2));
            return file.ToArray();
        }

        /// <summary>A PNG's signature and IHDR chunk alone.</summary>
        private static byte[] PngHeader(int width, int height)
        {
            var bytes = new List<byte> { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' };
            bytes.AddRange(new[] { (byte)(width >> 24), (byte)(width >> 16), (byte)(width >> 8), (byte)width });
            bytes.AddRange(new[] { (byte)(height >> 24), (byte)(height >> 16), (byte)(height >> 8), (byte)height });
            bytes.AddRange(new byte[] { 8, 6, 0, 0, 0, 0, 0, 0, 0 });
            return bytes.ToArray();
        }

        /// <summary>A JPEG's start and frame header (SOF0) alone.</summary>
        private static byte[] JpegHeader(int width, int height) => new byte[]
        {
            0xFF, 0xD8, 0xFF, 0xC0, 0, 17, 8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 3,
            1, 0x22, 0, 2, 0x11, 1, 3, 0x11, 1,
        };

        /// <summary>Pixels from rows of letters, top row first, kept bottom row first as Unity keeps them (red is the letter).</summary>
        private static Color32[] Letters(string[] rows)
        {
            int w = rows[0].Length, h = rows.Length;
            var pixels = new Color32[w * h];
            for (int v = 0; v < h; v++)
            for (int u = 0; u < w; u++)
                pixels[(h - 1 - v) * w + u] = new Color32((byte)rows[v][u], 0, 0, 255);
            return pixels;
        }

        private static string[] Rows(Color32[] pixels, int w, int h)
        {
            var rows = new string[h];
            for (int v = 0; v < h; v++)
            {
                var row = new char[w];
                for (int u = 0; u < w; u++) row[u] = (char)pixels[(h - 1 - v) * w + u].r;
                rows[v] = new string(row);
            }
            return rows;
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

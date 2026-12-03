using UnityEngine;

namespace Companion.Apps.Compass
{
    /// <summary>
    /// What a JPEG or PNG says about itself before it is decoded: its size, and a JPEG's EXIF orientation (how the camera
    /// was held). Unity's decoder reads neither, so <see cref="CompassMedia.Decode(byte[], int, string)"/> checks the size
    /// before it decodes and turns the picture upright after it scales it down.
    /// </summary>
    public struct ImageHeader
    {
        public int Width;
        public int Height;

        /// <summary>The EXIF orientation, 1 to 8 (1 upright, 3 upside down, 6 and 8 on their sides); 1 when there is none.</summary>
        public int Orientation;

        public long Pixels => (long)Width * Height;

        /// <summary>
        /// Reads a PNG's or a JPEG's header. False when the data is neither or the header is damaged; the orientation is
        /// then 1 and the size 0.
        /// </summary>
        public static bool TryRead(byte[] data, out ImageHeader header)
        {
            header = new ImageHeader { Orientation = 1 };
            if (data == null || data.Length < 4) return false;
            if (data[0] == 0x89 && data[1] == 'P' && data[2] == 'N' && data[3] == 'G') return TryReadPng(data, ref header);
            if (data[0] == 0xFF && data[1] == 0xD8) return TryReadJpeg(data, ref header);
            return false;
        }

        // A PNG's first chunk is IHDR: its length, "IHDR", then the width and height, big-endian.
        private static bool TryReadPng(byte[] d, ref ImageHeader header)
        {
            if (d.Length < 24 || d[12] != 'I' || d[13] != 'H' || d[14] != 'D' || d[15] != 'R') return false;
            long width = U32(d, 16, false), height = U32(d, 20, false);
            if (width <= 0 || height <= 0 || width > int.MaxValue || height > int.MaxValue) return false;
            header.Width = (int)width;
            header.Height = (int)height;
            return true;
        }

        // A JPEG is segments, each a marker (0xFF, a code) and most with a big-endian length that counts itself. EXIF is in
        // APP1 and comes before the frame header (SOF0 to SOF15), which holds the size; the scan (SOS) follows them both.
        private static bool TryReadJpeg(byte[] d, ref ImageHeader header)
        {
            int i = 2;
            while (i + 4 <= d.Length)
            {
                if (d[i] != 0xFF) return false;
                while (i < d.Length && d[i] == 0xFF) i++;
                if (i >= d.Length) return false;
                byte marker = d[i++];
                // Markers that stand alone: the start, the restarts, TEM.
                if (marker == 0xD8 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) continue;
                // The end or the scan before any frame header: a damaged file.
                if (marker == 0xD9 || marker == 0xDA || i + 2 > d.Length) return false;
                int length = (d[i] << 8) | d[i + 1];
                if (length < 2 || i + length > d.Length) return false;
                int start = i + 2, end = i + length;
                if (marker == 0xE1)
                {
                    ReadExifOrientation(d, start, end, ref header);
                }
                else if (marker >= 0xC0 && marker <= 0xCF && marker != 0xC4 && marker != 0xC8 && marker != 0xCC)
                {
                    // Precision, then the height and the width.
                    if (end - start < 5) return false;
                    header.Height = (d[start + 1] << 8) | d[start + 2];
                    header.Width = (d[start + 3] << 8) | d[start + 4];
                    return header.Width > 0 && header.Height > 0;
                }
                i = end;
            }
            return false;
        }

        // APP1 holds "Exif\0\0" and a TIFF file: its byte order ("II" little-endian, "MM" big), 42, and where its first
        // directory is. The orientation is tag 0x0112 there, one SHORT held in the entry itself.
        private static void ReadExifOrientation(byte[] d, int start, int end, ref ImageHeader header)
        {
            if (end - start < 14 || d[start] != 'E' || d[start + 1] != 'x' || d[start + 2] != 'i' || d[start + 3] != 'f' ||
                d[start + 4] != 0 || d[start + 5] != 0) return;
            int tiff = start + 6;
            bool little;
            if (d[tiff] == 'I' && d[tiff + 1] == 'I') little = true;
            else if (d[tiff] == 'M' && d[tiff + 1] == 'M') little = false;
            else return;
            if (U16(d, tiff + 2, little) != 42) return;
            long directory = tiff + U32(d, tiff + 4, little);
            if (directory < tiff + 8 || directory + 2 > end) return;
            int entries = U16(d, (int)directory, little);
            for (int k = 0; k < entries; k++)
            {
                long entry = directory + 2 + 12L * k;
                if (entry + 12 > end) return;
                int e = (int)entry;
                if (U16(d, e, little) != 0x0112) continue;
                if (U16(d, e + 2, little) != 3) return;
                int value = U16(d, e + 8, little);
                if (value >= 1 && value <= 8) header.Orientation = value;
                return;
            }
        }

        private static int U16(byte[] d, int at, bool little) => little ? d[at] | (d[at + 1] << 8) : (d[at] << 8) | d[at + 1];

        private static long U32(byte[] d, int at, bool little) => little
            ? (long)d[at] | ((long)d[at + 1] << 8) | ((long)d[at + 2] << 16) | ((long)d[at + 3] << 24)
            : ((long)d[at] << 24) | ((long)d[at + 1] << 16) | ((long)d[at + 2] << 8) | d[at + 3];

        // ---- Turning a picture upright ----------------------------------------------------------------------------------------

        /// <summary>Whether a picture with this orientation lies on its side: upright, its width is its stored height.</summary>
        public static bool OnItsSide(int orientation) => orientation >= 5 && orientation <= 8;

        /// <summary>
        /// The pixels of a picture stored with an EXIF <paramref name="orientation"/>, turned upright. Rows run bottom to top
        /// (as Unity keeps them); the upright size is the same, or its sides swapped for 5 to 8. The same array for 1 or an
        /// orientation that is not one.
        /// </summary>
        public static Color32[] Upright(Color32[] pixels, int width, int height, int orientation, out int uprightWidth, out int uprightHeight)
        {
            uprightWidth = width;
            uprightHeight = height;
            if (orientation < 2 || orientation > 8 || pixels == null) return pixels;
            if (OnItsSide(orientation))
            {
                uprightWidth = height;
                uprightHeight = width;
            }
            int w = uprightWidth, h = uprightHeight;
            var upright = new Color32[pixels.Length];
            // For each upright pixel (u, v), v from the top, the stored pixel (x, y), y from the top, that EXIF puts there.
            for (int v = 0; v < h; v++)
            {
                int row = (h - 1 - v) * w;
                for (int u = 0; u < w; u++)
                {
                    int x, y;
                    switch (orientation)
                    {
                        case 2: x = width - 1 - u; y = v; break;
                        case 3: x = width - 1 - u; y = height - 1 - v; break;
                        case 4: x = u; y = height - 1 - v; break;
                        case 5: x = v; y = u; break;
                        case 6: x = v; y = height - 1 - u; break;
                        case 7: x = width - 1 - v; y = height - 1 - u; break;
                        default: x = width - 1 - v; y = u; break;
                    }
                    upright[row + u] = pixels[(height - 1 - y) * width + x];
                }
            }
            return upright;
        }
    }
}

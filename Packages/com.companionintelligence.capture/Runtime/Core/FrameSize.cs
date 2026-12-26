using System;
using System.Collections.Generic;

namespace Companion.Capture
{
    /// A width and a height in pixels.
    public struct FrameDimensions
    {
        public int Width;
        public int Height;

        public FrameDimensions(int width, int height)
        {
            Width = width;
            Height = height;
        }

        public int LongEdge => Math.Max(Width, Height);

        /// Width over height (only for a positive size).
        public double Aspect => (double)Width / Height;

        public override string ToString()
        {
            return Width + "x" + Height;
        }
    }

    /// Frame sizes: the web client's downscale rule, the choice of a camera configuration, and the size a camera image is
    /// converted at before it is scaled down.
    public static class FrameSize
    {
        /// The web client's long edge for a keyframe JPEG (Companion-Scan src/capture/frame-image.ts).
        public const int MaxLongEdgePx = 1280;
        /// The web client's JPEG quality, 0.8, on Unity's 1 to 100 scale.
        public const int JpegQuality = 80;

        /// A phone camera sensor's width over height (ARKit's and ARCore's 4:3): the sensor's aspect when the runtime does
        /// not say which configuration it runs.
        public const double SensorAspect = 4.0 / 3.0;

        /// How far apart two aspects may be and still count as the same, as a fraction: sizes are rounded to whole pixels.
        public const double AspectTolerance = 0.015;

        /// How many times the JPEG's size a camera image is converted at, at most, before it is averaged down
        /// (ConversionSize).
        public const int MaxFilterRatio = 2;

        /// Check the encoder's JPEG envelope and upright dimensions without decoding the pixels.
        /// Skip length-delimited segments (including embedded thumbnails) up to the first scan.
        public static bool MatchesJpeg(byte[] bytes, int width, int height)
        {
            if (bytes == null || bytes.Length < 4 || bytes[0] != 0xff || bytes[1] != 0xd8 ||
                bytes[bytes.Length - 2] != 0xff || bytes[bytes.Length - 1] != 0xd9 ||
                width <= 0 || height <= 0) return false;
            int end = bytes.Length - 2;
            int at = 2;
            bool found = false;
            while (at < end)
            {
                if (bytes[at++] != 0xff) return false;
                while (at < end && bytes[at] == 0xff) at++;
                if (end - at < 3) return false;
                int marker = bytes[at++];
                int length = bytes[at] * 256 + bytes[at + 1];
                if (length < 2 || length > end - at) return false;
                if (marker == 0xda) return found && length >= 8 && at + length < end;
                if (marker == 0xc0 || marker == 0xc1 || marker == 0xc2)
                {
                    if (found || length < 11 || length != 8 + 3 * bytes[at + 7] ||
                        bytes[at + 3] * 256 + bytes[at + 4] != height ||
                        bytes[at + 5] * 256 + bytes[at + 6] != width) return false;
                    found = true;
                }
                at += length;
            }
            return false;
        }

        /// The size a frame is encoded at: scaled down, never up, so its long edge is at most `maxLongEdgePx`, rounded
        /// like the web client's fitLongEdge (Math.round).
        public static FrameDimensions FitLongEdge(int width, int height, int maxLongEdgePx = MaxLongEdgePx)
        {
            if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "the size must be positive");
            if (maxLongEdgePx <= 0) throw new ArgumentOutOfRangeException(nameof(maxLongEdgePx));
            double scale = Math.Min(1.0, (double)maxLongEdgePx / Math.Max(width, height));
            return new FrameDimensions(Math.Max(1, RoundHalfUp(width * scale)), Math.Max(1, RoundHalfUp(height * scale)));
        }

        /// The camera configuration to ask for, as an index into `sizes`, the configurations the runtime lists (in the
        /// sensor's orientation). `currentIndex` is the one it runs now, or -1 when that is not known.
        ///
        /// - The sensor's aspect comes first: the current configuration's, which before anything is chosen is the
        ///   runtime's default and covers the whole sensor (4:3 on ARKit and ARCore), or SensorAspect when it is not known.
        ///   A configuration of another aspect is a crop of the sensor: ARKit's 1280 x 720 cuts the top and bottom off its
        ///   1920 x 1440, so its keyframes would see less of the room.
        /// - Of those, the smallest whose long edge reaches `targetLongEdge`, so the JPEG is made from at least that many
        ///   pixels without converting more than needed.
        /// - When none of the sensor's aspect reaches it, the smallest of any aspect that does: an ARCore phone may list
        ///   640 x 480 as its only 4:3 image, too few pixels for a scan. When none reaches it at all, the largest, of the
        ///   sensor's aspect first.
        /// - The current configuration when it has the size picked: the runtime keeps its own frame rate, and nothing
        ///   switches.
        ///
        /// Ties keep the earlier entry. -1 when the list is empty.
        public static int PickConfiguration(IList<FrameDimensions> sizes, int targetLongEdge = MaxLongEdgePx, int currentIndex = -1)
        {
            if (sizes == null || sizes.Count == 0) return -1;
            bool currentKnown = currentIndex >= 0 && currentIndex < sizes.Count && Valid(sizes[currentIndex]);
            double aspect = currentKnown ? sizes[currentIndex].Aspect : SensorAspect;

            int best = Smallest(sizes, targetLongEdge, aspect);
            if (best < 0) best = Smallest(sizes, targetLongEdge, null);
            if (best < 0) best = Largest(sizes, aspect);
            if (best < 0) best = Largest(sizes, null);
            if (best >= 0 && currentKnown && sizes[currentIndex].Width == sizes[best].Width && sizes[currentIndex].Height == sizes[best].Height)
            {
                return currentIndex;
            }
            return best;
        }

        /// The configuration the runtime runs, as an index into `sizes`, the configurations it lists, and `rates`, their
        /// frame rates (null where it gives none; the whole list may be null): the first of `running`'s size and
        /// `runningRate`, else the first of its size. -1 when none has its size. ARKit lists each format at 60 and at
        /// 30 fps, so the size alone would name the 60 fps entry for a session that runs at 30. PickConfiguration keeps
        /// the running entry when it picks the running size, whichever entry of that size it is given, so what matters
        /// for a switch is whether the running one is found at all (-1 lets the sensor's aspect decide).
        public static int RunningIndex(IList<FrameDimensions> sizes, IList<int?> rates, FrameDimensions running, int? runningRate)
        {
            if (sizes == null) return -1;
            int sameSize = -1;
            for (int i = 0; i < sizes.Count; i++)
            {
                if (sizes[i].Width != running.Width || sizes[i].Height != running.Height) continue;
                int? rate = rates != null && i < rates.Count ? rates[i] : null;
                if (rate == runningRate) return i;
                if (sameSize < 0) sameSize = i;
            }
            return sameSize;
        }

        /// Whether two sizes have the same width over height, to within AspectTolerance.
        public static bool SameAspect(FrameDimensions a, FrameDimensions b)
        {
            return Valid(a) && Valid(b) && OfAspect(a, b.Aspect);
        }

        /// The size to have the runtime convert a camera image of `width` x `height` to, before FrameResampler averages it
        /// down to `scaled` (FitLongEdge's size for it). The whole image, so the average takes in every pixel, unless it is
        /// more than MaxFilterRatio times `scaled` on a side: then that many times `scaled`, which bounds the buffer the
        /// conversion fills (2560 x 1920 RGBA32 is 19.7 MB) and the filter's work, at the cost of the runtime's nearest-pixel
        /// step on the way, which the average then smooths. The configurations FrameSize picks need no such step: ARKit's
        /// 1920 x 1440 is 1.5 times a 1280 x 960 JPEG.
        public static FrameDimensions ConversionSize(int width, int height, FrameDimensions scaled)
        {
            if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "the size must be positive");
            if (scaled.Width <= 0 || scaled.Height <= 0 || scaled.Width > width || scaled.Height > height)
            {
                throw new ArgumentOutOfRangeException(nameof(scaled), "a frame is only scaled down");
            }
            return new FrameDimensions(Math.Min(width, MaxFilterRatio * scaled.Width), Math.Min(height, MaxFilterRatio * scaled.Height));
        }

        // The smallest valid size whose long edge reaches the target, of the aspect when one is given; -1 when none does.
        private static int Smallest(IList<FrameDimensions> sizes, int targetLongEdge, double? aspect)
        {
            int best = -1;
            for (int i = 0; i < sizes.Count; i++)
            {
                FrameDimensions size = sizes[i];
                if (!Valid(size) || size.LongEdge < targetLongEdge) continue;
                if (aspect.HasValue && !OfAspect(size, aspect.Value)) continue;
                if (best < 0 || Area(size) < Area(sizes[best])) best = i;
            }
            return best;
        }

        // The largest valid size, of the aspect when one is given; -1 when there is none.
        private static int Largest(IList<FrameDimensions> sizes, double? aspect)
        {
            int best = -1;
            for (int i = 0; i < sizes.Count; i++)
            {
                FrameDimensions size = sizes[i];
                if (!Valid(size)) continue;
                if (aspect.HasValue && !OfAspect(size, aspect.Value)) continue;
                if (best < 0 || Area(size) > Area(sizes[best])) best = i;
            }
            return best;
        }

        private static bool OfAspect(FrameDimensions size, double aspect)
        {
            return Math.Abs(size.Aspect - aspect) <= AspectTolerance * aspect;
        }

        private static bool Valid(FrameDimensions size)
        {
            return size.Width > 0 && size.Height > 0;
        }

        private static long Area(FrameDimensions size)
        {
            return (long)size.Width * size.Height;
        }

        // JavaScript's Math.round: halves go up, also for negative numbers (not needed here, sizes are positive).
        private static int RoundHalfUp(double value)
        {
            return (int)Math.Floor(value + 0.5);
        }
    }
}

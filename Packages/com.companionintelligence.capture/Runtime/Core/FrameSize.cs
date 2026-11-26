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

        public override string ToString()
        {
            return Width + "x" + Height;
        }
    }

    /// Frame sizes: the web client's downscale rule, and the choice of a camera configuration.
    public static class FrameSize
    {
        /// The web client's long edge for a keyframe JPEG (Companion-Scan src/capture/frame-image.ts).
        public const int MaxLongEdgePx = 1280;
        /// The web client's JPEG quality, 0.8, on Unity's 1 to 100 scale.
        public const int JpegQuality = 80;

        /// The size a frame is encoded at: scaled down, never up, so its long edge is at most `maxLongEdgePx`, rounded
        /// like the web client's fitLongEdge (Math.round).
        public static FrameDimensions FitLongEdge(int width, int height, int maxLongEdgePx = MaxLongEdgePx)
        {
            if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "the size must be positive");
            if (maxLongEdgePx <= 0) throw new ArgumentOutOfRangeException(nameof(maxLongEdgePx));
            double scale = Math.Min(1.0, (double)maxLongEdgePx / Math.Max(width, height));
            return new FrameDimensions(Math.Max(1, RoundHalfUp(width * scale)), Math.Max(1, RoundHalfUp(height * scale)));
        }

        /// The camera configuration to ask for: the smallest whose long edge reaches `targetLongEdge`, so the JPEG is made
        /// from at least that many pixels without converting more than needed; the largest when none reaches it. Ties
        /// keep the earlier entry. -1 when the list is empty.
        public static int PickConfiguration(IList<FrameDimensions> sizes, int targetLongEdge = MaxLongEdgePx)
        {
            if (sizes == null || sizes.Count == 0) return -1;
            int best = -1;
            for (int i = 0; i < sizes.Count; i++)
            {
                FrameDimensions size = sizes[i];
                if (size.Width <= 0 || size.Height <= 0 || size.LongEdge < targetLongEdge) continue;
                if (best < 0 || Area(size) < Area(sizes[best])) best = i;
            }
            if (best >= 0) return best;
            for (int i = 0; i < sizes.Count; i++)
            {
                FrameDimensions size = sizes[i];
                if (size.Width <= 0 || size.Height <= 0) continue;
                if (best < 0 || Area(size) > Area(sizes[best])) best = i;
            }
            return best;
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

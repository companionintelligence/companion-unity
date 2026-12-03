using System;

namespace Companion.Capture
{
    /// Scales a camera frame down and turns it upright for the JPEG encoder, in one pass over RGBA32 pixels (4 bytes a
    /// pixel, rows from the top, as AR Foundation's CPU image converts them).
    ///
    /// The scale is an area average (a box filter): each output pixel is the mean of the source area it covers, the pixels
    /// at its edges weighted by how much of them it covers. AR Foundation's own downscale (XRCpuImage.Convert with smaller
    /// outputDimensions) takes the nearest pixel, which turns fine detail into jagged edges and moiré and moves edges by up
    /// to half a pixel. An average keeps what a camera with fewer pixels would see, and keeps every point where the
    /// pinhole's uniform rescale (PinholeIntrinsics.ScaledTo) puts it.
    ///
    /// The turn is FrameOrientation.TopDownToTextureRows': clockwise by a multiple of 90°, rows out bottom-up, ready for
    /// ImageConversion.EncodeArrayToJPG. Alpha is written opaque: a JPEG has none.
    ///
    /// Its output buffer and its weight tables are kept and used again while the sizes stay the same, so a scan's
    /// keyframes allocate nothing here after the first (Allocations counts what it made). One frame at a time: FrameEncoder
    /// runs one job at a time.
    public sealed class FrameResampler
    {
        private readonly ReusableBuffer _output = new ReusableBuffer();
        private BoxAxis _x;
        private BoxAxis _y;
        private int _tables;

        /// The buffers and weight tables made so far. Frames of the sizes the last one had make none.
        public int Allocations => _output.Allocations + _tables;

        /// The pixels `topDown` (`width` x `height`, RGBA32, rows from the top) averaged down to `scaledWidth` x
        /// `scaledHeight`, turned clockwise by `rotationDegrees` (a multiple of 90), and returned as bottom-up rows of the
        /// upright frame, which is `uprightWidth` x `uprightHeight`. The array returned is this resampler's own: it is
        /// written again by the next call.
        public byte[] Resample(byte[] topDown, int width, int height, int scaledWidth, int scaledHeight, int rotationDegrees,
                               out int uprightWidth, out int uprightHeight)
        {
            if (topDown == null) throw new ArgumentNullException(nameof(topDown));
            if (width <= 0 || height <= 0 || topDown.Length < (long)width * height * 4)
            {
                throw new ArgumentException("the pixels must hold width x height RGBA32 values", nameof(topDown));
            }
            if (scaledWidth <= 0 || scaledHeight <= 0 || scaledWidth > width || scaledHeight > height)
            {
                throw new ArgumentOutOfRangeException(nameof(scaledWidth), "a frame is only scaled down");
            }
            int angle = ((rotationDegrees % 360) + 360) % 360;
            if (angle % 90 != 0) throw new ArgumentOutOfRangeException(nameof(rotationDegrees), "must be a multiple of 90");

            int w = scaledWidth;
            int h = scaledHeight;
            bool quarterTurn = angle == 90 || angle == 270;
            uprightWidth = quarterTurn ? h : w;
            uprightHeight = quarterTurn ? w : h;
            byte[] rows = _output.Get(w * h * 4);

            // Where the scaled pixel (x, y) lands among the upright frame's bottom-up rows: origin + x * stepX + y * stepY.
            // These are FrameOrientation.Upright's turns, read backwards, followed by its top-to-bottom mirror.
            int origin;
            int stepX;
            int stepY;
            switch (angle)
            {
                case 90:
                    origin = (w - 1) * h + (h - 1);
                    stepX = -h;
                    stepY = -1;
                    break;
                case 180:
                    origin = w - 1;
                    stepX = -1;
                    stepY = w;
                    break;
                case 270:
                    origin = 0;
                    stepX = h;
                    stepY = 1;
                    break;
                default:
                    origin = (h - 1) * w;
                    stepX = 1;
                    stepY = -w;
                    break;
            }

            if (w == width && h == height)
            {
                Turn(topDown, w, h, rows, origin, stepX, stepY);
                return rows;
            }

            if (_x == null || _x.Source != width || _x.Target != w)
            {
                _x = new BoxAxis(width, w);
                _tables++;
            }
            if (_y == null || _y.Source != height || _y.Target != h)
            {
                _y = new BoxAxis(height, h);
                _tables++;
            }
            for (int y = 0; y < h; y++)
            {
                int y0 = _y.Start[y];
                int yn = _y.Count[y];
                int yWeights = y * _y.Stride;
                int line = origin + y * stepY;
                for (int x = 0; x < w; x++)
                {
                    int x0 = _x.Start[x];
                    int xn = _x.Count[x];
                    int xWeights = x * _x.Stride;
                    float r = 0f;
                    float g = 0f;
                    float b = 0f;
                    for (int j = 0; j < yn; j++)
                    {
                        float wy = _y.Weights[yWeights + j];
                        int s = ((y0 + j) * width + x0) * 4;
                        for (int i = 0; i < xn; i++, s += 4)
                        {
                            float weight = wy * _x.Weights[xWeights + i];
                            r += topDown[s] * weight;
                            g += topDown[s + 1] * weight;
                            b += topDown[s + 2] * weight;
                        }
                    }
                    int d = (line + x * stepX) * 4;
                    rows[d] = ToByte(r);
                    rows[d + 1] = ToByte(g);
                    rows[d + 2] = ToByte(b);
                    rows[d + 3] = 255;
                }
            }
            return rows;
        }

        // The same size: only turned.
        private static void Turn(byte[] topDown, int w, int h, byte[] rows, int origin, int stepX, int stepY)
        {
            int s = 0;
            for (int y = 0; y < h; y++)
            {
                int line = origin + y * stepY;
                for (int x = 0; x < w; x++, s += 4)
                {
                    int d = (line + x * stepX) * 4;
                    rows[d] = topDown[s];
                    rows[d + 1] = topDown[s + 1];
                    rows[d + 2] = topDown[s + 2];
                    rows[d + 3] = 255;
                }
            }
        }

        private static byte ToByte(float value)
        {
            if (value <= 0f) return 0;
            if (value >= 254.5f) return 255;
            return (byte)(value + 0.5f);
        }

        /// One axis of the box filter: for each output pixel, the first source pixel it covers, how many it covers, and how
        /// much of the output each one makes (the share of the output's span it covers; they add up to 1).
        private sealed class BoxAxis
        {
            public readonly int Source;
            public readonly int Target;
            public readonly int Stride;
            public readonly int[] Start;
            public readonly int[] Count;
            public readonly float[] Weights;

            public BoxAxis(int source, int target)
            {
                Source = source;
                Target = target;
                double span = (double)source / target;
                // A span covers at most ceil(span) + 1 source pixels, when it starts and ends part-way into one.
                Stride = (int)Math.Ceiling(span) + 1;
                Start = new int[target];
                Count = new int[target];
                Weights = new float[target * Stride];
                for (int o = 0; o < target; o++)
                {
                    double from = (double)o * source / target;
                    double to = (double)(o + 1) * source / target;
                    int first = (int)Math.Floor(from);
                    int end = Math.Min(source, (int)Math.Ceiling(to));
                    int n = 0;
                    double total = 0;
                    for (int s = first; s < end && n < Stride; s++)
                    {
                        double covered = Math.Min(to, s + 1) - Math.Max(from, s);
                        if (covered <= 1e-9) continue;
                        if (n == 0) Start[o] = s;
                        Weights[o * Stride + n] = (float)covered;
                        total += covered;
                        n++;
                    }
                    Count[o] = n;
                    for (int k = 0; k < n; k++) Weights[o * Stride + k] = (float)(Weights[o * Stride + k] / total);
                }
            }
        }
    }

    /// One byte array, kept and handed out again while the length asked for stays the same, so a frame of the size the
    /// last one had allocates nothing. Not thread-safe: its owner hands it to one job at a time.
    public sealed class ReusableBuffer
    {
        private byte[] _array;

        /// The arrays made so far.
        public int Allocations { get; private set; }

        /// The array of `length` bytes: the one handed out last when it has that length, else a new one. Its content is
        /// whatever was last written to it.
        public byte[] Get(int length)
        {
            if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));
            if (_array == null || _array.Length != length)
            {
                _array = new byte[length];
                Allocations++;
            }
            return _array;
        }
    }
}

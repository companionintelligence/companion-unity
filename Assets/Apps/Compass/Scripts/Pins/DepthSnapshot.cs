using UnityEngine;

namespace Companion.Apps.Compass
{
    /// <summary>
    /// A depth image's samples on a grid (row 0 the top of the view), each turned into metres along the view's axis only
    /// when it is asked for. A device's source refills its buffers with newer images, and counts the fills: a snapshot
    /// made from an earlier fill then has no data, never another view's.
    /// </summary>
    public abstract class DepthSamples
    {
        /// <summary>How many images it has held: a snapshot keeps the count it was made at.</summary>
        public int Fills { get; protected set; }

        /// <summary>How many samples it has turned into metres, all told (tests count them).</summary>
        public long Conversions { get; protected set; }

        /// <summary>The sample at a column and row, metres; 0 for no data.</summary>
        public abstract float MetresAt(int column, int row);
    }

    /// <summary>Samples that are metres already, row by row from the top: tests, and pictures made in code.</summary>
    public sealed class MetresGrid : DepthSamples
    {
        private readonly float[] _metres;
        private readonly int _width;

        public MetresGrid(float[] metres, int width)
        {
            _metres = metres;
            _width = width;
        }

        public override float MetresAt(int column, int row)
        {
            Conversions++;
            int i = row * _width + column;
            return _metres != null && i >= 0 && i < _metres.Length ? _metres[i] : 0f;
        }
    }

    /// <summary>
    /// One environment depth image, with the view it was seen from: where the view was in the world, and its frustum as
    /// the tangents of its edges (OpenXR's field-of-view angles: left and down negative). Row 0 is the top of the view. A
    /// sample of 0, or less than <see cref="MinReliableM"/>, is no data. A device's image is kept as the device gave it and
    /// a sample is turned into metres only where a pin asks (9 at a time), not the whole image 4 times a second (code
    /// review, 2026-12-02).
    /// </summary>
    public sealed class DepthSnapshot
    {
        /// <summary>Meta's Depth API is unreliable within about 0.2 m (Companion.Capture's DepthMath says the same).</summary>
        public const float MinReliableM = 0.2f;

        private readonly DepthSamples _samples;
        private readonly int _fill;

        /// <summary>A snapshot of distances in metres along the view's axis, row by row from the top.</summary>
        public DepthSnapshot(int width, int height, float[] metres, Vector3 position, Quaternion rotation, float tanLeft, float tanRight,
            float tanUp, float tanDown, float timeS)
            : this(width, height, new MetresGrid(metres, width), position, rotation, tanLeft, tanRight, tanUp, tanDown, timeS)
        {
            Metres = metres;
        }

        /// <summary>A snapshot of a device's image: <paramref name="samples"/> as it holds it now (its current fill).</summary>
        public DepthSnapshot(int width, int height, DepthSamples samples, Vector3 position, Quaternion rotation, float tanLeft, float tanRight,
            float tanUp, float tanDown, float timeS)
        {
            Width = width;
            Height = height;
            _samples = samples;
            _fill = samples != null ? samples.Fills : 0;
            Position = position;
            Rotation = rotation;
            TanLeft = tanLeft;
            TanRight = tanRight;
            TanUp = tanUp;
            TanDown = tanDown;
            TimeS = timeS;
        }

        public int Width { get; }
        public int Height { get; }

        /// <summary>The distances it was made from, metres, row by row from the top; null for a device's image.</summary>
        public float[] Metres { get; }

        /// <summary>Its samples, as they are read.</summary>
        public DepthSamples Samples => _samples;

        /// <summary>
        /// Whether its samples are still its own image: false once the source has refilled them with a newer one, and the
        /// snapshot has no data from then on.
        /// </summary>
        public bool Current => _samples != null && _samples.Fills == _fill;

        public Vector3 Position { get; }
        public Quaternion Rotation { get; }
        public float TanLeft { get; }
        public float TanRight { get; }
        public float TanUp { get; }
        public float TanDown { get; }

        /// <summary>When it was seen (Time.realtimeSinceStartup).</summary>
        public float TimeS { get; }

        /// <summary>
        /// The real surface's distance along the view's axis where <paramref name="world"/> is seen (the nearest of the 3 x 3
        /// samples around it, so an edge counts as in front), and the point's own distance along the axis. False when the
        /// point is behind the view or outside it, no sample there has data, or the snapshot is no longer
        /// <see cref="Current"/>.
        /// </summary>
        public bool TrySample(Vector3 world, out float surfaceM, out float pointM)
        {
            surfaceM = 0f;
            Vector3 local = Quaternion.Inverse(Rotation) * (world - Position);
            pointM = local.z;
            if (local.z <= 0.01f || !Current) return false;
            float x = local.x / local.z, y = local.y / local.z;
            if (x < TanLeft || x > TanRight || y < TanDown || y > TanUp) return false;
            float u = (x - TanLeft) / (TanRight - TanLeft);
            float v = (TanUp - y) / (TanUp - TanDown);
            int cx = Mathf.Clamp((int)(u * Width), 0, Width - 1);
            int cy = Mathf.Clamp((int)(v * Height), 0, Height - 1);
            float nearest = float.MaxValue;
            for (int dy = -1; dy <= 1; dy++)
            {
                int row = cy + dy;
                if (row < 0 || row >= Height) continue;
                for (int dx = -1; dx <= 1; dx++)
                {
                    int col = cx + dx;
                    if (col < 0 || col >= Width) continue;
                    float d = _samples.MetresAt(col, row);
                    if (d >= MinReliableM && d < nearest) nearest = d;
                }
            }
            if (nearest == float.MaxValue) return false;
            surfaceM = nearest;
            return true;
        }

        /// <summary>
        /// Whether a real surface stands in front of <paramref name="world"/> by more than <paramref name="marginM"/>. A
        /// point the depth does not cover is not hidden.
        /// </summary>
        public bool Hides(Vector3 world, float marginM)
        {
            if (!TrySample(world, out float surface, out float point)) return false;
            return surface < point - marginM;
        }
    }

    /// <summary>Where Compass gets environment depth from: the newest snapshot, or null while there is none.</summary>
    public interface IDepthSource
    {
        DepthSnapshot Latest { get; }

        /// <summary>A line for the status page: which depth, and why none.</summary>
        string Describe();
    }

    /// <summary>The depth the labels read: the device's, or a test's in its place.</summary>
    public sealed class DepthSwitch : IDepthSource
    {
        public IDepthSource Source { get; set; }
        public DepthSnapshot Latest => Source != null ? Source.Latest : null;
        public string Describe() => Source != null ? Source.Describe() : "no environment depth here";
    }

    /// <summary>A source with a fixed snapshot: tests, and devices without depth (null).</summary>
    public sealed class FixedDepthSource : IDepthSource
    {
        public FixedDepthSource(DepthSnapshot snapshot = null, string why = "no environment depth on this device")
        {
            Latest = snapshot;
            Why = why;
        }

        public DepthSnapshot Latest { get; set; }
        public string Why { get; set; }
        public string Describe() => Latest != null ? "environment depth" : Why;
    }
}

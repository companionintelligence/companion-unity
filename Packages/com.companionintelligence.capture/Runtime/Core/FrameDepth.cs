using System;

namespace Companion.Capture
{
    /// How the samples of a depth image's plane are stored: AR Foundation's XRCpuImage.Format.DepthUint16 (millimetres)
    /// or DepthFloat32 (metres).
    public enum DepthSampleFormat
    {
        Uint16Millimetres,
        Float32Metres,
    }

    /// The depth map a phone's or tablet's keyframe carries: the environment depth image of the moment the picture was
    /// taken (ARCore's, or ARKit's scene depth on an iPhone or iPad with LiDAR), turned upright with the picture, row 0 at
    /// the top. Millimetres along the camera's forward axis; 0 where nothing was measured (nearer than MinMillimetres,
    /// farther than the sensor sees, or a hole).
    ///
    /// It is kept with the picture. The detector's boxes come back about 18 seconds after the picture, when the person
    /// has moved on and the runtime holds only the depth of the present, so each picture keeps its own map and a box found
    /// in it is placed from that (DepthPlacement), at what the camera saw, not where a ray meets a plane behind or under
    /// it. ARCore's stays on the phone. ARKit's also goes up with its keyframe as the keyframe's depth map
    /// (CaptureProfile.SendsArDepth, RegisteredRecord).
    ///
    /// The map covers the picture's whole field of view at a much lower resolution (ARCore's is about 160 x 90, ARKit's
    /// 256 x 192), so a point at fractions (u, v) of the picture is at the same fractions of the map.
    public sealed class FrameDepth
    {
        /// What measured it on an Android phone or tablet, as a name for the log and the notes.
        public const string ArCoreSource = "arcore-environment-depth";

        /// What measured it on an iPhone or iPad: ARKit's scene depth, from the LiDAR scanner. The `depth` record's source.
        public const string ArKitSource = "arkit-scene-depth";

        /// How far apart in time a depth map and the picture it goes up with may be, seconds. ARKit's scene depth comes
        /// with the camera image in one frame, under one timestamp. A map from another frame was measured at another pose
        /// than the keyframe's, which its record would claim.
        public const double SameFrameSeconds = 0.002;

        /// Nearer than this is no data (DepthMath.MinReliableMetres, in millimetres).
        public const int MinMillimetres = 200;

        private readonly ushort[] _millimetres;
        private int _valid = -1;

        public FrameDepth(int width, int height, ushort[] millimetres, string source, double? imageTimestamp = null)
        {
            if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "the size must be positive");
            if (millimetres == null) throw new ArgumentNullException(nameof(millimetres));
            if (millimetres.Length != width * height) throw new ArgumentException("the samples must fill the size exactly", nameof(millimetres));
            Width = width;
            Height = height;
            _millimetres = millimetres;
            Source = source ?? "";
            ImageTimestamp = imageTimestamp;
        }

        public int Width { get; }
        public int Height { get; }

        /// What measured it (ArCoreSource).
        public string Source { get; }

        /// The depth image's own timestamp, seconds on the runtime's clock, when it gave one.
        public double? ImageTimestamp { get; }

        /// The sample at column x, row y, in millimetres: 0 for no data, and for a place outside the map.
        public ushort At(int x, int y)
        {
            return x < 0 || y < 0 || x >= Width || y >= Height ? (ushort)0 : _millimetres[y * Width + x];
        }

        /// How many samples hold a measurement.
        public int ValidCount
        {
            get
            {
                if (_valid < 0)
                {
                    int count = 0;
                    for (int i = 0; i < _millimetres.Length; i++)
                    {
                        if (_millimetres[i] != 0) count++;
                    }
                    _valid = count;
                }
                return _valid;
            }
        }

        /// The share of the samples that hold a measurement, 0 to 1. ARCore's first maps after its depth starts hold none.
        public double MeasuredShare => (double)ValidCount / _millimetres.Length;

        /// How much of a map must be measured for depth to count as there: a quarter, as much as a box's window needs
        /// (DepthPlacement.MinMeasuredShare, in the perception package). The step at the start of a scan waits for it.
        public const double ReadyShare = 0.25;

        /// The map after the picture it lies over is turned clockwise by <paramref name="rotationDegrees"/> (a multiple of
        /// 90), the turn FrameOrientation.Upright makes of the picture's pixels. Rows run top-down before and after.
        public FrameDepth Turned(int rotationDegrees)
        {
            if (((rotationDegrees % 360) + 360) % 360 == 0) return this;
            ushort[] turned = FrameOrientation.Upright(_millimetres, Width, Height, rotationDegrees, false, out int width, out int height);
            return new FrameDepth(width, height, turned, Source, ImageTimestamp);
        }

        /// The map as a keyframe upload's `depth` file: a 16-bit greyscale PNG of the millimetres, row 0 at the top (Png16).
        public byte[] ToPng()
        {
            return Png16.Encode(Width, Height, _millimetres);
        }

        /// The `depth` record of this map going up with its keyframe, for a map registered to the picture (ARKit's scene
        /// depth: the camera's own view, at the moment of the picture). Its view is the keyframe camera's: the keyframe's
        /// camera pose <paramref name="cameraPose"/> (the server's convention, as the keyframe record has it), and the
        /// picture's pinhole <paramref name="picture"/> scaled to the map. Null, with <paramref name="why"/>, when it cannot
        /// go: no pinhole for the picture, a map of another shape or from another frame than the picture's
        /// (<paramref name="pictureTimestamp"/>, seconds on the runtime's clock), or a map that measured nothing.
        public KeyframeDepthRecord RegisteredRecord(PoseF cameraPose, PinholeIntrinsics? picture, double? pictureTimestamp, out string why)
        {
            why = null;
            if (!picture.HasValue || !picture.Value.IsValid)
            {
                why = "the picture has no intrinsics for its depth map";
                return null;
            }
            if (!SameView(Width, Height, picture.Value.Width, picture.Value.Height))
            {
                why = "the depth map (" + Width + "x" + Height + ") is not the picture's shape (" + picture.Value.Width + "x" + picture.Value.Height + ")";
                return null;
            }
            if (ImageTimestamp.HasValue && pictureTimestamp.HasValue && Math.Abs(ImageTimestamp.Value - pictureTimestamp.Value) > SameFrameSeconds)
            {
                why = "the depth map is from another frame than the picture (" +
                      (ImageTimestamp.Value - pictureTimestamp.Value).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) + " s apart)";
                return null;
            }
            if (ValidCount == 0)
            {
                why = "the depth map measured nothing";
                return null;
            }
            return new KeyframeDepthRecord
            {
                Intrinsics = picture.Value.ScaledTo(Width, Height),
                Pose = cameraPose,
                Source = string.IsNullOrEmpty(Source) ? ArKitSource : Source,
                TimestampNs = ImageTimestamp.HasValue && ImageTimestamp.Value >= 0 ? (long)Math.Round(ImageTimestamp.Value * 1e9) : (long?)null,
            };
        }

        /// Whether a depth image of this size can lie over a camera image of that size: the same shape, within
        /// <paramref name="tolerance"/> (a fraction), so that both cover one field of view. Both are in the sensor's
        /// orientation, before either is turned.
        public static bool SameView(int depthWidth, int depthHeight, int imageWidth, int imageHeight, double tolerance = 0.03)
        {
            if (depthWidth <= 0 || depthHeight <= 0 || imageWidth <= 0 || imageHeight <= 0) return false;
            double depth = (double)depthWidth / depthHeight;
            double image = (double)imageWidth / imageHeight;
            return Math.Abs(depth - image) <= tolerance * image;
        }

        /// A depth in millimetres as a map sample: 0, no data, for anything nearer than MinMillimetres or too far for 16 bits.
        public static ushort FromMillimetres(int millimetres)
        {
            return millimetres < MinMillimetres || millimetres > ushort.MaxValue ? (ushort)0 : (ushort)millimetres;
        }

        /// The samples of a depth image's plane as a map, row 0 first. <paramref name="plane"/> is the plane's bytes, rows
        /// <paramref name="rowStride"/> bytes apart and samples <paramref name="pixelStride"/> bytes apart, as AR
        /// Foundation's XRCpuImage.Plane gives them. Null when the plane is too small for that, or its samples are
        /// narrower than the format.
        public static ushort[] ReadPlane(byte[] plane, int width, int height, int rowStride, int pixelStride, DepthSampleFormat format)
        {
            int bytes = format == DepthSampleFormat.Float32Metres ? 4 : 2;
            if (plane == null || width <= 0 || height <= 0 || pixelStride < bytes || rowStride < (width - 1) * pixelStride + bytes) return null;
            if ((long)(height - 1) * rowStride + (long)(width - 1) * pixelStride + bytes > plane.Length) return null;

            var map = new ushort[width * height];
            for (int y = 0; y < height; y++)
            {
                int row = y * rowStride;
                for (int x = 0; x < width; x++)
                {
                    int at = row + x * pixelStride;
                    map[y * width + x] = format == DepthSampleFormat.Float32Metres
                        ? DepthMath.ToMillimetres(BitConverter.ToSingle(plane, at))
                        : FromMillimetres(plane[at] | (plane[at + 1] << 8));
                }
            }
            return map;
        }
    }
}

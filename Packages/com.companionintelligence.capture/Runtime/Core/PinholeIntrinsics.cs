using System;

namespace Companion.Capture
{
    /// A pinhole camera in one image's pixel grid: focal lengths and principal point in pixels, and the image size.
    ///
    /// Coordinates are continuous, with (0, 0) at the top-left corner of the image and +y down, the convention of the
    /// Quest app's PinholeIntrinsics (Companion-Scan meta/): a uniform rescale multiplies every value, and a quarter turn
    /// of the image moves the principal point by the image's size, not its size minus one. The half-pixel difference
    /// from OpenCV's pixel-centre convention is far below what an uncalibrated camera can resolve.
    public struct PinholeIntrinsics
    {
        public double Fx;
        public double Fy;
        public double Cx;
        public double Cy;
        public int Width;
        public int Height;

        public PinholeIntrinsics(double fx, double fy, double cx, double cy, int width, int height)
        {
            Fx = fx;
            Fy = fy;
            Cx = cx;
            Cy = cy;
            Width = width;
            Height = height;
        }

        /// Positive, finite focal lengths and a positive image size.
        public bool IsValid
        {
            get
            {
                return Fx > 0 && Fy > 0 && !double.IsInfinity(Fx) && !double.IsInfinity(Fy) &&
                       !double.IsNaN(Cx) && !double.IsNaN(Cy) && !double.IsInfinity(Cx) && !double.IsInfinity(Cy) &&
                       Width > 0 && Height > 0;
            }
        }

        /// Upright RGB and depth captures require the optical centre inside the image.
        public bool IsInFrame => IsValid && Cx > 0 && Cx < Width && Cy > 0 && Cy < Height;

        /// The vertical field of view in degrees, the `fovYDeg` the web client sends.
        public double FovYDegrees => 2 * Math.Atan(Height / (2 * Fy)) * 180 / Math.PI;

        /// The horizontal field of view in degrees.
        public double FovXDegrees => 2 * Math.Atan(Width / (2 * Fx)) * 180 / Math.PI;

        public double Aspect => (double)Width / Height;

        /// A centred camera with square pixels and the given vertical field of view: what a device that reports no
        /// intrinsics is assumed to be. Mark anything made from it as an estimate.
        public static PinholeIntrinsics FromFovY(double fovYDegrees, int width, int height)
        {
            if (!(fovYDegrees > 0 && fovYDegrees < 180)) throw new ArgumentOutOfRangeException(nameof(fovYDegrees));
            if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "the size must be positive");
            double f = height / (2 * Math.Tan(fovYDegrees * Math.PI / 360));
            return new PinholeIntrinsics(f, f, width / 2.0, height / 2.0, width, height);
        }

        /// The same camera in a rescaled image (a downscaled JPEG). Each axis scales by its own factor.
        public PinholeIntrinsics ScaledTo(int newWidth, int newHeight)
        {
            if (newWidth <= 0 || newHeight <= 0) throw new ArgumentOutOfRangeException(nameof(newWidth), "the size must be positive");
            double sx = (double)newWidth / Width;
            double sy = (double)newHeight / Height;
            return new PinholeIntrinsics(Fx * sx, Fy * sy, Cx * sx, Cy * sy, newWidth, newHeight);
        }

        /// The same camera after its image is turned clockwise by `rotationDegrees` (a multiple of 90), the turn
        /// FrameOrientation.Upright applies to the pixels. A quarter turn swaps the axes: the image is Height wide.
        public PinholeIntrinsics Rotated(int rotationDegrees)
        {
            int angle = ((rotationDegrees % 360) + 360) % 360;
            switch (angle)
            {
                case 0:
                    return this;
                case 90:
                    // A pixel at (x, y) lands at (Height - y, x).
                    return new PinholeIntrinsics(Fy, Fx, Height - Cy, Cx, Height, Width);
                case 180:
                    return new PinholeIntrinsics(Fx, Fy, Width - Cx, Height - Cy, Width, Height);
                case 270:
                    // A pixel at (x, y) lands at (y, Width - x).
                    return new PinholeIntrinsics(Fy, Fx, Cy, Width - Cx, Height, Width);
                default:
                    throw new ArgumentOutOfRangeException(nameof(rotationDegrees), "must be a multiple of 90");
            }
        }

        public override string ToString()
        {
            return "fx " + Fx + " fy " + Fy + " cx " + Cx + " cy " + Cy + " " + Width + "x" + Height;
        }
    }
}

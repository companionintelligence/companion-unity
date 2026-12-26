using System;

namespace Companion.Capture
{
    /// The camera intrinsics a keyframe's meta record carries, in the shape the Scan server reads
    /// (Companion-Scan server/main.ts, normaliseIntrinsics): the web client's six fields, plus the pinhole's fx, fy, cx and
    /// cy when they are known. The server takes the pinhole when it is there and the field of view otherwise.
    public struct FrameIntrinsics
    {
        /// Vertical field of view of the JPEG, in degrees.
        public float FovYDeg;
        /// Width over height of the JPEG.
        public float Aspect;
        /// The JPEG's size, which every other value describes.
        public int Width;
        public int Height;
        /// The size of the frame the JPEG was made from (before downscaling, after turning upright).
        public int SourceWidth;
        public int SourceHeight;
        /// True when Fx, Fy, Cx and Cy hold a pinhole in the JPEG's pixel grid.
        public bool HasPinhole;
        public double Fx;
        public double Fy;
        public double Cx;
        public double Cy;
        /// Where the values came from; written into the record so a reconstruction can tell an estimate from a calibration.
        public IntrinsicsSource Source;

        /// A coherent description of the upright JPEG. A field of view alone remains an estimate.
        public bool IsValid =>
            Width > 0 && Height > 0 && SourceWidth >= Width && SourceHeight >= Height &&
            FovYDeg > 0 && FovYDeg < 180 && Math.Abs(Aspect - (double)Width / Height) <= 0.001 &&
            (!HasPinhole || new PinholeIntrinsics(Fx, Fy, Cx, Cy, Width, Height).IsInFrame);

        /// Detection and reconstruction must use the same lens and the same upright pixel grid.
        public bool Matches(PinholeIntrinsics? rays)
        {
            if (!IsValid) return false;
            if (!rays.HasValue) return !HasPinhole;
            PinholeIntrinsics lens = rays.Value;
            if (!lens.IsInFrame || lens.Width != Width || lens.Height != Height) return false;
            return HasPinhole
                ? lens.Fx == Fx && lens.Fy == Fy && lens.Cx == Cx && lens.Cy == Cy
                : Math.Abs(lens.FovYDegrees - FovYDeg) <= 0.001;
        }

        /// The record for a JPEG of `pinhole.Width` × `pinhole.Height`, made from a frame of the source size.
        public static FrameIntrinsics FromPinhole(PinholeIntrinsics pinhole, int sourceWidth, int sourceHeight, IntrinsicsSource source)
        {
            if (!pinhole.IsValid) throw new ArgumentException("the pinhole is not valid: " + pinhole, nameof(pinhole));
            return new FrameIntrinsics
            {
                FovYDeg = (float)pinhole.FovYDegrees,
                Aspect = (float)pinhole.Aspect,
                Width = pinhole.Width,
                Height = pinhole.Height,
                SourceWidth = sourceWidth,
                SourceHeight = sourceHeight,
                HasPinhole = true,
                Fx = pinhole.Fx,
                Fy = pinhole.Fy,
                Cx = pinhole.Cx,
                Cy = pinhole.Cy,
                Source = source,
            };
        }

        /// The web client's record: a field of view and a size, no pinhole (the Aura scaffold's only form).
        public static FrameIntrinsics FromFieldOfView(float fovYDeg, int width, int height, int sourceWidth, int sourceHeight)
        {
            return new FrameIntrinsics
            {
                FovYDeg = fovYDeg,
                Aspect = height > 0 ? (float)width / height : 0f,
                Width = width,
                Height = height,
                SourceWidth = sourceWidth,
                SourceHeight = sourceHeight,
                Source = IntrinsicsSource.AssumedFieldOfView,
            };
        }
    }
}

using System;

namespace Companion.Capture
{
    /// The sizes one camera image (AR Foundation's CPU image, in the sensor's orientation) goes through on its way to a
    /// keyframe JPEG, and the intrinsics that follow its pixels. ArCpuImageFrameSource has the runtime convert the image to
    /// RGBA32 at Converted, FrameResampler averages that down to Scaled and turns it upright, and the JPEG is Upright.
    /// Pure, so the tests check that the record's intrinsics describe the JPEG's pixels.
    public struct CpuImageFrame
    {
        /// The camera image, in the sensor's orientation.
        public FrameDimensions Image;
        /// What the runtime converts it to: the whole image, unless that is more than FrameSize.MaxFilterRatio times the
        /// JPEG's size (FrameSize.ConversionSize).
        public FrameDimensions Converted;
        /// The JPEG's size before it is turned: the web client's long edge (FrameSize.FitLongEdge).
        public FrameDimensions Scaled;
        /// The clockwise turn that makes it upright, a multiple of 90.
        public int RotationDegrees;

        /// The plan for a camera image of `imageWidth` x `imageHeight` turned by `rotationDegrees`.
        public static CpuImageFrame For(int imageWidth, int imageHeight, int rotationDegrees, int maxLongEdgePx = FrameSize.MaxLongEdgePx)
        {
            int angle = ((rotationDegrees % 360) + 360) % 360;
            if (angle % 90 != 0) throw new ArgumentOutOfRangeException(nameof(rotationDegrees), "must be a multiple of 90");
            FrameDimensions scaled = FrameSize.FitLongEdge(imageWidth, imageHeight, maxLongEdgePx);
            return new CpuImageFrame
            {
                Image = new FrameDimensions(imageWidth, imageHeight),
                Converted = FrameSize.ConversionSize(imageWidth, imageHeight, scaled),
                Scaled = scaled,
                RotationDegrees = angle,
            };
        }

        private bool QuarterTurn => RotationDegrees == 90 || RotationDegrees == 270;

        /// The JPEG's size.
        public FrameDimensions Upright => QuarterTurn ? new FrameDimensions(Scaled.Height, Scaled.Width) : Scaled;

        /// The camera image's size turned upright: the record's sourceWidth and sourceHeight.
        public FrameDimensions UprightImage => QuarterTurn ? new FrameDimensions(Image.Height, Image.Width) : Image;

        /// The runtime's pinhole in the JPEG's grid. The runtime gives it for an image of its own size (the CPU image's on
        /// ARCore and ARKit): it is rescaled to Scaled, each axis by its own factor, then turned with the pixels. Null when
        /// there is none or it is not valid.
        public PinholeIntrinsics? JpegPinhole(PinholeIntrinsics? runtime)
        {
            if (!runtime.HasValue || !runtime.Value.IsValid) return null;
            return runtime.Value.ScaledTo(Scaled.Width, Scaled.Height).Rotated(RotationDegrees);
        }

        /// The keyframe record's intrinsics: the JPEG's pinhole (JpegPinhole) when there is one, else a centred camera
        /// with `assumedFovYDeg`. The source size is the camera image's, turned upright.
        public FrameIntrinsics Record(PinholeIntrinsics? jpegPinhole, float assumedFovYDeg)
        {
            FrameDimensions upright = Upright;
            FrameDimensions source = UprightImage;
            return jpegPinhole.HasValue
                ? FrameIntrinsics.FromPinhole(jpegPinhole.Value, source.Width, source.Height, IntrinsicsSource.Runtime)
                : FrameIntrinsics.FromFieldOfView(assumedFovYDeg, upright.Width, upright.Height, source.Width, source.Height);
        }
    }
}

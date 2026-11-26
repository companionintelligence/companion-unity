using System;

namespace Companion.Capture
{
    /// A Camera2 pixel rectangle (android.graphics.Rect without the Android dependency): left and top inclusive, right
    /// and bottom exclusive.
    public struct PixelRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public PixelRect(int left, int top, int right, int bottom)
        {
            Left = left;
            Top = top;
            Right = right;
            Bottom = bottom;
        }

        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    /// Where a stream's intrinsics came from, for the log and the keyframe record.
    public enum IntrinsicsSource
    {
        /// None could be found or made.
        None,
        /// The XR runtime's own (AR Foundation's XRCameraIntrinsics: ARCore, ARKit, Meta OpenXR).
        Runtime,
        /// Camera2's LENS_INTRINSIC_CALIBRATION, mapped to the stream.
        Calibration,
        /// Estimated from Camera2's focal length and physical sensor size: an estimate, not a calibration.
        FocalLengthEstimate,
        /// Assumed from a configured field of view: the least trustworthy.
        AssumedFieldOfView,
    }

    /// Intrinsics for a Camera2 stream, from the characteristics a camera reports. A port of Companion-Scan's
    /// CoordinateConversions.intrinsicsForStream (meta/) and FocalLengthIntrinsics and CameraFacts.streamIntrinsics
    /// (android-xr/probe), with their numbers.
    public static class Camera2Intrinsics
    {
        /// LENS_INTRINSIC_CALIBRATION (fx, fy, cx, cy, s in pre-correction active array pixels) in a stream's pixel grid.
        /// Without a SCALER_CROP_REGION, a stream is the active array centre-cropped to the stream's aspect ratio and then
        /// scaled to the stream's size (Camera2's output cropping rules; rule A3 of the Quest app).
        public static PinholeIntrinsics ForStream(float[] calibration, PixelRect preCorrectionActiveArray, PixelRect activeArray,
                                                  int streamWidth, int streamHeight)
        {
            if (calibration == null || calibration.Length < 4)
            {
                throw new ArgumentException("LENS_INTRINSIC_CALIBRATION needs at least fx, fy, cx, cy", nameof(calibration));
            }
            if (streamWidth <= 0 || streamHeight <= 0) throw new ArgumentOutOfRangeException(nameof(streamWidth), "the stream size must be positive");
            if (activeArray.Width <= 0 || activeArray.Height <= 0) throw new ArgumentException("the active array must not be empty", nameof(activeArray));

            double cxActive = calibration[2] + (preCorrectionActiveArray.Left - activeArray.Left);
            double cyActive = calibration[3] + (preCorrectionActiveArray.Top - activeArray.Top);

            double aw = activeArray.Width;
            double ah = activeArray.Height;
            double streamAspect = (double)streamWidth / streamHeight;
            double cropW;
            double cropH;
            if (streamAspect > aw / ah)
            {
                cropW = aw;
                cropH = aw / streamAspect;
            }
            else
            {
                cropH = ah;
                cropW = ah * streamAspect;
            }
            double offsetX = (aw - cropW) / 2;
            double offsetY = (ah - cropH) / 2;
            double scale = streamWidth / cropW;
            return new PinholeIntrinsics(calibration[0] * scale, calibration[1] * scale, (cxActive - offsetX) * scale,
                                         (cyActive - offsetY) * scale, streamWidth, streamHeight);
        }

        /// A reported calibration is taken only when it is plausible: positive focal lengths giving a horizontal field of
        /// view between 10° and 170°, and a principal point inside the active array. The Aura's depth camera reports
        /// fx = fy = 2.4 and a principal point of (0, 0), its focal length in millimetres copied over.
        public static bool IsPlausible(float[] calibration, PixelRect activeArray)
        {
            if (calibration == null || calibration.Length < 4) return false;
            float fx = calibration[0];
            float fy = calibration[1];
            float cx = calibration[2];
            float cy = calibration[3];
            if (!(fx > 0f && fy > 0f)) return false;
            double fovX = 2 * Math.Atan(activeArray.Width / (2.0 * fx)) * 180 / Math.PI;
            if (fovX < 10.0 || fovX > 170.0) return false;
            return cx > 0f && cx < activeArray.Width && cy > 0f && cy < activeArray.Height;
        }

        /// The focal length in active-array pixels from the focal length and the sensor's physical size, with the
        /// principal point at the centre, in the stream's grid. Camera2 defines the physical size as the full pixel
        /// array's. On the Aura (camera 0: 2.4 mm, 3.2 × 2.4 mm, a 1920 × 1080 array) the two pitches disagree, as a 16:9
        /// crop of a 4:3 sensor would; the width's pitch is used for both axes (1440 px, 67.4° by 41.1° at 1920 × 1080),
        /// and `squarePixels` says whether the pitches agreed to 1 %. False when an input is missing.
        public static bool TryEstimateFromFocalLength(float focalLengthMm, float physicalWidthMm, float physicalHeightMm,
                                                      int pixelArrayWidth, int pixelArrayHeight, PixelRect activeArray,
                                                      int streamWidth, int streamHeight, out PinholeIntrinsics intrinsics,
                                                      out double focalPxFromWidth, out double focalPxFromHeight,
                                                      out bool squarePixels)
        {
            intrinsics = default;
            focalPxFromWidth = 0;
            focalPxFromHeight = 0;
            squarePixels = false;
            if (!(focalLengthMm > 0f && physicalWidthMm > 0f && physicalHeightMm > 0f)) return false;
            if (pixelArrayWidth <= 0 || pixelArrayHeight <= 0 || activeArray.Width <= 0 || activeArray.Height <= 0) return false;
            if (streamWidth <= 0 || streamHeight <= 0) return false;

            double pitchX = (double)physicalWidthMm / pixelArrayWidth;
            double pitchY = (double)physicalHeightMm / pixelArrayHeight;
            focalPxFromWidth = focalLengthMm / pitchX;
            focalPxFromHeight = focalLengthMm / pitchY;
            squarePixels = Math.Abs(pitchX - pitchY) <= 0.01 * pitchX;
            var calibration = new[]
            {
                (float)focalPxFromWidth, (float)focalPxFromWidth, activeArray.Width / 2f, activeArray.Height / 2f, 0f,
            };
            intrinsics = ForStream(calibration, activeArray, activeArray, streamWidth, streamHeight);
            return true;
        }

        /// The stream's intrinsics, best source first: a plausible LENS_INTRINSIC_CALIBRATION, then the focal-length
        /// estimate. IntrinsicsSource.None when neither is possible.
        public static IntrinsicsSource Choose(float[] calibration, PixelRect? preCorrectionActiveArray, PixelRect? activeArray,
                                              float[] focalLengthsMm, float physicalWidthMm, float physicalHeightMm,
                                              int pixelArrayWidth, int pixelArrayHeight, int streamWidth, int streamHeight,
                                              out PinholeIntrinsics intrinsics)
        {
            intrinsics = default;
            if (!activeArray.HasValue || streamWidth <= 0 || streamHeight <= 0) return IntrinsicsSource.None;
            PixelRect active = activeArray.Value;
            if (IsPlausible(calibration, active))
            {
                intrinsics = ForStream(calibration, preCorrectionActiveArray ?? active, active, streamWidth, streamHeight);
                return IntrinsicsSource.Calibration;
            }
            if (focalLengthsMm == null || focalLengthsMm.Length == 0) return IntrinsicsSource.None;
            if (TryEstimateFromFocalLength(focalLengthsMm[0], physicalWidthMm, physicalHeightMm, pixelArrayWidth,
                                           pixelArrayHeight, active, streamWidth, streamHeight, out intrinsics,
                                           out _, out _, out _))
            {
                return IntrinsicsSource.FocalLengthEstimate;
            }
            return IntrinsicsSource.None;
        }
    }
}

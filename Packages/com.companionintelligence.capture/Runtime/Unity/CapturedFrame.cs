using System;

namespace Companion.Capture
{
    /// One camera frame, upright and encoded, with what the keyframe record needs: its intrinsics, the camera's pose in
    /// Unity's convention (world space of the XR Origin), what that pose is the pose of, and when it was taken.
    public sealed class CapturedFrame
    {
        public CapturedFrame(byte[] jpeg, FrameIntrinsics intrinsics, PinholeIntrinsics? pinhole, PoseF cameraPose,
                             PoseSource poseSource, double timestampMs, long capturedAtMs)
        {
            Jpeg = jpeg ?? throw new ArgumentNullException(nameof(jpeg));
            Intrinsics = intrinsics;
            Pinhole = pinhole;
            CameraPose = cameraPose;
            PoseSource = poseSource;
            TimestampMs = timestampMs;
            CapturedAtMs = capturedAtMs;
        }

        /// The upright JPEG.
        public byte[] Jpeg { get; }
        public int Width => Intrinsics.Width;
        public int Height => Intrinsics.Height;
        /// The record's intrinsics: the pinhole when one is known, else a field of view.
        public FrameIntrinsics Intrinsics { get; }
        /// The pinhole in the JPEG's grid, when known (detection rays need it).
        public PinholeIntrinsics? Pinhole { get; }
        /// The camera's pose, Unity convention. KeyframeRecord takes PoseConvention.ToRightHanded of it.
        public PoseF CameraPose { get; }
        public PoseSource PoseSource { get; }
        /// Milliseconds on the app's monotonic clock (Time.realtimeSinceStartupAsDouble), the record's `timestamp`.
        public double TimestampMs { get; }
        /// Milliseconds since the Unix epoch, the record's `capturedAt`.
        public long CapturedAtMs { get; }

        /// The camera image's own timestamp, seconds on the runtime's clock (XRCpuImage.timestamp); null when the source has none.
        public double? ImageTimestamp { get; set; }

        /// The latest camera frame's timestamp before the image was read, nanoseconds (ARCameraFrameEventArgs.timestampNs).
        public long? FrameTimestampNs { get; set; }

        /// Which camera took it: "left" or "right" on a Quest; null elsewhere.
        public string Camera { get; set; }

        /// The depth map of the moment this was taken, on a phone or tablet whose profile reads one
        /// (CaptureProfile.ArDepthImage); upright, so it lies over the JPEG. Null where there is none: a device without
        /// depth, or a keyframe taken before the runtime had a depth image. Kept on the device, to place what the detector
        /// finds in this picture; an iPhone or iPad with LiDAR also sends it with the keyframe (CaptureProfile.SendsArDepth),
        /// as the keyframe's depth map.
        public FrameDepth Depth { get; set; }

        /// The pinhole to cast detection rays with: the frame's own, or one assumed from its field of view.
        public PinholeIntrinsics RayPinhole()
        {
            if (Pinhole.HasValue && Pinhole.Value.IsValid) return Pinhole.Value;
            float fov = Intrinsics.FovYDeg > 0 && Intrinsics.FovYDeg < 180 ? Intrinsics.FovYDeg : 60f;
            return PinholeIntrinsics.FromFovY(fov, Math.Max(1, Width), Math.Max(1, Height));
        }
    }

    /// Where a keyframe's JPEG comes from: a camera, or generated frames for testing the upload path.
    public interface IFrameSource : IDisposable
    {
        /// Short name for the log and the status panel ("ARCore CPU image", "WebCamTexture camera 0", ...).
        string Name { get; }

        /// True once frames can be asked for.
        bool IsReady { get; }

        /// What the source is doing or why it cannot give frames, for the status panel.
        string Status { get; }

        /// Starts the source. False, with the reason in Status, when it cannot start.
        bool Start();

        /// Begins encoding the newest frame, taken with the camera at `cameraPose` (Unity convention). `done` is called
        /// once on the main thread, from a later Pump, with the frame or with null and a reason. False, without a call,
        /// when there is no new frame to take now.
        bool TryBeginCapture(PoseF cameraPose, PoseSource poseSource, Action<CapturedFrame, string> done);

        /// Delivers finished frames to their callbacks. The owner calls it every frame, on the main thread.
        void Pump();
    }
}

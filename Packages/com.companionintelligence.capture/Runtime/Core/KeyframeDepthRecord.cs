namespace Companion.Capture
{
    /// What a keyframe's depth map is a map of: the `depth` field of its keyframe record, as the Scan server's contract
    /// has it (Companion-Scan docs/pipelines/keyframe-depth.md, `KeyframeDepth` there). The map itself goes beside the
    /// record as the upload's `depth` file: a 16-bit greyscale PNG (Png16), millimetres along the view's axis, 0 for no
    /// data, row 0 at the top.
    ///
    /// The view is the depth sensor's, not the camera's that took the keyframe: on a Quest, the left eye's view of the
    /// environment depth frame, at its own pose and time. The server lines the two up later.
    public sealed class KeyframeDepthRecord
    {
        /// What measured the depth on a Quest: Meta's environment depth, through AR Foundation's occlusion.
        public const string MetaEnvironmentDepth = "meta-environment-depth";

        /// The view's pinhole intrinsics in the depth image's pixels; Width and Height are the image's size.
        public PinholeIntrinsics Intrinsics;

        /// The view's pose in the server's convention (PoseConvention.ToRightHanded), in the same frame as the keyframe's.
        public PoseF Pose;

        /// What measured it.
        public string Source = MetaEnvironmentDepth;

        /// When the depth frame was taken, in nanoseconds on the runtime's clock, when it says.
        public long? TimestampNs;

        /// The view's near and far planes, metres. An infinite far plane is left out.
        public double? NearM;
        public double? FarM;
    }
}

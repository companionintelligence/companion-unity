namespace Companion.Capture
{
    /// What a device's AR runtime says it measures besides the camera, read once when the app starts (ArSensing, from AR
    /// Foundation's subsystem descriptors). On an iPhone or iPad both need the LiDAR scanner. CaptureProfile.ForDeviceId
    /// turns them into what a scan does there, so a device without them scans as before.
    public readonly struct DeviceSensing
    {
        /// Nothing besides the camera: an iPhone without LiDAR, the Editor, or a runtime not asked.
        public static readonly DeviceSensing None = default;

        public DeviceSensing(bool sceneDepth, bool meshing)
        {
            SceneDepth = sceneDepth;
            Meshing = meshing;
        }

        /// The runtime gives an environment depth image with each camera frame (ARKit's scene depth).
        public bool SceneDepth { get; }

        /// The runtime builds a mesh of the room (ARKit's scene reconstruction).
        public bool Meshing { get; }

        public override string ToString()
        {
            if (SceneDepth && Meshing) return "scene depth and room mesh";
            if (SceneDepth) return "scene depth";
            return Meshing ? "room mesh" : "camera only";
        }
    }
}

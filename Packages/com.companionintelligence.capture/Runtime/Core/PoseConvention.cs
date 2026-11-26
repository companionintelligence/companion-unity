namespace Companion.Capture
{
    /// Converts between Unity's pose convention and the one the Scan server stores.
    ///
    /// Unity is left-handed, +Y up, +Z forward, and a camera looks down its +Z. The Scan server's keyframe pose is
    /// camera-to-world in the OpenGL convention that WebXR and three.js use: right-handed, +Y up, and the camera looks
    /// down its own -Z with +X right and +Y up in the image (Companion-Scan meta/, CoordinateConversions.kt, frame G).
    ///
    /// Mirroring the Z axis takes one to the other, on both sides of the transform (world and camera), so a camera's
    /// forward +Z becomes -Z while right and up keep their meaning: a position (x, y, z) becomes (x, y, -z), and a unit
    /// quaternion (qx, qy, qz, qw) becomes (-qx, -qy, qz, qw). Unity's OpenXR plug-in maps OpenXR's right-handed space
    /// into Unity by the same mirror, so this is exact for a pose read from OpenXR. The mirror is its own inverse.
    public static class PoseConvention
    {
        /// A Unity pose (left-handed, +Z forward) as the Scan server stores it (right-handed, -Z forward).
        public static PoseF ToRightHanded(PoseF pose)
        {
            return new PoseF(pose.X, pose.Y, -pose.Z, -pose.Qx, -pose.Qy, pose.Qz, pose.Qw);
        }

        /// A Scan server pose as a Unity pose. The same mirror as ToRightHanded.
        public static PoseF FromRightHanded(PoseF pose)
        {
            return ToRightHanded(pose);
        }
    }
}

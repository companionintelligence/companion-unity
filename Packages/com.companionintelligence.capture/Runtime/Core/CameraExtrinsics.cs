using System;

namespace Companion.Capture
{
    /// Where a headset's camera sits on the head, from the Camera2 values LENS_POSE_TRANSLATION and LENS_POSE_ROTATION,
    /// and the camera's pose in the room from the head's. A port of Companion-Scan meta/'s CoordinateConversions
    /// (headFromCamera, cameraPoseInScene), whose derivation it keeps:
    ///
    /// - D, the Android device frame Camera2 gives the lens pose in: right-handed, +X right, +Y up, +Z out of the
    ///   display. On a headset the display faces the wearer, so +Z points backwards out of the face.
    /// - C, the Camera2 camera frame: +X along image rows, +Y down the image, +Z along the optical axis (OpenCV style).
    ///   Camera2 writes the projection as K · [R | -R·t], so p_C = R · (p_D - t).
    /// - H, the head frame in Unity's convention (+X right, +Y up, +Z forward): D with its Z flipped (assumption A2 of the
    ///   Kotlin code: the lens pose's origin, LENS_POSE_REFERENCE, is the head origin OpenXR reports).
    ///
    /// Then p_H = (M·Rᵀ·F)·p_K + M·t, with M = diag(1, 1, -1), F = diag(1, -1, 1) and K the Unity-style camera frame
    /// (+Y up, +Z forward); M·Rᵀ·F = (M·R·M)⁻¹ · (M·F), and M·F is the half turn about X. Nothing here has been checked on
    /// a headset: the Quest and the Aura checks in the package README are what settle it.
    public static class CameraExtrinsics
    {
        /// The camera's pose in the head frame, Unity convention (camera +X right, +Y up, +Z forward), from the raw
        /// Camera2 translation (x, y, z in metres) and rotation (x, y, z, w). A missing or short array gives the identity
        /// for that part (Camera2 returns null when a camera cannot state its pose), and `complete` says whether both
        /// were given.
        public static PoseF HeadFromCamera(float[] lensTranslation, float[] lensRotationXyzw, out bool complete)
        {
            bool hasTranslation = lensTranslation != null && lensTranslation.Length >= 3;
            bool hasRotation = lensRotationXyzw != null && lensRotationXyzw.Length >= 4;
            complete = hasTranslation && hasRotation;

            double tx = 0, ty = 0, tz = 0;
            if (hasTranslation)
            {
                tx = lensTranslation[0];
                ty = lensTranslation[1];
                tz = -lensTranslation[2];
            }

            double qx = 0, qy = 0, qz = 0, qw = 1;
            if (hasRotation)
            {
                // The lens rotation mirrored in Z (-x, -y, z, w), inverted (conjugated, after normalising), then turned
                // half way round X: (1, 0, 0, 0).
                double mx = -lensRotationXyzw[0], my = -lensRotationXyzw[1], mz = lensRotationXyzw[2], mw = lensRotationXyzw[3];
                double n = Math.Sqrt(mx * mx + my * my + mz * mz + mw * mw);
                if (n > 1e-12 && !double.IsInfinity(n))
                {
                    mx /= n; my /= n; mz /= n; mw /= n;
                    PoseMath.Multiply(-mx, -my, -mz, mw, 1, 0, 0, 0, out qx, out qy, out qz, out qw);
                    double m = Math.Sqrt(qx * qx + qy * qy + qz * qz + qw * qw);
                    qx /= m; qy /= m; qz /= m; qw /= m;
                }
                else
                {
                    complete = false;
                }
            }

            return new PoseF((float)tx, (float)ty, (float)tz, (float)qx, (float)qy, (float)qz, (float)qw);
        }

        /// The camera's pose in the room, Unity convention: the head's pose composed with the camera's pose on the head.
        public static PoseF CameraInWorld(PoseF headInWorld, PoseF headFromCamera)
        {
            return PoseMath.Compose(headInWorld, headFromCamera);
        }

        /// The pose a keyframe sends as `meta.pose`: the camera's pose in the room, converted to the Scan server's
        /// convention.
        public static PoseF KeyframePose(PoseF headInWorld, PoseF headFromCamera)
        {
            return PoseConvention.ToRightHanded(CameraInWorld(headInWorld, headFromCamera));
        }
    }
}

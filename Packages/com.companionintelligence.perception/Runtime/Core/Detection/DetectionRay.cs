using System;
using Companion.Capture;
using Companion.Perception.Tracking;

namespace Companion.Perception.Detection
{
    /// <summary>A ray in the room: an origin and a unit direction.</summary>
    public readonly struct Ray3
    {
        public Ray3(Vec3 origin, Vec3 direction)
        {
            Origin = origin;
            Direction = direction;
        }

        public Vec3 Origin { get; }
        public Vec3 Direction { get; }

        /// <summary>The point <paramref name="distance"/> metres along the ray.</summary>
        public Vec3 PointAt(double distance)
        {
            return Origin + Direction * distance;
        }

        /// <summary>How far <paramref name="point"/> is from the ray's line, in metres.</summary>
        public double DistanceTo(Vec3 point)
        {
            Vec3 d = point - Origin;
            double along = Vec3.Dot(d, Direction);
            return (d - Direction * along).Length;
        }
    }

    /// <summary>
    /// From a 2D detection to the room: the ray from the camera through a box, and the 3D detection the track table takes
    /// once the engine has found where the ray meets a surface. Unity's convention throughout: the camera looks down its
    /// +Z with +Y up, and the image's v runs down, so a pixel (u, v) looks along ((u - cx) / fx, -(v - cy) / fy, 1).
    /// </summary>
    public static class DetectionRay
    {
        /// <summary>
        /// The ray through pixel (<paramref name="u"/>, <paramref name="v"/>) of a frame with pinhole <paramref name="k"/>, from a
        /// camera at <paramref name="cameraPose"/> (Unity convention: the camera's own pose, not the head's). False for an
        /// invalid pinhole or pose.
        /// </summary>
        public static bool TryPixelRay(PinholeIntrinsics k, PoseF cameraPose, double u, double v, out Ray3 ray)
        {
            ray = default;
            if (!k.IsValid || !PoseMath.IsUsable(cameraPose) || double.IsNaN(u) || double.IsNaN(v) ||
                double.IsInfinity(u) || double.IsInfinity(v))
            {
                return false;
            }
            double x = (u - k.Cx) / k.Fx;
            double y = -(v - k.Cy) / k.Fy;
            PoseF unit = PoseMath.Normalized(cameraPose);
            PoseMath.Rotate(unit, x, y, 1, out double dx, out double dy, out double dz);
            Vec3 direction = new Vec3(dx, dy, dz).Normalized();
            ray = new Ray3(new Vec3(cameraPose.X, cameraPose.Y, cameraPose.Z), direction);
            return true;
        }

        /// <summary>
        /// The ray through the centre of <paramref name="detection"/>, whose box is in pixels of a frame of
        /// <paramref name="frameWidth"/> × <paramref name="frameHeight"/> (the reply's size). The pinhole is rescaled to that
        /// frame when the service decoded the image at another size.
        /// </summary>
        public static bool TryDetectionRay(Detection2D detection, int frameWidth, int frameHeight, PinholeIntrinsics k,
                                           PoseF cameraPose, out Ray3 ray)
        {
            ray = default;
            if (frameWidth <= 0 || frameHeight <= 0 || !k.IsValid) return false;
            PinholeIntrinsics inFrame = frameWidth == k.Width && frameHeight == k.Height ? k : k.ScaledTo(frameWidth, frameHeight);
            return TryPixelRay(inFrame, cameraPose, detection.CenterX, detection.CenterY, out ray);
        }

        /// <summary>
        /// The detection the track table takes: the raw label and score, where the ray met a surface, that surface's
        /// normal, the frame it came from, and its box as fractions of the frame.
        /// </summary>
        public static Detection3D ToDetection3D(Detection2D detection, int frameWidth, int frameHeight, Vec3 hitPoint,
                                                Vec3 surfaceNormal, string frameId)
        {
            NormalizedBox? box = null;
            if (detection.TryNormalize(frameWidth, frameHeight, out NormalizedBox normalized)) box = normalized;
            return new Detection3D(detection.Label, detection.Confidence, hitPoint, surfaceNormal, frameId, box);
        }

        /// <summary>A Unity-convention pose's position, in the track table's type.</summary>
        public static Vec3 PositionOf(PoseF pose)
        {
            return new Vec3(pose.X, pose.Y, pose.Z);
        }

        /// <summary>A Unity-convention pose's rotation, in the extras' type.</summary>
        public static Quat RotationOf(PoseF pose)
        {
            return new Quat(pose.Qx, pose.Qy, pose.Qz, pose.Qw);
        }

        /// <summary>The distance along <paramref name="ray"/> at which it meets the plane through <paramref name="point"/> with normal <paramref name="normal"/>; false when it runs parallel or the plane is behind.</summary>
        public static bool TryIntersectPlane(Ray3 ray, Vec3 point, Vec3 normal, out double distance)
        {
            distance = 0;
            double denominator = Vec3.Dot(ray.Direction, normal);
            if (Math.Abs(denominator) < 1e-9) return false;
            distance = Vec3.Dot(point - ray.Origin, normal) / denominator;
            return distance > 0 && !double.IsInfinity(distance);
        }
    }
}

using System;
using System.Collections.Generic;
using Companion.Capture;

namespace Companion.Perception.Detection
{
    /// <summary>
    /// Where a detector's box is in the room, from the depth map its own keyframe carried (<see cref="FrameDepth"/>): the
    /// depth in the middle of the box, along the ray the box's centre makes. The picture's map is what the camera saw
    /// when it took the picture. A ray cast when the detector answers, some seconds later, from where the camera was,
    /// meets planes, and whatever depth the camera holds now, which is not the picture's: it finds the floor behind a
    /// chair, not the chair.
    ///
    /// The depth is the distance along the camera's forward axis (ARCore's depth image is), not along the ray, so the
    /// ray's length is the depth over the cosine of the angle between the two.
    /// </summary>
    public static class DepthPlacement
    {
        /// <summary>How a hit found this way is named in a scan's sidecar (Companion-Scan's <c>ObjectPlacement</c>).</summary>
        public const string PlacementWord = "depth";

        /// <summary>The share of the box's width and height, around its centre, that is read first: the middle of a box is its object.</summary>
        public const double CentreShare = 0.5;

        /// <summary>
        /// Which of a window's measured depths, nearest first, is the box's: the 30th percentile. A box holds its object
        /// and what lies behind it, and the object is the nearer; the plain median takes the object only where it fills
        /// more than half the window. A few spurious near samples, which an estimated depth has at edges, stay below it.
        /// </summary>
        public const double NearQuantile = 0.3;

        /// <summary>The fewest measured samples a window needs.</summary>
        public const int MinSamples = 5;

        /// <summary>The share of a window's samples that must be measured: ARCore's map has holes, and a window that is mostly hole says nothing.</summary>
        public const double MinMeasuredShare = 0.25;

        /// <summary>Where a box's centre ray meets what the picture's depth saw.</summary>
        public readonly struct Hit
        {
            public Hit(Vec3 point, Vec3 normal, double distance, double depthMetres, int samples, bool wholeBox)
            {
                Point = point;
                Normal = normal;
                Distance = distance;
                DepthMetres = depthMetres;
                Samples = samples;
                WholeBox = wholeBox;
            }

            /// <summary>The point in the room (the camera pose's frame).</summary>
            public Vec3 Point { get; }

            /// <summary>Towards the camera: depth gives no surface direction, and a tag faces the person who saw it.</summary>
            public Vec3 Normal { get; }

            /// <summary>How far along the ray from the camera, metres.</summary>
            public double Distance { get; }

            /// <summary>How far in front of the camera, along its forward axis, metres: the map's own value.</summary>
            public double DepthMetres { get; }

            /// <summary>How many measured samples the depth was taken from.</summary>
            public int Samples { get; }

            /// <summary>True when the box's middle had too little depth, and the whole box was read.</summary>
            public bool WholeBox { get; }
        }

        /// <summary>
        /// The hit for <paramref name="box"/> (in pixels of a frame of <paramref name="frameWidth"/> x
        /// <paramref name="frameHeight"/>, the picture the map lies over) seen by a camera at <paramref name="cameraPose"/>
        /// (Unity convention) with <paramref name="pinhole"/>. False when the box's middle and the whole box both have too
        /// little measured depth, or what is measured is farther than <paramref name="maxDistance"/>: the caller then
        /// places the box some other way.
        /// </summary>
        public static bool TryPlace(FrameDepth depth, PinholeIntrinsics pinhole, PoseF cameraPose, Detection2D box,
                                    int frameWidth, int frameHeight, double maxDistance, out Hit hit)
        {
            hit = default;
            if (depth == null || frameWidth <= 0 || frameHeight <= 0 || !pinhole.IsValid) return false;
            if (!DetectionRay.TryDetectionRay(box, frameWidth, frameHeight, pinhole, cameraPose, out Ray3 ray)) return false;

            bool whole = false;
            if (!TryNearDepth(depth, box, frameWidth, frameHeight, CentreShare, maxDistance, out double millimetres, out int samples))
            {
                whole = true;
                if (!TryNearDepth(depth, box, frameWidth, frameHeight, 1.0, maxDistance, out millimetres, out samples)) return false;
            }

            // Depth runs along the camera's forward axis; the ray's length runs along the ray.
            PoseMath.Rotate(PoseMath.Normalized(cameraPose), 0, 0, 1, out double fx, out double fy, out double fz);
            double cosine = ray.Direction.X * fx + ray.Direction.Y * fy + ray.Direction.Z * fz;
            if (!(cosine > 1e-3)) return false;
            double metres = millimetres / 1000.0;
            double distance = metres / cosine;
            if (distance > maxDistance) return false;
            hit = new Hit(ray.PointAt(distance), -ray.Direction, distance, metres, samples, whole);
            return true;
        }

        /// <summary>
        /// The near-quantile depth, in millimetres, of the measured samples in the window <paramref name="share"/> of the
        /// box wide and high around its centre. The window is at least 3 x 3 samples of the map, and the map covers the
        /// whole picture, so a pixel of the picture is at the same fractions of the map.
        /// </summary>
        private static bool TryNearDepth(FrameDepth depth, Detection2D box, int frameWidth, int frameHeight, double share,
                                         double maxDistance, out double millimetres, out int samples)
        {
            millimetres = 0;
            samples = 0;
            double scaleX = depth.Width / (double)frameWidth;
            double scaleY = depth.Height / (double)frameHeight;
            double halfWidth = Math.Max(0, box.Width) * share / 2;
            double halfHeight = Math.Max(0, box.Height) * share / 2;
            int centreX = (int)Math.Floor(box.CenterX * scaleX);
            int centreY = (int)Math.Floor(box.CenterY * scaleY);
            int x0 = Math.Max(0, Math.Min((int)Math.Floor((box.CenterX - halfWidth) * scaleX), centreX - 1));
            int x1 = Math.Min(depth.Width - 1, Math.Max((int)Math.Ceiling((box.CenterX + halfWidth) * scaleX) - 1, centreX + 1));
            int y0 = Math.Max(0, Math.Min((int)Math.Floor((box.CenterY - halfHeight) * scaleY), centreY - 1));
            int y1 = Math.Min(depth.Height - 1, Math.Max((int)Math.Ceiling((box.CenterY + halfHeight) * scaleY) - 1, centreY + 1));
            if (x1 < x0 || y1 < y0) return false;

            double maxMillimetres = maxDistance * 1000.0;
            var measured = new List<ushort>((x1 - x0 + 1) * (y1 - y0 + 1));
            int total = 0;
            for (int y = y0; y <= y1; y++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    total++;
                    ushort value = depth.At(x, y);
                    if (value >= FrameDepth.MinMillimetres && value <= maxMillimetres) measured.Add(value);
                }
            }
            if (measured.Count < MinSamples || measured.Count < MinMeasuredShare * total) return false;
            measured.Sort();
            millimetres = measured[(int)Math.Floor((measured.Count - 1) * NearQuantile)];
            samples = measured.Count;
            return true;
        }
    }
}

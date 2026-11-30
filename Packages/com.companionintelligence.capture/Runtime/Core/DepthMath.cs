using System;

namespace Companion.Capture
{
    /// The arithmetic that turns one view of an environment depth frame, as AR Foundation's occlusion gives it on a
    /// Meta Quest, into the depth map a keyframe carries (Companion-Scan docs/pipelines/keyframe-depth.md): millimetres
    /// along the view's axis, and the view's pinhole intrinsics.
    ///
    /// Each formula is the one AR Foundation itself uses to draw occlusion (ARShaderOcclusion and Shaders/Utils.hlsl in
    /// com.unity.xr.arfoundation 6.7), so a depth that occludes correctly on the headset converts the same way here.
    public static class DepthMath
    {
        /// No depth sensor this map comes from measures nearer than this: Meta's Depth API is unreliable within about
        /// 0.2 m, so nearer samples are written as no data.
        public const double MinReliableMetres = 0.2;

        /// The pinhole intrinsics, in the depth image's pixels (corner origin, +y down, as PinholeIntrinsics), of a view
        /// whose frustum is given as OpenXR field-of-view angles in radians: XrFovf and AR Foundation's XRFov, where
        /// left and down are negative and right and up positive. The left edge is u = 0 and the top edge v = 0.
        public static PinholeIntrinsics FromFov(int width, int height, double angleLeft, double angleRight,
                                                double angleUp, double angleDown)
        {
            double tanLeft = Math.Tan(angleLeft);
            double tanRight = Math.Tan(angleRight);
            double tanUp = Math.Tan(angleUp);
            double tanDown = Math.Tan(angleDown);
            double fx = width / (tanRight - tanLeft);
            double fy = height / (tanUp - tanDown);
            return new PinholeIntrinsics(fx, fy, -tanLeft * fx, tanUp * fy, width, height);
        }

        /// The distance along the view's axis, metres, of a depth-buffer value in [0, 1] (the non-symmetric range of a
        /// Vulkan depth buffer). A far plane that is infinite, or in front of the near one, is the infinite projection
        /// Meta's depth uses: then the distance is near / (1 - value). The value 1 is infinitely far.
        public static double DepthBufferToMetres(double value, double near, double far)
        {
            double invDepthFactor;
            double depthOffset;
            if (far < near || double.IsInfinity(far))
            {
                invDepthFactor = -2.0 * near;
                depthOffset = -1.0;
            }
            else
            {
                invDepthFactor = -2.0 * far * near / (far - near);
                depthOffset = -(far + near) / (far - near);
            }
            double symmetric = value * 2.0 - 1.0;
            return invDepthFactor / (symmetric + depthOffset);
        }

        /// A distance as a depth map sample: millimetres, rounded. 0, which the map reads as no data, for anything that
        /// is not a finite distance from minMetres to 65.535 m.
        public static ushort ToMillimetres(double metres, double minMetres = MinReliableMetres)
        {
            if (double.IsNaN(metres) || double.IsInfinity(metres) || metres < minMetres || metres <= 0) return 0;
            double mm = Math.Round(metres * 1000.0);
            if (mm < 1 || mm > ushort.MaxValue) return 0;
            return (ushort)mm;
        }
    }
}

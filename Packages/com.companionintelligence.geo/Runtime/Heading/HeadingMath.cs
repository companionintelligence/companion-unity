using System;

namespace Companion.Geo.Heading
{
    /// <summary>How the screen is turned against the device's natural (portrait) orientation; Unity's ScreenOrientation.</summary>
    public enum ScreenRotation
    {
        /// <summary>Upright, the top edge up.</summary>
        Portrait,
        /// <summary>Turned a quarter anticlockwise: the top edge to the left, the home side to the right.</summary>
        LandscapeLeft,
        /// <summary>Turned a quarter clockwise: the top edge to the right.</summary>
        LandscapeRight,
        /// <summary>Upside down.</summary>
        PortraitUpsideDown,
    }

    /// <summary>
    /// Heading arithmetic between three frames:
    /// <list type="bullet">
    /// <item>the device's sensor frame, right-handed, as Android and iOS report a magnetometer: x to the right edge,
    /// y to the top edge, z out of the screen towards the user, all for the natural (portrait) orientation;</item>
    /// <item>the camera's local frame, Unity's: x screen-right, y screen-up, z forward (out of the back of the device);</item>
    /// <item>the tracking frame (AR Foundation's or a headset's session space): y up, gravity-aligned, an arbitrary yaw.</item>
    /// </list>
    /// A yaw is the turn about up that takes a tracking-frame azimuth to a true bearing: bearing = azimuth + yaw.
    /// </summary>
    public static class HeadingMath
    {
        /// <summary>
        /// A device-frame vector (sensor axes) on the camera's local axes, for a screen turned as given. AR Foundation
        /// turns the camera with the screen, while a sensor stays fixed to the device.
        /// </summary>
        public static Vec3d DeviceToCameraLocal(Vec3d device, ScreenRotation rotation)
        {
            switch (rotation)
            {
                case ScreenRotation.LandscapeLeft:
                    return new Vec3d(-device.Y, device.X, -device.Z);
                case ScreenRotation.LandscapeRight:
                    return new Vec3d(device.Y, -device.X, -device.Z);
                case ScreenRotation.PortraitUpsideDown:
                    return new Vec3d(-device.X, -device.Y, -device.Z);
                default:
                    return new Vec3d(device.X, device.Y, -device.Z);
            }
        }

        /// <summary>The azimuth of the camera's forward axis in the tracking frame; NaN when it looks straight up or down.</summary>
        public static double ForwardAzimuthDeg(Quatd cameraRotation) => cameraRotation.Forward.AzimuthDeg;

        /// <summary>How far the camera's forward axis is above the horizon, degrees (negative below).</summary>
        public static double ForwardPitchDeg(Quatd cameraRotation)
        {
            Vec3d f = cameraRotation.Forward;
            return Math.Atan2(f.Y, f.HorizontalLength) * Angles.RadToDeg;
        }

        /// <summary>
        /// The yaw that makes the camera's forward axis read <paramref name="trueBearingDeg"/>: what a compass heading of
        /// the camera's direction, or an aim at something whose bearing is known, says about the tracking frame.
        /// </summary>
        public static double YawFromBearing(double trueBearingDeg, double forwardAzimuthDeg) =>
            Angles.Wrap180(trueBearingDeg - forwardAzimuthDeg);

        /// <summary>
        /// Where a magnetometer says magnetic north is in the tracking frame: the field turned from the device's axes into
        /// the tracking frame by the camera's rotation, then its horizontal part. Works however the device is held, so
        /// it needs no per-platform heading convention. <paramref name="horizontalFraction"/> is the share of the field
        /// that is horizontal: near a magnetic pole, or next to steel, it falls and the azimuth means little.
        /// Returns NaN when the field is vertical or zero.
        /// </summary>
        public static double MagneticNorthAzimuthDeg(Quatd cameraRotation, Vec3d fieldDevice, ScreenRotation rotation, out double horizontalFraction)
        {
            Vec3d world = cameraRotation.Rotate(DeviceToCameraLocal(fieldDevice, rotation));
            double total = world.Length;
            horizontalFraction = total > 0 ? world.HorizontalLength / total : 0;
            return world.AzimuthDeg;
        }

        /// <summary>
        /// The yaw from a magnetometer reading and the declination at the place: magnetic north lies at true bearing
        /// <paramref name="declinationDeg"/> (east positive), and at <see cref="MagneticNorthAzimuthDeg"/> in the
        /// tracking frame.
        /// </summary>
        public static double YawFromMagnetometer(Quatd cameraRotation, Vec3d fieldDevice, ScreenRotation rotation, double declinationDeg, out double horizontalFraction)
        {
            double azimuth = MagneticNorthAzimuthDeg(cameraRotation, fieldDevice, rotation, out horizontalFraction);
            return double.IsNaN(azimuth) ? double.NaN : Angles.Wrap180(declinationDeg - azimuth);
        }

        /// <summary>
        /// Compass's alignedHeadingOffset: the manual heading offset that makes the camera's heading read the target's
        /// true bearing while it faces the target. Today's offset plus the error, folded into [-180, 180) and rounded to a
        /// tenth of a degree. A non-finite offset counts as 0.
        /// </summary>
        public static double AlignedHeadingOffset(double currentOffsetDeg, double deviceHeadingDeg, double targetBearingDeg)
        {
            double current = double.IsNaN(currentOffsetDeg) || double.IsInfinity(currentOffsetDeg) ? 0 : currentOffsetDeg;
            double folded = Angles.Wrap180(current + (targetBearingDeg - deviceHeadingDeg));
            return Geodesy.RoundHalfUp(folded * 10) / 10;
        }
    }
}

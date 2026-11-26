using System;

namespace Companion.Geo.Heading
{
    /// <summary>The outcome of asking where an aiming target is.</summary>
    public readonly struct AimTarget
    {
        public readonly bool Ok;
        /// <summary>True bearing of the target from the user, degrees, when <see cref="Ok"/>.</summary>
        public readonly double BearingDeg;
        /// <summary>How uncertain an aim at it is, degrees (1 sigma), when <see cref="Ok"/>.</summary>
        public readonly double SigmaDeg;
        /// <summary>Why it cannot be aimed at, for the user, when not <see cref="Ok"/>.</summary>
        public readonly string Problem;

        private AimTarget(bool ok, double bearingDeg, double sigmaDeg, string problem)
        {
            Ok = ok;
            BearingDeg = bearingDeg;
            SigmaDeg = sigmaDeg;
            Problem = problem;
        }

        public static AimTarget At(double bearingDeg, double sigmaDeg) => new AimTarget(true, bearingDeg, sigmaDeg, null);

        public static AimTarget Refused(string problem) => new AimTarget(false, double.NaN, double.NaN, problem);
    }

    /// <summary>
    /// Heading calibration by aiming, as in Compass's src/core/calibration.ts: turn until something you can see, the sun
    /// or a place, is in the middle of the view, and confirm. The tracking frame's yaw then becomes whatever makes the
    /// view's forward axis face that thing's true bearing. It is the only north a device without a magnetometer has, so
    /// it is how a headset finds north.
    /// </summary>
    public static class AimCalibration
    {
        /// <summary>Below this the sun is hard to see and refraction moves it about.</summary>
        public const double SunMinElevationDeg = 2;

        /// <summary>Above this an aiming error grows too much in azimuth (by 1 / cos(elevation)).</summary>
        public const double SunMaxElevationDeg = 60;

        /// <summary>A place must be this many times the position's accuracy away: that keeps the bearing error under 3 degrees.</summary>
        public const double MinDistancePerAccuracy = 20;

        /// <summary>The accuracy assumed for a position that reports a better one: GPS is rarely truer than this.</summary>
        public const double AccuracyFloorM = 5;

        /// <summary>How well a person centres a target by hand, degrees (1 sigma), before the target's own uncertainty.</summary>
        public const double HandAimSigmaDeg = 1.5;

        /// <summary>Where the sun is from the user, or why it cannot be aimed at.</summary>
        public static AimTarget Sun(GeoPoint user, DateTime when)
        {
            SunFix sun = SunPosition.Compute(user.LatitudeDeg, user.LongitudeDeg, when);
            if (sun.ElevationDeg < SunMinElevationDeg)
                return AimTarget.Refused("The sun is too low to aim at. Pick a place you can see instead.");
            if (sun.ElevationDeg > SunMaxElevationDeg)
                return AimTarget.Refused("The sun is too high to aim at well. Pick a place you can see instead.");
            // An aim is a direction in the view; its azimuth error grows by 1 / cos(elevation).
            double sigma = HandAimSigmaDeg / Math.Cos(sun.ElevationDeg * Angles.DegToRad);
            return AimTarget.At(sun.AzimuthDeg, sigma);
        }

        /// <summary>Where a place is from the user, or why it is too close to aim at with this position accuracy.</summary>
        public static AimTarget Place(GeoPoint user, double accuracyM, GeoPoint place, string placeName)
        {
            double accuracy = Math.Max(AccuracyFloorM, double.IsNaN(accuracyM) || double.IsInfinity(accuracyM) ? AccuracyFloorM : accuracyM);
            double nearest = MinDistancePerAccuracy * accuracy;
            double distance = Geodesy.HaversineDistanceM(user, place);
            if (distance < nearest)
            {
                return AimTarget.Refused(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "{0} is too close to aim at with your position's accuracy (±{1:0} m). Pick a place at least {2:0} m away.",
                    string.IsNullOrEmpty(placeName) ? "That place" : placeName, accuracy, Math.Ceiling(nearest / 10) * 10));
            }
            double positionSigmaDeg = Math.Atan2(accuracy, distance) * Angles.RadToDeg;
            double sigma = Math.Sqrt(HandAimSigmaDeg * HandAimSigmaDeg + positionSigmaDeg * positionSigmaDeg);
            return AimTarget.At(Geodesy.BearingDeg(user, place), sigma);
        }
    }
}

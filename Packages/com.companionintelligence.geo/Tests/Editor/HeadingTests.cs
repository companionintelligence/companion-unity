using System;
using Companion.Geo.Heading;
using Companion.Geo.Magnetic;
using NUnit.Framework;

namespace Companion.Geo.Tests
{
    /// <summary>Compass's tests/calibration.test.ts, ported, and the magnetometer and aiming maths that are new here.</summary>
    public class HeadingTests
    {
        [TestCase(0, 350, 10, 20)]
        [TestCase(0, 10, 350, -20)]
        [TestCase(5, 100, 100, 5)]
        [TestCase(170, 0, 30, -160)]
        [TestCase(-170, 30, 0, 160)]
        [TestCase(double.NaN, 90, 95, 5)]
        [TestCase(0, 12.34, 15, 2.7)]
        public void AlignedHeadingOffset(double offset, double heading, double target, double expected) =>
            Assert.AreEqual(expected, HeadingMath.AlignedHeadingOffset(offset, heading, target), 1e-9);

        [Test]
        public void ForwardAzimuthOfAnUprightCamera()
        {
            foreach (double deg in new double[] { 0, 45, 90, 179, 181, 270, 359 })
            {
                Quatd q = Quatd.FromYawDeg(deg);
                Assert.Less(Angles.Between(HeadingMath.ForwardAzimuthDeg(q), deg), 1e-9, deg.ToString());
                Assert.AreEqual(0, HeadingMath.ForwardPitchDeg(q), 1e-9);
            }
        }

        [Test]
        public void ForwardAzimuthFollowsTheMiddleOfTheViewWhenTiltedAndRolled()
        {
            // Looking 50 degrees up towards bearing 120, rolled 10 degrees: Unity's Euler(-50, 120, 10).
            Quatd q = Quatd.FromEulerDeg(-50, 120, 10);
            Assert.Less(Angles.Between(HeadingMath.ForwardAzimuthDeg(q), 120), 1e-9);
            Assert.AreEqual(50, HeadingMath.ForwardPitchDeg(q), 1e-9);
        }

        [Test]
        public void YawTurnsTrackingAzimuthsIntoBearings()
        {
            // The camera faces tracking azimuth 30 while the compass says it faces true bearing 100: yaw 70.
            double yaw = HeadingMath.YawFromBearing(100, 30);
            Assert.AreEqual(70, yaw, 1e-12);
            Assert.AreEqual(100, Angles.Wrap360(Quatd.FromYawDeg(yaw).Rotate(Quatd.FromYawDeg(30).Forward).AzimuthDeg), 1e-9);
            Assert.AreEqual(-20, HeadingMath.YawFromBearing(10, 30), 1e-12);
        }

        /// <summary>The earth's field at a place, on Unity's east-up-north axes.</summary>
        private static Vec3d FieldEnu(double lat, double lon, out double declination)
        {
            var when = new DateTime(2026, 11, 25, 0, 0, 0, DateTimeKind.Utc);
            Assert.IsTrue(MagneticModel.TryGetField(lat, lon, 0, when, out MagneticFieldVector f));
            declination = MagneticModel.GetDeclination(lat, lon, 0, when).DeclinationDeg;
            // X north, Y east, Z down.
            return new Vec3d(f.YNT, -f.ZNT, f.XNT);
        }

        [Test]
        public void AnUprightPortraitPhoneFacingNorthSeesTheFieldOutOfItsBack()
        {
            // Worked by hand from the sensor axes: facing north, upright, the device's -z (out of the back) is north and
            // its +y (top edge) is up. So the field's north part is along -z and its down part along -y.
            Vec3d enu = FieldEnu(37.8047, -122.443, out double declination);
            double north = enu.Z, east = enu.X, down = -enu.Y;
            var device = new Vec3d(east, -down, -north);
            // The tracking frame is the earth frame here (yaw 0), and the camera faces +z.
            double yaw = HeadingMath.YawFromMagnetometer(Quatd.Identity, device, ScreenRotation.Portrait, declination, out double horizontal);
            Assert.AreEqual(0, yaw, 1e-9);
            Assert.Greater(horizontal, 0.3);
        }

        [Test]
        public void ALandscapeLeftPhoneFacingNorthNeedsTheTurnedAxes()
        {
            // Turned a quarter anticlockwise from portrait, still facing north: the right edge (+x) points up, the top
            // edge (+y) points west, and +z (towards the user) points south.
            Vec3d enu = FieldEnu(37.8047, -122.443, out double declination);
            double north = enu.Z, east = enu.X, down = -enu.Y;
            var device = new Vec3d(-down, -east, -north);
            double yaw = HeadingMath.YawFromMagnetometer(Quatd.Identity, device, ScreenRotation.LandscapeLeft, declination, out _);
            Assert.AreEqual(0, yaw, 1e-9);
            // Read as portrait, the same numbers would put north somewhere else.
            double wrong = HeadingMath.YawFromMagnetometer(Quatd.Identity, device, ScreenRotation.Portrait, declination, out _);
            Assert.Greater(Math.Abs(wrong), 5);
        }

        /// <summary>The inverse of <see cref="HeadingMath.DeviceToCameraLocal"/>.</summary>
        private static Vec3d CameraLocalToDevice(Vec3d c, ScreenRotation rotation)
        {
            switch (rotation)
            {
                case ScreenRotation.LandscapeLeft: return new Vec3d(c.Y, -c.X, -c.Z);
                case ScreenRotation.LandscapeRight: return new Vec3d(-c.Y, c.X, -c.Z);
                case ScreenRotation.PortraitUpsideDown: return new Vec3d(-c.X, -c.Y, -c.Z);
                default: return new Vec3d(c.X, c.Y, -c.Z);
            }
        }

        [Test]
        public void TheMagnetometerGivesTheYawForAnyPoseAndScreenRotation()
        {
            var rng = new TestRandom(3);
            foreach (var place in new[] { (37.8047, -122.443), (69.65, 18.96), (-33.87, 151.21), (0.0, 120.0) })
            {
                Vec3d enu = FieldEnu(place.Item1, place.Item2, out double declination);
                foreach (ScreenRotation rotation in Enum.GetValues(typeof(ScreenRotation)))
                {
                    for (int i = 0; i < 50; i++)
                    {
                        double trueYaw = rng.NextDouble() * 360 - 180;
                        // A camera pose in the tracking frame: any heading, pitch within +/-70, any roll.
                        Quatd camera = Quatd.FromEulerDeg(rng.NextDouble() * 140 - 70, rng.NextDouble() * 360, rng.NextDouble() * 360);
                        Vec3d tracking = Quatd.FromYawDeg(-trueYaw).Rotate(enu);
                        Vec3d local = camera.Inverse().Rotate(tracking);
                        Vec3d device = CameraLocalToDevice(local, rotation);
                        double yaw = HeadingMath.YawFromMagnetometer(camera, device, rotation, declination, out _);
                        Assert.Less(Angles.Between(yaw, trueYaw), 1e-6, rotation + " " + i);
                    }
                }
            }
        }

        [Test]
        public void DeviceToCameraLocalTurnsAQuarterForEachLandscape()
        {
            var top = new Vec3d(0, 1, 0);
            Assert.AreEqual(new Vec3d(0, 1, 0), HeadingMath.DeviceToCameraLocal(top, ScreenRotation.Portrait).Normalized());
            Assert.AreEqual(-1, HeadingMath.DeviceToCameraLocal(top, ScreenRotation.LandscapeLeft).X, 1e-12, "top edge to the left");
            Assert.AreEqual(1, HeadingMath.DeviceToCameraLocal(top, ScreenRotation.LandscapeRight).X, 1e-12, "top edge to the right");
            Assert.AreEqual(-1, HeadingMath.DeviceToCameraLocal(top, ScreenRotation.PortraitUpsideDown).Y, 1e-12);
            Assert.AreEqual(1, HeadingMath.DeviceToCameraLocal(new Vec3d(0, 0, -1), ScreenRotation.Portrait).Z, 1e-12, "out of the back is forward");
        }

        [Test]
        public void AimAtTheSunOnlyWhenItIsWorthAimingAt()
        {
            var marina = new GeoPoint(37.8047, -122.443);
            AimTarget noon = AimCalibration.Sun(marina, new DateTime(2026, 11, 25, 20, 0, 0, DateTimeKind.Utc));
            Assert.IsTrue(noon.Ok, noon.Problem);
            Assert.AreEqual(SunPosition.Compute(37.8047, -122.443, new DateTime(2026, 11, 25, 20, 0, 0, DateTimeKind.Utc)).AzimuthDeg, noon.BearingDeg, 1e-12);
            Assert.Greater(noon.SigmaDeg, AimCalibration.HandAimSigmaDeg);
            AimTarget night = AimCalibration.Sun(marina, new DateTime(2026, 11, 25, 8, 0, 0, DateTimeKind.Utc));
            Assert.IsFalse(night.Ok);
            StringAssert.Contains("too low", night.Problem);
            // Quito at noon near an equinox: the sun is almost overhead.
            AimTarget high = AimCalibration.Sun(new GeoPoint(-0.18, -78.47), new DateTime(2026, 3, 20, 17, 15, 0, DateTimeKind.Utc));
            Assert.IsFalse(high.Ok);
            StringAssert.Contains("too high", high.Problem);
        }

        [Test]
        public void AimAtAPlaceFarEnoughAwayForThePositionAccuracy()
        {
            var user = new GeoPoint(37.8047, -122.443);
            var (lat, lon) = Oracles.VincentyDestination(37.8047, -122.443, 250, 150);
            AimTarget near = AimCalibration.Place(user, 10, new GeoPoint(lat, lon), "The kiosk");
            Assert.IsFalse(near.Ok);
            StringAssert.Contains("The kiosk is too close", near.Problem);
            StringAssert.Contains("±10 m", near.Problem);
            StringAssert.Contains("200 m away", near.Problem);
            (lat, lon) = Oracles.VincentyDestination(37.8047, -122.443, 250, 2000);
            AimTarget far = AimCalibration.Place(user, 10, new GeoPoint(lat, lon), "Palace of Fine Arts");
            Assert.IsTrue(far.Ok);
            Assert.Less(Angles.Between(far.BearingDeg, 250), 1e-5);
            Assert.Less(far.SigmaDeg, 2);
            Assert.IsTrue(AimCalibration.Place(user, double.NaN, new GeoPoint(lat, lon), null).Ok, "an unknown accuracy counts as 5 m");
        }
    }
}

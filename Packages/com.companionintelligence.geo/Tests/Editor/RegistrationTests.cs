using System;
using Companion.Geo.Registration;
using NUnit.Framework;

namespace Companion.Geo.Tests
{
    /// <summary>
    /// The registration of a tracking frame to the earth, on synthetic walks: a true yaw and origin are chosen, the
    /// device's tracking positions and the fixes are made from them, and the solver has to find them again.
    /// </summary>
    public class RegistrationTests
    {
        private static readonly GeoPoint Marina = new GeoPoint(37.8047, -122.443, 0);

        /// <summary>A world where the tracking frame's origin is at <paramref name="trackingOriginEnu"/> and turned by <paramref name="yawDeg"/>.</summary>
        private sealed class World
        {
            public readonly FloatingOrigin Earth = new FloatingOrigin(Marina);
            public double YawDeg;
            public Vec3d TrackingOriginEnu;

            public Vec3d ToEnu(Vec3d tracking) => Quatd.FromYawDeg(YawDeg).Rotate(tracking) + TrackingOriginEnu;

            public GeoPoint ToGeodetic(Vec3d tracking) => Earth.ToGeodetic(ToEnu(tracking));
        }

        private static PositionFix Fix(World w, Vec3d tracking, double t, double accuracy, TestRandom noise = null, FixKind kind = FixKind.Gnss,
            double verticalAccuracy = double.NaN)
        {
            Vec3d enu = w.ToEnu(tracking);
            if (noise != null) enu += new Vec3d(noise.NextGaussian(accuracy / Math.Sqrt(2)), 0, noise.NextGaussian(accuracy / Math.Sqrt(2)));
            return new PositionFix(w.Earth.ToGeodetic(enu), accuracy, verticalAccuracy, tracking, t, kind);
        }

        [Test]
        public void NothingIsPlacedWithoutAFix()
        {
            var r = new TrackingRegistration();
            RegistrationEstimate e = r.Solve(0);
            Assert.IsFalse(e.HasPosition);
            Assert.IsFalse(e.IsPlaced);
            r.AddCompassYaw(20, 5, 0);
            Assert.IsFalse(r.Solve(1).IsPlaced);
        }

        [Test]
        public void APositionWithoutNorthIsNotPlaced()
        {
            var w = new World { YawDeg = 40, TrackingOriginEnu = new Vec3d(5, 0, -3) };
            var r = new TrackingRegistration();
            r.AddFix(Fix(w, new Vec3d(0, 1.5, 0), 0, 5));
            RegistrationEstimate e = r.Solve(0);
            Assert.IsTrue(e.HasPosition);
            Assert.IsFalse(e.HasYaw);
            Assert.IsFalse(e.IsPlaced);
        }

        [Test]
        public void StandingStillWithACompassFindsNorthAndWhereTheDeviceIs()
        {
            var w = new World { YawDeg = 37, TrackingOriginEnu = new Vec3d(12, 0, -7) };
            var r = new TrackingRegistration();
            var rng = new TestRandom(1);
            var device = new Vec3d(2, 1.5, -3);
            for (int i = 0; i < 60; i++)
            {
                r.AddCompassYaw(37 + rng.NextGaussian(8), 8, i * 0.5);
            }
            r.AddFix(Fix(w, device, 29, 4));
            RegistrationEstimate e = r.Solve(30);
            Assert.IsTrue(e.IsPlaced);
            Assert.AreEqual(YawSource.Compass, e.YawSource);
            Assert.Less(Angles.Between(e.YawDeg, 37), 3, "60 samples of 8 degrees average to about 1");
            Assert.Less(e.YawSigmaDeg, 3);
            // A single fix pins the device itself, whatever the yaw.
            GeoPoint at = r.TrackingToGeodetic(device);
            Assert.Less(Geodesy.HaversineDistanceM(at, w.ToGeodetic(device)), 0.01);
        }

        [Test]
        public void WalkingWithoutACompassFindsNorthFromTheTrack()
        {
            var w = new World { YawDeg = -112, TrackingOriginEnu = new Vec3d(-40, 0, 25) };
            var r = new TrackingRegistration();
            var rng = new TestRandom(2);
            // An L: 80 m along tracking +z, then 60 m along +x, one fix a second at walking pace, GPS noise 4 m.
            for (int i = 0; i <= 140; i++)
            {
                Vec3d p = i <= 80 ? new Vec3d(0, 1.5, i) : new Vec3d(i - 80, 1.5, 80);
                r.AddFix(Fix(w, p, i, 4, rng));
            }
            RegistrationEstimate e = r.Solve(140);
            Assert.IsTrue(e.IsPlaced);
            Assert.AreEqual(YawSource.Trajectory, e.YawSource);
            Assert.Less(Angles.Between(e.YawDeg, -112), 3);
            var end = new Vec3d(60, 1.5, 80);
            Assert.Less(Geodesy.HaversineDistanceM(r.TrackingToGeodetic(end), w.ToGeodetic(end)), 4);
        }

        [Test]
        public void TheTrackIsNotTrustedBeforeTheUserHasWalkedFarEnough()
        {
            var w = new World { YawDeg = 80, TrackingOriginEnu = Vec3d.Zero };
            var r = new TrackingRegistration();
            var rng = new TestRandom(5);
            for (int i = 0; i < 10; i++) r.AddFix(Fix(w, new Vec3d(0, 1.5, i * 0.3), i, 5, rng));
            Assert.IsFalse(r.Solve(10).HasYaw, "3 m of walking against 5 m fixes says nothing about north");
        }

        [Test]
        public void AnAimWinsOverTheCompassUntilItIsCleared()
        {
            var w = new World { YawDeg = 50, TrackingOriginEnu = Vec3d.Zero };
            var r = new TrackingRegistration();
            r.AddFix(Fix(w, new Vec3d(0, 1.5, 0), 0, 5));
            for (int i = 0; i < 20; i++) r.AddCompassYaw(10, 6, i);
            Assert.AreEqual(10, r.Solve(20).YawDeg, 1e-6);
            r.SetAim(50, 1.5, 20);
            RegistrationEstimate aimed = r.Solve(21);
            Assert.AreEqual(YawSource.Aim, aimed.YawSource);
            Assert.AreEqual(50, aimed.YawDeg, 1e-6);
            r.ClearAim();
            Assert.AreEqual(10, r.Solve(22).YawDeg, 1e-6);
        }

        [Test]
        public void WithCompassAfterAimTheAimStillDominates()
        {
            var w = new World { YawDeg = 50, TrackingOriginEnu = Vec3d.Zero };
            var r = new TrackingRegistration(new RegistrationSettings { CompassAfterAim = true });
            r.AddFix(Fix(w, new Vec3d(0, 1.5, 0), 0, 5));
            r.AddCompassYaw(40, 10, 0);
            r.SetAim(50, 1.5, 0);
            RegistrationEstimate e = r.Solve(1);
            Assert.AreEqual(YawSource.Combined, e.YawSource);
            Assert.Less(Angles.Between(e.YawDeg, 50), 0.5);
        }

        [Test]
        public void WithCompassAfterAimTheAimStillDominatesAStreamOfCompassReadings()
        {
            // Ten readings a second share their bias, so the filter's own sigma says nothing about the compass against an
            // aim: it shrinks as if they were independent.
            var w = new World { YawDeg = 50, TrackingOriginEnu = Vec3d.Zero };
            var r = new TrackingRegistration(new RegistrationSettings { CompassAfterAim = true });
            r.AddFix(Fix(w, new Vec3d(0, 1.5, 0), 0, 5));
            for (int i = 0; i < 100; i++) r.AddCompassYaw(40, 10, i * 0.1);
            r.SetAim(50, 1.5, 10);
            RegistrationEstimate e = r.Solve(10);
            Assert.AreEqual(YawSource.Combined, e.YawSource);
            Assert.Less(Angles.Between(e.YawDeg, 50), 0.5);
        }

        [Test]
        public void ARoughAimDoesNotSilenceTheCompass()
        {
            // "I face north" is good to about 20 degrees: on a headset it is the only north there is, but beside a
            // better compass it must not replace it.
            var w = new World { YawDeg = 10, TrackingOriginEnu = Vec3d.Zero };
            var r = new TrackingRegistration();
            r.AddFix(Fix(w, new Vec3d(0, 1.5, 0), 0, 5));
            for (int i = 0; i < 20; i++) r.AddCompassYaw(10, 6, i);
            r.SetAim(0, 20, 20);
            RegistrationEstimate e = r.Solve(21);
            Assert.AreEqual(YawSource.Combined, e.YawSource);
            Assert.Less(Angles.Between(e.YawDeg, 10), 1.5, "the compass outweighs a rough aim");
        }

        [Test]
        public void ARoughAimSilencesACompassThatIsWorseStill()
        {
            // Where the field is nearly vertical a reading can be worse than "I face north" (a magnetometer's sigma
            // grows as the field's level share shrinks): then the aim is the better north and wins, as any aim does
            // while it beats a reading.
            var w = new World { YawDeg = 0, TrackingOriginEnu = Vec3d.Zero };
            var r = new TrackingRegistration();
            r.AddFix(Fix(w, new Vec3d(0, 1.5, 0), 0, 5));
            for (int i = 0; i < 20; i++) r.AddCompassYaw(30, 25, i);
            r.SetAim(0, 20, 20);
            RegistrationEstimate e = r.Solve(21);
            Assert.AreEqual(YawSource.Aim, e.YawSource);
            Assert.Less(Angles.Between(e.YawDeg, 0), 0.5);
        }

        [Test]
        public void AnAimGivesWayToTheCompassOnceDriftHasMadeItWorseThanAReading()
        {
            var w = new World { YawDeg = 50, TrackingOriginEnu = Vec3d.Zero };
            var r = new TrackingRegistration(new RegistrationSettings { AimDriftDeg2PerS = 1 });
            r.AddFix(Fix(w, new Vec3d(0, 1.5, 0), 0, 5));
            for (int i = 0; i < 20; i++) r.AddCompassYaw(10, 6, i);
            r.SetAim(50, 1.5, 20);
            Assert.AreEqual(YawSource.Aim, r.Solve(21).YawSource, "a fresh aim is better than a compass reading");
            // 2.25 + 40 deg^2 of drift is worse than one 6-degree reading (36 deg^2): the compass has a say again.
            r.AddCompassYaw(10, 6, 60);
            RegistrationEstimate e = r.Solve(60);
            Assert.AreEqual(YawSource.Combined, e.YawSource);
            Assert.Greater(Angles.Between(e.YawDeg, 50), 5);
            Assert.Greater(Angles.Between(e.YawDeg, 10), 5);
        }

        [Test]
        public void AnAimDriftsSlowly()
        {
            var w = new World { YawDeg = 0, TrackingOriginEnu = Vec3d.Zero };
            var r = new TrackingRegistration();
            r.AddFix(new PositionFix(Marina, 5, double.NaN, Vec3d.Zero, 0, FixKind.Manual));
            r.SetAim(0, 1.5, 0);
            double now = r.Solve(0).YawSigmaDeg;
            double later = r.Solve(600).YawSigmaDeg;
            Assert.AreEqual(1.5, now, 1e-9);
            Assert.Greater(later, now);
            Assert.Less(later, 2.5, "ten minutes of tracking drift");
        }

        [Test]
        public void TheGeodeticAndTrackingFramesRoundTrip()
        {
            var w = new World { YawDeg = 123, TrackingOriginEnu = new Vec3d(300, -2, -150) };
            var r = new TrackingRegistration();
            r.AddFix(Fix(w, new Vec3d(1, 1.6, 2), 0, 3));
            r.SetAim(123, 1, 0);
            r.Solve(0);
            var rng = new TestRandom(9);
            for (int i = 0; i < 100; i++)
            {
                var p = new Vec3d(rng.NextGaussian(500), rng.NextGaussian(20), rng.NextGaussian(500));
                Vec3d back = r.GeodeticToTracking(r.TrackingToGeodetic(p));
                Assert.Less((back - p).Length, 1e-6);
            }
        }

        [Test]
        public void TheEnuRootPosePutsChildrenWhereEnuToTrackingDoes()
        {
            var w = new World { YawDeg = -71, TrackingOriginEnu = new Vec3d(-20, 0, 40) };
            var r = new TrackingRegistration();
            r.AddFix(Fix(w, new Vec3d(0, 1.5, 0), 0, 3));
            r.SetAim(-71, 1, 0);
            r.Solve(0);
            r.EnuRootPose(out Vec3d rootPosition, out double rootYaw);
            var rng = new TestRandom(4);
            for (int i = 0; i < 50; i++)
            {
                var enu = new Vec3d(rng.NextGaussian(1000), rng.NextGaussian(30), rng.NextGaussian(1000));
                // What Unity does with a child at local position `enu` under a root at (rootPosition, Euler(0, rootYaw, 0)).
                Vec3d child = Quatd.FromYawDeg(rootYaw).Rotate(enu) + rootPosition;
                Assert.Less((child - r.EnuToTracking(enu)).Length, 1e-6);
            }
        }

        [Test]
        public void APlaceLandsInTheRightDirectionFromTheDevice()
        {
            var w = new World { YawDeg = 25, TrackingOriginEnu = new Vec3d(3, 0, 4) };
            var r = new TrackingRegistration();
            var device = new Vec3d(-1, 1.5, 2);
            r.AddFix(Fix(w, device, 0, 3));
            r.SetAim(25, 1, 0);
            r.Solve(0);
            GeoPoint here = w.ToGeodetic(device);
            var (lat, lon) = Oracles.VincentyDestination(here.LatitudeDeg, here.LongitudeDeg, 300, 800);
            Vec3d place = r.GeodeticToTracking(new GeoPoint(lat, lon, 0));
            // In the tracking frame the place is at azimuth 300 - 25 from the device.
            Assert.Less(Angles.Between((place - device).AzimuthDeg, 275), 0.01);
            Assert.AreEqual(800, (place - device).HorizontalLength, 0.5);
        }

        [Test]
        public void AManualPositionStandsInUntilABetterFixArrives()
        {
            var w = new World { YawDeg = 0, TrackingOriginEnu = Vec3d.Zero };
            var r = new TrackingRegistration();
            var device = new Vec3d(0, 1.6, 0);
            var (lat, lon) = Oracles.VincentyDestination(Marina.LatitudeDeg, Marina.LongitudeDeg, 90, 40);
            // The user picks a spot 40 m east of where they are.
            r.SetManualPosition(new GeoPoint(lat, lon), 15, device, 0);
            r.SetAim(0, 2, 0);
            RegistrationEstimate manual = r.Solve(1);
            Assert.AreEqual(FixKind.Manual, manual.PositionKind);
            Assert.IsFalse(r.ManualSetAside, "the manual position is the one in use");
            Assert.AreEqual(40, Geodesy.HaversineDistanceM(r.TrackingToGeodetic(device), w.ToGeodetic(device)), 0.5);
            r.AddFix(Fix(w, device, 2, 4));
            RegistrationEstimate gnss = r.Solve(3);
            Assert.AreEqual(FixKind.Gnss, gnss.PositionKind);
            Assert.Less(Geodesy.HaversineDistanceM(r.TrackingToGeodetic(device), w.ToGeodetic(device)), 0.5);
            Assert.AreEqual(1, CountManual(r), "the manual fix is kept, only set aside");
            Assert.IsTrue(r.ManualSetAside, "and the registration says so, for a page that names the source in use");
            r.Solve(100);
            Assert.IsFalse(r.ManualSetAside, "once the better fix is a minute old, the manual position counts again");
        }

        [Test]
        public void ALaunchPositionStaysPutWhenCoarserNetworkFixesArrive()
        {
            var r = new TrackingRegistration();
            var device = new Vec3d(0, 1.6, 0);
            var sample = new GeoPoint(52.3988, 4.9372);
            r.SetManualPosition(sample, 5, device, 0);
            r.SetAim(30, 2, 0);
            r.Solve(0);
            var world = new World();
            for (int i = 1; i <= 12; i++)
            {
                r.AddFix(Fix(world, device, i, 30, kind: FixKind.Network, verticalAccuracy: 4));
                RegistrationEstimate estimate = r.Solve(i);
                Assert.AreEqual(FixKind.Manual, estimate.PositionKind);
                Assert.IsFalse(r.ManualSetAside);
                Assert.Less(Geodesy.HaversineDistanceM(sample, r.TrackingToGeodetic(device)), 0.1);
                Assert.Less(Geodesy.HaversineDistanceM(sample, estimate.Origin), 0.1);
                Assert.IsFalse(estimate.HeightKnown);
                Assert.AreEqual(30, estimate.YawDeg, 0.01);
            }
            r.ClearManualPosition();
            Assert.AreEqual(FixKind.Network, r.Solve(13).PositionKind);
            Assert.Less(Geodesy.HaversineDistanceM(Marina, r.TrackingToGeodetic(device)), 0.1);
        }

        [Test]
        public void ANewManualPositionDoesNotMoveTheOriginOfAFinerFixUntilItExpires()
        {
            var r = new TrackingRegistration();
            var device = new Vec3d(0, 1.6, 0);
            var sample = new GeoPoint(52.3988, 4.9372);
            r.AddFix(Fix(new World(), device, 0, 3));
            r.SetManualPosition(sample, 5, device, 1);
            Assert.AreEqual(FixKind.Gnss, r.Solve(59).PositionKind);
            Assert.IsTrue(r.ManualSetAside);
            Assert.Less(Geodesy.HaversineDistanceM(Marina, r.TrackingToGeodetic(device)), 0.1);
            Assert.AreEqual(FixKind.Manual, r.Solve(60).PositionKind);
            Assert.IsFalse(r.ManualSetAside);
            Assert.Less(Geodesy.HaversineDistanceM(sample, r.TrackingToGeodetic(device)), 0.1);
        }

        [Test]
        public void AMinuteOfGpsFixes_ReadsNoMoreAccurateThanOneOfThem()
        {
            // Consecutive fixes share most of their error, so sixty of them are not sixty independent measurements: taken
            // as independent they read "±0 m" on a phone (phone emulator, 2026-12-01).
            var w = new World { YawDeg = 0, TrackingOriginEnu = Vec3d.Zero };
            var r = new TrackingRegistration();
            var device = new Vec3d(0, 1.6, 0);
            for (int i = 0; i < 60; i++) r.AddFix(Fix(w, device, i, 3));
            RegistrationEstimate e = r.Solve(60);
            Assert.IsTrue(e.HasPosition);
            Assert.AreEqual(3, e.PositionSigmaM, 1e-9, "as accurate as the best fix, no more");
            r.AddFix(Fix(w, device, 61, 8));
            Assert.AreEqual(3, r.Solve(61).PositionSigmaM, 1e-9, "a worse fix does not make it worse either");
        }

        private static int CountManual(TrackingRegistration r)
        {
            int n = 0;
            foreach (PositionFix f in r.Fixes) if (f.Kind == FixKind.Manual) n++;
            return n;
        }

        [Test]
        public void HeightsAreRealOnlyWithATrustedVerticalFix()
        {
            var w = new World { YawDeg = 0, TrackingOriginEnu = new Vec3d(0, 120, 0) };
            var device = new Vec3d(0, 0.2, 0);
            var r = new TrackingRegistration();
            r.AddFix(Fix(w, device, 0, 5));
            r.SetAim(0, 1, 0);
            RegistrationEstimate eye = r.Solve(0);
            Assert.IsFalse(eye.HeightKnown);
            Assert.AreEqual(r.Settings.EyeHeightM, r.TrackingToEnu(device).Y, 1e-6, "eye height over the assumed ground");

            GeoPoint truth = w.ToGeodetic(device);
            r.AddFix(new PositionFix(truth, 5, 8, device, 1, FixKind.Gnss));
            RegistrationEstimate real = r.Solve(1);
            Assert.IsTrue(real.HeightKnown);
            Assert.AreEqual(120.2, r.TrackingToEnu(device).Y, 0.05);
        }

        [Test]
        public void AGroundHeightFromAnElevationSourceLiftsTheEyeLevel()
        {
            var r = new TrackingRegistration();
            var device = new Vec3d(0, 1.0, 0);
            r.AddFix(new PositionFix(Marina, 5, double.NaN, device, 0, FixKind.Network));
            r.GroundHeightM = 250;
            r.SetAim(0, 1, 0);
            RegistrationEstimate e = r.Solve(0);
            Assert.IsTrue(e.HeightKnown);
            Assert.AreEqual(250 + r.Settings.EyeHeightM, r.TrackingToEnu(device).Y, 1e-3);
        }

        [Test]
        public void TheOriginFollowsTheUserPastAKilometre()
        {
            var w = new World { YawDeg = 0, TrackingOriginEnu = Vec3d.Zero };
            var r = new TrackingRegistration();
            int moved = 0;
            r.OriginMoved += _ => moved++;
            r.SetAim(0, 1, 0);
            r.AddFix(Fix(w, new Vec3d(0, 1.6, 0), 0, 5));
            r.Solve(0);
            var far = new Vec3d(0, 1.6, 1500);
            r.AddFix(Fix(w, far, 1000, 5));
            RegistrationEstimate e = r.Solve(1000);
            Assert.AreEqual(1, moved);
            Assert.Less(Geodesy.HaversineDistanceM(e.Origin, w.ToGeodetic(far)), 1);
            Assert.Less(Geodesy.HaversineDistanceM(r.TrackingToGeodetic(far), w.ToGeodetic(far)), 1);
        }

        [Test]
        public void ATrackingResetDropsNorthAndKeepsAManualPositionOnlyWhenAsked()
        {
            var r = new TrackingRegistration();
            r.SetManualPosition(Marina, 10, new Vec3d(4, 1.6, 4), 0);
            r.SetAim(30, 1, 0);
            Assert.IsTrue(r.Solve(0).IsPlaced);
            r.ResetTracking(Vec3d.Zero, 5, keepManualHere: true);
            RegistrationEstimate kept = r.Solve(5);
            Assert.IsTrue(kept.HasPosition);
            Assert.IsFalse(kept.HasYaw);
            Assert.Less(Geodesy.HaversineDistanceM(r.TrackingToGeodetic(new Vec3d(0, 1.6, 0)), Marina), 0.01);
            r.ResetTracking(Vec3d.Zero, 6, keepManualHere: false);
            Assert.IsFalse(r.Solve(6).HasPosition);
        }

        [Test]
        public void ATrackingResetWhereTheUserStayedPut_KeepsTheLastAutomaticPosition_WithItsAge()
        {
            var w = new World();
            var r = new TrackingRegistration();
            r.AddFix(Fix(w, new Vec3d(4, 1.6, 4), 1, 2000, kind: FixKind.Network));
            r.AddCompassYaw(30, 5, 1);
            Assert.IsTrue(r.Solve(1).HasPosition);
            GeoPoint before = r.TrackingToGeodetic(new Vec3d(4, 1.6, 4));

            r.ResetTracking(new Vec3d(0, 1.6, 0), 3, keepManualHere: true);
            RegistrationEstimate kept = r.Solve(3);
            Assert.IsTrue(kept.HasPosition, "with approximate location only, the next one comes after 10 minutes");
            Assert.AreEqual(FixKind.Network, kept.PositionKind);
            Assert.IsFalse(kept.HasYaw, "north belongs to the old tracking frame");
            Assert.Less(Geodesy.HaversineDistanceM(before, r.TrackingToGeodetic(new Vec3d(0, 1.6, 0))), 0.1);
            Assert.IsTrue(r.Solve(1 + 610).HasPosition, "it lasts until Android's next approximate position");
            Assert.IsFalse(r.Solve(1 + r.Settings.MaxFixAgeS + 1).HasPosition, "the reset made it no younger");
        }

        [Test]
        public void ATrackingResetWhereTheUserMoved_DropsTheAutomaticPosition()
        {
            var r = new TrackingRegistration();
            r.AddFix(Fix(new World(), new Vec3d(0, 1.6, 0), 1, 20));
            Assert.IsTrue(r.Solve(1).HasPosition);
            r.ResetTracking(Vec3d.Zero, 3, keepManualHere: false);
            Assert.IsFalse(r.Solve(3).HasPosition);
        }

        [Test]
        public void OldFixesAgeOut()
        {
            var w = new World { YawDeg = 0, TrackingOriginEnu = Vec3d.Zero };
            var r = new TrackingRegistration();
            r.AddFix(Fix(w, new Vec3d(0, 1.6, 0), 0, 5));
            Assert.AreEqual(1, r.Fixes.Count);
            r.Solve(r.Settings.MaxFixAgeS + 1);
            Assert.AreEqual(0, r.Fixes.Count);
        }

        [Test]
        public void TheYawFilterRefusesOutliersAndRestartsWhenTheyPersist()
        {
            var f = new YawFilter();
            for (int i = 0; i < 20; i++) Assert.IsTrue(f.Update(10, 3, i));
            Assert.AreEqual(10, f.YawDeg, 1e-9);
            Assert.IsFalse(f.Update(120, 3, 20), "110 degrees off is refused");
            Assert.AreEqual(10, f.YawDeg, 1e-9);
            for (int i = 0; i < f.RestartAfterRefusals - 2; i++) f.Update(120, 3, 21 + i);
            Assert.AreEqual(10, f.YawDeg, 1e-9);
            Assert.IsTrue(f.Update(120, 3, 40), "after enough refusals the filter believes the measurements");
            Assert.AreEqual(120, f.YawDeg, 1e-9);
        }

        [Test]
        public void TheYawFilterAveragesAcrossTheWrap()
        {
            var f = new YawFilter();
            f.Update(179, 5, 0);
            f.Update(-179, 5, 0);
            Assert.Less(Angles.Between(f.YawDeg, 180), 0.01);
            Assert.IsFalse(f.Update(double.NaN, 5, 1));
            Assert.IsFalse(f.Update(0, 0, 1));
        }

        [Test]
        public void TheYawFilterKeepsTheSigmaOfItsLastReading()
        {
            var f = new YawFilter();
            Assert.AreEqual(double.PositiveInfinity, f.LastMeasurementSigmaDeg);
            for (int i = 0; i < 50; i++) f.Update(10, 8, i * 0.1);
            Assert.Less(f.SigmaDeg, 2, "many readings shrink the filter's sigma");
            Assert.AreEqual(8, f.LastMeasurementSigmaDeg, 1e-12, "but not a reading's");
            Assert.IsTrue(f.Update(11, 4, 5));
            Assert.AreEqual(4, f.LastMeasurementSigmaDeg, 1e-12);
            Assert.IsFalse(f.Update(170, 4, 5.1));
            Assert.AreEqual(4, f.LastMeasurementSigmaDeg, 1e-12, "a refused reading changes nothing");
            f.Reset();
            Assert.AreEqual(double.PositiveInfinity, f.LastMeasurementSigmaDeg);
        }
    }
}

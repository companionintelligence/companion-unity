// The depth map a phone's keyframe carries on the device (FrameDepth): how a depth image's plane becomes millimetres,
// how the map turns with its picture, and which devices read one. The placement from it is DepthPlacementTests, in the
// perception package.

using System;
using NUnit.Framework;

namespace Companion.Capture.Tests
{
    public class FrameDepthTests
    {
        [Test]
        public void AUint16Plane_BecomesMillimetres_AndNothingNearerThanTheMinimumIsKept()
        {
            // 3 wide, 2 high, every row padded to 8 bytes: 6 bytes of samples, then 2 of padding. Little endian.
            var plane = new byte[]
            {
                150, 0, 200, 0, 0xDC, 0x05, 0xEE, 0xEE, // 150 (too near), 200, 1500
                0xFF, 0xFF, 0, 0, 0xB8, 0x0B, 0xEE, 0xEE, // 65535, 0, 3000
            };
            ushort[] map = FrameDepth.ReadPlane(plane, 3, 2, 8, 2, DepthSampleFormat.Uint16Millimetres);
            CollectionAssert.AreEqual(new ushort[] { 0, 200, 1500, 65535, 0, 3000 }, map);
        }

        [Test]
        public void AFloatPlane_BecomesMillimetres_AndNonsenseBecomesNoData()
        {
            float[] metres = { 0.1f, 0.2f, 1.5f, float.NaN, float.PositiveInfinity, 70f, -1f, 0f };
            var plane = new byte[metres.Length * 4];
            for (int i = 0; i < metres.Length; i++) BitConverter.GetBytes(metres[i]).CopyTo(plane, i * 4);
            ushort[] map = FrameDepth.ReadPlane(plane, 4, 2, 16, 4, DepthSampleFormat.Float32Metres);
            // Too near, the nearest kept, an ordinary one, then not a number, infinite, farther than 16 bits of millimetres,
            // negative and zero.
            CollectionAssert.AreEqual(new ushort[] { 0, 200, 1500, 0, 0, 0, 0, 0 }, map);
        }

        [Test]
        public void APlaneTooSmallForItsRows_GivesNothing()
        {
            Assert.IsNull(FrameDepth.ReadPlane(new byte[13], 3, 2, 8, 2, DepthSampleFormat.Uint16Millimetres), "a byte short");
            Assert.IsNull(FrameDepth.ReadPlane(new byte[64], 3, 2, 8, 1, DepthSampleFormat.Uint16Millimetres), "samples narrower than the format");
            Assert.IsNull(FrameDepth.ReadPlane(new byte[64], 3, 2, 4, 2, DepthSampleFormat.Uint16Millimetres), "rows shorter than their samples");
            Assert.IsNull(FrameDepth.ReadPlane(new byte[64], 3, 2, 8, 2, DepthSampleFormat.Float32Metres), "samples narrower than a float");
            Assert.IsNull(FrameDepth.ReadPlane(null, 3, 2, 8, 2, DepthSampleFormat.Uint16Millimetres));
            Assert.IsNull(FrameDepth.ReadPlane(new byte[64], 0, 2, 8, 2, DepthSampleFormat.Uint16Millimetres));
        }

        [Test]
        public void TheMapTurnsWithItsPicture_AsTheFramePixelsDo()
        {
            // 3 wide, 2 high; each value names its place.
            var map = new FrameDepth(3, 2, new ushort[] { 1000, 2000, 3000, 4000, 5000, 6000 }, FrameDepth.ArCoreSource, 12.5);

            FrameDepth quarter = map.Turned(90);
            Assert.AreEqual(2, quarter.Width);
            Assert.AreEqual(3, quarter.Height);
            // Turned clockwise, the bottom-left sample is the top-left and the top-left the top-right.
            Assert.AreEqual(4000, quarter.At(0, 0));
            Assert.AreEqual(1000, quarter.At(1, 0));
            Assert.AreEqual(6000, quarter.At(0, 2));
            Assert.AreEqual(3000, quarter.At(1, 2));
            Assert.AreEqual(12.5, quarter.ImageTimestamp, "what it says about itself is kept");
            Assert.AreEqual(FrameDepth.ArCoreSource, quarter.Source);

            FrameDepth half = map.Turned(180);
            Assert.AreEqual(3, half.Width);
            Assert.AreEqual(6000, half.At(0, 0));
            Assert.AreEqual(1000, half.At(2, 1));

            FrameDepth back = map.Turned(270);
            Assert.AreEqual(2, back.Width);
            Assert.AreEqual(3000, back.At(0, 0), "a three-quarter turn puts the top-right sample top-left");

            Assert.AreSame(map, map.Turned(0));
            Assert.AreSame(map, map.Turned(360));
        }

        [Test]
        public void ADepthImage_CanLieOverACameraImage_OnlyOfTheSameShape()
        {
            Assert.IsTrue(FrameDepth.SameView(160, 90, 640, 360));
            Assert.IsTrue(FrameDepth.SameView(160, 90, 1920, 1080));
            Assert.IsTrue(FrameDepth.SameView(160, 120, 640, 480));
            Assert.IsFalse(FrameDepth.SameView(160, 90, 640, 480), "a 16:9 map over a 4:3 picture covers another view");
            Assert.IsFalse(FrameDepth.SameView(90, 160, 640, 360), "turned the other way");
            Assert.IsFalse(FrameDepth.SameView(0, 90, 640, 360));
            Assert.IsFalse(FrameDepth.SameView(160, 90, 640, 0));
        }

        [Test]
        public void TheMapCountsWhatWasMeasured_AndAnswersNothingOutsideItself()
        {
            var map = new FrameDepth(2, 2, new ushort[] { 0, 1500, 0, 2500 }, FrameDepth.ArCoreSource);
            Assert.AreEqual(2, map.ValidCount);
            Assert.AreEqual(1500, map.At(1, 0));
            Assert.AreEqual(0, map.At(-1, 0));
            Assert.AreEqual(0, map.At(2, 0));
            Assert.AreEqual(0, map.At(0, 2));
            Assert.AreEqual(0, map.At(0, -1));
        }

        [Test]
        public void TheMeasuredShare_IsTheShareOfSamplesThatHoldAMeasurement()
        {
            var half = new FrameDepth(2, 2, new ushort[] { 0, 1500, 0, 2500 }, FrameDepth.ArCoreSource);
            Assert.AreEqual(0.5, half.MeasuredShare, 1e-9);

            // ARCore's first map after its depth started, in a scan on 2 Dec: 0 of 14400 samples measured.
            var empty = new FrameDepth(160, 90, new ushort[160 * 90], FrameDepth.ArCoreSource);
            Assert.AreEqual(0.0, empty.MeasuredShare);

            var turned = new FrameDepth(3, 2, new ushort[] { 1000, 0, 0, 0, 0, 0 }, FrameDepth.ArCoreSource).Turned(90);
            Assert.AreEqual(1.0 / 6, turned.MeasuredShare, 1e-9, "turning the map keeps what it measured");
        }

        [Test]
        public void TheMap_RefusesASizeItsSamplesDoNotFill()
        {
            Assert.Throws<ArgumentException>(() => new FrameDepth(2, 2, new ushort[3], FrameDepth.ArCoreSource));
            Assert.Throws<ArgumentOutOfRangeException>(() => new FrameDepth(0, 2, new ushort[0], FrameDepth.ArCoreSource));
            Assert.Throws<ArgumentNullException>(() => new FrameDepth(2, 2, null, FrameDepth.ArCoreSource));
        }

        [Test]
        public void OnlyTheAndroidPhoneReadsTheDepthImage()
        {
            Assert.IsTrue(CaptureProfile.ForDeviceId("android").ArDepthImage, "a phone or tablet reads ARCore's depth image");
            Assert.IsFalse(CaptureProfile.ForDeviceId("android").EnvironmentDepth, "the headsets' own depth upload is another path");
            foreach (string id in new[] { "quest3", "aura", "pico4pro", "ios", "macos", "editor" })
            {
                Assert.IsFalse(CaptureProfile.ForDeviceId(id).ArDepthImage, id);
            }
        }

        // An iPhone or iPad with LiDAR: ARKit's scene depth goes up with each keyframe, as the depth map Quest 3 and the
        // Aura send, and the scan records ARKit's room mesh (review of the iOS clients, 2026-12-02, U-14).

        private static FrameDepth Map(int width, int height, ushort value, double? timestamp = null)
        {
            var samples = new ushort[width * height];
            for (int i = 0; i < samples.Length; i++) samples[i] = i % 7 == 0 ? (ushort)0 : value;
            return new FrameDepth(width, height, samples, FrameDepth.ArKitSource, timestamp);
        }

        [Test]
        public void AnIPhonesDepthMap_GoesUpInThePicturesView_ScaledToTheMap()
        {
            FrameDepth depth = Map(256, 192, 1800, 12.5);
            var picture = new PinholeIntrinsics(1500, 1490, 950, 730, 1920, 1440);
            var pose = new PoseF(1, 2, 3, 0, 0, 0, 1);
            KeyframeDepthRecord record = depth.RegisteredRecord(pose, picture, 12.5004, out string why);
            Assert.IsNotNull(record, why);
            Assert.AreEqual(256, record.Intrinsics.Width);
            Assert.AreEqual(192, record.Intrinsics.Height);
            Assert.AreEqual(200, record.Intrinsics.Fx, 1e-9);
            Assert.AreEqual(1490 * 192.0 / 1440, record.Intrinsics.Fy, 1e-9);
            Assert.AreEqual(950 * 256.0 / 1920, record.Intrinsics.Cx, 1e-9);
            Assert.AreEqual(730 * 192.0 / 1440, record.Intrinsics.Cy, 1e-9);
            Assert.AreEqual(1f, record.Pose.X, "the keyframe camera's own pose: ARKit registers the map to the picture");
            Assert.AreEqual(2f, record.Pose.Y);
            Assert.AreEqual(3f, record.Pose.Z);
            Assert.AreEqual(1f, record.Pose.Qw);
            Assert.AreEqual("arkit-scene-depth", record.Source);
            Assert.AreEqual(12_500_000_000L, record.TimestampNs);
            Assert.IsNull(record.NearM);
            Assert.IsNull(record.FarM);
        }

        [Test]
        public void AnUprightPicturesMap_IsTurnedWithIt_AndStaysInItsView()
        {
            // A phone held upright: the picture and its map are both turned a quarter clockwise before they go up.
            var picture = new PinholeIntrinsics(1500, 1500, 950, 730, 1920, 1440);
            KeyframeDepthRecord record = Map(256, 192, 1800).Turned(90).RegisteredRecord(PoseF.Identity, picture.Rotated(90), null, out string why);
            Assert.IsNotNull(record, why);
            Assert.AreEqual(192, record.Intrinsics.Width);
            Assert.AreEqual(256, record.Intrinsics.Height);
            Assert.AreEqual((1440 - 730) * 192.0 / 1440, record.Intrinsics.Cx, 1e-9);
            Assert.AreEqual(950 * 256.0 / 1920, record.Intrinsics.Cy, 1e-9);
            Assert.IsNull(record.TimestampNs, "no timestamp, none claimed");
        }

        [Test]
        public void ADepthMapThatCannotSayWhereItLooked_DoesNotGoUp()
        {
            var picture = new PinholeIntrinsics(1500, 1500, 960, 720, 1920, 1440);
            Assert.IsNull(Map(256, 192, 1800).RegisteredRecord(PoseF.Identity, null, null, out string why));
            StringAssert.Contains("no intrinsics", why);
            Assert.IsNull(Map(256, 192, 1800).RegisteredRecord(PoseF.Identity, new PinholeIntrinsics(0, 0, 960, 720, 1920, 1440), null, out why));
            StringAssert.Contains("no intrinsics", why);

            Assert.IsNull(Map(256, 192, 1800).RegisteredRecord(PoseF.Identity, new PinholeIntrinsics(1500, 1500, 960, 540, 1920, 1080), null, out why));
            StringAssert.Contains("not the picture's shape", why);

            Assert.IsNull(Map(256, 192, 1800, 12.5).RegisteredRecord(PoseF.Identity, picture, 12.533, out why), "the frame after");
            StringAssert.Contains("another frame", why);

            Assert.IsNull(Map(256, 192, 0).RegisteredRecord(PoseF.Identity, picture, null, out why));
            StringAssert.Contains("measured nothing", why);
        }

        [Test]
        public void TheDepthFile_IsTheMapAsA16BitGreyscalePng()
        {
            FrameDepth depth = Map(4, 3, 2345);
            var samples = new ushort[12];
            for (int y = 0; y < 3; y++)
            {
                for (int x = 0; x < 4; x++) samples[y * 4 + x] = depth.At(x, y);
            }
            CollectionAssert.AreEqual(Png16.Encode(4, 3, samples), depth.ToPng());
        }

        [Test]
        public void AnIPhoneWithLidar_SendsItsSceneDepth_AndRecordsTheRoomMesh()
        {
            CaptureProfile lidar = CaptureProfile.ForDeviceId("ios", new DeviceSensing(true, true));
            Assert.IsTrue(lidar.ArDepthImage);
            Assert.IsTrue(lidar.SendsArDepth);
            Assert.AreEqual(FrameDepth.ArKitSource, lidar.ArDepthSource);
            Assert.IsTrue(lidar.RoomMesh);
            Assert.IsTrue(lidar.Sensing.SceneDepth && lidar.Sensing.Meshing);
            Assert.IsFalse(lidar.EnvironmentDepth, "the headsets' own depth path is another");
            StringAssert.Contains("LiDAR", lidar.Summary);

            CaptureProfile depthOnly = CaptureProfile.ForDeviceId("ios", new DeviceSensing(true, false));
            Assert.IsTrue(depthOnly.SendsArDepth);
            Assert.IsFalse(depthOnly.RoomMesh);
            CaptureProfile meshOnly = CaptureProfile.ForDeviceId("ios", new DeviceSensing(false, true));
            Assert.IsFalse(meshOnly.ArDepthImage);
            Assert.IsFalse(meshOnly.SendsArDepth);
            Assert.IsTrue(meshOnly.RoomMesh);
        }

        [Test]
        public void AnIPhoneWithoutLidar_ScansAsBefore()
        {
            foreach (CaptureProfile phone in new[] { CaptureProfile.ForDeviceId("ios"), CaptureProfile.ForDeviceId("ios", DeviceSensing.None) })
            {
                Assert.IsFalse(phone.ArDepthImage);
                Assert.IsFalse(phone.SendsArDepth);
                Assert.IsFalse(phone.RoomMesh);
                Assert.IsTrue(phone.ThermalState, "its thermal state is read all the same");
                Assert.AreEqual("iPhone: ARKit's CPU image and camera pose through AR Foundation", phone.Summary);
            }
            Assert.AreEqual("camera only", DeviceSensing.None.ToString());
        }

        [Test]
        public void WhatTheRuntimeSays_ChangesOnlyAnIPhonesProfile()
        {
            var everything = new DeviceSensing(true, true);
            foreach (string id in new[] { "android", "quest3", "aura", "pico4pro", "macos", "editor" })
            {
                CaptureProfile plain = CaptureProfile.ForDeviceId(id);
                CaptureProfile told = CaptureProfile.ForDeviceId(id, everything);
                Assert.AreEqual(plain.ArDepthImage, told.ArDepthImage, id);
                Assert.AreEqual(plain.EnvironmentDepth, told.EnvironmentDepth, id);
                Assert.AreEqual(plain.Summary, told.Summary, id);
                Assert.IsFalse(told.SendsArDepth, id);
                Assert.AreEqual(plain.RoomMesh, told.RoomMesh, id + ": Quest 3's is Space Setup's, whatever the runtime says");
                Assert.AreEqual(plain.ThermalState, told.ThermalState, id);
                Assert.IsFalse(told.Sensing.SceneDepth || told.Sensing.Meshing, id);
            }
            Assert.AreEqual(FrameDepth.ArCoreSource, CaptureProfile.ForDeviceId("android").ArDepthSource, "ARCore's stays on the phone");
        }
    }
}

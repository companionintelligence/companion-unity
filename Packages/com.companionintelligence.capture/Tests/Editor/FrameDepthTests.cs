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
    }
}

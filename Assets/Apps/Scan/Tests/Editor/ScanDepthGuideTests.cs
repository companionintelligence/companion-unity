using Companion.Capture;
using Companion.Perception;
using Companion.Perception.Scene;
using NUnit.Framework;

namespace Companion.Apps.Scan.Tests
{
    public class ScanDepthGuideTests
    {
        private static ScenePlaneRecord Plane(string id = "p", string label = "wall", float z = 3, bool measured = true)
        {
            var p = ScenePlaneRecord.FromUnity(id, 0, "vertical", new PoseF(0, 0, z, .70710678f, 0, 0, .70710678f),
                new[] { new Vec2(-2, -2), new Vec2(2, -2), new Vec2(2, 2), new Vec2(-2, 2) }, measured);
            p.SemanticLabel = label;
            return p;
        }

        private static SceneGraph Room()
        {
            var g = new SceneGraph();
            g.SetPlane(Plane());
            return g;
        }

        private static KeyframeDepthRecord View(float x = 0, float z = 0, long? ns = null) => new KeyframeDepthRecord
        {
            Pose = new PoseF(x, 0, z, 0, 0, 0, 1),
            Intrinsics = new PinholeIntrinsics(60, 60, 32, 24, 64, 48),
            TimestampNs = ns,
        };

        private static ushort[] Returns(ushort m)
        {
            var mm = new ushort[64 * 48];
            for (int i = 0; i < mm.Length; i++) mm[i] = m;
            return mm;
        }

        private static ScanDepthGuide Pin(SceneGraph g)
        {
            var guide = new ScanDepthGuide();
            guide.Observe(g, "walk", 1, 10, View(ns: 100), Returns(3060), 1);
            StringAssert.Contains("side", guide.Cue);
            Assert.That(guide.Point.Z, Is.EqualTo(-3).Within(.001));
            Assert.IsFalse(guide.Verified);
            return guide;
        }

        [TestCase(3000)]
        [TestCase(3030)]
        [TestCase(3250)]
        [TestCase(0)]
        public void NoReviewForOrdinaryDepthOrBlockage(int mm)
        {
            var g = new ScanDepthGuide();
            g.Observe(Room(), "walk", 1, 1, View(), Returns((ushort)mm), 1);
            Assert.IsNull(g.Cue);
        }

        [Test]
        public void IncompleteOrMixedGridAndExtentAreNotEvidence()
        {
            var g = new ScanDepthGuide();
            var room = Room();
            var bad = Returns(3060);
            bad[24 * 64 + 32] = 2990;
            g.Observe(room, "walk", 1, 1, View(), bad, 1);
            Assert.IsNull(g.Cue);
            g.Observe(room, "walk", 1, 2, View(), new ushort[9], 2);
            Assert.IsNull(g.Cue);
            room.SetPlane(Plane(measured: false));
            g.Observe(room, "walk", 1, 3, View(), Returns(3060), 3);
            Assert.IsNull(g.Cue);
        }

        [Test]
        public void SameBearingStaleAndOutOfViewFramesCannotConfirm()
        {
            var room = Room();
            var guide = Pin(room);
            guide.Observe(room, "walk", 1, 10, View(.5f), Returns(3000), 2);
            guide.Observe(room, "walk", 1, 11, View(.5f, ns: 99), Returns(3000), 3);
            guide.Observe(room, "walk", 1, 12, View(0, -.5f), Returns(2500), 4);
            guide.Observe(room, "walk", 1, 13, View(.15f), Returns(3000), 5);
            guide.Observe(room, "walk", 1, 14, View(2), Returns(3000), 6);
            Assert.IsFalse(guide.Verified);
            guide.Observe(room, "walk", 1, 15, View(.5f, ns: 200), Returns(3050), 7);
            Assert.IsFalse(guide.Verified);
        }

        [Test]
        public void OnlyNativePatchReprojectedFromSideConfirms()
        {
            var room = Room();
            var guide = Pin(room);
            var mm = Returns(3000);
            mm[24 * 64 + 22] = 0;
            guide.Observe(room, "walk", 1, 11, View(.5f), mm, 2);
            Assert.IsFalse(guide.Verified);
            mm[24 * 64 + 22] = 3000;
            mm[24 * 64 + 32] = 0; // lens centre is no longer where the pin is
            guide.Observe(room, "walk", 1, 12, View(.5f), mm, 3);
            Assert.IsTrue(guide.Verified);
            guide.Tick("walk", 1, true, 7);
            Assert.IsNull(guide.Cue);
        }

        [Test]
        public void ANewOpeningClearsTheMarkerEvenIfNoFurtherPhotoIsAccepted()
        {
            var room = Room();
            var guide = Pin(room);
            room.SetPlane(Plane("glass", "window"));
            guide.CheckMap(room);
            Assert.IsNull(guide.Cue);
        }

        [Test]
        public void NoRingHangingOverTheMeasuredEdge()
        {
            var guide = new ScanDepthGuide();
            guide.Observe(Room(), "walk", 1, 1, View(1.98f), Returns(3060), 1);
            Assert.IsNull(guide.Cue);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void FloorAndCeilingUseTheSensorsOwnRotatedPose(bool floor)
        {
            var plane = Plane(label: floor ? "floor" : "ceiling");
            plane.Pose = new PoseF(0, floor ? -2 : 2, 0, 0, 0, 0, 1);
            var room = new SceneGraph();
            room.SetPlane(plane);
            var guide = new ScanDepthGuide();
            var view = View();
            view.Pose = new PoseF(0, 0, 0, floor ? -.70710678f : .70710678f, 0, 0, .70710678f);
            guide.Observe(room, "walk", 1, 1, view, Returns(1930), 1);
            Assert.That(guide.Point.Y, Is.EqualTo(floor ? -2 : 2).Within(.001));
            view.Pose.X = .4f;
            guide.Observe(room, "walk", 1, 2, view, Returns(2000), 2);
            Assert.IsTrue(guide.Verified);
        }

        [TestCase("moved")]
        [TestCase("new door")]
        [TestCase("block")]
        [TestCase("epoch")]
        [TestCase("tracking")]
        [TestCase("session")]
        [TestCase("stale")]
        public void ChangedRoomOrTrackingDropsReview(string change)
        {
            var room = Room();
            var guide = Pin(room);
            switch (change)
            {
                case "moved": room.SetPlane(Plane(z: 3.06f)); break;
                case "new door": room.SetPlane(Plane("door", "door", 3.04f)); break;
                case "block": room.SetPlane(Plane("table", "table", 2)); break;
                case "epoch": guide.Tick("walk", 2, true, 2); break;
                case "tracking": guide.Tick("walk", 1, false, 2); break;
                case "session": guide.Tick("other", 1, true, 2); break;
                case "stale":
                    room.FloorSync.Track(true, 1);
                    room.FloorSync.Track(false, 1);
                    break;
            }
            guide.Observe(room, "walk", 1, 11, View(.5f), Returns(3000), 3);
            Assert.IsFalse(guide.Verified);
            Assert.IsNull(guide.Cue);
        }
    }
}

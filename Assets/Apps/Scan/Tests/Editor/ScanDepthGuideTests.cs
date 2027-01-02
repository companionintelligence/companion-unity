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

        private static ushort[] Edge(bool left)
        {
            var mm = Returns(3000);
            for (int y = 22; y <= 26; y++)
            for (int dx = 0; dx < 3; dx++)
                mm[y * 64 + 32 + (left ? dx : -dx)] = 2100;
            return mm;
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ForegroundEdgeChoosesClearSideAndRejectsBlockedOrPartialReprojection(bool left)
        {
            var room = Room();
            var guide = new ScanDepthGuide();
            guide.Observe(room, "walk", 1, 1, View(), Edge(left), 1);
            StringAssert.Contains(left ? "Left side" : "Right side", guide.Cue);
            guide.Observe(room, "walk", 1, 2, View(), Returns(3000), 2);
            Assert.IsFalse(guide.Verified, "Same view cannot verify the spot");
            var side = View(left ? -.5f : .5f);
            var mm = Returns(3000);
            // Far corner of the reprojected grid. The image centre and inner 3x3 agree.
            int corner = 26 * 64 + (left ? 44 : 24);
            mm[corner] = 2100;
            guide.Observe(room, "walk", 1, 3, side, mm, 3);
            StringAssert.Contains("obscured", guide.Cue);
            Assert.IsFalse(guide.Verified);
            mm[corner] = 0;
            guide.Observe(room, "walk", 1, 4, side, mm, 4);
            StringAssert.Contains("missing", guide.Cue);
            Assert.IsFalse(guide.Verified);
            mm[corner] = 3000;
            guide.Observe(room, "walk", 1, 5, side, mm, 5);
            Assert.IsTrue(guide.Verified);
            Assert.IsFalse(guide.Reviewing);
        }

        [Test]
        public void MappedBarrierVetoesAnOtherwisePlausibleSide()
        {
            var room = Room();
            var barrier = Plane("barrier");
            barrier.Pose = new PoseF(.18f, 0, 0, 0, 0, -.70710678f, .70710678f);
            room.SetPlane(barrier);
            StringAssert.Contains("Left side", Pin(room).Cue);
            var guide = new ScanDepthGuide();
            guide.Observe(room, "walk", 1, 1, View(), Edge(false), 1);
            StringAssert.Contains("blocked", guide.Cue, "The only side with measured background is blocked");
            Assert.IsFalse(guide.Verified);
        }

        [Test]
        public void LostFramingReplacesMovementCueBeforeTheWearerHasShifted()
        {
            var room = Room();
            var guide = Pin(room);
            var view = View();
            view.Pose = new PoseF(0, 0, 0, 0, .38268343f, 0, .92387953f);
            guide.Observe(room, "walk", 1, 11, view, Returns(3000), 2);
            StringAssert.Contains("Centre the ring", guide.Cue);
            Assert.IsFalse(guide.Verified);
        }

        [Test]
        public void OpeningOutsideTheCentreButInsideTheReprojectedGridPreventsConfirmation()
        {
            var room = Room();
            var guide = Pin(room);
            var window = Plane("glass", "window");
            var pose = window.Pose;
            pose.X = 2.10f;
            window.Pose = pose;
            room.SetPlane(window);
            guide.Observe(room, "walk", 1, 11, View(.5f), Returns(3000), 2);
            Assert.IsTrue(guide.Reviewing);
            Assert.IsFalse(guide.Verified);
        }

        [Test]
        public void UnknownDepthAndUniformForegroundDoNotInventAnEdge()
        {
            var room = Room();
            var guide = new ScanDepthGuide();
            var mm = Edge(true);
            mm[22 * 64 + 30] = 0;
            guide.Observe(room, "walk", 1, 1, View(), mm, 1);
            Assert.IsNull(guide.Cue);
            guide.Observe(room, "walk", 1, 2, View(), Returns(2100), 2);
            Assert.IsNull(guide.Cue);
        }

        [Test]
        public void RetryKeepsOriginalSpotAndSkipOnlyMutesThatSpot()
        {
            var room = Room();
            var guide = Pin(room);
            var original = guide.Point;
            guide.Observe(room, "walk", 1, 11, View(-.1f, ns: 110), Returns(3060), 3);
            StringAssert.Contains("Left side", guide.Cue);
            guide.Retry(19);
            guide.Tick("walk", 1, true, 25);
            Assert.IsTrue(guide.Reviewing);
            Assert.AreEqual(original, guide.Point);
            guide.Observe(room, "walk", 1, 12, View(.5f, ns: 110), Returns(3000), 26);
            Assert.IsFalse(guide.Verified, "Replayed reading");
            guide.Skip(27);
            Assert.IsNull(guide.Cue);
            guide.Observe(room, "walk", 1, 13, View(), Returns(3060), 28);
            Assert.IsNull(guide.Cue);
            guide.Observe(room, "walk", 1, 14, View(.5f), Returns(3060), 29);
            Assert.IsTrue(guide.Reviewing);
            Assert.AreNotEqual(original, guide.Point);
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

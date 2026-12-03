// Where a detector's box is in the room, from the depth map its keyframe carried (DepthPlacement): the depth in the
// middle of the box, along the ray its centre makes. The map is a phone's ARCore depth image, upright with the picture.

using System;
using Companion.Capture;
using Companion.Perception.Detection;
using NUnit.Framework;

namespace Companion.Perception.Tests
{
    public class DepthPlacementTests
    {
        private const int FrameWidth = 1280;
        private const int FrameHeight = 720;

        // A 1280 x 720 picture, a 1000 pixel focal length, the principal point in the middle.
        private static readonly PinholeIntrinsics Pinhole = new PinholeIntrinsics(1000, 1000, 640, 360, FrameWidth, FrameHeight);

        /// A map of the given size whose value at (x, y) is <paramref name="millimetres"/>(x, y).
        private static FrameDepth Map(int width, int height, Func<int, int, int> millimetres)
        {
            var samples = new ushort[width * height];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++) samples[y * width + x] = FrameDepth.FromMillimetres(millimetres(x, y));
            }
            return new FrameDepth(width, height, samples, FrameDepth.ArCoreSource);
        }

        private static Detection2D Box(double centreX, double centreY, double width = 200, double height = 200)
        {
            return new Detection2D("chair", 0.9, centreX - width / 2, centreY - height / 2, width, height);
        }

        private static bool Place(FrameDepth depth, PoseF pose, Detection2D box, out DepthPlacement.Hit hit, double maxDistance = 8)
        {
            return DepthPlacement.TryPlace(depth, Pinhole, pose, box, FrameWidth, FrameHeight, maxDistance, out hit);
        }

        [Test]
        public void ABoxInTheMiddleOfAWall_IsPlacedAtTheWallsDepth()
        {
            FrameDepth wall = Map(160, 90, (x, y) => 2000);
            Assert.IsTrue(Place(wall, PoseF.Identity, Box(640, 360), out DepthPlacement.Hit hit));
            Assert.AreEqual(0.0, hit.Point.X, 1e-6);
            Assert.AreEqual(0.0, hit.Point.Y, 1e-6);
            Assert.AreEqual(2.0, hit.Point.Z, 1e-6);
            Assert.AreEqual(2.0, hit.Distance, 1e-6);
            Assert.AreEqual(2.0, hit.DepthMetres, 1e-9);
            Assert.AreEqual(-1.0, hit.Normal.Z, 1e-6, "the tag faces the camera");
            Assert.IsFalse(hit.WholeBox);
        }

        [Test]
        public void ABoxOffTheAxis_IsPlacedAtTheDepthAlongTheViewAxis_NotAlongTheRay()
        {
            FrameDepth wall = Map(160, 90, (x, y) => 2000);
            // 360 pixels right of the middle is 0.36 of the focal length; 200 above it is 0.2 up (the picture's v runs down).
            Assert.IsTrue(Place(wall, PoseF.Identity, Box(1000, 160), out DepthPlacement.Hit hit));
            Assert.AreEqual(0.72, hit.Point.X, 1e-6);
            Assert.AreEqual(0.4, hit.Point.Y, 1e-6);
            Assert.AreEqual(2.0, hit.Point.Z, 1e-6, "a flat wall is 2 m in front of the camera all over");
            Assert.AreEqual(2.0 * Math.Sqrt(1 + 0.36 * 0.36 + 0.2 * 0.2), hit.Distance, 1e-6, "the ray is longer than the depth");
        }

        [Test]
        public void TheCameraPose_PutsThePointInTheRoom()
        {
            FrameDepth wall = Map(160, 90, (x, y) => 2000);
            // The camera at (1, 2, 3), turned a quarter about +Y: it looks along +X.
            var pose = new PoseF(1f, 2f, 3f, 0f, 0.70710678f, 0f, 0.70710678f);
            Assert.IsTrue(Place(wall, pose, Box(640, 360), out DepthPlacement.Hit hit));
            Assert.AreEqual(3.0, hit.Point.X, 1e-4);
            Assert.AreEqual(2.0, hit.Point.Y, 1e-4);
            Assert.AreEqual(3.0, hit.Point.Z, 1e-4);
            Assert.AreEqual(-1.0, hit.Normal.X, 1e-4, "towards the camera, back along the way it looked");
        }

        [Test]
        public void ATagOnAnObject_IsMetAtTheObject_NotAtTheWallBehindIt()
        {
            // A wall 4 m away with a block 1.5 m away in its middle (columns 60-99, rows 30-59 of 160 x 90).
            FrameDepth room = Map(160, 90, (x, y) => x >= 60 && x <= 99 && y >= 30 && y <= 59 ? 1500 : 4000);

            Assert.IsTrue(Place(room, PoseF.Identity, Box(640, 360, 320, 240), out DepthPlacement.Hit onBlock));
            Assert.AreEqual(1.5, onBlock.DepthMetres, 1e-9, "the object, not the wall behind it");
            Assert.AreEqual(1.5, onBlock.Point.Z, 1e-6);

            Assert.IsTrue(Place(room, PoseF.Identity, Box(200, 100, 100, 100), out DepthPlacement.Hit onWall));
            Assert.AreEqual(4.0, onWall.DepthMetres, 1e-9);
        }

        [Test]
        public void ABoxHalfOnAnObject_TakesTheObjectsFront_NotTheWallBehindIt()
        {
            FrameDepth room = Map(160, 90, (x, y) => x >= 60 && x <= 99 && y >= 30 && y <= 59 ? 1500 : 4000);
            // Centred on the block's right edge: half its window is the block, half the wall.
            Assert.IsTrue(Place(room, PoseF.Identity, Box(800, 360), out DepthPlacement.Hit hit));
            Assert.AreEqual(1.5, hit.DepthMetres, 1e-9, "the nearer of the two, as the 30th percentile takes it");
        }

        [Test]
        public void AFewSpuriousNearSamples_DoNotPullTheTagToTheCamera()
        {
            // 5% of the samples are a wild 0.3 m, spread through the map.
            FrameDepth noisy = Map(160, 90, (x, y) => (y * 160 + x) % 20 == 0 ? 300 : 2000);
            Assert.IsTrue(Place(noisy, PoseF.Identity, Box(640, 360), out DepthPlacement.Hit hit));
            Assert.AreEqual(2.0, hit.DepthMetres, 1e-9);
        }

        [Test]
        public void AMiddleWithTooLittleMeasured_ReadsTheWholeBox()
        {
            // A big box whose middle is a hole (no data) in a wall 3 m away.
            FrameDepth holed = Map(160, 90, (x, y) => x >= 60 && x <= 99 && y >= 30 && y <= 59 ? 0 : 3000);
            Assert.IsTrue(Place(holed, PoseF.Identity, Box(640, 360, 800, 480), out DepthPlacement.Hit hit));
            Assert.IsTrue(hit.WholeBox, "the middle is mostly hole, so the box's other parts are read");
            Assert.AreEqual(3.0, hit.DepthMetres, 1e-9);
        }

        [Test]
        public void ABoxWithNoDepth_IsNotPlaced()
        {
            Assert.IsFalse(Place(Map(160, 90, (x, y) => 0), PoseF.Identity, Box(640, 360), out _), "nothing measured");
            // Four samples are fewer than the five a window needs, and a hole all round them is no box to read.
            FrameDepth sparse = Map(160, 90, (x, y) => (x == 80 || x == 81) && (y == 45 || y == 46) ? 2000 : 0);
            Assert.IsFalse(Place(sparse, PoseF.Identity, Box(640, 360), out _));
        }

        [Test]
        public void ADepthBeyondTheLimit_IsNotPlaced_AndTheLimitIsOnTheRaysLength()
        {
            FrameDepth far = Map(160, 90, (x, y) => 9000);
            Assert.IsFalse(Place(far, PoseF.Identity, Box(640, 360), out _), "9 m is farther than 8 m");
            Assert.IsTrue(Place(far, PoseF.Identity, Box(640, 360), out DepthPlacement.Hit allowed, 10));
            Assert.AreEqual(9.0, allowed.DepthMetres, 1e-9);

            // 7.8 m in front is inside the limit, but a ray 0.36 off the axis is 8.28 m long.
            FrameDepth edge = Map(160, 90, (x, y) => 7800);
            Assert.IsTrue(Place(edge, PoseF.Identity, Box(640, 360), out _));
            Assert.IsFalse(Place(edge, PoseF.Identity, Box(1000, 360), out _));
        }

        [Test]
        public void AMapOfAnotherSize_IsReadByFractionsOfThePicture()
        {
            // The same object at the same place in a 16 x 9 map and a 160 x 90 one.
            Func<int, int, int> block(int scale) => (x, y) => x >= 6 * scale && x <= 9 * scale + scale - 1 && y >= 3 * scale && y <= 5 * scale + scale - 1 ? 1500 : 4000;
            Assert.IsTrue(Place(Map(16, 9, block(1)), PoseF.Identity, Box(640, 360, 320, 240), out DepthPlacement.Hit small));
            Assert.IsTrue(Place(Map(160, 90, block(10)), PoseF.Identity, Box(640, 360, 320, 240), out DepthPlacement.Hit large));
            Assert.AreEqual(1.5, small.DepthMetres, 1e-9);
            Assert.AreEqual(1.5, large.DepthMetres, 1e-9);
        }

        [Test]
        public void ABoxAtTheEdgeOfThePicture_IsReadWithinTheMap()
        {
            FrameDepth wall = Map(160, 90, (x, y) => 2500);
            Assert.IsTrue(Place(wall, PoseF.Identity, Box(20, 20, 60, 60), out DepthPlacement.Hit corner));
            Assert.AreEqual(2.5, corner.DepthMetres, 1e-9);
            Assert.IsTrue(Place(wall, PoseF.Identity, Box(1270, 710, 40, 40), out DepthPlacement.Hit far));
            Assert.AreEqual(2.5, far.DepthMetres, 1e-9);
        }

        [Test]
        public void ABadPinholeOrPoseOrMap_IsNotPlaced()
        {
            FrameDepth wall = Map(160, 90, (x, y) => 2000);
            Assert.IsFalse(DepthPlacement.TryPlace(wall, default, PoseF.Identity, Box(640, 360), FrameWidth, FrameHeight, 8, out _), "no pinhole");
            Assert.IsFalse(DepthPlacement.TryPlace(wall, Pinhole, new PoseF(0f, 0f, 0f, 0f, 0f, 0f, 0f), Box(640, 360), FrameWidth, FrameHeight, 8, out _), "no rotation");
            Assert.IsFalse(DepthPlacement.TryPlace(null, Pinhole, PoseF.Identity, Box(640, 360), FrameWidth, FrameHeight, 8, out _), "no map");
            Assert.IsFalse(DepthPlacement.TryPlace(wall, Pinhole, PoseF.Identity, Box(640, 360), 0, FrameHeight, 8, out _), "no frame");
        }

        [Test]
        public void ADepthHit_IsNamedAsTheSidecarNamesIt()
        {
            Assert.AreEqual("depth", DepthPlacement.PlacementWord);
        }
    }
}

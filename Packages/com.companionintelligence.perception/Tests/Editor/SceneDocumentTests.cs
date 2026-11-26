// The scan extras v2 document of a capture session: keyframes as frames, tracks as objects, the runtime's planes, and
// the schema they must meet.

using System.Linq;
using Companion.Capture;
using Companion.Perception.Detection;
using Companion.Perception.Extras;
using Companion.Perception.Scene;
using Companion.Perception.Tracking;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Companion.Perception.Tests
{
    public class SceneDocumentTests
    {
        private const string Created = "2026-11-25T21:00:00.0000000Z";
        private const string Updated = "2026-11-25T21:05:00.0000000Z";

        [TestCase(PlaneClasses.Floor, "floor", "FLOOR")]
        [TestCase(PlaneClasses.Ceiling, "ceiling", "CEILING")]
        [TestCase(PlaneClasses.WallFace, "wall", "WALL_FACE")]
        [TestCase(PlaneClasses.InnerWallFace, "wall", "WALL_FACE")]
        [TestCase(PlaneClasses.InvisibleWallFace, "invisible wall", "INVISIBLE_WALL_FACE")]
        [TestCase(PlaneClasses.WallFace | PlaneClasses.WallArt, "wall art", "WALL_ART")]
        [TestCase(PlaneClasses.DoorFrame, "door", "DOOR_FRAME")]
        [TestCase(PlaneClasses.WindowFrame, "window", "WINDOW_FRAME")]
        [TestCase(PlaneClasses.Table, "table", "TABLE")]
        [TestCase(PlaneClasses.Couch, "couch", "COUCH")]
        [TestCase(PlaneClasses.Seat, "chair", "OTHER")]
        [TestCase(PlaneClasses.Other, "other", "OTHER")]
        [TestCase(PlaneClasses.None, "other", "OTHER")]
        public void APlanesClassification_IsATagAndAMetaLabel(uint classes, string tag, string semantic)
        {
            ScanPlane plane = SceneDocument.Plane("1", classes, PoseF.Identity, 2, 3, null);
            Assert.AreEqual(tag, plane.Label);
            Assert.AreEqual(semantic, plane.Semantic);
        }

        [Test]
        public void TheBits_AreARFoundations()
        {
            // AR Foundation 6.7.1, UnityEngine.XR.ARSubsystems.PlaneClassifications.
            Assert.AreEqual(1u, PlaneClasses.Ceiling);
            Assert.AreEqual(4u, PlaneClasses.Floor);
            Assert.AreEqual(16u, PlaneClasses.WallFace);
            Assert.AreEqual(256u, PlaneClasses.Table);
            Assert.AreEqual(1u << 31, PlaneClasses.Other);
        }

        [Test]
        public void AKeyframe_IsAFrameWithItsServerPathAndPinhole()
        {
            var pose = new PoseF(1, 1.5f, 2, 0, 0.7071068f, 0, 0.7071068f);
            ScanFrame frame = SceneDocument.Frame("sess-9", 3, Created, pose, new PinholeIntrinsics(900, 900, 640, 360, 1280, 720));
            Assert.AreEqual("kf-00003", frame.Id);
            Assert.AreEqual("sessions/sess-9/keyframes/kf-00003.jpg", frame.Image);
            Assert.AreEqual(Created, frame.TimestampUtc);
            Assert.AreEqual(new Vec3(1, 1.5, 2), frame.Pose.Position);
            Assert.AreEqual(900.0, frame.Intrinsics.Fx);
            Assert.AreEqual(720, frame.Intrinsics.Height);
            Assert.IsNull(SceneDocument.Frame("sess-9", 4, Created, pose, null).Intrinsics, "no pinhole, no intrinsics");
        }

        [Test]
        public void TheDocument_HoldsFramesObjectsAndPlanes_AndMeetsTheSchema()
        {
            var table = new TrackTable();
            var cup = new Detection2D("a coffee cup", 0.8, 100, 100, 40, 40);
            table.Update(1.0, new[] { DetectionRay.ToDetection3D(cup, 640, 480, new Vec3(0.5, 0.8, 1.5), new Vec3(0, 1, 0), "kf-00000") });

            ScanFrame frame = SceneDocument.Frame("sess-1", 0, Created, PoseF.Identity, new PinholeIntrinsics(500, 500, 320, 240, 640, 480));
            ScanPlane floor = SceneDocument.Plane("abc", PlaneClasses.Floor, PoseF.Identity, 4, 3,
                                                  new[] { new Vec3(-2, 0, -1.5), new Vec3(2, 0, -1.5), new Vec3(2, 0, 1.5), new Vec3(-2, 0, 1.5) });
            var device = new ScanDevice { Model = "Quest 3", Os = "Horizon OS", App = "Companion Scan", AppVersion = "0.1.0" };

            ScanExtras extras = SceneDocument.Build("sess-1", Created, Updated, device, new[] { frame }, table, new[] { floor });
            Assert.AreEqual("sess-1", extras.Space.Id);
            Assert.AreEqual(ScanSpace.UnityWorldFrame, extras.Space.Frame);
            Assert.AreEqual(1, extras.Frames.Count);
            Assert.AreEqual(1, extras.Objects.Count);
            Assert.AreEqual("cup", extras.Objects[0].Label.Tag);
            Assert.AreEqual("plane-abc", extras.Planes[0].Id);
            Assert.AreEqual(4, extras.Planes[0].Boundary.Count);
            Assert.IsNotNull(extras.Bounds);

            JObject written = ExtrasWriter.Write(extras);
            var errors = MiniSchema.Validate(written, JObject.Parse(TestPaths.ReadSchema()));
            CollectionAssert.IsEmpty(errors, string.Join("; ", errors));

            ExtrasReadResult read = ExtrasReader.Read(written.ToString());
            Assert.IsTrue(read.Success, string.Join("; ", read.Warnings));
            Assert.AreEqual(1, read.Extras.Objects.Count, "it reads back");
            Assert.AreEqual(1, read.Extras.Planes.Count);
        }

        [Test]
        public void ASessionId_IsRequired()
        {
            Assert.Throws<System.ArgumentException>(() => SceneDocument.Build("", Created, Updated, null, null, null, null));
        }

        [Test]
        public void NonFiniteSizesAndPoints_AreLeftOut()
        {
            ScanPlane plane = SceneDocument.Plane("x", PlaneClasses.Table, PoseF.Identity, double.NaN, 1,
                                                  new[] { new Vec3(double.NaN, 0, 0), new Vec3(1, 0, 0) });
            Assert.AreEqual(0.0, plane.Size.Value.X);
            Assert.AreEqual(1, plane.Boundary.Count);
            Assert.AreEqual(1, plane.Boundary.Count(p => p.IsFinite));
        }
    }
}

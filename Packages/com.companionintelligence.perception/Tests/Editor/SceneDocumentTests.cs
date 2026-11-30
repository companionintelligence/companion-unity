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
        public void AnArFoundationPlane_TakesTheExtrasConvention_NormalOnZ()
        {
            // AR Foundation: a floor's normal is its pose's +Y, its extents on x and z, its centre in plane space (x, z).
            ScanPlane floor = SceneDocument.PlaneFromArFoundation("f", PlaneClasses.Floor, PoseF.Identity, new Vec2(0.25, 0.5), 4, 3, null);
            var q = new Quat(floor.Pose.Rotation.X, floor.Pose.Rotation.Y, floor.Pose.Rotation.Z, floor.Pose.Rotation.W);
            Vec3 z = SceneMath.Rotate(q, new Vec3(0, 0, 1));
            Assert.AreEqual(1.0, z.Y, 1e-6, "the pose's +Z is the plane's normal (up for a floor)");
            Vec3 y = SceneMath.Rotate(q, new Vec3(0, 0, 0) + new Vec3(0, 1, 0));
            Assert.AreEqual(-1.0, y.Z, 1e-6, "the pose's +Y is AR Foundation's -Z");
            Assert.AreEqual(new Vec2(0.25, -0.5), floor.Center.Value, "the centre (x, z) is (x, -z) on the new axes");
            Assert.AreEqual(new Vec2(4, 3), floor.Size.Value);
            Assert.AreEqual("floor", floor.Label);
        }

        [Test]
        public void TheTagBooksObjects_BecomeExtrasObjects_WithTheirSources()
        {
            var book = new Tagging.TagBook();
            book.ObserveTrack(4, "cup", 0.7, new Vec3(0.5, 0.8, 1.5), new Vec3(0, 1, 0), new Tagging.VisionSighting { Score = 0.7 });
            book.SetVolume("V-1", "table", "TABLE", new OrientedBox(new Vec3(1, 0.4, 2), Quat.Identity, new Vec3(1.2, 0.8, 0.6)), 0);
            book.AddUser("u1", "kettle", new Vec3(0, 1, 0), null, 0, Created);
            book.Rename("track-4", "mug", Created);
            var objects = book.Listed().Select(item => SceneDocument.ObjectFromTag(item, "sess-1")).ToList();

            Assert.AreEqual("sess-1-track-4", objects[0].Id);
            Assert.AreEqual(ObjectSource.Manual, objects[0].Source, "a person renamed it");
            Assert.AreEqual("mug", objects[0].Label.Text);
            Assert.AreEqual("cup", (string)objects[0].Unknown["ai_label"]);
            Assert.AreEqual("anchor-V-1", objects[1].Id);
            Assert.AreEqual(ObjectSource.Device, objects[1].Source);
            Assert.AreEqual("V-1", objects[1].AnchorUuid);
            Assert.AreEqual(1.2, objects[1].Bounds.Size.X, 1e-9);
            Assert.AreEqual(0.8, objects[1].Bounds.Size.Y, 1e-9);
            Assert.AreEqual(0.6, objects[1].Bounds.Size.Z, 1e-9);
            Assert.AreEqual(ObjectSource.Manual, objects[2].Source);
            Assert.AreEqual("sess-1-user-u1", objects[2].Id);

            ScanExtras extras = SceneDocument.BuildWithObjects("sess-1", Created, Updated, null, null, objects, null);
            JObject written = ExtrasWriter.Write(extras);
            var errors = MiniSchema.Validate(written, JObject.Parse(TestPaths.ReadSchema()));
            CollectionAssert.IsEmpty(errors, string.Join("; ", errors));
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

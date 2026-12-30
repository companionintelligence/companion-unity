using Companion.Capture;
using Companion.Perception.Export;
using Companion.Perception.Scene;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Companion.Perception.Tests
{
    public sealed class MeasuredFloorSyncTests
    {
        private static readonly Vec2[] Square = { new Vec2(-2, -2), new Vec2(2, -2), new Vec2(2, 2), new Vec2(-2, 2) };
        private static readonly Vec3 Down = new Vec3(0, -1, 0);
        private static Vec3 From(double x, double z = 0) => ScanCoordinates.Point(new Vec3(x, 1.7, z));
        private static ScenePlaneRecord Floor(string id = "p", Vec2[] polygon = null) =>
            ScenePlaneRecord.FromUnity(id, PlaneClasses.Floor, "horizontal-up", PoseF.Identity, polygon ?? Square);
        private static SceneGraph Room()
        {
            var graph = new SceneGraph();
            graph.SetPlane(Floor());
            graph.FloorSync.Track(true, 3);
            return graph;
        }

        private static JToken Exported(SceneGraph graph, bool include = true) =>
            ScanExport.Build(new ScanExportInput
            {
                Scene = graph, ScanName = "floor", SessionId = "session", IncludeFloorSync = include,
            }).Sidecar["sceneGraph"];

        private static void Pair(SceneGraph graph)
        {
            Assert.IsTrue(graph.FloorSync.TryMark(From(0.5, 0.25), Down, out string reason), reason);
            Assert.IsTrue(graph.FloorSync.TryMark(From(0.5, 1.25), Down, out reason), reason);
        }

        private static void Absent(JToken graph)
        {
            Assert.IsNull(graph["syncAnchor"]);
            Assert.IsNull(graph["syncTarget"]);
        }

        [Test]
        public void MeasuredPair_ExportsTheSameScanAxesAsKeyframesAndAllPlaneEpochs()
        {
            var scene = Room();
            scene.SetPlane(ScenePlaneRecord.FromUnity("w", PlaneClasses.WallFace, "vertical",
                new PoseF(0, 1, 2, -.70710678f, 0, 0, .70710678f), Square));
            Pair(scene);
            Absent(Exported(scene, include: false)); // a live checkpoint is not the sealed scan
            var g = Exported(scene);
            Assert.AreEqual("meta-openxr", (string)g["source"]);
            Assert.AreEqual(3, (int)g["epoch"]);
            foreach (var p in g["planes"]) Assert.AreEqual(3, (int)p["epoch"]);
            var anchor = g["syncAnchor"];
            Assert.AreEqual("Sync point", (string)anchor["label"]);
            Assert.AreEqual(3, (int)anchor["epoch"]);
            Assert.AreEqual(.5, (double)anchor["position"]["x"]);
            Assert.AreEqual(0, (double)anchor["position"]["y"]);
            Assert.AreEqual(-.25, (double)anchor["position"]["z"]);
            Assert.AreEqual(-1, (double)anchor["forward"]["z"]);
            Assert.AreEqual(-1.25, (double)g["syncTarget"]["z"]);
        }

        [Test]
        public void UndoRetakeAndBaseline_ExactlySixtyCentimetresIsEnough()
        {
            var scene = Room();
            var marks = scene.FloorSync;
            Assert.IsTrue(marks.TryMark(From(0), Down, out _));
            Assert.IsFalse(marks.TryMark(From(.5999), Down, out _));
            Assert.AreEqual(1, marks.Count);
            Absent(Exported(scene));
            Assert.IsTrue(marks.TryMark(From(.6), Down, out _));
            Assert.IsFalse(marks.TryMark(From(1), Down, out _));
            Assert.AreEqual(1, (int)Exported(scene)["syncAnchor"]["forward"]["x"]);
            marks.Undo();
            Assert.AreEqual(1, marks.Count);
            Assert.IsTrue(marks.TryPoint(0, out _));
            Assert.IsFalse(marks.TryPoint(1, out _));
            Absent(Exported(scene));
            Assert.IsTrue(marks.TryMark(From(-1), Down, out _));
            Assert.AreEqual(-1, (int)Exported(scene)["syncAnchor"]["forward"]["x"]);
            marks.Reset();
            Assert.AreEqual(0, marks.Count);
            Absent(Exported(scene));
        }

        [Test]
        public void NoFloor_OrTable_OrEstimatedPlane_OrDegenerateBoundary_CannotClaimAMark()
        {
            var scene = new SceneGraph();
            scene.FloorSync.Track(true, 0);
            Assert.IsFalse(scene.FloorSync.TryMark(From(0), Down, out _));
            scene.SetPlane(ScenePlaneRecord.FromUnity("table", PlaneClasses.Table, "horizontal-up", PoseF.Identity, Square));
            Assert.IsFalse(scene.FloorSync.TryMark(From(0), Down, out _));
            var estimated = Floor();
            estimated.RawSemanticLabel = null;
            scene.SetPlane(estimated);
            Assert.IsFalse(scene.FloorSync.TryMark(From(0), Down, out _));
            scene.SetPlane(Floor(polygon: new [] { new Vec2(-2, 0), new Vec2(1, 0), new Vec2(2, 0) }));
            Assert.IsFalse(scene.FloorSync.TryMark(From(0), Down, out _));
            Absent(Exported(scene));
        }

        [Test]
        public void Contour_BothHitsMustBeInsideTheSameConcaveFloor()
        {
            var scene = Room();
            scene.SetPlane(Floor(polygon: new [] { new Vec2(-2,-2), new Vec2(2,-2), new Vec2(2,0),
                new Vec2(0,0), new Vec2(0,2), new Vec2(-2,2) }));
            var sync = scene.FloorSync;
            Assert.IsFalse(sync.TryMark(From(1, 1), Down, out _));
            Assert.IsTrue(sync.TryMark(From(-1, 1), Down, out _));
            Assert.IsFalse(sync.TryMark(From(1, 1), Down, out _));
            scene.SetPlane(Floor("different"));
            Assert.IsFalse(sync.TryMark(From(1, 1), Down, out _));
            Assert.IsTrue(sync.TryMark(From(-1, 2), Down, out _), "measured boundary");
        }

        [Test]
        public void SlantedRay_RotatedRaisedFloor_StaysInTheSameFrameAsTheCamera()
        {
            var scene = Room();
            scene.SetPlane(ScenePlaneRecord.FromUnity("p", PlaneClasses.Floor, "horizontal-up",
                new PoseF(3, .25f, 2, 0, .70710678f, 0, .70710678f),
                new [] { new Vec2(-2, -.5), new Vec2(2, -.5), new Vec2(2, .5), new Vec2(-2, .5) }));
            var sync = scene.FloorSync;
            Assert.IsFalse(sync.TryMark(From(4, 2), Down, out _));
            Assert.IsTrue(sync.TryHit(From(3, 1), ScanCoordinates.Point(new Vec3(0,-1.45,2)), out Vec3 hit, out _));
            Assert.AreEqual(3, hit.X, 1e-6);
            Assert.AreEqual(.25, hit.Y, 1e-6);
            Assert.AreEqual(-3, hit.Z, 1e-6);
            Assert.AreEqual(0, sync.Count, "preview does not place a mark");
            Assert.IsTrue(sync.TryMark(From(3, 1), Down, out _));
            Assert.IsTrue(sync.TryMark(From(3, 1), ScanCoordinates.Point(new Vec3(0,-1.45,2)), out _));
            Assert.AreEqual(.25, (double)Exported(scene)["syncTarget"]["y"]);
        }

        [Test]
        public void InvalidAndUpwardRays_CannotCreateMarks()
        {
            var sync = Room().FloorSync;
            Assert.IsFalse(sync.TryMark(From(double.NaN), Down, out _));
            Assert.IsFalse(sync.TryMark(From(0), new Vec3(1,0,0), out _));
            Assert.IsFalse(sync.TryMark(From(0), -Down, out _));
            Assert.IsFalse(sync.TryMark(new Vec3(0,-1,0), Down, out _));
            Assert.IsFalse(sync.TryMark(From(0), new Vec3(0,double.NegativeInfinity,0), out _));
            Assert.AreEqual(0, sync.Count);
        }

        [TestCase(true, 4)]
        [TestCase(false, 3)]
        [TestCase(false, 4)]
        public void TrackingChangeOrLoss_ClearsPairAndRequiresFreshFloor(bool tracked, int epoch)
        {
            var scene = Room();
            Pair(scene);
            scene.FloorSync.Track(tracked, epoch);
            Assert.AreEqual(0, scene.FloorSync.Count);
            Absent(Exported(scene));
            scene.FloorSync.Track(true, epoch);
            Assert.IsFalse(scene.FloorSync.TryMark(From(0), Down, out _));
            scene.SetPlane(Floor());
            Pair(scene);
            Assert.AreEqual(epoch, (int)Exported(scene)["syncAnchor"]["epoch"]);
        }

        [Test]
        public void MovedContourOrRemovedFloor_InvalidatesThePairBeforeExport()
        {
            var scene = Room();
            Pair(scene);
            scene.SetPlane(Floor(polygon: new [] { new Vec2(-2,-2),new Vec2(2,-2),new Vec2(2,1),new Vec2(-2,1) }));
            Absent(Exported(scene));
            Assert.AreEqual(0, scene.FloorSync.Count);
            scene.SetPlane(Floor());
            Pair(scene);
            scene.Remove("p");
            scene.SetPlane(Floor());
            Absent(Exported(scene));
        }

        [Test]
        public void InterruptedTracking_CannotAcceptAnUpdateFromAnUntrackedFrame()
        {
            var scene = Room();
            Pair(scene);
            scene.FloorSync.Track(false, 3);
            scene.SetPlane(Floor());
            scene.FloorSync.Track(true, 3);
            Assert.IsFalse(scene.FloorSync.TryMark(From(0), Down, out _));
            scene.SetPlane(Floor());
            Pair(scene);
            Assert.AreEqual(2, scene.FloorSync.Count);
        }

        [Test]
        public void ARFoundationExtent_IsNotAMeasuredContourEvenWithFourCornersAndAFloorLabel()
        {
            var scene = Room();
            scene.SetPlane(ScenePlaneRecord.FromUnity("p", PlaneClasses.Floor, "horizontal-up", PoseF.Identity,
                Square, hasBoundaryVertices: false));
            Assert.IsFalse(scene.FloorSync.TryMark(From(0), Down, out _));
            JToken graph = Exported(scene);
            Absent(graph);
            Assert.AreEqual("extent", (string)graph["planes"][0]["boundary"]);
            scene.SetPlane(Floor());
            Pair(scene);
            Assert.IsNotNull(Exported(scene)["syncAnchor"]);
        }

        [Test]
        public void NoAnchorForAPartialOrSynthesizedContourOrMixedRoom()
        {
            var scene = Room();
            scene.SetPlane(Floor(polygon: new [] { new Vec2(-2,-2),new Vec2(2,-2),new Vec2(double.NaN,1),
                new Vec2(2,1),new Vec2(-2,1) }));
            Assert.IsFalse(scene.FloorSync.TryMark(From(0), Down, out _));
            scene.SetPlane(Floor());
            Pair(scene);
            var wall = ScenePlaneRecord.FromUnity("w", PlaneClasses.WallFace, "vertical",
                new PoseF(0, 1, 2, -.70710678f, 0, 0, .70710678f), Square);
            wall.Epoch = 5;
            scene.SetPlane(wall);
            Absent(Exported(scene));
            Assert.AreEqual(0, scene.FloorSync.Count);
            Assert.AreEqual(5, (int)Exported(scene)["planes"][1]["epoch"]);
        }

        [Test]
        public void ConflictingEpochAndNonOpenXRSource_AreNeverRelabelled()
        {
            var scene = Room();
            Pair(scene);
            scene.Planes[0].Epoch = 8;
            Absent(Exported(scene));
            Assert.AreEqual(8, (int)Exported(scene)["planes"][0]["epoch"]);
            scene.SetPlane(Floor());
            scene.Source = SceneGraph.ArKitSource;
            Assert.IsFalse(scene.FloorSync.TryMark(From(0), Down, out _));
        }
    }
}

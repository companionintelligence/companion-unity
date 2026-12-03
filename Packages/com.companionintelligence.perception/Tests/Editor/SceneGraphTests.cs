// The room's scene in the contract's convention (Companion-Scan's ScenePlane, SceneVolume, SceneMesh): Unity's
// left-handed world mirrored into the scan frame (x, y, -z), a plane's normal on its pose's +Y with its outline in the
// pose's own x and z, volumes made upright, meshes with glTF's winding, and the sidecar's sceneGraph summary.

using System;
using System.Collections.Generic;
using System.Linq;
using Companion.Capture;
using Companion.Perception.Scene;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Companion.Perception.Tests
{
    public class SceneGraphTests
    {
        private static readonly Vec2[] Square = { new Vec2(-1, -0.5), new Vec2(1, -0.5), new Vec2(1, 0.5), new Vec2(-1, 0.5) };

        private static void Near(Vec3 expected, Vec3 actual, string what, double tolerance = 1e-5)
        {
            Assert.AreEqual(expected.X, actual.X, tolerance, what + " x");
            Assert.AreEqual(expected.Y, actual.Y, tolerance, what + " y");
            Assert.AreEqual(expected.Z, actual.Z, tolerance, what + " z");
        }

        private static Quat RotationOf(PoseF pose) => new Quat(pose.Qx, pose.Qy, pose.Qz, pose.Qw);

        private static Vec3 PositionOf(PoseF pose) => new Vec3(pose.X, pose.Y, pose.Z);

        [Test]
        public void AFloor_IsMirroredIntoTheScanFrame_WithItsOutlineInItsOwnXZ()
        {
            var pose = new PoseF(0.5f, 0f, 2f, 0f, 0f, 0f, 1f);
            ScenePlaneRecord floor = ScenePlaneRecord.FromUnity("p1", PlaneClasses.Floor, "horizontal-up", pose, Square);

            Assert.AreEqual("floor", floor.SemanticLabel);
            Assert.AreEqual("FLOOR", floor.RawSemanticLabel);
            Assert.AreEqual("horizontal", floor.Orientation);
            Near(new Vec3(0.5, 0, -2), PositionOf(floor.Pose), "the position's z is mirrored");
            Assert.AreEqual(2.0, floor.AreaM2, 1e-9);
            Assert.AreEqual(4, floor.Polygon.Count);
            Assert.AreEqual(new Vec2(-1, 0.5), floor.Polygon[0], "a point (x, z) of the outline is (x, -z) in the mirrored plane");
            Near(new Vec3(-0.5, 0, -1.5), floor.Outline[0], "Unity (-0.5, 0, 1.5) in the scan frame");
            Near(new Vec3(0, 1, 0), SceneMath.Rotate(RotationOf(floor.Pose), new Vec3(0, 1, 0)), "the normal stays on +Y");
        }

        [Test]
        public void AWall_KeepsItsNormal_AndItsPolygonLandsOnItsOutline()
        {
            // A wall facing Unity's -X: the plane's +Y turned 90° about Z, at (2, 1.2, 1).
            Quat turn = SceneMath.AxisAngle(new Vec3(0, 0, 1), 90);
            var pose = new PoseF(2f, 1.2f, 1f, (float)turn.X, (float)turn.Y, (float)turn.Z, (float)turn.W);
            ScenePlaneRecord wall = ScenePlaneRecord.FromUnity("w1", PlaneClasses.WallFace, null, pose, Square);

            Assert.AreEqual("wall", wall.SemanticLabel);
            Assert.AreEqual("vertical", wall.Orientation, "from the normal when AR Foundation gives no alignment");
            Vec3 unityNormal = SceneMath.Rotate(turn, new Vec3(0, 1, 0));
            Near(ScanCoordinates.Point(unityNormal), SceneMath.Rotate(RotationOf(wall.Pose), new Vec3(0, 1, 0)), "the scan frame's normal is Unity's, mirrored");
            for (int i = 0; i < wall.Polygon.Count; i++)
            {
                Vec3 fromPolygon = SceneMath.Transform(PositionOf(wall.Pose), RotationOf(wall.Pose), new Vec3(wall.Polygon[i].X, 0, wall.Polygon[i].Y));
                Near(wall.Outline[i], fromPolygon, "point " + i + ": the pose applied to the polygon gives the outline", 1e-4);
            }
        }

        [Test]
        public void TheSummary_IsTheSidecarsSceneGraph()
        {
            var graph = new SceneGraph();
            graph.SetPlane(ScenePlaneRecord.FromUnity("f", PlaneClasses.Floor, "horizontal-up", new PoseF(0, 0.02f, 0, 0, 0, 0, 1), Square));
            graph.SetPlane(ScenePlaneRecord.FromUnity("c", PlaneClasses.Ceiling, "horizontal-down", new PoseF(0, 2.5f, 0, 1, 0, 0, 0), Square));
            graph.SetVolume(SceneVolumeRecord.FromUnity("v", BoxClasses.Table, new PoseF(1, 0.4f, 1, 0, 0, 0, 1), new Vec3(1.2, 0.8, 0.6)));
            var unityMesh = new float[] { 0, 0, 0, 1, 0, 0, 0, 0, 1 };
            graph.SetMesh(SceneMeshRecord.FromUnity("m", "GLOBAL_MESH", PoseF.Identity, unityMesh, new[] { 0, 1, 2 }));

            JObject summary = graph.SummaryJson(new[] { "XR_FB_scene" }, true, false);
            Assert.AreEqual(1, (int)summary["version"]);
            Assert.AreEqual("meta-openxr", (string)summary["source"]);
            Assert.AreEqual(0.02, (double)summary["floorY"], 1e-9);
            Assert.AreEqual(2.5, (double)summary["ceilingY"], 1e-9);
            CollectionAssert.AreEqual(new[] { "XR_FB_scene" }, summary["enabledFeatures"].Select(t => (string)t));
            Assert.AreEqual(2, ((JArray)summary["planes"]).Count);
            Assert.IsTrue((bool)summary["roomSetup"]["offered"]);
            Assert.IsFalse((bool)summary["roomSetup"]["started"]);

            JObject plane = (JObject)summary["planes"][0];
            CollectionAssert.IsSubsetOf(new[] { "id", "semanticLabel", "rawSemanticLabel", "orientation", "pose", "polygon", "outline", "areaM2", "source" },
                                        plane.Properties().Select(p => p.Name).ToArray());
            Assert.AreEqual(2, ((JArray)plane["polygon"][0]).Count, "polygon points are [x, z]");
            Assert.AreEqual(3, ((JArray)plane["outline"][0]).Count, "outline points are [x, y, z]");
            Assert.IsNotNull(plane["pose"]["rotation"]["w"]);

            JObject volume = (JObject)summary["volumes"][0];
            Assert.AreEqual("table", (string)volume["semanticLabel"]);
            Assert.AreEqual("TABLE", (string)volume["rawSemanticLabel"]);
            Assert.AreEqual(-1.0, (double)volume["center"]["z"], 1e-9, "the volume's centre is in the scan frame");
            Assert.AreEqual(0.8, (double)volume["size"]["y"], 1e-9);

            JObject mesh = (JObject)summary["meshes"][0];
            Assert.IsNull((string)mesh["semanticLabel"], "Meta's room mesh has no class");
            Assert.AreEqual("GLOBAL_MESH", (string)mesh["rawSemanticLabel"]);
            Assert.AreEqual(3, (int)mesh["vertexCount"]);
            Assert.AreEqual(1, (int)mesh["triangleCount"]);
            Assert.IsNull(mesh["positions"], "no vertices in the sidecar");
            Assert.IsNotNull(mesh["boundsLocal"]["max"]);

            Assert.IsTrue(graph.Remove("v"));
            Assert.AreEqual(0, graph.Volumes.Count);
            Assert.IsFalse(graph.Remove("v"));
        }

        [Test]
        public void EveryRecord_NamesTheRuntimeThatReportedIt()
        {
            var graph = new SceneGraph();
            Assert.AreEqual(SceneGraph.MetaOpenXrSource, graph.Source, "Meta's until the recorder knows the loader, as every scan was");
            graph.Source = SceneGraph.ArKitSource;
            graph.SetPlane(ScenePlaneRecord.FromUnity("f", PlaneClasses.Floor, "horizontal-up", PoseF.Identity, Square));
            graph.SetVolume(SceneVolumeRecord.FromUnity("v", BoxClasses.Table, new PoseF(1, 0.4f, 1, 0, 0, 0, 1), new Vec3(1.2, 0.8, 0.6)));
            graph.SetMesh(SceneMeshRecord.FromUnity("m", "GLOBAL_MESH", PoseF.Identity, new float[] { 0, 0, 0, 1, 0, 0, 0, 0, 1 }, new[] { 0, 1, 2 }));

            JObject summary = graph.SummaryJson(null, false, false);
            Assert.AreEqual("arkit", (string)summary["source"]);
            foreach (string kind in new[] { "planes", "volumes", "meshes" })
            {
                Assert.AreEqual("arkit", (string)summary[kind][0]["source"], kind);
            }
        }

        [TestCase("UnityEngine.XR.ARKit.ARKitLoader", "arkit", TestName = "AnIPhonesLoader_IsARKit")]
        [TestCase("UnityEngine.XR.ARCore.ARCoreLoader", "arcore", TestName = "AnAndroidPhonesLoader_IsARCore")]
        [TestCase("UnityEngine.XR.OpenXR.OpenXRLoader", "meta-openxr", TestName = "AQuestsLoader_IsMetaOpenXR")]
        [TestCase("UnityEngine.XR.Simulation.SimulationLoader", null, TestName = "AnotherLoader_NamesNoSource")]
        [TestCase(null, null, TestName = "NoLoader_NamesNoSource")]
        public void TheActiveLoader_NamesTheScenesSource(string loader, string source)
        {
            Assert.AreEqual(source, SceneGraph.SourceForLoader(loader));
        }

        [Test]
        public void AMeshKeepsItsFrontFaces_WhenMirrored()
        {
            // Unity: a triangle in y = 0 whose front (clockwise seen from above, Unity's rule) faces +Y.
            var vertices = new float[] { 0, 0, 0, 0, 0, 1, 1, 0, 0 };
            SceneMeshRecord mesh = SceneMeshRecord.FromUnity("m", null, PoseF.Identity, vertices, new[] { 0, 1, 2 });
            CollectionAssert.AreEqual(new float[] { 0, 0, 0, 0, 0, -1, 1, 0, 0 }, mesh.Positions, "z negated");
            CollectionAssert.AreEqual(new uint[] { 0, 2, 1 }, mesh.Indices, "two indices swapped");
            // glTF: counter-clockwise is the front. (b - a) x (c - a) must point up, where the Unity face pointed.
            Vec3 a = V(mesh.Positions, 0), b = V(mesh.Positions, 2), c = V(mesh.Positions, 1);
            Vec3 normal = Cross(b - a, c - a);
            Assert.Greater(normal.Y, 0, "the face still points up");
            Near(new Vec3(0, 0, -1), mesh.BoundsMin, "bounds in the mesh's own frame");
            Near(new Vec3(1, 0, 0), mesh.BoundsMax, "bounds max");
            Assert.AreEqual(0, SceneMeshRecord.FromUnity("x", null, PoseF.Identity, vertices, new[] { 0, 1, 7 }).TriangleCount, "a triangle naming no vertex is dropped");
        }

        private static Vec3 V(float[] p, int i) => new Vec3(p[i * 3], p[i * 3 + 1], p[i * 3 + 2]);

        private static Vec3 Cross(Vec3 u, Vec3 v) => new Vec3(u.Y * v.Z - u.Z * v.Y, u.Z * v.X - u.X * v.Z, u.X * v.Y - u.Y * v.X);

        [Test]
        public void AVolumeWithZUp_IsMadeUpright_AndKeepsItsCorners()
        {
            // A box whose own +Z points up (Meta scene volumes are z-up in their anchor's frame): 90° about X.
            Quat zUp = SceneMath.AxisAngle(new Vec3(1, 0, 0), -90);
            Assert.AreEqual(1.0, SceneMath.Rotate(zUp, new Vec3(0, 0, 1)).Y, 1e-9, "this rotation turns +Z up");
            var box = new OrientedBox(new Vec3(1, 0.5, 2), zUp, new Vec3(1.2, 0.6, 1.0));
            OrientedBox upright = box.Upright();

            Near(new Vec3(1.2, 1.0, 0.6), upright.Size, "the z side is now the height");
            Near(new Vec3(0, 1, 0), SceneMath.Rotate(upright.Rotation, new Vec3(0, 1, 0)), "its own +Y points up");
            Assert.IsTrue(upright.Contains(new Vec3(1.5, 0.9, 2.2)));
            Assert.IsFalse(upright.Contains(new Vec3(1.5, 1.2, 2.2)), "above the top");
            Assert.IsTrue(upright.Contains(new Vec3(1.5, 1.05, 2.2), 0.1), "within the margin");
            Near(new Vec3(1, 1.0, 2), upright.TopCenter(), "the label sits on the top face");

            foreach (Quat q in new[] { Quat.Identity, SceneMath.AxisAngle(new Vec3(1, 0, 0), 180), SceneMath.AxisAngle(new Vec3(0, 0, 1), 90),
                                       SceneMath.AxisAngle(new Vec3(0, 0, 1), -90), SceneMath.AxisAngle(new Vec3(1, 0, 0), 90), SceneMath.Yaw(37) })
            {
                OrientedBox turned = new OrientedBox(Vec3.Zero, q, new Vec3(1, 2, 3)).Upright();
                Assert.AreEqual(1.0, SceneMath.Rotate(turned.Rotation, new Vec3(0, 1, 0)).Y, 1e-9, "upright for " + q);
                Assert.AreEqual(1 * 2 * 3, turned.Size.X * turned.Size.Y * turned.Size.Z, 1e-9, "the same box");
            }
        }

        [Test]
        public void ASpaceSetupVolume_IsUprightInTheScanFrame()
        {
            Quat zUp = SceneMath.AxisAngle(new Vec3(1, 0, 0), -90);
            var pose = new PoseF(1f, 0.4f, 3f, (float)zUp.X, (float)zUp.Y, (float)zUp.Z, (float)zUp.W);
            SceneVolumeRecord volume = SceneVolumeRecord.FromUnity("v", BoxClasses.Couch, pose, new Vec3(2.0, 0.9, 0.8));
            Assert.AreEqual("sofa", volume.SemanticLabel);
            Near(new Vec3(2.0, 0.8, 0.9), volume.Box.Size, "size.y is the height");
            Near(new Vec3(1, 0.4, -3), volume.Box.Center, "the centre is mirrored");
            Near(new Vec3(1, 0.4, 3), volume.UnityBox.Center, "Unity's box stays for pins and adoption");
            Assert.AreEqual(1.0, SceneMath.Rotate(volume.Box.Rotation, new Vec3(0, 1, 0)).Y, 1e-6, "up in the scan frame too");
        }

        [Test]
        public void ADetectionsBox_IsEstimatedAtItsDistance()
        {
            OrientedBox? box = OrientedBox.FromDetection(new Vec3(0, 1, 2), new Vec3(0, 0, 1), 2.0, 200, 100, 1000, 1000);
            Assert.IsTrue(box.HasValue);
            Near(new Vec3(0.4, 0.2, 0.2), box.Value.Size, "width and height at 2 m, depth the smaller");
            Near(new Vec3(0, 1, 2.1), box.Value.Center, "pushed half a depth behind the surface it was seen on");
            Assert.IsNull(OrientedBox.FromDetection(new Vec3(0, 1, 2), new Vec3(0, 0, 1), 0, 200, 100, 1000, 1000));
        }
    }

    public class PolygonTriangulatorTests
    {
        private static double Area(IReadOnlyList<Vec2> p, List<int> t)
        {
            double sum = 0;
            for (int i = 0; i < t.Count; i += 3)
            {
                Vec2 a = p[t[i]], b = p[t[i + 1]], c = p[t[i + 2]];
                sum += Math.Abs((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)) / 2;
            }
            return sum;
        }

        [Test]
        public void AnLShapedFloor_IsCoveredExactly()
        {
            var l = new[] { new Vec2(0, 0), new Vec2(4, 0), new Vec2(4, 2), new Vec2(2, 2), new Vec2(2, 5), new Vec2(0, 5) };
            List<int> triangles = PolygonTriangulator.Triangulate(l);
            Assert.AreEqual(12, triangles.Count, "a hexagon is four triangles");
            Assert.AreEqual(Math.Abs(PolygonTriangulator.SignedArea(l)), Area(l, triangles), 1e-9, "no overlap, nothing left out");
            Assert.AreEqual(14.0, Math.Abs(PolygonTriangulator.SignedArea(l)), 1e-9);
        }

        [Test]
        public void EitherWinding_RepeatsAndStraightRuns_AreFine()
        {
            var clockwise = new[] { new Vec2(0, 0), new Vec2(0, 1), new Vec2(0, 1), new Vec2(1, 1), new Vec2(1, 0.5), new Vec2(1, 0) };
            List<int> triangles = PolygonTriangulator.Triangulate(clockwise);
            Assert.AreEqual(1.0, Area(clockwise, triangles), 1e-9);
            Assert.IsEmpty(PolygonTriangulator.Triangulate(new[] { new Vec2(0, 0), new Vec2(1, 1) }));
            Assert.IsEmpty(PolygonTriangulator.Triangulate(new[] { new Vec2(0, 0), new Vec2(1, 1), new Vec2(2, 2) }), "no area");
        }
    }
}

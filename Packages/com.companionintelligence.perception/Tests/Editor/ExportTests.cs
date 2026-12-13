// The scan's GLB and its upload sidecar, checked against Companion-Scan's wire conventions: the web exporter's layout
// (src/export/gltf.ts), detection extras with the facts lineage, the scene-planes and scene-meshes groups whose nodes never
// carry a label, the 200,000-vertex cap, the sidecar's keys, and every coordinate in the scan frame (x, y, -z). The GLB
// is read back with GlbFile, so its chunks, padding and accessors are checked too.

using System;
using System.Collections.Generic;
using System.Linq;
using Companion.Capture;
using Companion.Perception.Export;
using Companion.Perception.Facts;
using Companion.Perception.Scene;
using Companion.Perception.Tagging;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Companion.Perception.Tests
{
    public class GlbWriterTests
    {
        [Test]
        public void AWrittenFile_ReadsBack_WithItsChunksPaddedAndItsAccessorsBounded()
        {
            var writer = new GlbWriter();
            int material = writer.AddMaterial("m", 1, 0, 0, 0.5);
            int mesh = writer.AddMesh("tri", new float[] { 0, 0, 0, 1, 0, 0, 0, 2, -1 }, null, new uint[] { 0, 1, 2 }, GlbWriter.ModeTriangles, material);
            int root = writer.AddNode("root", null, null, -1, new JObject { ["type"] = "floor" });
            int child = writer.AddNode("child", new double[] { 1, 2, 3 }, new double[] { 0, 0, 0, 2 }, mesh, new JObject { ["label"] = "x" });
            writer.AddChild(root, child);
            writer.AddRoot(root);
            writer.SetScene("room-scan", new JObject { ["generator"] = "test" });
            byte[] glb = writer.ToGlb("test");

            Assert.AreEqual(0, glb.Length % 4, "the file is 4-byte aligned");
            Assert.IsTrue(GlbFile.TryRead(glb, out GlbFile file, out string error), error);
            JObject json = file.Json;
            Assert.AreEqual("2.0", (string)json["asset"]["version"]);
            Assert.AreEqual("room-scan", (string)json["scenes"][0]["name"]);
            Assert.AreEqual("test", (string)json["scenes"][0]["extras"]["generator"], "the scene's extras are three.js's scene userData");
            Assert.AreEqual(0, (int)json["scenes"][0]["nodes"][0]);
            Assert.AreEqual(1, (int)json["nodes"][0]["children"][0]);
            Assert.AreEqual("floor", (string)json["nodes"][0]["extras"]["type"]);
            Assert.IsNull(json["nodes"][0]["translation"], "a zero translation is left out");
            Assert.IsNull(json["nodes"][0]["mesh"]);
            CollectionAssert.AreEqual(new[] { 1.0, 2.0, 3.0 }, json["nodes"][1]["translation"].Select(t => (double)t));
            Assert.IsNull(json["nodes"][1]["rotation"], "(0, 0, 0, 2) is the identity once normalised, and an identity is left out");
            int turned = writer.AddNode("turned", null, new double[] { 0, 0, 2, 2 }, -1, null);
            JArray rotation = (JArray)writer.Json("t")["nodes"][turned]["rotation"];
            Assert.AreEqual(Math.Sqrt(0.5), (double)rotation[2], 1e-12, "the rotation is normalised");
            Assert.AreEqual(Math.Sqrt(0.5), (double)rotation[3], 1e-12);

            JObject material0 = (JObject)json["materials"][0];
            Assert.AreEqual("BLEND", (string)material0["alphaMode"]);
            Assert.IsTrue((bool)material0["doubleSided"]);
            Assert.IsNull(json["meshes"][0]["extras"], "nothing hangs off a mesh: the optimizer merges meshes across scans");

            int positions = (int)json["meshes"][0]["primitives"][0]["attributes"]["POSITION"];
            CollectionAssert.AreEqual(new[] { 0.0, 0.0, -1.0 }, json["accessors"][positions]["min"].Select(t => (double)t));
            CollectionAssert.AreEqual(new[] { 1.0, 2.0, 0.0 }, json["accessors"][positions]["max"].Select(t => (double)t));
            CollectionAssert.AreEqual(new float[] { 0, 0, 0, 1, 0, 0, 0, 2, -1 }, file.Floats(positions));
            int indices = (int)json["meshes"][0]["primitives"][0]["indices"];
            Assert.AreEqual(5123, (int)json["accessors"][indices]["componentType"], "short indices for a small mesh");
            CollectionAssert.AreEqual(new uint[] { 0, 1, 2 }, file.Indices(indices));
            foreach (JToken view in json["bufferViews"]) Assert.AreEqual(0, (long)view["byteOffset"] % 4, "views start on 4 bytes");
            Assert.AreEqual(file.Bin.Length, (long)json["buffers"][0]["byteLength"] + (4 - (long)json["buffers"][0]["byteLength"] % 4) % 4);
        }

        [Test]
        public void ABigMesh_UsesIntIndices_AndBadIndicesAreRefused()
        {
            var writer = new GlbWriter();
            var positions = new float[70000 * 3];
            var indices = new uint[] { 0, 1, 69999 };
            int mesh = writer.AddMesh("big", positions, null, indices, GlbWriter.ModeTriangles, -1);
            writer.AddRoot(writer.AddNode("n", null, null, mesh, null));
            Assert.IsTrue(GlbFile.TryRead(writer.ToGlb("t"), out GlbFile file, out _));
            int accessor = (int)file.Json["meshes"][0]["primitives"][0]["indices"];
            Assert.AreEqual(5125, (int)file.Json["accessors"][accessor]["componentType"]);
            CollectionAssert.AreEqual(indices, file.Indices(accessor));
            Assert.Throws<ArgumentException>(() => new GlbWriter().AddMesh("bad", new float[] { 0, 0, 0 }, null, new uint[] { 0, 1, 2 }, 4, -1));
        }

        [Test]
        public void ABrokenFile_IsNotRead()
        {
            Assert.IsFalse(GlbFile.TryRead(new byte[10], out _, out _));
            byte[] glb = new GlbWriter().ToGlb("t");
            glb[0] = 0;
            Assert.IsFalse(GlbFile.TryRead(glb, out _, out string error));
            StringAssert.Contains("glTF", error);
        }
    }

    public class ScanExportTests
    {
        private const string Session = "sess-42";
        private const string At = "2026-11-28T10:00:00.0000000Z";

        private static readonly Vec2[] Square = { new Vec2(-2, -1.5), new Vec2(2, -1.5), new Vec2(2, 1.5), new Vec2(-2, 1.5) };

        // The ids Book() gives its objects, in the order it lists them (the scanner's tag book makes random UUIDs).
        private const string SofaId = "6f1c2a0e-3b4d-4e5f-8a9b-0c1d2e3f4a01";
        private const string TableId = "6f1c2a0e-3b4d-4e5f-8a9b-0c1d2e3f4a02";
        private const string TagId = "6f1c2a0e-3b4d-4e5f-8a9b-0c1d2e3f4a03";

        /// A random UUID, as DetectionPinner's tag book makes one for each object (the engine-free runtime reads no random numbers).
        private static string NewUuid() => Guid.NewGuid().ToString("D");

        /// Hands out the given ids in turn, then random ones, as a tag book takes an id for each object it lists first.
        private static Func<string> Ids(params string[] ids)
        {
            var queue = new Queue<string>(ids);
            return () => queue.Count > 0 ? queue.Dequeue() : NewUuid();
        }

        /// A book with a vision sofa, a Space Setup table with a person's label, and a hand-placed tag; Unity's frame. Their
        /// ids are SofaId, TableId and TagId, or <paramref name="ids"/>'s.
        private static TagBook Book(Func<string> ids = null)
        {
            var book = new TagBook(ids ?? Ids(SofaId, TableId, TagId));
            NormalizedBox.TryCreate(0.1, 0.2, 0.5, 0.6, out NormalizedBox box);
            book.ObserveTrack(1, "sofa", 0.85, new Vec3(1, 0.4, 2), new Vec3(0, 1, 0), new VisionSighting
            {
                Score = 0.85,
                Facts = new ObjectFacts { Name = "grey sofa", Colors = new[] { "grey" }, LengthMm = 2000 },
                Description = "grey fabric sofa",
                ImageBox = box,
                FrameId = "kf-00002",
                AtMs = 1764324000000,
                CaptureIndex = 2,
                Placement = "scene-plane",
                EstimatedBox = new OrientedBox(new Vec3(1, 0.4, 2.3), Quat.Identity, new Vec3(2, 0.9, 0.9)),
            });
            book.SetVolume("vol-a", "table", "TABLE", new OrientedBox(new Vec3(-1, 0.375, 1), Quat.Identity, new Vec3(1.2, 0.75, 0.6)), 1764324000000);
            book.Rename("volume-vol-a", "dining table", At);
            book.AddUser("u1", "fire extinguisher", new Vec3(0, 0.5, -1), new Vec3(0, 1, 0), 1764324001000, At);
            return book;
        }

        private static SceneGraph Scene(bool withFloor = true)
        {
            var scene = new SceneGraph();
            if (withFloor) scene.SetPlane(ScenePlaneRecord.FromUnity("floor-1", PlaneClasses.Floor, "horizontal-up", new PoseF(0, 0, 0, 0, 0, 0, 1), Square));
            Quat wall = SceneMath.AxisAngle(new Vec3(1, 0, 0), -90);
            scene.SetPlane(ScenePlaneRecord.FromUnity("wall-1", PlaneClasses.WallFace, "vertical",
                                                      new PoseF(0, 1.25f, 1.5f, (float)wall.X, (float)wall.Y, (float)wall.Z, (float)wall.W), Square));
            scene.SetPlane(ScenePlaneRecord.FromUnity("art-1", PlaneClasses.WallArt, "vertical", new PoseF(0, 1.5f, 1.49f, (float)wall.X, (float)wall.Y, (float)wall.Z, (float)wall.W), Square));
            return scene;
        }

        private static ScanExportResult Export(TagBook book, SceneGraph scene, IReadOnlyList<PoseF> path = null, int maxVertices = ScanExport.MaxMeshVertices)
        {
            return ScanExport.Build(new ScanExportInput
            {
                SessionId = Session,
                CapturedAt = At,
                ExportedAt = At,
                ScanName = "quest-scan-2026-11-28T10-00-00",
                Objects = ScanExport.FromBook(book),
                Scene = scene,
                CameraPath = path ?? new[] { new PoseF(0, 1.6f, 0, 0, 0, 0, 1), new PoseF(0.5f, 1.6f, -0.5f, 0, 0, 0, 1), new PoseF(1, 1.6f, -1, 0, 0, 0, 1) },
                Device = new JObject { ["model"] = "Quest 3" },
                EnabledFeatures = new[] { "XR_FB_scene" },
                RoomSetupOffered = true,
                MaxMeshVertices = maxVertices,
            });
        }

        private static JObject Read(ScanExportResult result)
        {
            Assert.IsTrue(GlbFile.TryRead(result.Glb, out GlbFile file, out string error), error);
            return file.Json;
        }

        private static JObject Node(JObject json, string name)
        {
            return json["nodes"].Cast<JObject>().Single(n => (string)n["name"] == name);
        }

        private static IEnumerable<JObject> ChildrenOf(JObject json, string name)
        {
            JObject parent = Node(json, name);
            return (parent["children"] ?? new JArray()).Select(i => (JObject)json["nodes"][(int)i]);
        }

        [Test]
        public void TheGlb_HasTheWebExportersLayout()
        {
            JObject json = Read(Export(Book(), Scene()));
            JObject scene = (JObject)json["scenes"][0];
            Assert.AreEqual("room-scan", (string)scene["name"]);
            Assert.AreEqual(Session, (string)scene["extras"]["sessionId"]);
            Assert.AreEqual(3, (int)scene["extras"]["detectionCount"]);
            Assert.AreEqual(3, (int)scene["extras"]["poseCount"]);
            Assert.AreEqual(0.0, (double)scene["extras"]["floorY"]);
            Assert.IsNotNull(scene["extras"]["boundingBox"]["min"]);
            Assert.IsFalse(((JObject)scene["extras"]).Properties().Any(p => p.Name.StartsWith("geo", StringComparison.Ordinal)), "no geo fields: a Quest has no GNSS");

            Assert.AreEqual("Floor_Ground", (string)json["nodes"][(int)scene["nodes"][0]]["name"]);
            CollectionAssert.AreEqual(new[] { "Room_Unknown" }, ChildrenOf(json, "Floor_Ground").Select(n => (string)n["name"]));
            CollectionAssert.AreEqual(new[] { "camera-path", "detections", "scene-planes" }, ChildrenOf(json, "Room_Unknown").Select(n => (string)n["name"]),
                                      "no estimated floor when the scene has a floor plane, and no meshes group without meshes");
            foreach (JObject node in json["nodes"].Cast<JObject>())
            {
                Assert.AreEqual(Session, (string)node["extras"]["sessionId"], (string)node["name"] + " carries the provenance stamp");
                Assert.AreEqual(At, (string)node["extras"]["capturedAt"]);
            }
            JObject path = Node(json, "camera-path");
            Assert.AreEqual(3, (int)json["meshes"][(int)path["mesh"]]["primitives"][0]["mode"], "a line strip");
            Assert.AreEqual("camera_trajectory", (string)path["extras"]["type"]);
        }

        [Test]
        public void Detections_CarryTheWebsExtras_AndTheFactsLineage()
        {
            ScanExportResult result = Export(Book(), Scene());
            JObject json = Read(result);
            CollectionAssert.AreEqual(new[] { SofaId, TableId, TagId }, ChildrenOf(json, "detections").Select(n => (string)n["name"]),
                                      "each node named by its object's own id, in the book's order (TAM-4)");
            CollectionAssert.AreEqual(new[] { SofaId, TableId, TagId }, result.ObjectIds);

            JObject sofa = (JObject)Node(json, SofaId)["extras"];
            Assert.AreEqual(SofaId, (string)sofa["objectId"], "the node's name and its objectId are one, as the editor's ids need");
            Assert.AreEqual("detection", (string)sofa["objectType"]);
            Assert.AreEqual("furniture", (string)sofa["class"]);
            Assert.AreEqual("sofa", (string)sofa["label"]);
            Assert.AreEqual("sofa", (string)sofa["tag"]);
            Assert.AreEqual("grey fabric sofa", (string)sofa["description"]);
            Assert.AreEqual(0.85, (double)sofa["confidence"], 1e-9);
            Assert.AreEqual(-2.0, (double)sofa["worldPos"]["z"], 1e-9, "Unity's z = 2 is the scan frame's -2");
            CollectionAssert.AreEqual(new[] { 0.1, 0.2, 0.5, 0.6 }, sofa["bbox"].Select(t => (double)t));
            Assert.AreEqual(2, (int)sofa["captureIndex"]);
            Assert.AreEqual("vision", (string)sofa["origin"]);
            Assert.AreEqual("vision", (string)sofa["labelSource"]);
            Assert.AreEqual("sofa", (string)sofa["aiLabel"]);
            Assert.AreEqual("scene-plane", (string)sofa["placement"]);
            Assert.AreEqual("grey sofa", (string)sofa["facts"]["name"]);
            Assert.AreEqual(2000, (int)sofa["facts"]["lengthMm"]);
            Assert.AreEqual("vision", (string)sofa["factSources"]["lengthMm"]);
            Assert.AreEqual("bbox-at-distance", (string)sofa["obb"]["basis"]);
            Assert.IsTrue((bool)sofa["dimensionsEstimated"], "an estimated box is still an estimate");
            Assert.AreEqual("bbox-at-distance", (string)sofa["dimensionsBasis"]);
            Assert.IsTrue((bool)sofa["placeholder"], "and still a placeholder, as gltf.ts flags it: only a measured box is not");
            Assert.IsFalse((bool)sofa["reviewedByUser"]);
            CollectionAssert.AreEqual(new[] { Session }, sofa["sourceScanIds"].Select(t => (string)t));

            JObject table = (JObject)Node(json, TableId)["extras"];
            Assert.AreEqual("scene", (string)table["origin"]);
            Assert.AreEqual("user", (string)table["labelSource"], "the person renamed it");
            Assert.IsTrue((bool)table["reviewedByUser"]);
            Assert.AreEqual("scene-volume", (string)table["placement"]);
            Assert.AreEqual("vol-a", (string)table["sceneObjectId"]);
            Assert.AreEqual("scene-volume", (string)table["obb"]["basis"]);
            Assert.IsFalse((bool)table["dimensionsEstimated"], "a measured box");
            Assert.AreEqual("scene-volume", (string)table["dimensionsBasis"]);
            Assert.IsFalse((bool)table["placeholder"], "a measured box is the node: no placeholder");
            Assert.AreEqual(1200, (int)table["facts"]["lengthMm"]);
            Assert.AreEqual("measured", (string)table["factSources"]["lengthMm"]);
            Assert.AreEqual("furniture", (string)table["facts"]["category"]);
            Assert.AreEqual(-1.0, (double)table["worldPos"]["z"], 1e-9);
            Assert.IsNull(table["bbox"], "no image box for a scene object");

            JObject tag = (JObject)Node(json, TagId)["extras"];
            Assert.AreEqual("user", (string)tag["origin"]);
            Assert.AreEqual("manual", (string)tag["placement"]);
            Assert.IsNull(tag["obb"]);
            Assert.IsTrue((bool)tag["placeholder"], "no box: the web's placeholder size");
            Assert.IsTrue((bool)tag["dimensionsEstimated"]);
            Assert.AreEqual("placeholder", (string)tag["dimensionsBasis"]);
            Assert.AreEqual(1.0, (double)tag["worldPos"]["z"], 1e-9);
        }

        // gltf.ts: measured = usableBox(obb) && isMeasuredBox(obb); dimensionsEstimated and placeholder are both !measured,
        // dimensionsBasis is the usable box's basis or 'placeholder', and only a usable box is written as obb. These objects
        // have no id of their own, so they are numbered as gltf.ts numbers its boxes.
        [Test]
        public void TheObbFlags_AreTheWebExportersExactly()
        {
            ExportObject Estimated(OrientedBox box, string basis) => new ExportObject
            {
                Label = "lamp", Confidence = 0.7, WorldPos = new Vec3(0.5, 1, -1), Obb = box, ObbBasis = basis,
            };
            var boxes = new List<ExportObject>
            {
                Estimated(new OrientedBox(new Vec3(0.5, 1, -1.2), Quat.Identity, new Vec3(0.4, 0.6, 0.4)), "bbox-at-distance"),
                Estimated(new OrientedBox(new Vec3(0.5, 1, -1.2), new Quat(0, 0, 0, 2), new Vec3(0.4, 0.6, 0.4)), "scene-mesh"),
                Estimated(new OrientedBox(new Vec3(0.5, 1, -1.2), Quat.Identity, new Vec3(0.4, 0, 0.4)), "scene-volume"),
                Estimated(new OrientedBox(new Vec3(0.5, 1, -1.2), new Quat(0, 0, 0, 0), new Vec3(0.4, 0.6, 0.4)), "scene-volume"),
            };
            ScanExportResult result = ScanExport.Build(new ScanExportInput { SessionId = Session, CapturedAt = At, ScanName = "s", Objects = boxes });
            JObject json = Read(result);
            JArray detections = (JArray)result.Sidecar["detections"];

            JObject estimate = (JObject)Node(json, "lamp_001")["extras"];
            Assert.IsTrue((bool)estimate["placeholder"], "an estimate from the 2D box at its distance stays a placeholder");
            Assert.IsTrue((bool)estimate["dimensionsEstimated"]);
            Assert.AreEqual("bbox-at-distance", (string)estimate["dimensionsBasis"]);
            Assert.AreEqual(-1.2, (double)Node(json, "lamp_001")["translation"][2], 1e-9, "the estimate still sizes and places the node");

            JObject mesh = (JObject)Node(json, "lamp_002")["extras"];
            Assert.IsFalse((bool)mesh["placeholder"], "a scene mesh's bounds are measured");
            Assert.IsFalse((bool)mesh["dimensionsEstimated"]);
            Assert.AreEqual("scene-mesh", (string)mesh["dimensionsBasis"]);
            Assert.AreEqual(1.0, (double)mesh["obb"]["rotation"]["w"], 1e-9, "the rotation made unit, as usableBox makes it");

            foreach (string name in new[] { "lamp_003", "lamp_004" })
            {
                JObject degenerate = (JObject)Node(json, name)["extras"];
                Assert.IsTrue((bool)degenerate["placeholder"], name + ": a box with a flat side or no rotation is not usable");
                Assert.IsTrue((bool)degenerate["dimensionsEstimated"], name);
                Assert.AreEqual("placeholder", (string)degenerate["dimensionsBasis"], name);
                Assert.IsNull(degenerate["obb"], name + ": nor written");
            }
            Assert.IsNotNull(detections[0]["obb"]);
            Assert.IsNull(detections[2]["obb"], "the sidecar entry carries the same box as its node");
            Assert.IsNull(detections[3]["obb"]);
        }

        [Test]
        public void AMeasuredBox_SizesTheNode_AndItsFacesTurnOutward()
        {
            JObject json = Read(Export(Book(), Scene()));
            Assert.IsTrue(GlbFile.TryRead(Export(Book(), Scene()).Glb, out GlbFile file, out _));
            JObject table = Node(json, TableId);
            CollectionAssert.AreEqual(new[] { -1.0, 0.375, -1.0 }, table["translation"].Select(t => Math.Round((double)t, 6)), "the node sits at the box's centre");
            JObject primitive = (JObject)json["meshes"][(int)table["mesh"]]["primitives"][0];
            float[] p = file.Floats((int)primitive["attributes"]["POSITION"]);
            float[] n = file.Floats((int)primitive["attributes"]["NORMAL"]);
            uint[] t = file.Indices((int)primitive["indices"]);
            Assert.AreEqual(0.6, p.Where((v, i) => i % 3 == 0).Max(), 1e-6, "half its 1.2 m length");
            Assert.AreEqual(0.375, p.Where((v, i) => i % 3 == 1).Max(), 1e-6);
            Assert.AreEqual(36, t.Length);
            for (int i = 0; i < t.Length; i += 3)
            {
                double[] a = { p[t[i] * 3], p[t[i] * 3 + 1], p[t[i] * 3 + 2] };
                double[] b = { p[t[i + 1] * 3], p[t[i + 1] * 3 + 1], p[t[i + 1] * 3 + 2] };
                double[] c = { p[t[i + 2] * 3], p[t[i + 2] * 3 + 1], p[t[i + 2] * 3 + 2] };
                double[] u = { b[0] - a[0], b[1] - a[1], b[2] - a[2] };
                double[] v = { c[0] - a[0], c[1] - a[1], c[2] - a[2] };
                double[] cross = { u[1] * v[2] - u[2] * v[1], u[2] * v[0] - u[0] * v[2], u[0] * v[1] - u[1] * v[0] };
                double dot = cross[0] * n[t[i] * 3] + cross[1] * n[t[i] * 3 + 1] + cross[2] * n[t[i] * 3 + 2];
                Assert.Greater(dot, 0, "triangle " + i / 3 + " turns counter-clockwise seen from outside, as glTF's front faces do");
            }
        }

        [Test]
        public void ScenePlanes_AreNodesOfTheirOwn_WithNoLabel()
        {
            JObject json = Read(Export(Book(), Scene()));
            List<JObject> planes = ChildrenOf(json, "scene-planes").ToList();
            CollectionAssert.AreEqual(new[] { "plane-floor-1", "plane-wall-1", "plane-picture-1" }, planes.Select(n => (string)n["name"]));
            foreach (JObject plane in planes)
            {
                JObject extras = (JObject)plane["extras"];
                Assert.AreEqual("xr_plane", (string)extras["type"]);
                Assert.IsNull(extras["label"], "the editor takes any node with a label for a detection");
                Assert.AreEqual("meta-openxr", (string)extras["source"]);
                Assert.IsNotNull(extras["polygon"]);
                Assert.IsNotNull(extras["outline"]);
                Assert.IsNotNull(extras["areaM2"]);
                Assert.IsNotNull(plane["mesh"], "a triangulated polygon");
            }
            JObject floor = (JObject)planes[0]["extras"];
            Assert.AreEqual("floor-1", (string)floor["planeId"]);
            Assert.AreEqual("floor", (string)floor["semanticLabel"]);
            Assert.AreEqual("FLOOR", (string)floor["rawSemanticLabel"]);
            Assert.AreEqual("horizontal", (string)floor["orientation"]);
            Assert.AreEqual(12.0, (double)floor["areaM2"], 1e-9);
            JObject wall = (JObject)planes[1]["extras"];
            Assert.AreEqual("vertical", (string)wall["orientation"]);
            Assert.AreEqual(-1.5, (double)wall["outline"][0][2], 1e-4, "the wall's outline is in the scan frame");
        }

        [Test]
        public void SceneMeshes_StopAtTheVertexCap_AndTheRestStayInTheSidecar()
        {
            SceneGraph scene = Scene();
            float[] Grid(int vertices) => Enumerable.Range(0, vertices * 3).Select(i => (float)(i % 7) * 0.1f).ToArray();
            int[] Triangles(int vertices) => Enumerable.Range(0, (vertices / 3) * 3).ToArray();
            scene.SetMesh(SceneMeshRecord.FromUnity("m1", "GLOBAL_MESH", PoseF.Identity, Grid(30), Triangles(30)));
            scene.SetMesh(SceneMeshRecord.FromUnity("m2", "GLOBAL_MESH", PoseF.Identity, Grid(60), Triangles(60)));
            ScanExportResult result = Export(Book(), scene, null, 50);
            JObject json = Read(result);
            CollectionAssert.AreEqual(new[] { "mesh-room-1" }, ChildrenOf(json, "scene-meshes").Select(n => (string)n["name"]));
            JObject extras = (JObject)Node(json, "mesh-room-1")["extras"];
            Assert.AreEqual("xr_mesh", (string)extras["type"]);
            Assert.AreEqual("m1", (string)extras["meshId"]);
            Assert.AreEqual("GLOBAL_MESH", (string)extras["rawSemanticLabel"]);
            Assert.AreEqual(30, (int)extras["vertexCount"]);
            Assert.AreEqual(10, (int)extras["triangleCount"]);
            Assert.IsNull(extras["label"]);
            Assert.AreEqual(1, result.MeshesWritten);
            Assert.AreEqual(1, result.MeshesLeftOut);

            JArray meshes = (JArray)result.Sidecar["sceneGraph"]["meshes"];
            Assert.AreEqual(2, meshes.Count, "every mesh is in the sidecar");
            Assert.AreEqual("mesh-room-1", (string)meshes[0]["glbNode"]);
            Assert.IsNull(meshes[1]["glbNode"], "the one past the cap names no node");
        }

        [Test]
        public void WithoutAFloorPlane_TheEstimatedFloorIsDrawn()
        {
            JObject json = Read(Export(Book(), Scene(withFloor: false)));
            JObject floor = Node(json, "floor-plane");
            Assert.AreEqual("estimated_floor", (string)floor["extras"]["objectType"]);
            Assert.AreEqual("floor", (string)floor["extras"]["tag"]);
            Assert.IsNull(floor["extras"]["label"]);
            Assert.AreEqual(0.0, (double)json["scenes"][0]["extras"]["floorY"], "the XR Origin's floor");
        }

        [Test]
        public void TheSidecar_HasTheWebsKeys_AndTheNewOnes()
        {
            ScanExportResult result = Export(Book(), Scene());
            JObject sidecar = result.Sidecar;
            Assert.AreEqual(3, (int)sidecar["detectionCount"]);
            CollectionAssert.AreEqual(new[] { "sofa", "dining table", "fire extinguisher" }, sidecar["labels"].Select(t => (string)t));
            Assert.AreEqual(Session, (string)sidecar["sessionId"]);
            Assert.AreEqual("quest-scan-2026-11-28T10-00-00", (string)sidecar["scanName"]);
            Assert.AreEqual("uncalibrated", (string)sidecar["calibrationStatus"]);
            Assert.AreEqual("native-metric", (string)sidecar["scaleMode"]);
            Assert.AreEqual("metric", (string)sidecar["scaleKind"]);
            Assert.AreEqual(JTokenType.Null, sidecar["projectTransform"].Type);
            Assert.AreEqual(JTokenType.Null, sidecar["frameEpochs"].Type, "not recorded, never 'no shifts'");
            Assert.AreEqual(3, (int)sidecar["poseCount"]);
            Assert.AreEqual(0, (int)sidecar["pointCount"]);
            Assert.AreEqual("Quest 3", (string)sidecar["device"]["model"]);
            Assert.IsFalse(sidecar.Properties().Any(p => p.Name.StartsWith("geo", StringComparison.Ordinal)), "no geo fields");

            JArray detections = (JArray)sidecar["detections"];
            CollectionAssert.AreEqual(result.ObjectIds, detections.Select(d => (string)d["objectId"]), "the sidecar names the nodes, in their order");
            JObject sofa = (JObject)detections[0];
            CollectionAssert.IsSubsetOf(new[] { "label", "confidence", "worldPos", "objectId", "description", "facts", "factSources", "aiLabel",
                                                "labelSource", "origin", "placement", "obb", "worldRot", "captureIndex" },
                                        sofa.Properties().Select(p => p.Name).ToArray());
            Assert.AreEqual(-2.0, (double)sofa["worldPos"]["z"], 1e-9);
            Assert.AreEqual("vol-a", (string)detections[1]["sceneObjectId"]);

            JObject graph = (JObject)sidecar["sceneGraph"];
            Assert.AreEqual(1, (int)graph["version"]);
            Assert.AreEqual(3, ((JArray)graph["planes"]).Count);
            Assert.AreEqual(0, ((JArray)graph["volumes"]).Count, "this scene graph holds no volume; the table is the book's");
            Assert.Less(sidecar.ToString(Newtonsoft.Json.Formatting.None).Length, 2_000_000, "well under the ~2 MB budget");
        }

        [Test]
        public void TheCameraPath_IsAsGiven_AndAShortOneIsLeftOut()
        {
            JObject json = Read(Export(Book(), Scene(), new[] { new PoseF(0, 1.6f, 0, 0, 0, 0, 1) }));
            Assert.IsFalse(json["nodes"].Any(n => (string)n["name"] == "camera-path"), "one pose draws no path, as on the web");
            Assert.AreEqual(1, (int)json["scenes"][0]["extras"]["poseCount"]);
        }

        [Test]
        public void ADeletedObject_IsLeftOut_AndTheOthersKeepTheirIds()
        {
            TagBook book = Book();
            book.Delete("track-1", At);
            ScanExportResult result = Export(book, Scene());
            CollectionAssert.AreEqual(new[] { TableId, TagId }, result.ObjectIds,
                                      "until TAM-4 the others were numbered again, dining_table_001 and fire_extinguisher_002");
            Assert.AreEqual(2, result.DetectionCount);
        }

        // TAM-4: an object's id is its own, a UUID the tag book makes when it first lists the object, so renaming it,
        // deleting an object before it and exporting again (a resave) leave the id as it was. Until 2026-12-05 the id was the
        // label and the place ("sofa_001"), and the editor's edits, hides and Thing links keyed to it lost the object.
        [Test]
        public void AnObjectsId_IsAUuid_ThatARenameADeleteAndAResaveKeep()
        {
            TagBook book = Book(NewUuid);
            ScanExportResult first = Export(book, Scene());
            Assert.AreEqual(3, first.ObjectIds.Count);
            foreach (string id in first.ObjectIds) Assert.IsTrue(Guid.TryParseExact(id, "D", out _), id + " is a UUID in its usual form");
            CollectionAssert.AllItemsAreUnique(first.ObjectIds);
            string tag = book.All.Single(i => i.Key == "user-u1").ObjectId;
            Assert.AreEqual(tag, first.ObjectIds[2], "the node is named by the tag book's id");

            Assert.IsTrue(book.Rename("user-u1", "smoke detector", At));
            Assert.IsTrue(book.Delete("track-1", At));
            ScanExportResult second = Export(book, Scene());
            CollectionAssert.AreEqual(new[] { first.ObjectIds[1], tag }, second.ObjectIds, "renamed, and with the sofa before it deleted, each keeps its id");
            JObject node = (JObject)Node(Read(second), tag)["extras"];
            Assert.AreEqual(tag, (string)node["objectId"]);
            Assert.AreEqual("smoke detector", (string)node["label"], "the label is apart from the id");
            JObject entry = (JObject)second.Sidecar["detections"].Single(d => (string)d["label"] == "smoke detector");
            Assert.AreEqual(tag, (string)entry["objectId"], "and the sidecar names the same node");

            Assert.IsNull(new TagBook().AddUser("u2", "lamp", new Vec3(0, 0.5, -1), null, 1764324001000, At).ObjectId,
                          "a tag book made without an id source gives none, and the export numbers its objects as gltf.ts does");
        }

        // An object without a usable id of its own (none, one that would need escaping or holds a colon, or one an earlier
        // box of the export took) is numbered by its label and place, as gltf.ts numbers every box; no two nodes share a name.
        [Test]
        public void AnObjectWithoutAUsableId_IsNumbered_AndNoTwoNodesShareAName()
        {
            const string own = "a1b2c3d4-0000-4000-8000-000000000001";
            var objects = new List<ExportObject>
            {
                new ExportObject { ObjectId = own, Label = "chair", WorldPos = new Vec3(0, 0, 1) },
                new ExportObject { ObjectId = "has space", Label = "chair", WorldPos = new Vec3(1, 0, 1) },
                new ExportObject { ObjectId = own, Label = "lamp", WorldPos = new Vec3(2, 0, 1) },
                new ExportObject { Label = "lamp", WorldPos = new Vec3(3, 0, 1) },
                new ExportObject { ObjectId = "lamp_004", Label = "desk", WorldPos = new Vec3(4, 0, 1) },
                new ExportObject { ObjectId = "scan:desk", Label = "desk", WorldPos = new Vec3(5, 0, 1) },
            };
            ScanExportResult result = ScanExport.Build(new ScanExportInput { SessionId = Session, CapturedAt = At, ScanName = "s", Objects = objects });
            CollectionAssert.AreEqual(new[] { own, "chair_002", "lamp_003", "lamp_004", "desk_005", "desk_006" }, result.ObjectIds);
            CollectionAssert.AreEqual(result.ObjectIds, ChildrenOf(Read(result), "detections").Select(n => (string)n["name"]));

            // A number an object's own id already took gets a suffix rather than a second node of that name.
            ScanExportResult taken = ScanExport.Build(new ScanExportInput
            {
                SessionId = Session, CapturedAt = At, ScanName = "s",
                Objects = new[] { new ExportObject { ObjectId = "chair_002", Label = "sofa" }, new ExportObject { Label = "chair" } },
            });
            CollectionAssert.AreEqual(new[] { "chair_002", "chair_002_2" }, taken.ObjectIds);

            Assert.IsTrue(ScanExport.IsUsableObjectId(NewUuid()));
            Assert.IsFalse(ScanExport.IsUsableObjectId(null));
            Assert.IsFalse(ScanExport.IsUsableObjectId(""));
            Assert.IsFalse(ScanExport.IsUsableObjectId(new string('a', 129)), "at most 128 characters");
        }

        // The server's floor plan (buildScenePlan) draws every sceneGraph volume that no detection names, so a deleted
        // Space Setup table must leave the sceneGraph as well as the detections.
        [Test]
        public void ADeletedVolume_StaysOutOfTheSidecarsSceneGraph_Too()
        {
            TagBook book = Book();
            book.SetVolume("vol-b", "sofa", "COUCH", new OrientedBox(new Vec3(2, 0.4, 1), Quat.Identity, new Vec3(2, 0.8, 0.9)), 1764324000000);
            SceneGraph scene = Scene();
            scene.SetVolume(SceneVolumeRecord.FromUnity("vol-a", BoxClasses.Table, new PoseF(-1, 0.375f, 1, 0, 0, 0, 1), new Vec3(1.2, 0.75, 0.6)));
            scene.SetVolume(SceneVolumeRecord.FromUnity("vol-b", BoxClasses.Couch, new PoseF(2, 0.4f, 1, 0, 0, 0, 1), new Vec3(2, 0.8, 0.9)));
            Assert.IsTrue(book.Delete("volume-vol-a", At));
            CollectionAssert.AreEqual(new[] { "vol-a" }, ScanExport.DeletedVolumeIds(book));

            ScanExportResult result = ScanExport.Build(new ScanExportInput
            {
                SessionId = Session,
                CapturedAt = At,
                ScanName = "quest-scan-2026-11-28T10-00-00",
                Objects = ScanExport.FromBook(book),
                DeletedVolumeIds = ScanExport.DeletedVolumeIds(book),
                Scene = scene,
            });
            JArray volumes = (JArray)result.Sidecar["sceneGraph"]["volumes"];
            CollectionAssert.AreEqual(new[] { "vol-b" }, volumes.Select(v => (string)v["id"]), "the deleted table is out of the floor plan's source");
            JArray detections = (JArray)result.Sidecar["detections"];
            Assert.IsFalse(detections.Any(d => (string)d["sceneObjectId"] == "vol-a"), "and out of the detections, as before");
            Assert.IsTrue(detections.Any(d => (string)d["sceneObjectId"] == "vol-b"));
            Assert.AreEqual(3, ((JArray)result.Sidecar["sceneGraph"]["planes"]).Count, "the planes are all there");
            Assert.AreEqual(2, scene.Volumes.Count, "the room's record keeps it: the deletion is the person's, for their scans");
            Assert.AreEqual(2, ((JArray)scene.SummaryJson(null, false, false)["volumes"]).Count, "nothing left out unless asked");
        }

        // After a withdrawal the next scan must not upload what the vision model said of a Space Setup volume in the
        // withdrawn frames (description, facts with source vision, aiLabel, its bbox and capture).
        [Test]
        public void AfterAWithdrawal_TheNextScanCarriesNothingTheModelSaidOfAVolume()
        {
            var book = new TagBook(NewUuid);
            NormalizedBox.TryCreate(0.1, 0.2, 0.5, 0.6, out NormalizedBox box);
            book.SetVolume("vol-s", "sofa", "COUCH", new OrientedBox(new Vec3(1, 0.4, 2), Quat.Identity, new Vec3(2, 0.8, 0.9)), 1764324000000);
            book.ObserveTrack(1, "sofa", 0.9, new Vec3(1, 0.6, 2), null, new VisionSighting
            {
                Score = 0.9,
                Facts = new ObjectFacts { Name = "grey sofa", MassG = 40000 },
                Description = "grey fabric sofa",
                ImageBox = box,
                FrameId = "kf-00004",
                CaptureIndex = 4,
                AtMs = 1764324000000,
                Placement = "scene-plane",
            });
            Assert.IsTrue(book.Adopt(1, "vol-s"));
            ScanExportResult before = Export(book, Scene());
            JObject withdrawn = (JObject)before.Sidecar["detections"].Single();
            Assert.AreEqual("grey fabric sofa", (string)withdrawn["description"], "the withdrawn scan carried the model's words");
            Assert.AreEqual("vision", (string)withdrawn["factSources"]["massG"]);

            book.Withdraw();
            ScanExportResult next = Export(book, Scene());
            JObject sofa = (JObject)next.Sidecar["detections"].Single();
            Assert.AreEqual("sofa", (string)sofa["label"]);
            Assert.AreEqual(string.Empty, (string)sofa["description"], "the withdrawn frames' description is not uploaded again");
            Assert.IsNull(sofa["aiLabel"]);
            Assert.IsNull(sofa["captureIndex"]);
            Assert.IsNull(sofa["facts"]["name"]);
            Assert.IsNull(sofa["facts"]["massG"]);
            Assert.AreEqual(2000, (int)sofa["facts"]["lengthMm"], "the measured size is");
            CollectionAssert.AreEqual(new[] { "measured" }, ((JObject)sofa["factSources"]).Properties().Select(p => (string)p.Value).Distinct());
            Assert.AreEqual(before.ObjectIds.Single(), next.ObjectIds.Single(), "the Space Setup sofa keeps its id from scan to scan");
            JObject node = (JObject)Node(Read(next), next.ObjectIds.Single())["extras"];
            Assert.IsNull(node["bbox"], "nor the withdrawn frame's box");
            Assert.IsNull(node["captureIndex"]);
            Assert.IsNull(node["aiLabel"]);
            Assert.AreEqual(string.Empty, (string)node["description"]);
            Assert.IsNull(node["facts"]["massG"]);
        }

        [Test]
        public void SafeNames_AreTheWebs()
        {
            Assert.AreEqual("TV_screen", ScanExport.SafeName("TV screen"));
            Assert.AreEqual("grandma_s_sofa", ScanExport.SafeName("grandma's sofa"));
            Assert.AreEqual("x", ScanExport.SafeName("__x"));
            Assert.AreEqual("Object", ScanExport.SafeName("!!"));
            Assert.AreEqual("plant_012", ScanExport.ObjectId("plant", 12));
            Assert.AreEqual("quest-scan-2026-11-28T10-15-30.glb", ScanExport.FileName(new DateTimeOffset(2026, 11, 28, 10, 15, 30, TimeSpan.Zero)));
            // Each device names its scans; a Quest 3's keep their name (the phone emulator's scan was "quest-scan", 2026-12-01).
            var at = new DateTimeOffset(2026, 12, 1, 15, 18, 29, TimeSpan.Zero);
            Assert.AreEqual("quest-scan-2026-12-01T15-18-29.glb", ScanExport.FileName(at, "quest3"));
            Assert.AreEqual("android-scan-2026-12-01T15-18-29.glb", ScanExport.FileName(at, "android"));
            Assert.AreEqual("aura-scan-2026-12-01T15-18-29.glb", ScanExport.FileName(at, "aura"));
            Assert.AreEqual("editor-scan-2026-12-01T15-18-29.glb", ScanExport.FileName(at, "Editor"));
            Assert.AreEqual("opening", ScanExport.InferClass("door"));
            Assert.AreEqual("electronics", ScanExport.InferClass("tv"));
            Assert.AreEqual("fire_extinguisher", ScanExport.TagOf("Fire  Extinguisher"));
        }

        [Test]
        public void APersonsFieldsAndFacts_GoIntoTheNodeAndTheSidecar_AndReadBack()
        {
            TagBook book = Book();
            Assert.IsTrue(book.SetFacts("track-1", new ObjectFacts { PurchasePrice = 799, Currency = "EUR", AcquiredAt = "2024-05-01", Colors = new[] { "blue" } },
                                        new[] { "purchasePrice", "currency", "acquiredAt", "colors" }, At));
            Assert.IsTrue(book.SetDescription("track-1", "the good sofa", At));
            Assert.IsTrue(book.SetField("track-1", "Serial number", FieldType.Text, "SN-1", At));
            Assert.IsTrue(book.SetField("track-1", "Fragile", FieldType.Boolean, false, At));

            ScanExportResult result = Export(book, Scene());
            JObject node = (JObject)Node(Read(result), SofaId)["extras"];
            JObject entry = (JObject)result.Sidecar["detections"].Single(d => (string)d["label"] == "sofa");

            foreach (JObject extras in new[] { node, entry })
            {
                Assert.IsTrue(JToken.DeepEquals(JObject.Parse("{\"Serial number\":{\"type\":\"string\",\"value\":\"SN-1\"},\"Fragile\":{\"type\":\"boolean\",\"value\":false}}"), extras["fields"]),
                              extras["fields"]?.ToString());
                Assert.AreEqual("the good sofa", (string)extras["description"]);
                Assert.AreEqual("user", (string)extras["descriptionSource"]);
                Assert.AreEqual(799, (int)extras["facts"]["purchasePrice"]);
                Assert.AreEqual("user", (string)extras["factSources"]["purchasePrice"]);
                Assert.AreEqual("user", (string)extras["factSources"]["colors"]);
                Assert.AreEqual("vision", (string)extras["factSources"]["lengthMm"]);
                if (extras == node) Assert.IsTrue((bool)extras["reviewedByUser"], "the node says a person reviewed it");

                ObjectFacts facts = ObjectFacts.FromJson((JObject)extras["facts"]);
                Assert.AreEqual(799, facts.PurchasePrice);
                Assert.AreEqual("2024-05-01", facts.AcquiredAt);
                var fields = TagFields.FromJson((JObject)extras["fields"]);
                CollectionAssert.AreEqual(new[] { "Serial number", "Fragile" }, fields.Select(f => f.Key));
                Assert.AreEqual(false, fields[1].Value);
            }
            JObject table = (JObject)result.Sidecar["detections"].Single(d => (string)d["label"] == "dining table");
            Assert.IsNull(table["fields"], "no fields, no key");
            Assert.IsNull(table["descriptionSource"]);
        }
    }
}

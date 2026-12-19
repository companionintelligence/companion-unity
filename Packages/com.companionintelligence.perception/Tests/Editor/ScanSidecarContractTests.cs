// Perception's side of the Scan contract (the capture package's Tests/Fixtures~/scan-contract, read with its
// ScanContract): the scan's sidecar as ScanExport writes it, for a scene from each AR runtime the app runs on, held field
// by field to scan-sidecar.json (names, types, whether required, the values the server takes), and the /infer call as
// InferClient makes it and InferService reads its replies, held to infer.json and limits.json. Companion-Scan's
// tests/unit/server/scan_contract.test.ts checks its server against the same files.

using System.Collections.Generic;
using System.Linq;
using Companion.Capture;
using Companion.Perception.Detection;
using Companion.Perception.Export;
using Companion.Perception.Facts;
using Companion.Perception.Scene;
using Companion.Perception.Tagging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using ScanContract = Companion.Capture.Tests.ScanContract;

namespace Companion.Perception.Tests
{
    public class ScanSidecarContractTests
    {
        private const string At = "2026-12-02T10:15:30.0000000Z";

        /// The XR loaders the app runs with: ARKit on an iPhone, ARCore on an Android phone, OpenXR on a Quest or an Aura.
        private const string ArKitLoader = "UnityEngine.XR.ARKit.ARKitLoader";
        private const string ArCoreLoader = "UnityEngine.XR.ARCore.ARCoreLoader";
        private const string OpenXrLoader = "UnityEngine.XR.OpenXR.OpenXRLoader";

        private static readonly Vec2[] Square = { new Vec2(-2, -1.5), new Vec2(2, -1.5), new Vec2(2, 1.5), new Vec2(-2, 1.5) };

        private static readonly PoseF[] Path = { new PoseF(0, 1.6f, 0, 0, 0, 0, 1), new PoseF(0.5f, 1.6f, -0.5f, 0, 0, 0, 1), new PoseF(1, 1.6f, -1, 0, 0, 0, 1) };

        /// A book with every kind of object a scan carries: a vision sofa with facts, a person's description and a field, a
        /// scene table a person renamed, and a hand-placed tag. Unity's frame.
        private static TagBook Book()
        {
            var book = new TagBook();
            NormalizedBox.TryCreate(0.1, 0.2, 0.5, 0.6, out NormalizedBox box);
            book.ObserveTrack(1, "sofa", 0.85, new Vec3(1, 0.4, 2), new Vec3(0, 1, 0), new VisionSighting
            {
                Score = 0.85,
                Facts = new ObjectFacts { Name = "grey sofa", Colors = new[] { "grey" }, LengthMm = 2000 },
                Description = "grey fabric sofa",
                ImageBox = box,
                FrameId = "kf-00002",
                AtMs = 1764670530000,
                CaptureIndex = 2,
                Placement = "scene-plane",
                EstimatedBox = new OrientedBox(new Vec3(1, 0.4, 2.3), Quat.Identity, new Vec3(2, 0.9, 0.9)),
            });
            Assert.IsTrue(book.SetDescription("track-1", "the good sofa", At));
            Assert.IsTrue(book.SetField("track-1", "Serial number", FieldType.Text, "SN-1", At));
            book.SetVolume("vol-a", "table", "TABLE", new OrientedBox(new Vec3(-1, 0.375, 1), Quat.Identity, new Vec3(1.2, 0.75, 0.6)), 1764670530000);
            Assert.IsTrue(book.Rename("volume-vol-a", "dining table", At));
            book.AddUser("u1", "fire extinguisher", new Vec3(0, 0.5, -1), new Vec3(0, 1, 0), 1764670531000, At);
            return book;
        }

        /// A room as a runtime reports it: a floor and a wall, a couch volume and a room mesh, the wall and couch seen
        /// after a recentre. Every record names the runtime the recorder found running.
        private static SceneGraph Scene(string source)
        {
            var scene = new SceneGraph { Source = source };
            scene.SetPlane(ScenePlaneRecord.FromUnity("floor-1", PlaneClasses.Floor, "horizontal-up", new PoseF(0, 0, 0, 0, 0, 0, 1), Square));
            Quat turn = SceneMath.AxisAngle(new Vec3(1, 0, 0), -90);
            ScenePlaneRecord wall = ScenePlaneRecord.FromUnity("wall-1", PlaneClasses.WallFace, "vertical",
                                                               new PoseF(0, 1.25f, 1.5f, (float)turn.X, (float)turn.Y, (float)turn.Z, (float)turn.W), Square);
            wall.Epoch = 1;
            scene.SetPlane(wall);
            SceneVolumeRecord couch = SceneVolumeRecord.FromUnity("vol-b", BoxClasses.Couch, new PoseF(2, 0.4f, 1, 0, 0, 0, 1), new Vec3(2, 0.8, 0.9));
            couch.Epoch = 1;
            scene.SetVolume(couch);
            scene.SetMesh(SceneMeshRecord.FromUnity("m1", "GLOBAL_MESH", PoseF.Identity, new float[] { 0, 0, 0, 1, 0, 0, 0, 0, 1 }, new[] { 0, 1, 2 }));
            return scene;
        }

        private static object Sidecar(ScanExportResult result)
        {
            return ScanContract.Parse(result.Sidecar.ToString(Formatting.None), "the sidecar");
        }

        // ── The sidecar (scan-sidecar.json) ──────────────────────────────────────────────────────────────────────────

        [TestCase(ArKitLoader, SceneGraph.ArKitSource)]
        [TestCase(ArCoreLoader, SceneGraph.ArCoreSource)]
        [TestCase(OpenXrLoader, SceneGraph.MetaOpenXrSource)]
        public void TheSidecarOfAScanFromEachRuntime_FitsTheContract_AndNamesThatRuntime(string loader, string source)
        {
            Assert.AreEqual(source, SceneGraph.SourceForLoader(loader), "the source the recorder sets when " + loader + " runs");
            ScanExportResult result = ScanExport.Build(new ScanExportInput
            {
                SessionId = "sess-42",
                CapturedAt = At,
                ExportedAt = At,
                ScanName = "ios-scan-2026-12-02T10-15-30",
                Objects = ScanExport.FromBook(Book()),
                Scene = Scene(SceneGraph.SourceForLoader(loader)),
                CameraPath = Path,
                Device = new JObject { ["model"] = "iPhone16,1", ["os"] = "iOS 26.1" },
                EnabledFeatures = new string[0],
                RoomSetupOffered = true,
            });
            object sidecar = Sidecar(result);

            var contract = ScanContract.Load("scan-sidecar.json");
            Assert.AreEqual(ScanServer.ScanMetadataPart, ScanContract.Text(contract, "part"), "the part ScanServerClient.UploadScan sends it in");
            ScanContract.AssertFits(sidecar, ScanContract.Fields(contract, "fields"), true, "the sidecar of the " + source + " scan",
                                    ScanContract.Values(contract, "values"));

            // Unity has no geographic bearing in this capture. A local AR heading cannot supply its north reference.
            Assert.IsNull(ScanContract.At(sidecar, "geoBearing"));
            Assert.IsNull(ScanContract.At(sidecar, "geoBearingReference"));
            Assert.AreEqual("string|null?", ScanContract.Fields(contract, "fields")["geoBearingReference"]);
            CollectionAssert.AreEquivalent(new[] { "magnetic", "true" }, ScanContract.Values(contract, "values")["geoBearingReference"]);

            Assert.AreEqual(source, ScanContract.Text(sidecar, "sceneGraph.source"));
            foreach (string records in new[] { "planes", "meshes", "volumes" })
            {
                List<object> written = ScanContract.List(sidecar, "sceneGraph." + records);
                Assert.IsNotEmpty(written, "the scene's " + records + " are written");
                foreach (object record in written) Assert.AreEqual(source, ScanContract.Text(record, "source"), "each of the " + records + " names the runtime");
            }
            // Every kind of object, so the check above saw each optional field the export writes.
            List<object> detections = ScanContract.List(sidecar, "detections");
            Assert.AreEqual(3, detections.Count);
            foreach (string field in new[] { "facts", "factSources", "descriptionSource", "fields", "aiLabel", "sceneObjectId", "obb", "captureIndex" })
            {
                Assert.IsTrue(detections.Any(d => ScanContract.At(d, field) != null), "an object carries " + field);
            }
        }

        /// G20: the Place a scan was started for (a projectId of the Scan server's `GET /projects`) is its sidecar's
        /// `projectId`, which the contract types "string|null", and its scene's; with no Place, null as before.
        [TestCase("proj-2", "proj-2")]
        [TestCase("", null)]
        [TestCase(null, null)]
        public void TheScansPlace_IsItsProjectId_OrNull(string projectId, string written)
        {
            ScanExportResult result = ScanExport.Build(new ScanExportInput
            {
                SessionId = "sess-42",
                CapturedAt = At,
                ExportedAt = At,
                ScanName = "quest-scan-2026-12-02T10-15-30",
                ProjectId = projectId,
                Objects = ScanExport.FromBook(Book()),
                Scene = Scene(SceneGraph.MetaOpenXrSource),
                CameraPath = Path,
                Device = new JObject { ["model"] = "iPhone16,1", ["os"] = "iOS 26.1" },
                EnabledFeatures = new string[0],
                RoomSetupOffered = true,
            });
            object sidecar = Sidecar(result);
            var contract = ScanContract.Load("scan-sidecar.json");
            ScanContract.AssertFits(sidecar, ScanContract.Fields(contract, "fields"), true, "the sidecar of a scan for a Place",
                                    ScanContract.Values(contract, "values"));
            Assert.AreEqual(written, ScanContract.At(sidecar, "projectId"), "the sidecar names the Place");
            Assert.IsTrue(GlbFile.TryRead(result.Glb, out GlbFile file, out string error), error);
            JToken scene = file.Json["scenes"][0]["extras"]["projectId"];
            Assert.IsNotNull(scene, "the scene's extras have a projectId");
            Assert.AreEqual(written, scene.Type == JTokenType.Null ? null : (string)scene, "and so does the scene");
        }

        [Test]
        public void EverySourceTheAppWrites_IsOneTheServerTakes()
        {
            List<object> sources = ScanContract.List(ScanContract.Load("limits.json"), "sceneSources");
            var contract = ScanContract.Load("scan-sidecar.json");
            CollectionAssert.AreEquivalent(sources, ScanContract.Values(contract, "values")["sceneGraph.source"], "the sidecar takes the sources the server does");
            foreach (string loader in new[] { ArKitLoader, ArCoreLoader, OpenXrLoader })
            {
                CollectionAssert.Contains(sources, SceneGraph.SourceForLoader(loader), loader);
            }
            CollectionAssert.Contains(sources, new SceneGraph().Source, "the source of a scene recorded with no XR loader running (the Editor)");
            CollectionAssert.Contains(sources, SceneGraph.ArKitSource);
            CollectionAssert.Contains(sources, SceneGraph.ArCoreSource);
            CollectionAssert.Contains(sources, SceneGraph.MetaOpenXrSource);
        }

        [Test]
        public void TheContractsExampleSidecar_IsWhatScanExportWrites()
        {
            var contract = ScanContract.Load("scan-sidecar.json");
            object example = ScanContract.At(contract, "example");
            double N(object node, string path) => ScanContract.Number(node, path);
            string T(object node, string path) => ScanContract.Text(node, path);
            Vec3 V(object node, string path) => new Vec3(N(node, path + ".x"), N(node, path + ".y"), N(node, path + ".z"));
            Quat Q(object node, string path) => new Quat(N(node, path + ".x"), N(node, path + ".y"), N(node, path + ".z"), N(node, path + ".w"));

            // The objects are in the scan frame; the scene's records come from Unity's frame, (x, y, -z).
            var objects = new List<ExportObject>();
            foreach (object d in ScanContract.List(example, "detections"))
            {
                objects.Add(new ExportObject
                {
                    Label = T(d, "label"),
                    Confidence = N(d, "confidence"),
                    WorldPos = V(d, "worldPos"),
                    WorldRot = Q(d, "worldRot"),
                    Description = T(d, "description"),
                    LabelSource = T(d, "labelSource"),
                    Origin = T(d, "origin"),
                    Placement = T(d, "placement"),
                    Obb = new OrientedBox(V(d, "obb.center"), Q(d, "obb.rotation"), V(d, "obb.size")),
                    ObbBasis = T(d, "obb.basis"),
                    CaptureIndex = (int)N(d, "captureIndex"),
                });
            }
            var scene = new SceneGraph { Source = SceneGraph.SourceForLoader(ArKitLoader) };
            Assert.AreEqual(T(example, "sceneGraph.source"), scene.Source, "the example is an iPhone's scan");
            foreach (object p in ScanContract.List(example, "sceneGraph.planes"))
            {
                Assert.AreEqual("floor", T(p, "semanticLabel"));
                // FromUnity turns an outline point (x, z) into (x, -z), so the example's polygon goes in turned back.
                var boundary = new List<Vec2>();
                foreach (List<object> point in ScanContract.List(p, "polygon").Cast<List<object>>()) boundary.Add(new Vec2((double)point[0], -(double)point[1]));
                scene.SetPlane(ScenePlaneRecord.FromUnity(T(p, "id"), PlaneClasses.Floor, "horizontal-up", PoseF.Identity, boundary));
            }
            foreach (object v in ScanContract.List(example, "sceneGraph.volumes"))
            {
                Assert.AreEqual("table", T(v, "semanticLabel"));
                Vec3 center = V(v, "center");
                scene.SetVolume(SceneVolumeRecord.FromUnity(T(v, "id"), BoxClasses.Table, new PoseF((float)center.X, (float)center.Y, -(float)center.Z, 0, 0, 0, 1), V(v, "size")));
            }
            CollectionAssert.IsEmpty(ScanContract.List(example, "sceneGraph.meshes"));

            ScanExportResult result = ScanExport.Build(new ScanExportInput
            {
                SessionId = T(example, "sessionId"),
                CapturedAt = T(example, "capturedAt"),
                ExportedAt = T(example, "exportedAt"),
                ScanName = T(example, "scanName"),
                Objects = objects,
                Scene = scene,
                CameraPath = Path.Take((int)N(example, "poseCount")).ToArray(),
                Device = JObject.Parse(ScanContract.Show(ScanContract.Object(example, "device"))),
                EnabledFeatures = ScanContract.List(example, "sceneGraph.enabledFeatures").Cast<string>().ToArray(),
                RoomSetupOffered = (bool)ScanContract.At(example, "sceneGraph.roomSetup.offered"),
                RoomSetupStarted = (bool)ScanContract.At(example, "sceneGraph.roomSetup.started"),
                AutoSaved = (bool)ScanContract.At(example, "autoSaved"),
            });
            Assert.AreEqual(T(example, "generator"), ScanExport.Generator);
            string json = result.Sidecar.ToString(Formatting.None);
            List<string> differences = ScanContract.Differences(example, Sidecar(result), 1e-6);
            Assert.IsEmpty(differences, "ScanExport writes the contract's example as it is:\n  " + string.Join("\n  ", differences) + "\n" + json);
        }

        // ── /infer (infer.json, limits.json) ─────────────────────────────────────────────────────────────────────────

        [Test]
        public void AnInferCall_SendsTheContractsParts()
        {
            var call = ScanContract.Load("infer.json");
            Assert.AreEqual("POST " + InferService.InferPath, ScanContract.Text(call, "call"));
            Assert.AreEqual("form", ScanContract.Text(call, "request.body"));
            Dictionary<string, object> parts = ScanContract.Object(call, "request.parts");
            // What InferClient sends through ScanServerClient.PostImage: the frame, and the mode that asks for its objects.
            string[] sent = { ScanServer.ImagePart, InferService.ModeField };
            CollectionAssert.IsSubsetOf(sent, parts.Keys, "every part InferClient sends is one the server reads");
            foreach (KeyValuePair<string, object> part in parts)
            {
                if (true.Equals(ScanContract.At(part.Value, "required"))) CollectionAssert.Contains(sent, part.Key, "InferClient sends every required part");
            }
            Assert.AreEqual("file", ScanContract.Text(parts, ScanServer.ImagePart + ".kind"));
            Assert.AreEqual(ScanServer.JpegType, ScanContract.Text(parts, ScanServer.ImagePart + ".contentType"));
            Assert.AreEqual(InferService.ImageFileName, ScanContract.Text(parts, ScanServer.ImagePart + ".fileName"));
            Assert.AreEqual("text", ScanContract.Text(parts, InferService.ModeField + ".kind"));
            CollectionAssert.Contains(ScanContract.List(parts, InferService.ModeField + ".values"), InferService.DetectMode);
        }

        [Test]
        public void TheContractsInferReply_IsRead_FieldByField()
        {
            var call = ScanContract.Load("infer.json");
            CollectionAssert.Contains(ScanContract.List(call, "reply.status"), 200.0);
            CollectionAssert.IsSubsetOf(new[] { "[]", "[].label", "[].bbox", "[].bbox[]", "[].confidence", "[].description", "[].attributes" },
                                        ScanContract.Fields(call, "reply.fields").Keys, "the members InferService reads");
            List<object> example = ScanContract.List(call, "reply.example");
            Assert.IsTrue(InferService.TryParseReply(ScanContract.Show(example), out InferReply reply, out string error), error);
            Assert.AreEqual(example.Count, reply.Detections.Count);
            Assert.AreEqual(0, reply.Skipped, "every detection in the example is read");
            for (int i = 0; i < example.Count; i++)
            {
                object expected = example[i];
                InferDetection read = reply.Detections[i];
                Assert.AreEqual(ScanContract.Text(expected, "label"), read.Label);
                List<object> bbox = ScanContract.List(expected, "bbox");
                CollectionAssert.AreEqual(bbox.Cast<double>().ToArray(), new[] { read.Box.X1, read.Box.Y1, read.Box.X2, read.Box.Y2 }, "[x1, y1, x2, y2]");
                Assert.AreEqual(ScanContract.Number(expected, "confidence"), read.Confidence, 1e-12);
                Assert.AreEqual(ScanContract.Text(expected, "description"), read.Description);
                Assert.IsNotNull(read.Attributes, "the model's own words are kept");
                CollectionAssert.IsEmpty(read.FactProblems, "the example's words read as facts");
                Assert.IsFalse(read.Facts.IsEmpty, "and give some");
            }
        }

        [Test]
        public void EveryInferFailureInTheContract_IsReadAndRetriedAsItSays()
        {
            var call = ScanContract.Load("infer.json");
            CollectionAssert.AreEquivalent(new[] { "error", "code" }, ScanContract.Fields(call, "reply.errorFields").Keys, "the members InferService reads");
            List<object> errors = ScanContract.List(call, "reply.errors");
            Assert.IsNotEmpty(errors);
            foreach (object failure in errors)
            {
                long status = (long)ScanContract.Number(failure, "status");
                string code = ScanContract.Text(failure, "code");
                string body = "{\"error\":\"the server's words\",\"code\":\"" + code + "\"}";
                string what = status + " " + code;
                Assert.AreEqual(code, InferService.ErrorCode(body), what);
                Assert.AreEqual((bool)ScanContract.At(failure, "retry"), InferService.IsRetryable(status, body), what + ": whether a later frame is tried");
                StringAssert.Contains("the server's words", InferService.DescribeError(status, body), what);
            }
        }

        [Test]
        public void TheInferTimeout_OutlastsTheServersOwnWaits()
        {
            var limits = ScanContract.Load("limits.json");
            double timeoutMs = InferService.TimeoutSeconds * 1000.0;
            Assert.GreaterOrEqual(timeoutMs, ScanContract.Number(limits, "inferClientTimeoutMinMs"));
            Assert.Greater(timeoutMs, ScanContract.Number(limits, "inferModelLoadWaitMs") + ScanContract.Number(limits, "inferTimeoutMs"),
                           "a slow call ends in the server's 503 or 504, not in the client's own timeout");
        }
    }
}

using System;
using System.Collections.Generic;
using Companion.Capture;
using Newtonsoft.Json.Linq;

namespace Companion.Perception.Scene
{
    /// <summary>
    /// One plane of the room in the contract's convention (Companion-Scan <c>ScenePlane</c>, src/world/types.ts): its pose
    /// in the scan frame with the plane's normal along the pose's +Y, its outline in the pose's own x and z, the same
    /// outline in the scan frame, and its tag. AR Foundation's planes already put the normal on +Y and the boundary in
    /// x and z, so the only change is the Z mirror into the scan frame (<see cref="FromUnity"/>).
    /// </summary>
    public sealed class ScenePlaneRecord
    {
        public string Id { get; set; } = string.Empty;
        /// <summary>The editor's tag word (wall, floor, table...), or null.</summary>
        public string SemanticLabel { get; set; }
        /// <summary>Meta's own label (WALL_FACE...), unchanged, or null.</summary>
        public string RawSemanticLabel { get; set; }
        /// <summary>"horizontal", "vertical" or null.</summary>
        public string Orientation { get; set; }
        /// <summary>The plane's pose in the scan frame; its local +Y is the normal.</summary>
        public PoseF Pose { get; set; } = PoseF.Identity;
        /// <summary>The outline in the pose's own x and z, metres, in the runtime's order.</summary>
        public List<Vec2> Polygon { get; } = new List<Vec2>();
        /// <summary>The outline in the scan frame.</summary>
        public List<Vec3> Outline { get; } = new List<Vec3>();
        public double AreaM2 { get; set; }
        /// Only a complete runtime boundary in a valid pose can back a user sync mark.
        public bool HasMeasuredBoundary { get; private set; }
        public bool ExtentBoundary { get; private set; }
        public int? Epoch { get; set; }

        /// <summary>
        /// A plane AR Foundation reports, in the scan frame: <paramref name="unityPose"/> is the plane's transform in Unity's
        /// world, <paramref name="boundary"/> its outline in plane space (x, z as Vector2 x, y), and
        /// <paramref name="alignment"/> "horizontal-up", "horizontal-down", "vertical" or null (then the normal decides).
        /// A point (x, z) of the outline is (x, -z) in the mirrored plane: the mirror turns the plane's local z over.
        /// </summary>
        public static ScenePlaneRecord FromUnity(string id, uint classifications, string alignment, PoseF unityPose,
                                                 IEnumerable<Vec2> boundary, bool hasBoundaryVertices = true)
        {
            string raw = SceneLabels.MetaPlaneLabel(classifications);
            var plane = new ScenePlaneRecord
            {
                Id = id ?? string.Empty,
                RawSemanticLabel = raw,
                SemanticLabel = SceneLabels.Normalize(raw),
                Pose = ScanCoordinates.Pose(PoseMath.Normalized(unityPose)),
                ExtentBoundary = !hasBoundaryVertices,
                HasMeasuredBoundary = hasBoundaryVertices && PoseMath.IsRigid(unityPose),
            };
            Vec3 position = SceneMath.PositionOf(unityPose);
            Quat rotation = SceneMath.Normalized(SceneMath.RotationOf(unityPose));
            if (boundary != null)
            {
                foreach (Vec2 point in boundary)
                {
                    if (!point.IsFinite) { plane.HasMeasuredBoundary = false; continue; }
                    plane.Polygon.Add(new Vec2(point.X, -point.Y));
                    plane.Outline.Add(ScanCoordinates.Point(SceneMath.Transform(position, rotation, new Vec3(point.X, 0, point.Y))));
                }
            }
            plane.AreaM2 = Math.Abs(PolygonTriangulator.SignedArea(plane.Polygon));
            plane.HasMeasuredBoundary &= plane.Polygon.Count >= 3 && plane.AreaM2 > 0;
            plane.Orientation = OrientationOf(alignment, SceneMath.Rotate(rotation, new Vec3(0, 1, 0)));
            return plane;
        }

        /// <summary>"horizontal" or "vertical" from AR Foundation's alignment, else from the normal (within about 25°).</summary>
        public static string OrientationOf(string alignment, Vec3 normal)
        {
            switch (alignment)
            {
                case "horizontal-up":
                case "horizontal-down":
                    return "horizontal";
                case "vertical":
                    return "vertical";
            }
            if (!normal.IsFinite) return null;
            double up = Math.Abs(normal.Normalized().Y);
            if (up >= 0.9) return "horizontal";
            if (up <= 0.42) return "vertical";
            return null;
        }

        /// <summary>The record as the sidecar's <c>sceneGraph.planes</c> holds it, from the runtime <paramref name="source"/> names.</summary>
        public JObject ToJson(string source = SceneGraph.MetaOpenXrSource)
        {
            var polygon = new JArray();
            foreach (Vec2 p in Polygon) polygon.Add(new JArray(SceneJson.Round(p.X, 4), SceneJson.Round(p.Y, 4)));
            var outline = new JArray();
            foreach (Vec3 p in Outline) outline.Add(new JArray(SceneJson.Round(p.X, 4), SceneJson.Round(p.Y, 4), SceneJson.Round(p.Z, 4)));
            var json = new JObject
            {
                ["id"] = Id,
                ["semanticLabel"] = SemanticLabel,
                ["rawSemanticLabel"] = RawSemanticLabel,
                ["orientation"] = Orientation,
                ["pose"] = SceneJson.Pose(Pose),
                ["polygon"] = polygon,
                ["outline"] = outline,
                ["areaM2"] = SceneJson.Round(AreaM2, 4),
                ["source"] = source,
            };
            if (ExtentBoundary) json["boundary"] = "extent";
            if (Epoch.HasValue) json["epoch"] = Epoch.Value;
            return json;
        }
    }

    /// <summary>
    /// A bounded object the runtime knows: a Space Setup volume (a table, a couch, a bed). Companion-Scan's
    /// <c>SceneVolume</c>: centre and rotation in the scan frame, full side lengths along the box's own x, y (up) and z.
    /// </summary>
    public sealed class SceneVolumeRecord
    {
        public string Id { get; set; } = string.Empty;
        public string SemanticLabel { get; set; }
        public string RawSemanticLabel { get; set; }
        /// <summary>The box in the scan frame, its own +Y up.</summary>
        public OrientedBox Box { get; set; }
        public int? Epoch { get; set; }

        /// <summary>The box in Unity's world, its own +Y up: for pins and for adopting detections, which work in Unity's frame.</summary>
        public OrientedBox UnityBox { get; private set; }

        /// <summary>
        /// A box AR Foundation reports (its pose is the box's centre, its size along its own x, y and z), made upright
        /// (<see cref="OrientedBox.Upright"/>) and put in the scan frame.
        /// </summary>
        public static SceneVolumeRecord FromUnity(string id, uint classifications, PoseF unityPose, Vec3 size)
        {
            string raw = SceneLabels.MetaBoxLabel(classifications);
            OrientedBox upright = new OrientedBox(SceneMath.PositionOf(unityPose), SceneMath.RotationOf(unityPose),
                                                  new Vec3(Math.Abs(size.X), Math.Abs(size.Y), Math.Abs(size.Z))).Upright();
            return new SceneVolumeRecord
            {
                Id = id ?? string.Empty,
                RawSemanticLabel = raw,
                SemanticLabel = SceneLabels.Normalize(raw),
                UnityBox = upright,
                Box = upright.ToScan(),
            };
        }

        /// <summary>The record as the sidecar's <c>sceneGraph.volumes</c> holds it, from the runtime <paramref name="source"/> names.</summary>
        public JObject ToJson(string source = SceneGraph.MetaOpenXrSource)
        {
            var json = new JObject
            {
                ["id"] = Id,
                ["semanticLabel"] = SemanticLabel,
                ["rawSemanticLabel"] = RawSemanticLabel,
                ["center"] = SceneJson.Vector(Box.Center),
                ["rotation"] = SceneJson.Rotation(Box.Rotation),
                ["size"] = SceneJson.Vector(Box.Size),
                ["source"] = source,
            };
            if (Epoch.HasValue) json["epoch"] = Epoch.Value;
            return json;
        }
    }

    /// <summary>
    /// A mesh the runtime gives (Meta's room mesh), in the scan frame: the node pose, and the vertices in the node's own
    /// frame with the triangles in glTF's winding (<see cref="ScanCoordinates"/>). Companion-Scan's <c>SceneMesh</c>
    /// is the summary without the vertices, which go only into the GLB.
    /// </summary>
    public sealed class SceneMeshRecord
    {
        public string Id { get; set; } = string.Empty;
        public string SemanticLabel { get; set; }
        public string RawSemanticLabel { get; set; }
        public PoseF Pose { get; set; } = PoseF.Identity;
        public Vec3 BoundsMin { get; set; }
        public Vec3 BoundsMax { get; set; }
        public float[] Positions { get; set; } = new float[0];
        public uint[] Indices { get; set; } = new uint[0];
        public int VertexCount => Positions.Length / 3;
        public int TriangleCount => Indices.Length / 3;
        /// <summary>The GLB node that holds the geometry, once an export wrote one; null when it was left out.</summary>
        public string GlbNode { get; set; }
        public int? Epoch { get; set; }

        /// <summary>A mesh from Unity: its transform in Unity's world, its vertices (x, y, z each) and its triangle list.</summary>
        public static SceneMeshRecord FromUnity(string id, string rawLabel, PoseF unityPose, IReadOnlyList<float> vertices, IReadOnlyList<int> triangles)
        {
            float[] positions = ScanCoordinates.Positions(vertices);
            var mesh = new SceneMeshRecord
            {
                Id = id ?? string.Empty,
                RawSemanticLabel = rawLabel,
                SemanticLabel = SceneLabels.Normalize(rawLabel),
                Pose = ScanCoordinates.Pose(PoseMath.Normalized(unityPose)),
                Positions = positions,
                Indices = ScanCoordinates.Triangles(triangles, positions.Length / 3),
            };
            mesh.ComputeBounds();
            return mesh;
        }

        private void ComputeBounds()
        {
            if (Positions.Length < 3)
            {
                BoundsMin = Vec3.Zero;
                BoundsMax = Vec3.Zero;
                return;
            }
            double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
            for (int i = 0; i + 2 < Positions.Length; i += 3)
            {
                minX = Math.Min(minX, Positions[i]);
                minY = Math.Min(minY, Positions[i + 1]);
                minZ = Math.Min(minZ, Positions[i + 2]);
                maxX = Math.Max(maxX, Positions[i]);
                maxY = Math.Max(maxY, Positions[i + 1]);
                maxZ = Math.Max(maxZ, Positions[i + 2]);
            }
            BoundsMin = new Vec3(minX, minY, minZ);
            BoundsMax = new Vec3(maxX, maxY, maxZ);
        }

        /// <summary>The record as the sidecar's <c>sceneGraph.meshes</c> holds it, from the runtime <paramref name="source"/> names.</summary>
        public JObject ToJson(string source = SceneGraph.MetaOpenXrSource)
        {
            var json = new JObject
            {
                ["id"] = Id,
                ["semanticLabel"] = SemanticLabel,
                ["rawSemanticLabel"] = RawSemanticLabel,
                ["pose"] = SceneJson.Pose(Pose),
                ["boundsLocal"] = new JObject { ["min"] = SceneJson.Vector(BoundsMin), ["max"] = SceneJson.Vector(BoundsMax) },
                ["vertexCount"] = VertexCount,
                ["triangleCount"] = TriangleCount,
                ["source"] = source,
            };
            if (GlbNode != null) json["glbNode"] = GlbNode;
            if (Epoch.HasValue) json["epoch"] = Epoch.Value;
            return json;
        }
    }

    /// <summary>
    /// What the runtime knows of the room, in the scan frame: planes, volumes and meshes by id, in the order first seen.
    /// It is the Unity app's side of Companion-Scan's <c>SceneCapability</c>: <see cref="SummaryJson"/> is the upload
    /// sidecar's <c>sceneGraph</c> (<c>SceneGraphSummary</c>), and the GLB export draws its planes and meshes.
    /// </summary>
    public sealed class SceneGraph
    {
        /// <summary>
        /// Companion-Scan's <c>SceneSource</c> values (src/world/types.ts) for the runtimes this app runs on: Meta's scene on a
        /// Quest, ARKit's on an iPhone or iPad, ARCore's on an Android phone. The server takes no other (the Scan contract's
        /// sceneSources), so Android XR's OpenXR runtime (the Aura) is written as Meta's, as every scan was before.
        /// </summary>
        public const string MetaOpenXrSource = "meta-openxr";
        public const string ArKitSource = "arkit";
        public const string ArCoreSource = "arcore";

        /// <summary>
        /// The <c>SceneSource</c> of everything this graph records: the runtime that reported it, which the recorder sets from
        /// the XR loader that runs (<see cref="SourceForLoader"/>). Meta's until then.
        /// </summary>
        public string Source { get; set; } = MetaOpenXrSource;

        /// <summary>
        /// The source of the scene an XR loader's runtime reports, from the loader's type name: ARKit's loader gives
        /// <see cref="ArKitSource"/>, ARCore's <see cref="ArCoreSource"/>, an OpenXR loader <see cref="MetaOpenXrSource"/>;
        /// null for any other (or none).
        /// </summary>
        public static string SourceForLoader(string loaderTypeName)
        {
            if (string.IsNullOrEmpty(loaderTypeName)) return null;
            if (loaderTypeName.EndsWith(".ARKitLoader", StringComparison.Ordinal)) return ArKitSource;
            if (loaderTypeName.EndsWith(".ARCoreLoader", StringComparison.Ordinal)) return ArCoreSource;
            if (loaderTypeName.IndexOf("OpenXR", StringComparison.Ordinal) >= 0) return MetaOpenXrSource;
            return null;
        }

        /// <summary>What the frame is: Unity's XR Origin world (floor level), mirrored to right-handed as the keyframes are.</summary>
        public const string ReferenceSpace = "unity-xr-origin-floor";

        private readonly List<ScenePlaneRecord> _planes = new List<ScenePlaneRecord>();
        private readonly List<SceneVolumeRecord> _volumes = new List<SceneVolumeRecord>();
        private readonly List<SceneMeshRecord> _meshes = new List<SceneMeshRecord>();

        public MeasuredFloorSync FloorSync { get; }
        public SceneGraph() { FloorSync = new MeasuredFloorSync(this); }

        public IReadOnlyList<ScenePlaneRecord> Planes => _planes;
        public IReadOnlyList<SceneVolumeRecord> Volumes => _volumes;
        public IReadOnlyList<SceneMeshRecord> Meshes => _meshes;

        /// <summary>Bumped by every change, so a reader can tell the scene moved on.</summary>
        public int Version { get; private set; }

        public void SetPlane(ScenePlaneRecord plane)
        {
            if (plane == null) return;
            ScenePlaneRecord previous = _planes.Find(p => p.Id == plane.Id);
            if (previous != null && previous != plane) FloorSync.Forget(previous);
            FloorSync.Observe(plane);
            Replace(_planes, plane, p => p.Id == plane.Id);
        }

        public void SetVolume(SceneVolumeRecord volume)
        {
            Replace(_volumes, volume, v => v.Id == volume.Id);
        }

        public void SetMesh(SceneMeshRecord mesh)
        {
            Replace(_meshes, mesh, m => m.Id == mesh.Id);
        }

        /// <summary>Removes a plane, volume or mesh the runtime no longer reports (Space Setup was run again).</summary>
        public bool Remove(string id)
        {
            foreach (var plane in _planes)
                if (plane.Id == id) FloorSync.Forget(plane, removed: true);
            int removed = _planes.RemoveAll(p => p.Id == id) + _volumes.RemoveAll(v => v.Id == id) + _meshes.RemoveAll(m => m.Id == id);
            if (removed > 0) Version++;
            return removed > 0;
        }

        public SceneVolumeRecord Volume(string id)
        {
            return _volumes.Find(v => v.Id == id);
        }

        /// <summary>The floor's height in the scan frame: the largest horizontal plane tagged floor, else null.</summary>
        public double? FloorY => LargestHeight("floor");

        /// <summary>The ceiling's height in the scan frame, else null.</summary>
        public double? CeilingY => LargestHeight("ceiling");

        /// <summary>
        /// The sidecar's <c>sceneGraph</c> (<c>SceneGraphSummary</c>, version 1): no mesh vertices, which stay in the GLB.
        /// <paramref name="enabledFeatures"/> is what the session was granted (the OpenXR extensions the runtime enabled).
        /// The volumes named in <paramref name="leaveOutVolumeIds"/> (the ones a person deleted) are left out.
        /// </summary>
        public JObject SummaryJson(IEnumerable<string> enabledFeatures, bool roomSetupOffered, bool roomSetupStarted,
                                   IEnumerable<string> leaveOutVolumeIds = null, bool includeFloorSync = true)
        {
            var planes = new JArray();
            foreach (ScenePlaneRecord plane in _planes) planes.Add(plane.ToJson(Source));
            var meshes = new JArray();
            foreach (SceneMeshRecord mesh in _meshes) meshes.Add(mesh.ToJson(Source));
            var leftOut = new HashSet<string>(leaveOutVolumeIds ?? new string[0], StringComparer.Ordinal);
            var volumes = new JArray();
            foreach (SceneVolumeRecord volume in _volumes)
            {
                if (!leftOut.Contains(volume.Id)) volumes.Add(volume.ToJson(Source));
            }
            var json = new JObject
            {
                ["version"] = 1,
                ["source"] = Source,
                ["referenceSpace"] = ReferenceSpace,
            };
            if (enabledFeatures != null) json["enabledFeatures"] = new JArray(new List<string>(enabledFeatures).ToArray());
            json["floorY"] = FloorY.HasValue ? (JToken)SceneJson.Round(FloorY.Value, 4) : JValue.CreateNull();
            json["ceilingY"] = CeilingY.HasValue ? (JToken)SceneJson.Round(CeilingY.Value, 4) : JValue.CreateNull();
            json["planes"] = planes;
            json["meshes"] = meshes;
            json["volumes"] = volumes;
            if (includeFloorSync) FloorSync.WriteTo(json);
            json["roomSetup"] = new JObject { ["offered"] = roomSetupOffered, ["started"] = roomSetupStarted };
            return json;
        }

        private double? LargestHeight(string tag)
        {
            ScenePlaneRecord best = null;
            foreach (ScenePlaneRecord plane in _planes)
            {
                if (plane.SemanticLabel != tag) continue;
                if (best == null || plane.AreaM2 > best.AreaM2) best = plane;
            }
            return best != null ? best.Pose.Y : (double?)null;
        }

        private void Replace<T>(List<T> list, T item, Predicate<T> same)
        {
            if (item == null) return;
            int at = list.FindIndex(same);
            if (at >= 0) list[at] = item;
            else list.Add(item);
            Version++;
        }
    }

    /// <summary>The JSON shapes the scene records share, with numbers rounded to keep the sidecar small.</summary>
    public static class SceneJson
    {
        public static JObject Vector(Vec3 v, int digits = 4)
        {
            return new JObject { ["x"] = Round(v.X, digits), ["y"] = Round(v.Y, digits), ["z"] = Round(v.Z, digits) };
        }

        public static JObject Rotation(Quat q)
        {
            Quat n = SceneMath.Normalized(q);
            return new JObject { ["x"] = Round(n.X, 6), ["y"] = Round(n.Y, 6), ["z"] = Round(n.Z, 6), ["w"] = Round(n.W, 6) };
        }

        public static JObject Pose(PoseF pose)
        {
            return new JObject
            {
                ["position"] = Vector(new Vec3(pose.X, pose.Y, pose.Z)),
                ["rotation"] = Rotation(new Quat(pose.Qx, pose.Qy, pose.Qz, pose.Qw)),
            };
        }

        /// <summary>A finite number rounded to <paramref name="digits"/> decimals, written without ".0" when whole; NaN and infinity are 0.</summary>
        public static JValue Round(double value, int digits)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return new JValue(0);
            double rounded = Math.Round(value, digits, MidpointRounding.AwayFromZero);
            if (rounded == 0) rounded = 0; // no "-0"
            return Facts.ObjectFacts.JsonNumber(rounded);
        }
    }
}

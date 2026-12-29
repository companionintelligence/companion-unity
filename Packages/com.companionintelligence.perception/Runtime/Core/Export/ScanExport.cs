using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Companion.Capture;
using Companion.Perception.Facts;
using Companion.Perception.Scene;
using Companion.Perception.Tagging;
using Newtonsoft.Json.Linq;

namespace Companion.Perception.Export
{
    /// <summary>
    /// One object as a scan uploads it, in the scan frame: a detection node of the GLB and an entry of the sidecar's
    /// <c>detections</c>. The fields are Companion-Scan's <c>WorldDetection</c> with the facts lineage of the wire
    /// conventions (facts, factSources, aiLabel, labelSource, origin, placement, sceneObjectId, obb).
    /// </summary>
    public sealed class ExportObject
    {
        /// <summary>
        /// The object's stable id (<see cref="TaggedObject.ObjectId"/>, a UUID), which names its detection node and is its
        /// <c>objectId</c> in the node's extras and the sidecar. Null, or not usable as one
        /// (<see cref="ScanExport.IsUsableObjectId"/>): the export numbers the object by label and place instead, as
        /// gltf.ts does (<see cref="ScanExport.ObjectId(string, int)"/>).
        /// </summary>
        public string ObjectId { get; set; }
        public string Label { get; set; } = string.Empty;
        public double Confidence { get; set; }
        public string Description { get; set; } = string.Empty;
        /// <summary>A person wrote the description: written as <c>descriptionSource: "user"</c>.</summary>
        public bool DescriptionByUser { get; set; }
        /// <summary>A person's own fields (<see cref="TaggedObject.Fields"/>), written as <c>fields</c> when there are any.</summary>
        public IReadOnlyList<TagField> Fields { get; set; } = new TagField[0];
        public Vec3 WorldPos { get; set; }
        public Quat WorldRot { get; set; } = Quat.Identity;
        /// <summary>The 2D box of the sighting it came from, fractions of the frame; null for a scene or hand-placed object.</summary>
        public NormalizedBox? ImageBox { get; set; }
        public string ThumbnailDataUrl { get; set; }
        public long CaptureTimestampMs { get; set; }
        public int? CaptureIndex { get; set; }
        public SourcedFacts Facts { get; set; } = new SourcedFacts();
        public string AiLabel { get; set; }
        public string LabelSource { get; set; } = "vision";
        public string Origin { get; set; } = "vision";
        public string Placement { get; set; }
        public string SceneObjectId { get; set; }
        /// <summary>The box in the scan frame, or null.</summary>
        public OrientedBox? Obb { get; set; }
        /// <summary>"scene-volume", "scene-mesh", "bbox-at-distance" or "manual".</summary>
        public string ObbBasis { get; set; }
        public bool ReviewedByUser { get; set; }

        /// <summary>
        /// The box the GLB node is sized from, as gltf.ts's <c>usableBox</c>: a finite centre, every side above 0 and a
        /// rotation with a length (made unit). Null when there is none or it is not usable: the node is then the
        /// placeholder box, and neither the node nor the sidecar entry carries an <c>obb</c>.
        /// </summary>
        public OrientedBox? UsableObb
        {
            get
            {
                if (!Obb.HasValue || !Obb.Value.IsFinite) return null;
                OrientedBox box = Obb.Value;
                if (!(box.Size.X > 0 && box.Size.Y > 0 && box.Size.Z > 0)) return null;
                Quat q = box.Rotation;
                double length = Math.Sqrt(q.X * q.X + q.Y * q.Y + q.Z * q.Z + q.W * q.W);
                if (length < 1e-6) return null;
                return new OrientedBox(box.Center, new Quat(q.X / length, q.Y / length, q.Z / length, q.W / length), box.Size);
            }
        }

        /// <summary>The usable box's basis as the wire writes it: an obb named no basis is the 2D box's estimate.</summary>
        public string UsableObbBasis => UsableObb.HasValue ? (ObbBasis ?? "bbox-at-distance") : null;

        /// <summary>A usable box the runtime measured (a scene volume, a scene mesh's bounds), as gltf.ts's <c>isMeasuredBox</c>; an estimate from the image is not.</summary>
        public bool ObbMeasured => UsableObbBasis == "scene-volume" || UsableObbBasis == "scene-mesh";

        /// <summary>Whether it gets a box and a sidecar entry: the server numbers only those with a label and a finite position (detectionsFromMeta).</summary>
        public bool IsBoxDetection => Label.Length > 0 && WorldPos.IsFinite;

        /// <summary>A tag book's object in the scan frame.</summary>
        public static ExportObject From(TaggedObject item)
        {
            var result = new ExportObject
            {
                ObjectId = item.ObjectId,
                Label = item.Label ?? string.Empty,
                Confidence = item.Confidence,
                Description = item.Description ?? string.Empty,
                DescriptionByUser = item.DescriptionByUser,
                Fields = item.Fields,
                WorldPos = ScanCoordinates.Point(item.Origin == ObjectOrigin.Scene && item.Box.HasValue ? item.Box.Value.Center : item.Position),
                WorldRot = ScanCoordinates.Rotation(SceneMath.Normalized(item.Rotation)),
                ImageBox = item.ImageBox,
                CaptureTimestampMs = item.FirstSeenMs,
                CaptureIndex = item.CaptureIndex,
                Facts = item.Facts,
                AiLabel = item.AiLabel,
                LabelSource = TagNames.Of(item.LabelSource),
                Origin = TagNames.Of(item.Origin),
                Placement = item.Placement,
                SceneObjectId = item.SceneObjectId,
                Obb = item.Box.HasValue ? item.Box.Value.ToScan() : (OrientedBox?)null,
                ObbBasis = item.Box.HasValue ? item.BoxBasis : null,
                ReviewedByUser = item.ReviewedByUser,
            };
            return result;
        }
    }

    /// <summary>What one export is made from.</summary>
    public sealed class ScanExportInput
    {
        /// <summary>The Scan server's session id, or null when no session was open.</summary>
        public string SessionId { get; set; }
        /// <summary>The export's one timestamp, ISO 8601 UTC: the scene extras, every node stamp and the sidecar agree on it.</summary>
        public string CapturedAt { get; set; }
        public string ExportedAt { get; set; }
        /// <summary>The file's stem ("quest-scan-2026-11-28T10-15-30").</summary>
        public string ScanName { get; set; }
        /// <summary>
        /// The Place the scan is for, a <c>projectId</c> from the Scan server's <c>GET /projects</c> (G20): the sidecar and the
        /// scene name it, and the server files the scan in that Place's world. Null or empty: no Place (the contract's null).
        /// </summary>
        public string ProjectId { get; set; }
        public IReadOnlyList<ExportObject> Objects { get; set; } = new ExportObject[0];
        public SceneGraph Scene { get; set; }
        public bool IncludeFloorSync { get; set; } = true;
        /// <summary>The camera path in the scan frame.</summary>
        public IReadOnlyList<PoseF> CameraPath { get; set; } = new PoseF[0];
        /// <summary>The device snapshot, for the sidecar's <c>device</c>.</summary>
        public JObject Device { get; set; }
        public IEnumerable<string> EnabledFeatures { get; set; }
        public bool RoomSetupOffered { get; set; }
        public bool RoomSetupStarted { get; set; }
        public bool AutoSaved { get; set; }
        /// <summary>The floor height when the scene has no floor plane: the XR Origin sits on the floor, so 0.</summary>
        public double OriginFloorY { get; set; }
        /// <summary>
        /// The scene volumes a person deleted (<see cref="ScanExport.DeletedVolumeIds"/>): they are out of the detections,
        /// and stay out of the sidecar's <c>sceneGraph</c> too, so the server's floor plan does not draw them.
        /// </summary>
        public IEnumerable<string> DeletedVolumeIds { get; set; }
        /// <summary>Most scene-mesh vertices the GLB holds; the meshes past it are listed in the sidecar only.</summary>
        public int MaxMeshVertices { get; set; } = ScanExport.MaxMeshVertices;
    }

    /// <summary>A built export: the GLB, its sidecar, and what went into them.</summary>
    public sealed class ScanExportResult
    {
        public byte[] Glb { get; internal set; }
        public JObject Sidecar { get; internal set; }
        /// <summary>The objectIds of the detection nodes, in sidecar order.</summary>
        public IReadOnlyList<string> ObjectIds { get; internal set; }
        public int DetectionCount { get; internal set; }
        public int PoseCount { get; internal set; }
        public int PlaneCount { get; internal set; }
        public int MeshesWritten { get; internal set; }
        public int MeshVerticesWritten { get; internal set; }
        /// <summary>Scene meshes left out of the GLB by the vertex cap (still in the sidecar).</summary>
        public int MeshesLeftOut { get; internal set; }
    }

    /// <summary>
    /// Builds a scan's GLB and its upload sidecar the way Companion-Scan's web scanner does (src/export/gltf.ts), so the
    /// Spatial Editor shows a Unity scan like a web one: scene "room-scan" &gt; "Floor_Ground" &gt; "Room_Unknown" &gt; the
    /// camera path, an estimated floor (only when the scene has no floor plane), the <c>detections</c> group of
    /// labelled boxes, and the <c>scene-planes</c> and <c>scene-meshes</c> groups of the wire conventions. Everything is in
    /// the scan frame; every node carries the export's provenance stamp (<c>sessionId</c>, <c>capturedAt</c>); only
    /// detection nodes carry a <c>label</c>.
    /// </summary>
    public static class ScanExport
    {
        public const string Generator = "companion-unity-scan";
        public const int MaxMeshVertices = 200_000;
        public const string FloorName = "Floor_Ground";
        public const string RoomName = "Room_Unknown";

        private static readonly Regex NotAlphanumeric = new Regex("[^a-zA-Z0-9]");
        private static readonly Regex LeadingUnderscores = new Regex("^_+");
        private static readonly Regex Spaces = new Regex(@"\s+");

        /// <summary>The objects a tag book lists, in the scan frame, in order.</summary>
        public static List<ExportObject> FromBook(TagBook book)
        {
            var objects = new List<ExportObject>();
            if (book == null) return objects;
            foreach (TaggedObject item in book.Listed()) objects.Add(ExportObject.From(item));
            return objects;
        }

        /// <summary>The scene volumes of a tag book a person deleted, by their scene object id.</summary>
        public static List<string> DeletedVolumeIds(TagBook book)
        {
            var ids = new List<string>();
            if (book == null) return ids;
            foreach (TaggedObject item in book.All)
            {
                if (item.Origin == ObjectOrigin.Scene && item.Deleted && !string.IsNullOrEmpty(item.SceneObjectId)) ids.Add(item.SceneObjectId);
            }
            return ids;
        }

        /// <summary>
        /// The upload's file name: the device, "-scan-" and the time to the second. A Quest 3's keeps the name Quest scans
        /// always had ("quest-scan-2026-11-28T10-15-30.glb"); another device names itself by its Companion Core id
        /// ("android-scan-…", "aura-scan-…"). Every device was "quest-scan" before 2026-12-01.
        /// </summary>
        public static string FileName(DateTimeOffset at, string deviceId = null)
        {
            return DevicePrefix(deviceId) + "-scan-" + at.UtcDateTime.ToString("yyyy-MM-ddTHH-mm-ss", CultureInfo.InvariantCulture) + ".glb";
        }

        private static string DevicePrefix(string deviceId)
        {
            string id = (deviceId ?? string.Empty).Trim().ToLowerInvariant();
            if (id.Length == 0 || id == "quest3") return "quest";
            var letters = new StringBuilder(id.Length);
            foreach (char c in id)
            {
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')) letters.Append(c);
            }
            return letters.Length > 0 ? letters.ToString() : "quest";
        }

        /// <summary>The label with every character that is not a letter or digit as <c>_</c>, leading ones dropped, or "Object" (gltf.ts).</summary>
        public static string SafeName(string label)
        {
            string safe = LeadingUnderscores.Replace(NotAlphanumeric.Replace(label ?? string.Empty, "_"), "");
            return safe.Length > 0 ? safe : "Object";
        }

        /// <summary>
        /// The name and objectId of a detection node without a stable id (<see cref="ExportObject.ObjectId"/>), as gltf.ts
        /// names every box: the safe label, "_" and its 1-based place among the boxes, three digits. A tag book's objects
        /// have stable ids since 2026-12-05 (TAM-4); before, every Unity scan was numbered this way.
        /// </summary>
        public static string ObjectId(string label, int index)
        {
            return SafeName(label) + "_" + index.ToString("D3", CultureInfo.InvariantCulture);
        }

        private static readonly Regex UsableId = new Regex("^[A-Za-z0-9_.-]{1,128}$");

        /// <summary>
        /// Whether an object's own id can name its node: 1 to 128 letters, digits, "_", "." or "-", as a UUID is. Nothing
        /// that would need escaping in a URL, or split the editor's <c>scanId:name:lod</c> ids at a colon.
        /// </summary>
        public static bool IsUsableObjectId(string id) => id != null && UsableId.IsMatch(id);

        /// <summary>
        /// A box's node name and objectId: the object's own stable id, else (none, not usable, or one an earlier box of this
        /// export took) its label and place (<see cref="ObjectId(string, int)"/>), made unique in the export.
        /// </summary>
        private static string NodeId(ExportObject o, int index, HashSet<string> taken)
        {
            if (IsUsableObjectId(o.ObjectId) && taken.Add(o.ObjectId)) return o.ObjectId;
            string numbered = ObjectId(o.Label, index);
            string id = numbered;
            for (int n = 2; !taken.Add(id); n++) id = numbered + "_" + n.ToString(CultureInfo.InvariantCulture);
            return id;
        }

        /// <summary>The broad semantic class gltf.ts infers from a label.</summary>
        public static string InferClass(string label)
        {
            string l = (label ?? string.Empty).ToLowerInvariant();
            if (Regex.IsMatch(l, "wall|floor|ceiling|stair|column|ramp")) return "architecture";
            if (Regex.IsMatch(l, "door|window")) return "opening";
            if (Regex.IsMatch(l, "chair|sofa|couch|bed|desk|table|shelf|lamp|plant")) return "furniture";
            if (Regex.IsMatch(l, "sink|toilet|tub|shower|countertop|cabinet")) return "fixture";
            if (Regex.IsMatch(l, "monitor|tv|laptop|appliance")) return "electronics";
            if (Regex.IsMatch(l, "outlet|switch|vent|light")) return "infrastructure";
            return "object";
        }

        /// <summary>The editor's tag of a label: lower case, white space as <c>_</c> (gltf.ts).</summary>
        public static string TagOf(string label)
        {
            return Spaces.Replace((label ?? string.Empty).ToLowerInvariant(), "_");
        }

        /// <summary>The scan's Place as the sidecar and the scene write it: the id, or null when there is none (<see cref="ScanExportInput.ProjectId"/>).</summary>
        private static JToken ProjectIdJson(string projectId)
        {
            return string.IsNullOrEmpty(projectId) ? JValue.CreateNull() : (JToken)projectId;
        }

        public static ScanExportResult Build(ScanExportInput input)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            string sessionId = input.SessionId;
            string capturedAt = input.CapturedAt ?? string.Empty;
            SceneGraph scene = input.Scene ?? new SceneGraph();
            var boxes = new List<ExportObject>();
            foreach (ExportObject o in input.Objects ?? new ExportObject[0])
            {
                if (o != null && o.IsBoxDetection) boxes.Add(o);
            }
            IReadOnlyList<PoseF> path = input.CameraPath ?? new PoseF[0];
            double floorY = scene.FloorY ?? input.OriginFloorY;
            var bounds = new Bounds3();

            var glb = new GlbWriter();
            JObject Stamp(JObject extras)
            {
                extras["sessionId"] = sessionId != null ? (JToken)sessionId : JValue.CreateNull();
                extras["capturedAt"] = capturedAt;
                return extras;
            }

            int floorGroup = glb.AddNode(FloorName, null, null, -1, Stamp(new JObject { ["type"] = "floor", ["floorName"] = FloorName }));
            int roomGroup = glb.AddNode(RoomName, null, null, -1, Stamp(new JObject
            {
                ["type"] = "room", ["roomName"] = RoomName, ["floorName"] = FloorName, ["scanName"] = input.ScanName,
            }));
            glb.AddChild(floorGroup, roomGroup);
            glb.AddRoot(floorGroup);

            // 1. The camera path.
            if (path.Count >= 2)
            {
                var positions = new float[path.Count * 3];
                for (int i = 0; i < path.Count; i++)
                {
                    positions[i * 3] = path[i].X;
                    positions[i * 3 + 1] = path[i].Y;
                    positions[i * 3 + 2] = path[i].Z;
                    bounds.Add(new Vec3(path[i].X, path[i].Y, path[i].Z));
                }
                int material = glb.AddMaterial("camera-path", 1.0, 0.92, 0.23);
                int mesh = glb.AddMesh("camera-path", positions, null, null, GlbWriter.ModeLineStrip, material);
                int node = glb.AddNode("camera-path", null, null, mesh, Stamp(new JObject
                {
                    ["type"] = "camera_trajectory", ["poseCount"] = path.Count, ["roomName"] = RoomName, ["floorName"] = FloorName,
                }));
                glb.AddChild(roomGroup, node);
            }

            // 2. The detections, in the order the server lists the sidecar's entries, each node named by its object's stable id
            // (one without falls back to gltf.ts's label and place). The node's name, its extras' objectId and the sidecar's
            // objectId are the same, as the editor's ids (scanId:name:lod) and the server's Thing matching expect.
            var objectIds = new List<string>();
            var takenIds = new HashSet<string>(StringComparer.Ordinal);
            var sidecarDetections = new JArray();
            if (boxes.Count > 0)
            {
                int group = glb.AddNode("detections", null, null, -1, Stamp(new JObject
                {
                    ["type"] = "detections", ["roomName"] = RoomName, ["floorName"] = FloorName,
                }));
                glb.AddChild(roomGroup, group);
                var materials = new Dictionary<int, int>();
                for (int i = 0; i < boxes.Count; i++)
                {
                    ExportObject o = boxes[i];
                    string objectId = NodeId(o, i + 1, takenIds);
                    objectIds.Add(objectId);
                    bounds.Add(o.WorldPos);

                    Vec3 center = o.WorldPos;
                    Quat rotation = o.WorldRot;
                    Vec3 size;
                    OrientedBox? obb = o.UsableObb;
                    if (obb.HasValue)
                    {
                        center = obb.Value.Center;
                        rotation = obb.Value.Rotation;
                        size = obb.Value.Size;
                        bounds.Add(obb.Value);
                    }
                    else
                    {
                        // gltf.ts's placeholder: the image box's size times fixed numbers, never smaller than 25 x 20 cm.
                        double bw = Math.Max((o.ImageBox.HasValue ? o.ImageBox.Value.Width : 0) * 3.5, 0.25);
                        double bh = Math.Max((o.ImageBox.HasValue ? o.ImageBox.Value.Height : 0) * 3.0, 0.20);
                        size = new Vec3(bw, bh, bw * 0.75);
                    }
                    int colour = Palette(o.Label);
                    if (!materials.TryGetValue(colour, out int material))
                    {
                        material = glb.AddMaterial("detection-" + colour.ToString("x6", CultureInfo.InvariantCulture),
                                                   ((colour >> 16) & 0xff) / 255.0, ((colour >> 8) & 0xff) / 255.0, (colour & 0xff) / 255.0, 0.30);
                        materials[colour] = material;
                    }
                    BoxGeometry(size, out float[] positions, out float[] normals, out uint[] indices);
                    int mesh = glb.AddMesh(objectId, positions, normals, indices, GlbWriter.ModeTriangles, material);
                    int node = glb.AddNode(objectId, Vector(center), Quaternion(rotation), mesh, DetectionExtras(o, objectId, sessionId, capturedAt));
                    glb.AddChild(group, node);
                    sidecarDetections.Add(SidecarDetection(o, objectId));
                }
            }

            // 3. The room's planes.
            int planeCount = 0;
            if (scene.Planes.Count > 0)
            {
                int group = glb.AddNode("scene-planes", null, null, -1, Stamp(new JObject
                {
                    ["type"] = "scene_planes", ["count"] = scene.Planes.Count, ["source"] = scene.Source,
                    ["roomName"] = RoomName, ["floorName"] = FloorName,
                }));
                glb.AddChild(roomGroup, group);
                var perTag = new Dictionary<string, int>(StringComparer.Ordinal);
                var materials = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (ScenePlaneRecord plane in scene.Planes)
                {
                    string tag = NameToken(plane.SemanticLabel, "unlabelled");
                    perTag.TryGetValue(tag, out int n);
                    perTag[tag] = ++n;
                    string name = "plane-" + tag + "-" + n.ToString(CultureInfo.InvariantCulture);
                    foreach (Vec3 p in plane.Outline) bounds.Add(p);

                    int mesh = -1;
                    if (PlaneGeometry(plane.Polygon, out float[] positions, out float[] normals, out uint[] indices))
                    {
                        if (!materials.TryGetValue(tag, out int material))
                        {
                            PlaneColour(plane.SemanticLabel, out double r, out double g, out double b, out double a);
                            material = glb.AddMaterial("plane-" + tag, r, g, b, a);
                            materials[tag] = material;
                        }
                        mesh = glb.AddMesh(name, positions, normals, indices, GlbWriter.ModeTriangles, material);
                    }
                    JObject planeJson = plane.ToJson(scene.Source);
                    var extras = new JObject
                    {
                        ["type"] = "xr_plane",
                        ["planeId"] = plane.Id,
                        ["semanticLabel"] = planeJson["semanticLabel"],
                        ["rawSemanticLabel"] = planeJson["rawSemanticLabel"],
                        ["orientation"] = planeJson["orientation"],
                        ["polygon"] = planeJson["polygon"],
                        ["outline"] = planeJson["outline"],
                        ["areaM2"] = planeJson["areaM2"],
                        ["source"] = scene.Source,
                    };
                    int node = glb.AddNode(name, PoseTranslation(plane.Pose), PoseRotation(plane.Pose), mesh, Stamp(extras));
                    glb.AddChild(group, node);
                    planeCount++;
                }
            }

            // 4. The room's meshes, up to the vertex cap.
            int meshesWritten = 0;
            int verticesWritten = 0;
            int leftOut = 0;
            if (scene.Meshes.Count > 0)
            {
                int group = -1;
                var perTag = new Dictionary<string, int>(StringComparer.Ordinal);
                int material = -1;
                foreach (SceneMeshRecord record in scene.Meshes)
                {
                    record.GlbNode = null;
                    if (record.VertexCount == 0 || record.TriangleCount == 0) continue;
                    if (verticesWritten + record.VertexCount > input.MaxMeshVertices)
                    {
                        leftOut++;
                        continue;
                    }
                    if (group < 0)
                    {
                        group = glb.AddNode("scene-meshes", null, null, -1, Stamp(new JObject
                        {
                            ["type"] = "scene_meshes", ["source"] = scene.Source, ["roomName"] = RoomName, ["floorName"] = FloorName,
                        }));
                        glb.AddChild(roomGroup, group);
                        material = glb.AddMaterial("scene-mesh", 0.62, 0.70, 0.68, 0.35);
                    }
                    string tag = NameToken(record.SemanticLabel, "room");
                    perTag.TryGetValue(tag, out int n);
                    perTag[tag] = ++n;
                    string name = "mesh-" + tag + "-" + n.ToString(CultureInfo.InvariantCulture);
                    int mesh = glb.AddMesh(name, record.Positions, VertexNormals(record.Positions, record.Indices), record.Indices,
                                           GlbWriter.ModeTriangles, material);
                    var extras = new JObject
                    {
                        ["type"] = "xr_mesh",
                        ["meshId"] = record.Id,
                        ["semanticLabel"] = record.SemanticLabel,
                        ["rawSemanticLabel"] = record.RawSemanticLabel,
                        ["vertexCount"] = record.VertexCount,
                        ["triangleCount"] = record.TriangleCount,
                        ["source"] = scene.Source,
                    };
                    int node = glb.AddNode(name, PoseTranslation(record.Pose), PoseRotation(record.Pose), mesh, Stamp(extras));
                    glb.AddChild(group, node);
                    record.GlbNode = name;
                    meshesWritten++;
                    verticesWritten += record.VertexCount;
                    Quat meshRotation = SceneMath.RotationOf(record.Pose);
                    Vec3 localCenter = (record.BoundsMin + record.BoundsMax) * 0.5;
                    bounds.Add(new OrientedBox(SceneMath.Transform(SceneMath.PositionOf(record.Pose), meshRotation, localCenter), meshRotation,
                                               record.BoundsMax - record.BoundsMin));
                }
            }
            foreach (SceneVolumeRecord volume in scene.Volumes) bounds.Add(volume.Box);

            // 5. The estimated floor, only when the scene has no floor plane (the editor's map falls back to it).
            if (!scene.FloorY.HasValue && bounds.HasAny)
            {
                double width = Math.Max(bounds.Max.X - bounds.Min.X + 1.5, 1);
                double depth = Math.Max(bounds.Max.Z - bounds.Min.Z + 1.5, 1);
                var cx = (bounds.Min.X + bounds.Max.X) / 2;
                var cz = (bounds.Min.Z + bounds.Max.Z) / 2;
                var corners = new List<Vec2>
                {
                    new Vec2(-width / 2, -depth / 2), new Vec2(width / 2, -depth / 2), new Vec2(width / 2, depth / 2), new Vec2(-width / 2, depth / 2),
                };
                if (PlaneGeometry(corners, out float[] positions, out float[] normals, out uint[] indices))
                {
                    int material = glb.AddMaterial("estimated-floor", 0.15, 0.20, 0.22, 0.45);
                    int mesh = glb.AddMesh("floor-plane", positions, normals, indices, GlbWriter.ModeTriangles, material);
                    int node = glb.AddNode("floor-plane", new[] { cx, floorY, cz }, null, mesh, Stamp(new JObject
                    {
                        ["objectType"] = "estimated_floor", ["tag"] = "floor", ["roomName"] = RoomName, ["floorName"] = FloorName,
                        ["y"] = SceneJson.Round(floorY, 4), ["widthM"] = SceneJson.Round(width, 3), ["depthM"] = SceneJson.Round(depth, 3),
                    }));
                    glb.AddChild(roomGroup, node);
                }
            }

            glb.SetScene("room-scan", new JObject
            {
                ["generator"] = Generator,
                ["version"] = "2.0",
                ["capturedAt"] = capturedAt,
                ["sessionId"] = sessionId != null ? (JToken)sessionId : JValue.CreateNull(),
                ["scanName"] = input.ScanName,
                ["floorName"] = FloorName,
                ["roomName"] = RoomName,
                ["projectId"] = ProjectIdJson(input.ProjectId),
                ["areaId"] = JValue.CreateNull(),
                ["autoSaved"] = input.AutoSaved,
                ["pointCount"] = 0,
                ["detectionCount"] = boxes.Count,
                ["poseCount"] = path.Count,
                ["qualitySummary"] = JValue.CreateNull(),
                ["frameEpochs"] = JValue.CreateNull(),
                ["calibration"] = JValue.CreateNull(),
                ["boundingBox"] = bounds.HasAny ? bounds.ToJson() : (JToken)JValue.CreateNull(),
                ["floorY"] = SceneJson.Round(floorY, 4),
                ["sceneSource"] = scene.Source,
            });

            byte[] bytes = glb.ToGlb(Generator);
            var labels = new JArray();
            foreach (ExportObject o in boxes) labels.Add(o.Label);
            var sidecar = new JObject
            {
                ["detectionCount"] = boxes.Count,
                ["labels"] = labels,
                ["detections"] = sidecarDetections,
                ["exportedAt"] = input.ExportedAt ?? capturedAt,
                ["capturedAt"] = capturedAt,
                ["sessionId"] = sessionId != null ? (JToken)sessionId : JValue.CreateNull(),
                ["scanName"] = input.ScanName,
                ["projectId"] = ProjectIdJson(input.ProjectId),
                ["areaId"] = JValue.CreateNull(),
                ["floorId"] = JValue.CreateNull(),
                ["roomId"] = JValue.CreateNull(),
                ["projectTransform"] = JValue.CreateNull(),
                ["calibrationMethod"] = JValue.CreateNull(),
                ["calibrationStatus"] = "uncalibrated",
                ["scaleMode"] = "native-metric",
                ["scaleKind"] = "metric",
                ["calibration"] = JValue.CreateNull(),
                ["autoSaved"] = input.AutoSaved,
                ["pointCount"] = 0,
                ["poseCount"] = path.Count,
                ["qualityStatus"] = JValue.CreateNull(),
                ["qualityCoverageScore"] = JValue.CreateNull(),
                ["qualityMissingAreas"] = JValue.CreateNull(),
                ["qualityLowLightFrames"] = JValue.CreateNull(),
                ["qualityDriftEvents"] = JValue.CreateNull(),
                ["qualityReflectiveWarnings"] = JValue.CreateNull(),
                ["qualityRecommendations"] = new JArray(),
                ["qualitySummary"] = JValue.CreateNull(),
                ["frameEpochs"] = JValue.CreateNull(),
                ["sceneGraph"] = scene.SummaryJson(input.EnabledFeatures, input.RoomSetupOffered, input.RoomSetupStarted, input.DeletedVolumeIds, input.IncludeFloorSync),
                ["device"] = input.Device != null ? (JToken)input.Device : JValue.CreateNull(),
                ["generator"] = Generator,
            };

            return new ScanExportResult
            {
                Glb = bytes,
                Sidecar = sidecar,
                ObjectIds = objectIds,
                DetectionCount = boxes.Count,
                PoseCount = path.Count,
                PlaneCount = planeCount,
                MeshesWritten = meshesWritten,
                MeshVerticesWritten = verticesWritten,
                MeshesLeftOut = leftOut,
            };
        }

        /// <summary>A detection node's extras: gltf.ts's fields, then the facts lineage of the wire conventions.</summary>
        private static JObject DetectionExtras(ExportObject o, string objectId, string sessionId, string capturedAt)
        {
            string klass = InferClass(o.Label);
            var extras = new JObject
            {
                ["objectId"] = objectId,
                ["objectType"] = "detection",
                ["class"] = klass,
                ["label"] = o.Label,
                ["tag"] = TagOf(o.Label),
                ["roomName"] = RoomName,
                ["floorName"] = FloorName,
                ["confidence"] = SceneJson.Round(o.Confidence, 4),
                ["description"] = o.Description ?? string.Empty,
                ["thumbnailDataUrl"] = o.ThumbnailDataUrl != null ? (JToken)o.ThumbnailDataUrl : JValue.CreateNull(),
                ["captureTimestamp"] = o.CaptureTimestampMs,
                ["worldPos"] = SceneJson.Vector(o.WorldPos),
                ["worldRot"] = SceneJson.Rotation(o.WorldRot),
            };
            if (o.ImageBox.HasValue) extras["bbox"] = ImageBoxJson(o.ImageBox.Value);
            // As gltf.ts: only a measured box (a scene volume, a scene mesh's bounds) makes the node's size real and the
            // node no placeholder. A box estimated from the 2D box at its distance sizes the node, and is still an estimate
            // and still a placeholder.
            bool measured = o.ObbMeasured;
            extras["dimensionsEstimated"] = !measured;
            extras["dimensionsBasis"] = o.UsableObbBasis ?? "placeholder";
            extras["placeholder"] = !measured;
            extras["sessionId"] = sessionId != null ? (JToken)sessionId : JValue.CreateNull();
            extras["capturedAt"] = capturedAt;
            if (o.CaptureIndex.HasValue) extras["captureIndex"] = o.CaptureIndex.Value;
            extras["sourceScanIds"] = sessionId != null ? new JArray(sessionId) : new JArray();
            extras["reviewedByUser"] = o.ReviewedByUser;
            extras["ignored"] = false;
            extras["structuralCategory"] = klass == "architecture" ? "structural" : "non-structural";
            AddLineage(extras, o);
            return extras;
        }

        /// <summary>A sidecar <c>detections</c> entry: gltf.ts's label, confidence and worldPos, then the wire conventions' keys.</summary>
        private static JObject SidecarDetection(ExportObject o, string objectId)
        {
            var entry = new JObject
            {
                ["label"] = o.Label,
                ["confidence"] = SceneJson.Round(o.Confidence, 4),
                ["worldPos"] = SceneJson.Vector(o.WorldPos),
                ["objectId"] = objectId,
                ["description"] = o.Description ?? string.Empty,
            };
            AddLineage(entry, o);
            entry["worldRot"] = SceneJson.Rotation(o.WorldRot);
            if (o.CaptureIndex.HasValue) entry["captureIndex"] = o.CaptureIndex.Value;
            return entry;
        }

        private static void AddLineage(JObject target, ExportObject o)
        {
            if (o.Facts != null && !o.Facts.Facts.IsEmpty)
            {
                target["facts"] = o.Facts.Facts.ToJson();
                target["factSources"] = o.Facts.SourcesJson();
            }
            if (o.DescriptionByUser && !string.IsNullOrEmpty(o.Description)) target["descriptionSource"] = "user";
            if (o.Fields != null && o.Fields.Count > 0) target["fields"] = TagFields.ToJson(o.Fields);
            if (!string.IsNullOrEmpty(o.AiLabel)) target["aiLabel"] = o.AiLabel;
            target["labelSource"] = o.LabelSource;
            target["origin"] = o.Origin;
            if (!string.IsNullOrEmpty(o.Placement)) target["placement"] = o.Placement;
            if (!string.IsNullOrEmpty(o.SceneObjectId)) target["sceneObjectId"] = o.SceneObjectId;
            OrientedBox? obb = o.UsableObb;
            if (obb.HasValue)
            {
                target["obb"] = new JObject
                {
                    ["center"] = SceneJson.Vector(obb.Value.Center),
                    ["rotation"] = SceneJson.Rotation(obb.Value.Rotation),
                    ["size"] = SceneJson.Vector(obb.Value.Size),
                    ["basis"] = o.UsableObbBasis,
                };
            }
        }

        private static JArray ImageBoxJson(NormalizedBox box)
        {
            return new JArray(SceneJson.Round(box.X1, 4), SceneJson.Round(box.Y1, 4), SceneJson.Round(box.X2, 4), SceneJson.Round(box.Y2, 4));
        }

        /// <summary>A box of the given full sizes, centred on its node, with faces turning counter-clockwise from outside (glTF).</summary>
        internal static void BoxGeometry(Vec3 size, out float[] positions, out float[] normals, out uint[] indices)
        {
            double hx = size.X / 2, hy = size.Y / 2, hz = size.Z / 2;
            var p = new List<float>(72);
            var n = new List<float>(72);
            var t = new List<uint>(36);
            // Each face: its normal and two tangents u, v with u x v = normal, so (-u-v, u-v, u+v, -u+v) turns counter-clockwise seen from outside.
            Face(new Vec3(1, 0, 0), new Vec3(0, hy, 0), new Vec3(0, 0, hz), hx, p, n, t);
            Face(new Vec3(-1, 0, 0), new Vec3(0, 0, hz), new Vec3(0, hy, 0), hx, p, n, t);
            Face(new Vec3(0, 1, 0), new Vec3(0, 0, hz), new Vec3(hx, 0, 0), hy, p, n, t);
            Face(new Vec3(0, -1, 0), new Vec3(hx, 0, 0), new Vec3(0, 0, hz), hy, p, n, t);
            Face(new Vec3(0, 0, 1), new Vec3(hx, 0, 0), new Vec3(0, hy, 0), hz, p, n, t);
            Face(new Vec3(0, 0, -1), new Vec3(0, hy, 0), new Vec3(hx, 0, 0), hz, p, n, t);
            positions = p.ToArray();
            normals = n.ToArray();
            indices = t.ToArray();
        }

        private static void Face(Vec3 normal, Vec3 u, Vec3 v, double half, List<float> p, List<float> n, List<uint> t)
        {
            uint start = (uint)(p.Count / 3);
            Vec3 c = normal * half;
            foreach (Vec3 corner in new[] { c - u - v, c + u - v, c + u + v, c - u + v })
            {
                p.Add((float)corner.X);
                p.Add((float)corner.Y);
                p.Add((float)corner.Z);
                n.Add((float)normal.X);
                n.Add((float)normal.Y);
                n.Add((float)normal.Z);
            }
            t.Add(start);
            t.Add(start + 1);
            t.Add(start + 2);
            t.Add(start);
            t.Add(start + 2);
            t.Add(start + 3);
        }

        /// <summary>
        /// A plane's polygon (its own x, z) as triangles in its y = 0 plane, each facing +Y (the normal), with +Y normals.
        /// False for fewer than three usable points.
        /// </summary>
        internal static bool PlaneGeometry(IReadOnlyList<Vec2> polygon, out float[] positions, out float[] normals, out uint[] indices)
        {
            positions = null;
            normals = null;
            indices = null;
            if (polygon == null || polygon.Count < 3) return false;
            List<int> triangles = PolygonTriangulator.Triangulate(polygon);
            if (triangles.Count < 3) return false;
            positions = new float[polygon.Count * 3];
            normals = new float[polygon.Count * 3];
            for (int i = 0; i < polygon.Count; i++)
            {
                positions[i * 3] = (float)polygon[i].X;
                positions[i * 3 + 2] = (float)polygon[i].Y;
                normals[i * 3 + 1] = 1f;
            }
            indices = new uint[triangles.Count];
            for (int i = 0; i + 2 < triangles.Count; i += 3)
            {
                int a = triangles[i], b = triangles[i + 1], c = triangles[i + 2];
                // In (x, z) a triangle faces +Y when it turns clockwise: (b - a) x (c - a) has a positive y.
                double cross = (polygon[b].X - polygon[a].X) * (polygon[c].Y - polygon[a].Y) - (polygon[b].Y - polygon[a].Y) * (polygon[c].X - polygon[a].X);
                indices[i] = (uint)a;
                indices[i + 1] = (uint)(cross > 0 ? c : b);
                indices[i + 2] = (uint)(cross > 0 ? b : c);
            }
            return true;
        }

        /// <summary>Area-weighted vertex normals of a triangle list in glTF's winding.</summary>
        internal static float[] VertexNormals(float[] positions, uint[] indices)
        {
            var normals = new double[positions.Length];
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                int a = (int)indices[i] * 3, b = (int)indices[i + 1] * 3, c = (int)indices[i + 2] * 3;
                double ux = positions[b] - positions[a], uy = positions[b + 1] - positions[a + 1], uz = positions[b + 2] - positions[a + 2];
                double vx = positions[c] - positions[a], vy = positions[c + 1] - positions[a + 1], vz = positions[c + 2] - positions[a + 2];
                double nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
                foreach (int v in new[] { a, b, c })
                {
                    normals[v] += nx;
                    normals[v + 1] += ny;
                    normals[v + 2] += nz;
                }
            }
            var result = new float[positions.Length];
            for (int v = 0; v + 2 < normals.Length; v += 3)
            {
                double length = Math.Sqrt(normals[v] * normals[v] + normals[v + 1] * normals[v + 1] + normals[v + 2] * normals[v + 2]);
                if (length > 1e-12)
                {
                    result[v] = (float)(normals[v] / length);
                    result[v + 1] = (float)(normals[v + 1] / length);
                    result[v + 2] = (float)(normals[v + 2] / length);
                }
                else
                {
                    result[v + 1] = 1f;
                }
            }
            return result;
        }

        /// <summary>A colour for a label (0xRRGGBB): the same label always gets the same one.</summary>
        internal static int Palette(string label)
        {
            int[] colours = { 0x4fd1b5, 0xf2a65a, 0x7aa6f7, 0xe86f8f, 0xb38cf0, 0x9ad35b, 0xf2d45a, 0x5ac8e8 };
            uint hash = 2166136261;
            foreach (char c in (label ?? string.Empty).ToLowerInvariant())
            {
                hash ^= c;
                hash *= 16777619;
            }
            return colours[hash % (uint)colours.Length];
        }

        private static void PlaneColour(string tag, out double r, out double g, out double b, out double a)
        {
            switch (tag)
            {
                case "floor":
                    r = 0.15; g = 0.20; b = 0.22; a = 0.55;
                    return;
                case "wall":
                    r = 0.72; g = 0.76; b = 0.74; a = 0.35;
                    return;
                case "ceiling":
                    r = 0.85; g = 0.87; b = 0.86; a = 0.20;
                    return;
                case "door":
                case "window":
                    r = 0.31; g = 0.82; b = 0.71; a = 0.45;
                    return;
                default:
                    r = 0.56; g = 0.94; b = 0.83; a = 0.30;
                    return;
            }
        }

        private static string NameToken(string tag, string fallback)
        {
            if (string.IsNullOrEmpty(tag)) return fallback;
            string token = Regex.Replace(tag.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
            return token.Length > 0 ? token : fallback;
        }

        private static double[] Vector(Vec3 v)
        {
            return new[] { v.X, v.Y, v.Z };
        }

        private static double[] Quaternion(Quat q)
        {
            return new[] { q.X, q.Y, q.Z, q.W };
        }

        private static double[] PoseTranslation(PoseF pose)
        {
            return new double[] { pose.X, pose.Y, pose.Z };
        }

        private static double[] PoseRotation(PoseF pose)
        {
            return new double[] { pose.Qx, pose.Qy, pose.Qz, pose.Qw };
        }

        /// <summary>A growing axis-aligned box, for the scene's <c>boundingBox</c>.</summary>
        private sealed class Bounds3
        {
            public Vec3 Min { get; private set; }
            public Vec3 Max { get; private set; }
            public bool HasAny { get; private set; }

            public void Add(Vec3 point)
            {
                if (!point.IsFinite) return;
                Min = HasAny ? Vec3.Min(Min, point) : point;
                Max = HasAny ? Vec3.Max(Max, point) : point;
                HasAny = true;
            }

            public void Add(OrientedBox box)
            {
                if (!box.IsFinite) return;
                for (int i = 0; i < 8; i++)
                {
                    var local = new Vec3((i & 1) == 0 ? -box.Size.X / 2 : box.Size.X / 2,
                                         (i & 2) == 0 ? -box.Size.Y / 2 : box.Size.Y / 2,
                                         (i & 4) == 0 ? -box.Size.Z / 2 : box.Size.Z / 2);
                    Add(SceneMath.Transform(box.Center, SceneMath.Normalized(box.Rotation), local));
                }
            }

            public JObject ToJson()
            {
                return new JObject { ["min"] = SceneJson.Vector(Min), ["max"] = SceneJson.Vector(Max) };
            }
        }
    }
}

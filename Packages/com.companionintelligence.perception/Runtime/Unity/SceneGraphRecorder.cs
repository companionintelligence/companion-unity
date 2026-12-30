using System;
using System.Collections.Generic;
using Companion.Capture;
using Companion.Perception.Scene;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;
using UnityEngine.XR.Management;

namespace Companion.Perception
{
    /// <summary>
    /// Records what the runtime knows of the room, from AR Foundation's managers, in the scan frame: Space Setup's planes
    /// (<see cref="ARPlaneManager"/>), its bounding boxes (<see cref="ARBoundingBoxManager"/>) and its room mesh
    /// (<see cref="ARMeshManager"/>), as Companion-Scan's ScenePlane, SceneVolume and SceneMesh records
    /// (<see cref="SceneGraph"/>). On Quest all three come from Space Setup, need USE_SCENE, and arrive once the managers
    /// run; a plane another plane subsumed is dropped. Volumes are announced, so the tag book can list each one as an object.
    /// The records name the runtime that reported them (<see cref="SceneGraph.Source"/>): ARKit's on an iPhone, ARCore's on
    /// an Android phone, Meta's on a Quest, from the XR loader that runs.
    /// </summary>
    public sealed class SceneGraphRecorder : MonoBehaviour
    {
        private ARPlaneManager _planes;
        private ARBoundingBoxManager _boxes;
        private ARMeshManager _meshes;

        /// <summary>The records, in the scan frame.</summary>
        public SceneGraph Graph { get; } = new SceneGraph();

        /// <summary>A volume was added or moved (its record holds its box in Unity's frame and in the scan frame).</summary>
        public event Action<SceneVolumeRecord> VolumeChanged;

        /// <summary>The runtime stopped reporting a volume; the argument is its id.</summary>
        public event Action<string> VolumeRemoved;

        /// <summary>Anything changed.</summary>
        public event Action Changed;

        public int PlaneCount => Graph.Planes.Count;
        public int VolumeCount => Graph.Volumes.Count;
        public int MeshCount => Graph.Meshes.Count;

        /// <summary>Vertices across the room's meshes.</summary>
        public int MeshVertexCount
        {
            get
            {
                int count = 0;
                foreach (SceneMeshRecord mesh in Graph.Meshes) count += mesh.VertexCount;
                return count;
            }
        }

        /// <summary>Starts listening to the managers there are (any may be null), and takes what they hold now.</summary>
        public void Attach(ARPlaneManager planes, ARBoundingBoxManager boxes, ARMeshManager meshes)
        {
            Detach();
            string source = SceneGraph.SourceForLoader(ActiveLoaderType());
            if (source != null) Graph.Source = source;
            _planes = planes;
            _boxes = boxes;
            _meshes = meshes;
            if (_planes != null)
            {
                _planes.trackablesChanged.AddListener(OnPlanes);
                foreach (ARPlane plane in _planes.trackables) SetPlane(plane);
            }
            if (_boxes != null)
            {
                _boxes.trackablesChanged.AddListener(OnBoxes);
                foreach (ARBoundingBox box in _boxes.trackables) SetBox(box);
            }
            if (_meshes != null)
            {
                _meshes.meshesChanged += OnMeshes;
                foreach (MeshFilter mesh in _meshes.meshes) SetMesh(mesh);
            }
            Changed?.Invoke();
        }

        /// <summary>The type of the XR loader XR Management started, or null when none runs.</summary>
        private static string ActiveLoaderType()
        {
            try
            {
                XRManagerSettings manager = XRGeneralSettings.Instance != null ? XRGeneralSettings.Instance.Manager : null;
                XRLoader loader = manager != null ? manager.activeLoader : null;
                return loader != null ? loader.GetType().FullName : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private void Detach()
        {
            if (_planes != null) _planes.trackablesChanged.RemoveListener(OnPlanes);
            if (_boxes != null) _boxes.trackablesChanged.RemoveListener(OnBoxes);
            if (_meshes != null) _meshes.meshesChanged -= OnMeshes;
            _planes = null;
            _boxes = null;
            _meshes = null;
        }

        private void OnDestroy()
        {
            Detach();
        }

        private void OnPlanes(ARTrackablesChangedEventArgs<ARPlane> args)
        {
            int version = Graph.Version;
            foreach (ARPlane plane in args.added) SetPlane(plane);
            foreach (ARPlane plane in args.updated) SetPlane(plane);
            foreach (KeyValuePair<TrackableId, ARPlane> removed in args.removed) Graph.Remove(removed.Key.ToString());
            if (Graph.Version != version) Changed?.Invoke();
        }

        private void OnBoxes(ARTrackablesChangedEventArgs<ARBoundingBox> args)
        {
            int version = Graph.Version;
            foreach (ARBoundingBox box in args.added) SetBox(box);
            foreach (ARBoundingBox box in args.updated) SetBox(box);
            foreach (KeyValuePair<TrackableId, ARBoundingBox> removed in args.removed)
            {
                string id = removed.Key.ToString();
                if (Graph.Remove(id)) VolumeRemoved?.Invoke(id);
            }
            if (Graph.Version != version) Changed?.Invoke();
        }

        private void OnMeshes(ARMeshesChangedEventArgs args)
        {
            if (args.added != null) foreach (MeshFilter mesh in args.added) SetMesh(mesh);
            if (args.updated != null) foreach (MeshFilter mesh in args.updated) SetMesh(mesh);
            if (args.removed != null)
            {
                foreach (MeshFilter mesh in args.removed)
                {
                    if (mesh != null) Graph.Remove(MeshId(mesh));
                }
            }
            Changed?.Invoke();
        }

        private void SetPlane(ARPlane plane)
        {
            if (plane == null) return;
            string id = plane.trackableId.ToString();
            if (plane.subsumedBy != null)
            {
                Graph.Remove(id);
                return;
            }
            Transform t = plane.transform;
            var pose = new PoseF(t.position.x, t.position.y, t.position.z, t.rotation.x, t.rotation.y, t.rotation.z, t.rotation.w);
            var boundary = new List<Vec2>();
            foreach (Vector2 p in plane.boundary) boundary.Add(new Vec2(p.x, p.y));
            // ARPlane.UpdateBoundary synthesizes an extent rectangle when the subsystem has no boundary vertices.
            // Four corners alone cannot distinguish it from a measured rectangular floor.
            bool hasBoundaryVertices = _planes != null && _planes.descriptor?.supportsBoundaryVertices == true;
            ScenePlaneRecord record = ScenePlaneRecord.FromUnity(id, (uint)plane.classifications, Alignment(plane.alignment),
                                                                 pose, boundary, hasBoundaryVertices);
            // A runtime may report every plane as updated each frame; a record that has not moved is not a change.
            ScenePlaneRecord known = FindPlane(id);
            if (record.SemanticLabel == "floor" && plane.trackingState != TrackingState.Tracking)
            {
                if (known != null && known.SemanticLabel == "floor") Graph.Remove(id);
                return;
            }
            if (known != null && !Graph.FloorSync.Stale(known) && SamePlane(known, record)) return;
            Graph.SetPlane(record);
        }

        private ScenePlaneRecord FindPlane(string id)
        {
            foreach (ScenePlaneRecord plane in Graph.Planes)
            {
                if (plane.Id == id) return plane;
            }
            return null;
        }

        private static bool SamePlane(ScenePlaneRecord a, ScenePlaneRecord b)
        {
            if (a.SemanticLabel != b.SemanticLabel || a.Polygon.Count != b.Polygon.Count ||
                a.HasMeasuredBoundary != b.HasMeasuredBoundary || a.ExtentBoundary != b.ExtentBoundary || a.Orientation != b.Orientation) return false;
            if (!Near(new Vec3(a.Pose.X, a.Pose.Y, a.Pose.Z), new Vec3(b.Pose.X, b.Pose.Y, b.Pose.Z)) || !Near(a.Pose, b.Pose)) return false;
            for (int i = 0; i < a.Polygon.Count; i++)
            {
                if (Math.Abs(a.Polygon[i].X - b.Polygon[i].X) > Tolerance || Math.Abs(a.Polygon[i].Y - b.Polygon[i].Y) > Tolerance) return false;
            }
            return true;
        }

        private static bool SameBox(OrientedBox a, OrientedBox b)
        {
            return Near(a.Center, b.Center) && Near(a.Size, b.Size) &&
                   Math.Abs(a.Rotation.X - b.Rotation.X) + Math.Abs(a.Rotation.Y - b.Rotation.Y) + Math.Abs(a.Rotation.Z - b.Rotation.Z) +
                   Math.Abs(a.Rotation.W - b.Rotation.W) < 1e-4;
        }

        /// <summary>A millimetre: a record that moved less than this has not changed.</summary>
        private const double Tolerance = 0.001;

        private static bool Near(Vec3 a, Vec3 b)
        {
            return Math.Abs(a.X - b.X) <= Tolerance && Math.Abs(a.Y - b.Y) <= Tolerance && Math.Abs(a.Z - b.Z) <= Tolerance;
        }

        private static bool Near(PoseF a, PoseF b)
        {
            return Math.Abs(a.Qx - b.Qx) + Math.Abs(a.Qy - b.Qy) + Math.Abs(a.Qz - b.Qz) + Math.Abs(a.Qw - b.Qw) < 1e-4;
        }

        private void SetBox(ARBoundingBox box)
        {
            if (box == null) return;
            Transform t = box.transform;
            var pose = new PoseF(t.position.x, t.position.y, t.position.z, t.rotation.x, t.rotation.y, t.rotation.z, t.rotation.w);
            Vector3 size = box.size;
            SceneVolumeRecord record = SceneVolumeRecord.FromUnity(box.trackableId.ToString(), (uint)box.classifications, pose,
                                                                   new Vec3(size.x, size.y, size.z));
            if (!record.Box.IsFinite || !(record.Box.Size.X > 0) || !(record.Box.Size.Y > 0) || !(record.Box.Size.Z > 0)) return;
            SceneVolumeRecord known = Graph.Volume(record.Id);
            if (known != null && known.SemanticLabel == record.SemanticLabel && SameBox(known.Box, record.Box)) return;
            Graph.SetVolume(record);
            VolumeChanged?.Invoke(record);
        }

        private void SetMesh(MeshFilter filter)
        {
            if (filter == null) return;
            Mesh mesh = filter.sharedMesh;
            if (mesh == null || mesh.vertexCount == 0) return;
            Vector3[] vertices = mesh.vertices;
            int[] triangles = mesh.triangles;
            var xyz = new float[vertices.Length * 3];
            for (int i = 0; i < vertices.Length; i++)
            {
                xyz[i * 3] = vertices[i].x;
                xyz[i * 3 + 1] = vertices[i].y;
                xyz[i * 3 + 2] = vertices[i].z;
            }
            Transform t = filter.transform;
            var pose = new PoseF(t.position.x, t.position.y, t.position.z, t.rotation.x, t.rotation.y, t.rotation.z, t.rotation.w);
            // Meta's room mesh is the scene's GLOBAL_MESH: one mesh of the whole room, with no class of its own.
            Graph.SetMesh(SceneMeshRecord.FromUnity(MeshId(filter), "GLOBAL_MESH", pose, xyz, triangles));
        }

        /// <summary>The mesh's trackable id: ARMeshManager names each mesh's GameObject "Mesh &lt;trackable id&gt;".</summary>
        private static string MeshId(MeshFilter filter)
        {
            string name = filter.gameObject.name ?? string.Empty;
            return name.StartsWith("Mesh ", StringComparison.Ordinal) ? name.Substring(5) : name;
        }

        private static string Alignment(PlaneAlignment alignment)
        {
            switch (alignment)
            {
                case PlaneAlignment.HorizontalUp:
                    return "horizontal-up";
                case PlaneAlignment.HorizontalDown:
                    return "horizontal-down";
                case PlaneAlignment.Vertical:
                    return "vertical";
                default:
                    return null;
            }
        }
    }
}

using Companion.Capture;
using Companion.Perception.Scene;
using UnityEngine;

namespace Companion.Perception
{
    public sealed partial class DetectionPinner
    {
#if UNITY_EDITOR
        private bool? _floorRecordingForTests;
        private bool _floorTrackedForTests;
        private int _floorEpochForTests;

        public void SetFloorSyncTrackingForTests(bool recording, bool tracked, int epoch)
        {
            _floorRecordingForTests = recording;
            _floorTrackedForTests = tracked;
            _floorEpochForTests = epoch;
            if (!recording) ResetFloorSync();
            RefreshFloorTracking();
        }
#endif

        private bool RefreshFloorTracking(bool stopping = false)
        {
            if (_scene == null) return false;
#if UNITY_EDITOR
            if (_floorRecordingForTests.HasValue)
            {
                _scene.Graph.FloorSync.Track(_floorRecordingForTests.Value && _floorTrackedForTests, _floorEpochForTests);
                return _floorRecordingForTests.Value;
            }
#endif
            if (_capture == null || _capture.Gate == null ||
                (_capture.CurrentPhase != ScanCapture.Phase.Recording && !stopping)) return false;
            _scene.Graph.FloorSync.Track(_capture.HasCurrentTracking, _capture.Gate.Epoch);
            return true;
        }

        public int FloorSyncCount => RefreshFloorTracking() ? _scene.Graph.FloorSync.Count : 0;

        public void ResetFloorSync()
        {
            if (_scene != null) _scene.Graph.FloorSync.Reset();
        }

        public void UndoFloorSync()
        {
            if (RefreshFloorTracking()) _scene.Graph.FloorSync.Undo();
        }

        private static Vec3 ScanVector(Vector3 v) => ScanCoordinates.Point(new Vec3(v.x, v.y, v.z));
        private static Vector3 WorldVector(Vec3 v) => new Vector3((float)v.X, (float)v.Y, (float)-v.Z);

        public bool TryGetFloorSyncPoint(int index, out Vector3 worldPoint)
        {
            worldPoint = default;
            if (!RefreshFloorTracking() || !_scene.Graph.FloorSync.TryPoint(index, out Vec3 point)) return false;
            worldPoint = WorldVector(point);
            return true;
        }

        public bool TryGetFloorSyncHit(Ray worldRay, out Vector3 worldPoint, out string reason)
        {
            worldPoint = default;
            reason = "Start a scan to mark the floor.";
            if (!RefreshFloorTracking() || !_scene.Graph.FloorSync.TryHit(ScanVector(worldRay.origin),
                ScanVector(worldRay.direction), out Vec3 hit, out reason)) return false;
            worldPoint = WorldVector(hit);
            return true;
        }

        public bool TryMarkFloorSync(Ray worldRay, out string reason)
        {
            reason = "Start a scan to mark the floor.";
            return RefreshFloorTracking() && _scene.Graph.FloorSync.TryMark(ScanVector(worldRay.origin),
                ScanVector(worldRay.direction), out reason);
        }
    }
}

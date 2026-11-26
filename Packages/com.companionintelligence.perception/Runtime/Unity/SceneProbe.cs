using System.Collections.Generic;
using Companion.Perception.Detection;
using Companion.Perception.Scene;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;
using CaptureMath = Companion.Capture;

namespace Companion.Perception
{
    /// Where a ray from the camera meets the room, best source first:
    ///
    /// 1. AR Foundation's raycast (ARRaycastManager): planes and, on phones, feature points and depth. On Quest and the Aura
    ///    it needs the raycast and plane features of the device's OpenXR group.
    /// 2. Unity physics, for any collider in the scene (planes with colliders, meshes).
    /// 3. The floor: on a headset the XR Origin sits on the floor, so the floor is its height; on a phone, the lowest
    ///    horizontal plane found so far. A detection whose ray points down meets it; otherwise there is no hit.
    ///
    /// Hits further than MaxDistance are ignored: a box that far away would be pinned on a guess.
    public sealed class SceneProbe
    {
        public const float MaxDistance = 8f;

        private static readonly List<ARRaycastHit> Hits = new List<ARRaycastHit>();

        private readonly ARRaycastManager _raycasts;
        private readonly ARPlaneManager _planes;
        private readonly Transform _origin;
        private readonly bool _originOnFloor;

        public SceneProbe(ARRaycastManager raycasts, ARPlaneManager planes, Transform origin, bool originOnFloor)
        {
            _raycasts = raycasts;
            _planes = planes;
            _origin = origin;
            _originOnFloor = originOnFloor;
        }

        /// What gave the last hit: "ar", "physics", "floor", or "none".
        public string LastSource { get; private set; } = "none";

        public bool TryHit(Ray3 ray, out Vec3 point, out Vec3 normal)
        {
            var unityRay = new Ray(new Vector3((float)ray.Origin.X, (float)ray.Origin.Y, (float)ray.Origin.Z),
                                   new Vector3((float)ray.Direction.X, (float)ray.Direction.Y, (float)ray.Direction.Z));
            point = default;
            normal = new Vec3(0, 1, 0);

            if (_raycasts != null && _raycasts.isActiveAndEnabled && _raycasts.subsystem != null && _raycasts.subsystem.running)
            {
                Hits.Clear();
                const TrackableType types = TrackableType.PlaneWithinPolygon | TrackableType.PlaneEstimated |
                                            TrackableType.FeaturePoint | TrackableType.Depth;
                if (_raycasts.Raycast(unityRay, Hits, types) && Hits.Count > 0 && Hits[0].distance <= MaxDistance)
                {
                    Pose hit = Hits[0].pose;
                    Vector3 up = hit.rotation * Vector3.up;
                    point = new Vec3(hit.position.x, hit.position.y, hit.position.z);
                    normal = new Vec3(up.x, up.y, up.z);
                    LastSource = "ar";
                    return true;
                }
            }

            if (Physics.Raycast(unityRay, out RaycastHit physicsHit, MaxDistance))
            {
                point = new Vec3(physicsHit.point.x, physicsHit.point.y, physicsHit.point.z);
                normal = new Vec3(physicsHit.normal.x, physicsHit.normal.y, physicsHit.normal.z);
                LastSource = "physics";
                return true;
            }

            if (TryFloorHeight(out float floorY) &&
                DetectionRay.TryIntersectPlane(ray, new Vec3(0, floorY, 0), new Vec3(0, 1, 0), out double distance) &&
                distance <= MaxDistance)
            {
                point = ray.PointAt(distance);
                normal = new Vec3(0, 1, 0);
                LastSource = "floor";
                return true;
            }

            LastSource = "none";
            return false;
        }

        private bool TryFloorHeight(out float y)
        {
            y = 0f;
            bool found = false;
            if (_planes != null)
            {
                foreach (ARPlane plane in _planes.trackables)
                {
                    if (plane.alignment != PlaneAlignment.HorizontalUp) continue;
                    bool isFloor = (((uint)plane.classifications) & PlaneClasses.Floor) != 0;
                    float height = plane.transform.position.y;
                    if (isFloor || !found || height < y)
                    {
                        y = height;
                        found = true;
                        if (isFloor) return true;
                    }
                }
            }
            if (found) return true;
            if (_originOnFloor && _origin != null)
            {
                y = _origin.position.y;
                return true;
            }
            return false;
        }

        /// The capture core's pose as a Unity Pose (for the pins' placement code).
        public static Pose ToPose(CaptureMath.PoseF pose)
        {
            return new Pose(new Vector3(pose.X, pose.Y, pose.Z), new Quaternion(pose.Qx, pose.Qy, pose.Qz, pose.Qw));
        }
    }
}

using System.Collections.Generic;
using Companion.Perception.Detection;
using Companion.Perception.Scene;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;
using CaptureMath = Companion.Capture;

namespace Companion.Perception
{
    /// <summary>Marks the GameObjects of the room's scene mesh (Meta's room mesh), so a physics hit on one reads as <c>scene-mesh</c>.</summary>
    public sealed class SceneMeshSurface : MonoBehaviour
    {
    }

    /// <summary>
    /// Where a ray from the camera meets the room, best source first:
    ///
    /// 1. AR Foundation's raycast (ARRaycastManager): planes, Space Setup volumes and, on Quest, the environment depth
    ///    raycast; on phones feature points and depth. On Quest and the Aura it needs the raycast and plane features of
    ///    the device's OpenXR group.
    /// 2. Unity physics, for any collider in the scene (planes with colliders, the room mesh).
    /// 3. The floor: on a headset the XR Origin sits on the floor, so the floor is its height; on a phone, the lowest
    ///    horizontal plane found so far. A detection whose ray points down meets it; otherwise there is no hit.
    ///
    /// Hits further than MaxDistance are ignored: a box that far away would be pinned on a guess. Each hit says how it
    /// was found (<see cref="LastPlacement"/>), in Companion-Scan's <c>ObjectPlacement</c> words.
    /// </summary>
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

        /// <summary>What gave the last hit: "ar", "physics", "floor", or "none".</summary>
        public string LastSource { get; private set; } = "none";

        /// <summary>
        /// How the last hit was found: "scene-plane", "scene-volume", "scene-mesh", "depth", "point-cloud", "hit-test" or
        /// "fallback" (the floor); null when there was none.
        /// </summary>
        public string LastPlacement { get; private set; }

        /// <summary>How far along the ray the last hit was, metres.</summary>
        public float LastDistance { get; private set; }

        public bool TryHit(Ray3 ray, out Vec3 point, out Vec3 normal)
        {
            var unityRay = new Ray(new Vector3((float)ray.Origin.X, (float)ray.Origin.Y, (float)ray.Origin.Z),
                                   new Vector3((float)ray.Direction.X, (float)ray.Direction.Y, (float)ray.Direction.Z));
            point = default;
            normal = new Vec3(0, 1, 0);
            LastPlacement = null;
            LastDistance = 0f;

            if (_raycasts != null && _raycasts.isActiveAndEnabled && _raycasts.subsystem != null && _raycasts.subsystem.running)
            {
                Hits.Clear();
                const TrackableType types = TrackableType.PlaneWithinPolygon | TrackableType.PlaneEstimated |
                                            TrackableType.FeaturePoint | TrackableType.Depth | TrackableType.BoundingBox;
                if (_raycasts.Raycast(unityRay, Hits, types) && Hits.Count > 0 && Hits[0].distance <= MaxDistance)
                {
                    Pose hit = Hits[0].pose;
                    Vector3 up = hit.rotation * Vector3.up;
                    point = new Vec3(hit.position.x, hit.position.y, hit.position.z);
                    normal = new Vec3(up.x, up.y, up.z);
                    LastSource = "ar";
                    LastPlacement = PlacementOf(Hits[0].hitType);
                    LastDistance = Hits[0].distance;
                    return true;
                }
            }

            if (Physics.Raycast(unityRay, out RaycastHit physicsHit, MaxDistance))
            {
                point = new Vec3(physicsHit.point.x, physicsHit.point.y, physicsHit.point.z);
                normal = new Vec3(physicsHit.normal.x, physicsHit.normal.y, physicsHit.normal.z);
                LastSource = "physics";
                LastPlacement = physicsHit.collider.GetComponentInParent<ARPlane>() != null ? "scene-plane"
                    : physicsHit.collider.GetComponentInParent<SceneMeshSurface>() != null ? "scene-mesh"
                    : "hit-test";
                LastDistance = physicsHit.distance;
                return true;
            }

            if (TryFloorHeight(out float floorY) &&
                DetectionRay.TryIntersectPlane(ray, new Vec3(0, floorY, 0), new Vec3(0, 1, 0), out double distance) &&
                distance <= MaxDistance)
            {
                point = ray.PointAt(distance);
                normal = new Vec3(0, 1, 0);
                LastSource = "floor";
                LastPlacement = "fallback";
                LastDistance = (float)distance;
                return true;
            }

            LastSource = "none";
            return false;
        }

        /// <summary>The <c>ObjectPlacement</c> word for an AR raycast hit's trackable type.</summary>
        public static string PlacementOf(TrackableType type)
        {
            const TrackableType planes = TrackableType.PlaneWithinPolygon | TrackableType.PlaneWithinBounds |
                                         TrackableType.PlaneWithinInfinity | TrackableType.PlaneEstimated;
            if ((type & TrackableType.BoundingBox) != 0) return "scene-volume";
            if ((type & planes) != 0) return "scene-plane";
            if ((type & TrackableType.Depth) != 0) return "depth";
            if ((type & TrackableType.FeaturePoint) != 0) return "point-cloud";
            return "hit-test";
        }

        /// <summary>The floor's height in Unity's world: the floor plane, else the lowest upward plane, else the XR Origin's on a headset.</summary>
        public bool TryFloorHeight(out float y)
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

        /// <summary>The capture core's pose as a Unity Pose (for the pins' placement code).</summary>
        public static Pose ToPose(CaptureMath.PoseF pose)
        {
            return new Pose(new Vector3(pose.X, pose.Y, pose.Z), new Quaternion(pose.Qx, pose.Qy, pose.Qz, pose.Qw));
        }
    }
}

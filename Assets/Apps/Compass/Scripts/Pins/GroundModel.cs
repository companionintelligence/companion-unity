using System.Collections.Generic;
using Companion.Core.XR;
using Companion.Geo.Unity;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

namespace Companion.Apps.Compass
{
    /// <summary>
    /// Where the ground is under the viewer, in the geo session's content frame (east-up-north metres): what near pins and
    /// the trail stand on.
    /// <list type="number">
    /// <item><b>A headset tracked from the floor</b> (Quest 3, PICO, the Aura): the tracking space's own floor, y = 0.</item>
    /// <item><b>A phone with AR tracking:</b> the lowest horizontal plane ARCore or ARKit has found below the camera, among
    /// those under the viewer or within <see cref="PlaneNearM"/> of them.</item>
    /// <item><b>Otherwise:</b> the registration's eye height (1.6 m) below the eyes.</item>
    /// </list>
    /// A place's own height (OpenStreetMap's <c>ele</c>) is used instead where the vertical fix is trusted.
    /// </summary>
    public sealed class GroundModel
    {
        /// <summary>A plane must lie this far below the camera to be the ground (not a table at hand height).</summary>
        public const float PlaneBelowEyeM = 0.6f;

        /// <summary>
        /// A plane is the ground only this close to the viewer, metres from its edge (0 when they stand over it). AR tracking
        /// keeps every plane it found for the whole session, and the lowest of them all could be a lower street, a car park
        /// or a stairwell far behind the viewer (code review, 2026-12-02).
        /// </summary>
        public const float PlaneNearM = 3f;

        private readonly GeoSession _session;
        private readonly CompanionRig _rig;
        private readonly bool _floorTracked;
        private readonly ARPlaneManager _planes;
        // Each horizontal plane's height and how far the viewer is from it, gathered anew at each ask (no garbage).
        private readonly List<(float y, float distanceM)> _nearPlanes = new List<(float y, float distanceM)>();

        public GroundModel(GeoSession session, CompanionRig rig, bool floorTracked, ARPlaneManager planes)
        {
            _session = session;
            _rig = rig;
            _floorTracked = floorTracked;
            _planes = planes;
        }

        /// <summary>What the last answer came from: "the floor", "an AR plane" or "eye height".</summary>
        public string Source { get; private set; } = "eye height";

        /// <summary>
        /// Adds horizontal plane detection to a phone's XR Origin (no visuals) for the ground; null where there is no AR
        /// tracking. A headset's builds keep their planes off: they would ask for scene data.
        /// </summary>
        public static ARPlaneManager AddPhonePlanes(CompanionRig rig)
        {
            if (rig == null || rig.Origin == null) return null;
            GameObject origin = rig.Origin.gameObject;
            ARPlaneManager planes = origin.GetComponent<ARPlaneManager>();
            if (planes == null) planes = origin.AddComponent<ARPlaneManager>();
            planes.requestedDetectionMode = PlaneDetectionMode.Horizontal;
            return planes;
        }

        public float GroundY()
        {
            if (_session == null || _rig == null || _rig.Head == null) return 0f;
            Transform root = _session.ContentRoot;
            Vector3 head = _rig.Head.position;
            Transform tracking = _session.trackingSpace;
            if (_floorTracked && tracking != null)
            {
                Vector3 local = tracking.InverseTransformPoint(head);
                // Up to 2.3 m: a head below half a metre is a tracking space not on the floor yet (or a test rig).
                if (local.y > 0.5f && local.y < 2.3f)
                {
                    Source = "the floor";
                    return root.InverseTransformPoint(tracking.TransformPoint(new Vector3(local.x, 0f, local.z))).y;
                }
            }
            if (_planes != null && _planes.enabled)
            {
                _nearPlanes.Clear();
                foreach (ARPlane plane in _planes.trackables)
                {
                    // A plane merged into another is that one's now.
                    if (plane.alignment != PlaneAlignment.HorizontalUp || plane.subsumedBy != null) continue;
                    Vector3 local = plane.transform.InverseTransformPoint(head);
                    _nearPlanes.Add((plane.transform.position.y, DistanceOutside(new Vector2(local.x, local.z), plane.centerInPlaneSpace, plane.extents)));
                }
                if (TryLowestNearPlane(_nearPlanes, head.y, out float lowest))
                {
                    Source = "an AR plane";
                    return root.InverseTransformPoint(new Vector3(head.x, lowest, head.z)).y;
                }
            }
            Source = "eye height";
            return root.InverseTransformPoint(head).y - _session.eyeHeightM;
        }

        /// <summary>
        /// The ground's height from horizontal planes, each given by its height and how far the viewer stands from its edge:
        /// the lowest at least <see cref="PlaneBelowEyeM"/> below the eyes among those within <see cref="PlaneNearM"/>. The
        /// floor under a table is lower than the table, so it wins. False when no plane is near enough.
        /// </summary>
        public static bool TryLowestNearPlane(IReadOnlyList<(float y, float distanceM)> planes, float eyeY, out float groundY)
        {
            groundY = float.PositiveInfinity;
            for (int i = 0; i < planes.Count; i++)
            {
                (float y, float distanceM) = planes[i];
                if (distanceM > PlaneNearM || y >= eyeY - PlaneBelowEyeM) continue;
                if (y < groundY) groundY = y;
            }
            return !float.IsPositiveInfinity(groundY);
        }

        /// <summary>
        /// How far a point in a plane's own 2D space lies outside the plane's bounding rectangle (its centre and half sizes
        /// there), metres; 0 over it.
        /// </summary>
        public static float DistanceOutside(Vector2 point, Vector2 centre, Vector2 extents)
        {
            float dx = Mathf.Max(0f, Mathf.Abs(point.x - centre.x) - extents.x);
            float dy = Mathf.Max(0f, Mathf.Abs(point.y - centre.y) - extents.y);
            return Mathf.Sqrt(dx * dx + dy * dy);
        }
    }
}

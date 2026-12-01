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
    /// <item><b>A phone with AR tracking:</b> the lowest horizontal plane ARCore or ARKit has found below the camera.</item>
    /// <item><b>Otherwise:</b> the registration's eye height (1.6 m) below the eyes.</item>
    /// </list>
    /// A place's own height (OpenStreetMap's <c>ele</c>) is used instead where the vertical fix is trusted.
    /// </summary>
    public sealed class GroundModel
    {
        /// <summary>A plane must lie this far below the camera to be the ground (not a table at hand height).</summary>
        public const float PlaneBelowEyeM = 0.6f;

        private readonly GeoSession _session;
        private readonly CompanionRig _rig;
        private readonly bool _floorTracked;
        private readonly ARPlaneManager _planes;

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
                float lowest = float.PositiveInfinity;
                foreach (ARPlane plane in _planes.trackables)
                {
                    if (plane.alignment != PlaneAlignment.HorizontalUp) continue;
                    float y = plane.transform.position.y;
                    if (y < head.y - PlaneBelowEyeM && y < lowest) lowest = y;
                }
                if (!float.IsPositiveInfinity(lowest))
                {
                    Source = "an AR plane";
                    return root.InverseTransformPoint(new Vector3(head.x, lowest, head.z)).y;
                }
            }
            Source = "eye height";
            return root.InverseTransformPoint(head).y - _session.eyeHeightM;
        }
    }
}

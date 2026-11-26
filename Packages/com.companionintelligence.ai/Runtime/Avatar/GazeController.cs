using UnityEngine;

namespace Companion.AI.Avatar
{
    /// <summary>
    /// Damped look-at: turns the avatar's body (yaw only) and head toward a point, by default the user's camera. Rig-free,
    /// so it works on any model; <see cref="LookAt"/> holds another point for a few seconds. The head turn is limited so the
    /// neck never twists past what a person could do. Ported from companion-agent-unity's <c>GazeController</c>.
    /// </summary>
    public sealed class GazeController : MonoBehaviour
    {
        [SerializeField] private Transform body;
        [SerializeField] private Transform head;
        [SerializeField] private Transform viewer;
        [SerializeField] private float turnSpeed = 4f;
        [Tooltip("The furthest the head turns from the body's forward, in degrees.")]
        [SerializeField, Range(0f, 90f)] private float maxHeadAngle = 60f;

        private Vector3? _target;
        private float _holdUntil;
        private Quaternion _headRest = Quaternion.identity;
        private bool _hasRest;

        private void Awake()
        {
            if (body == null) body = transform;
            CaptureRest();
        }

        public void SetRig(Transform bodyTransform, Transform headTransform)
        {
            if (bodyTransform != null) body = bodyTransform;
            head = headTransform;
            CaptureRest();
        }

        /// <summary>Who to look at when nothing else holds the gaze (the XR or phone camera); null uses Camera.main.</summary>
        public void SetViewer(Transform viewerTransform) => viewer = viewerTransform;

        /// <summary>Looks at a world point for <paramref name="holdSeconds"/>, then back at the user.</summary>
        public void LookAt(Vector3 worldPoint, float holdSeconds = 4f)
        {
            _target = worldPoint;
            _holdUntil = Time.time + holdSeconds;
        }

        public void LookAtUser() => _target = null;

        private void CaptureRest()
        {
            if (head == null || body == null) return;
            _headRest = Quaternion.Inverse(body.rotation) * head.rotation;
            _hasRest = true;
        }

        private void LateUpdate()
        {
            Vector3 focus;
            if (_target.HasValue && Time.time < _holdUntil) focus = _target.Value;
            else
            {
                var eye = viewer != null ? viewer : (Camera.main != null ? Camera.main.transform : null);
                if (eye == null) return;
                focus = eye.position;
            }

            if (body != null)
            {
                Vector3 flat = focus - body.position;
                flat.y = 0f;
                if (flat.sqrMagnitude > 1e-4f)
                    body.rotation = Quaternion.Slerp(body.rotation, Quaternion.LookRotation(flat.normalized, Vector3.up), Time.deltaTime * turnSpeed);
            }

            if (head != null && body != null && _hasRest)
            {
                Vector3 dir = focus - head.position;
                if (dir.sqrMagnitude < 1e-4f) return;
                // The look direction in the body's frame, limited to the neck's reach, on top of the head's rest pose.
                Vector3 local = Quaternion.Inverse(body.rotation) * dir.normalized;
                Vector3 limited = Vector3.RotateTowards(Vector3.forward, local, maxHeadAngle * Mathf.Deg2Rad, 0f);
                Quaternion look = body.rotation * Quaternion.LookRotation(limited, Vector3.up) * _headRest;
                head.rotation = Quaternion.Slerp(head.rotation, look, Time.deltaTime * turnSpeed * 1.5f);
            }
        }
    }
}

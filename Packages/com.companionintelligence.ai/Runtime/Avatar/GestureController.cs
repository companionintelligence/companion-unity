using UnityEngine;

namespace Companion.AI.Avatar
{
    /// <summary>
    /// Points a transform (the avatar's arm, or a "pointer") toward a world target for a few seconds: a rig-free, damped
    /// aim. Ported from companion-agent-unity's <c>GestureController</c>.
    /// </summary>
    public sealed class GestureController : MonoBehaviour
    {
        [SerializeField] private Transform pointer;
        [SerializeField] private float aimSpeed = 6f;
        [SerializeField] private float holdSeconds = 3f;

        private Vector3? _target;
        private float _holdUntil;
        private Quaternion _rest;
        private bool _hasRest;

        public void SetPointer(Transform t)
        {
            pointer = t;
            if (pointer != null)
            {
                _rest = pointer.localRotation;
                _hasRest = true;
            }
        }

        private void Awake() => SetPointer(pointer);

        /// <summary>Points at a world position for a few seconds.</summary>
        public void PointAt(Vector3 worldPoint)
        {
            _target = worldPoint;
            _holdUntil = Time.time + holdSeconds;
        }

        public void ClearPoint() => _target = null;

        private void LateUpdate()
        {
            if (pointer == null) return;
            if (_target.HasValue && Time.time < _holdUntil)
            {
                Vector3 dir = _target.Value - pointer.position;
                if (dir.sqrMagnitude > 1e-4f)
                    pointer.rotation = Quaternion.Slerp(pointer.rotation, Quaternion.LookRotation(dir.normalized, Vector3.up), Time.deltaTime * aimSpeed);
            }
            else if (_hasRest)
            {
                pointer.localRotation = Quaternion.Slerp(pointer.localRotation, _rest, Time.deltaTime * aimSpeed);
            }
        }
    }
}

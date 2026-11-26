using Companion.Core.Devices;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Core.UI
{
    /// <summary>
    /// A titled card in the world: a frame, a fill, a title and a body text, sized in millimetres. It starts in
    /// front of the viewer and follows lazily: it moves back in front only when the viewer has turned away by more
    /// than <see cref="followAngle"/>, so it can be read without chasing the head.
    /// </summary>
    public sealed class WorldPanel : MonoBehaviour
    {
        [Tooltip("Metres from the viewer.")]
        public float distance = 1.2f;
        [Tooltip("Metres below eye height.")]
        public float drop = 0.1f;
        [Tooltip("Degrees off the line of sight before the panel moves back in front.")]
        public float followAngle = 35f;
        [Tooltip("Seconds the panel takes to settle when it follows.")]
        public float followTime = 0.35f;
        public bool follow = true;

        public Canvas Canvas { get; private set; }
        public Text Title { get; private set; }
        public Text Body { get; private set; }
        public RectTransform Content { get; private set; }
        public UiTheme Theme { get; private set; }

        private Transform _viewer;
        private Vector3 _targetPosition;
        private Quaternion _targetRotation;
        private Vector3 _velocity;
        private bool _placed;

        /// <summary>Makes a panel for the given display and viewer.</summary>
        public static WorldPanel Create(string name, Vector2 sizeMm, DisplayKind display, Camera viewer)
        {
            var theme = UiTheme.For(display);
            var canvas = WorldUi.CreateCanvas(name, sizeMm, viewer);
            var panel = canvas.gameObject.AddComponent<WorldPanel>();
            panel.Canvas = canvas;
            panel.Theme = theme;
            panel._viewer = viewer != null ? viewer.transform : null;

            const float frame = 6f;
            WorldUi.AddImage(canvas.transform, "Frame", theme.Frame);
            var fill = WorldUi.AddImage(canvas.transform, "Fill", theme.Panel);
            WorldUi.Stretch(fill.rectTransform, Vector2.zero, Vector2.one, new Vector2(frame, frame), new Vector2(-frame, -frame));
            // On an additive display the dark fill reads as clear, so the bright frame and text carry the panel.

            panel.Title = WorldUi.AddText(fill.transform, "Title", name, 44, theme.Title, TextAnchor.UpperLeft, FontStyle.Bold);
            WorldUi.Stretch(panel.Title.rectTransform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(28, -84), new Vector2(-28, -20));

            var content = new GameObject("Content", typeof(RectTransform));
            content.transform.SetParent(fill.transform, false);
            panel.Content = (RectTransform)content.transform;
            WorldUi.Stretch(panel.Content, Vector2.zero, Vector2.one, new Vector2(28, 24), new Vector2(-28, -96));

            panel.Body = WorldUi.AddText(panel.Content, "Body", string.Empty, 26, theme.Body);
            WorldUi.Stretch(panel.Body.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            return panel;
        }

        public void SetViewer(Transform viewer)
        {
            _viewer = viewer;
            _placed = false;
        }

        /// <summary>Moves the panel in front of the viewer at once.</summary>
        public void PlaceInFront()
        {
            if (_viewer == null) return;
            ComputeTarget(out _targetPosition, out _targetRotation);
            transform.SetPositionAndRotation(_targetPosition, _targetRotation);
            _velocity = Vector3.zero;
            _placed = true;
        }

        private void LateUpdate()
        {
            if (_viewer == null)
            {
                var main = Camera.main;
                if (main == null) return;
                _viewer = main.transform;
                if (Canvas != null && Canvas.worldCamera == null) Canvas.worldCamera = main;
            }
            if (!_placed) { PlaceInFront(); return; }
            if (!follow) return;

            Vector3 toPanel = transform.position - _viewer.position;
            Vector3 forward = Flatten(_viewer.forward);
            if (Vector3.Angle(Flatten(toPanel), forward) > followAngle || Mathf.Abs(toPanel.magnitude - distance) > 0.6f)
                ComputeTarget(out _targetPosition, out _targetRotation);

            transform.position = Vector3.SmoothDamp(transform.position, _targetPosition, ref _velocity, followTime);
            transform.rotation = Quaternion.Slerp(transform.rotation, _targetRotation, 1f - Mathf.Exp(-Time.deltaTime / Mathf.Max(0.01f, followTime) * 3f));
        }

        private void ComputeTarget(out Vector3 position, out Quaternion rotation)
        {
            Vector3 forward = Flatten(_viewer.forward);
            position = _viewer.position + forward * distance + Vector3.down * drop;
            rotation = Quaternion.LookRotation(position - _viewer.position, Vector3.up);
        }

        private static Vector3 Flatten(Vector3 v)
        {
            v.y = 0f;
            return v.sqrMagnitude < 1e-6f ? Vector3.forward : v.normalized;
        }
    }
}

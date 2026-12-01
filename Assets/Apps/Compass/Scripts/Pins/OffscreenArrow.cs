using System;
using Companion.Core.UI;
using Companion.Geo;
using Companion.Geo.Places;
using Companion.Geo.Unity;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Apps.Compass
{
    /// <summary>
    /// An arrow on the panel's edge pointing to the selected place while its pin is out of view: turn the way it points and
    /// the pin comes into view. Hidden while the pin is in view, nothing is selected, or there is no position and north.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class OffscreenArrow : MonoBehaviour
    {
        /// <summary>How far in from the panel's edge the arrow sits, and its size, canvas units (mm).</summary>
        public const float InsetMm = 26f;
        public const float SizeMm = 44f;

        /// <summary>Within this much of the view's edge a pin counts as out of view.</summary>
        public const float ViewMargin = 0.06f;

        private WorldPanel _panel;
        private Camera _camera;
        private GeoSession _session;
        private Func<Place> _target;
        private Image _arrow;

        public bool IsShown => _arrow != null && _arrow.enabled;

        /// <summary>Which way it points on the panel, degrees: 0 right, 90 up, 180 left, -90 down.</summary>
        public float AngleDeg { get; private set; }

        public static OffscreenArrow Create(WorldPanel panel, Camera camera, GeoSession session, UiTheme theme, Func<Place> target)
        {
            var arrow = panel.gameObject.AddComponent<OffscreenArrow>();
            arrow._panel = panel;
            arrow._camera = camera;
            arrow._session = session;
            arrow._target = target;
            // Core's Back icon points left; it is turned to point the way to go.
            arrow._arrow = WorldUi.AddIcon(panel.Canvas.transform, "Off-screen arrow", UiIcon.Back, theme.Accent, SizeMm);
            arrow._arrow.enabled = false;
            return arrow;
        }

        private void LateUpdate()
        {
            Place place = _target != null ? _target() : null;
            if (place == null || _camera == null || _session == null || !_session.Estimate.IsPlaced || !_panel.ContentVisible)
            {
                _arrow.enabled = false;
                return;
            }
            Vec3d enu = _session.Registration.GeodeticToEnu(place.Point);
            Vector3 world = _session.ContentRoot.TransformPoint(new Vector3((float)enu.X, (float)enu.Y, (float)enu.Z));
            world.y = _camera.transform.position.y;
            Vector3 vp = _camera.WorldToViewportPoint(world);
            bool inView = vp.z > 0f && vp.x > ViewMargin && vp.x < 1f - ViewMargin && vp.y > ViewMargin && vp.y < 1f - ViewMargin;
            if (inView)
            {
                _arrow.enabled = false;
                return;
            }
            Vector3 local = _camera.transform.InverseTransformPoint(world);
            var direction = new Vector2(local.x, local.y);
            // Behind the viewer: point the shorter way round.
            if (local.z < 0f) direction = new Vector2(local.x >= 0f ? 1f : -1f, 0f);
            if (direction.sqrMagnitude < 1e-8f) direction = Vector2.right;
            direction.Normalize();
            AngleDeg = Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg;

            var card = (RectTransform)_panel.Canvas.transform;
            Vector2 half = card.rect.size * 0.5f - new Vector2(InsetMm, InsetMm);
            float t = Mathf.Min(Mathf.Abs(direction.x) > 1e-4f ? half.x / Mathf.Abs(direction.x) : float.MaxValue,
                Mathf.Abs(direction.y) > 1e-4f ? half.y / Mathf.Abs(direction.y) : float.MaxValue);
            RectTransform rect = _arrow.rectTransform;
            rect.anchoredPosition = direction * t;
            rect.localRotation = Quaternion.Euler(0f, 0f, AngleDeg - 180f);
            _arrow.enabled = true;
            // Drawn last on the panel, over its parts.
            rect.SetAsLastSibling();
        }
    }
}

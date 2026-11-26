using Companion.Core.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Perception
{
    /// A pin in the room: a label on a small world-space card that turns to face the viewer, placed where a track is. A
    /// lost track's pin dims and stays (a later sweep may find the object again); a retired one is removed.
    public sealed class PinView : MonoBehaviour
    {
        /// The label card, in millimetres (WorldUi: 1 canvas unit is 1 mm).
        public static readonly Vector2 SizeMm = new Vector2(180f, 44f);

        private Transform _viewer;
        private Text _label;
        private Image _fill;
        private UiTheme _theme;
        private bool _lost;

        public int TrackId { get; private set; }

        public static PinView Create(int trackId, Camera viewer, UiTheme theme, Transform parent)
        {
            var root = new GameObject("Pin " + trackId);
            if (parent != null) root.transform.SetParent(parent, false);
            var pin = root.AddComponent<PinView>();
            pin.TrackId = trackId;
            pin._viewer = viewer != null ? viewer.transform : null;
            pin._theme = theme;

            Canvas canvas = WorldUi.CreateCanvas("Label", SizeMm, viewer, root.transform);
            // The card floats a little above the point, so the point itself stays visible.
            canvas.transform.localPosition = new Vector3(0f, 0.06f, 0f);
            pin._fill = WorldUi.AddImage(canvas.transform, "Fill", theme.Panel);
            pin._label = WorldUi.AddText(canvas.transform, "Text", "", 26, theme.Title, TextAnchor.MiddleCenter, FontStyle.Bold);
            WorldUi.Stretch((RectTransform)pin._label.transform, Vector2.zero, Vector2.one, new Vector2(6f, 2f), new Vector2(-6f, -2f));

            Canvas dot = WorldUi.CreateCanvas("Point", new Vector2(14f, 14f), viewer, root.transform);
            WorldUi.AddImage(dot.transform, "Fill", theme.Accent);
            return pin;
        }

        public void Show(string text, Vector3 position)
        {
            transform.position = position;
            _label.text = text;
            SetLost(false);
        }

        public void SetLost(bool lost)
        {
            if (_lost == lost) return;
            _lost = lost;
            float alpha = lost ? 0.35f : 1f;
            Color fill = _theme.Panel;
            fill.a *= alpha;
            _fill.color = fill;
            Color text = _theme.Title;
            text.a = alpha;
            _label.color = text;
        }

        private void LateUpdate()
        {
            if (_viewer == null) return;
            Vector3 away = transform.position - _viewer.position;
            if (away.sqrMagnitude < 1e-6f) return;
            transform.rotation = Quaternion.LookRotation(away, Vector3.up);
        }
    }
}

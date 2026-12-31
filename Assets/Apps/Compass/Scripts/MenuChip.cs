using Companion.Core.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Apps.Compass
{
    /// <summary>
    /// The small Menu button shown while Compass's panel is minimised (<see cref="CompassUi.Minimised"/>). It stands at the
    /// middle of the panel's lower edge, facing the same way: the hidden panel goes on following the head, so the chip
    /// does too, low in the view and out of the way of the horizon's labels. Pressing it brings the panel back.
    /// </summary>
    [DefaultExecutionOrder(1000)]
    public sealed class MenuChip : MonoBehaviour
    {
        private WorldPanel _panel;
        private Transform _viewer;
        private Button _search;
        private Button _filters;

        // Move the single return button out of the bearing arrow and its distance label.
        internal bool Guiding { get; set; }

        /// <summary>While guiding, where the chip floats from the eyes (right, up, ahead), in panel distances.</summary>
        internal Vector3 GuidingOffset { get; set; } = new Vector3(.4f, -.36f, 1f);

        /// <summary>A phone's view is too narrow for a chip beside the guide: it floats above the label instead.</summary>
        internal bool OnPhone { get; set; }

        public event System.Action SearchRequested;
        public event System.Action FiltersRequested;

        // Only Home has shortcuts. A hidden keyboard or guide always restores the same page.
        public void ShowShortcuts(bool visible)
        {
            if (_search == null) return;
            _search.gameObject.SetActive(visible);
            _filters.gameObject.SetActive(visible);
            var rect = (RectTransform)transform;
            rect.sizeDelta = new Vector2(visible ? 826 : 272, rect.sizeDelta.y);
            WorldUi.Stretch((RectTransform)Button.transform, Vector2.zero, new Vector2(0, 1),
                new Vector2(4, 4), new Vector2(268, -4));
        }

        /// <summary>The chip's button (tests press it).</summary>
        public Button Button { get; private set; }

        public static MenuChip Create(WorldPanel panel, Camera viewer, Vector2 sizeMm, bool headset = false)
        {
            Canvas canvas = WorldUi.CreateCanvas("Menu chip", sizeMm, viewer, null, panel.Style.PixelsPerMm);
            var chip = canvas.gameObject.AddComponent<MenuChip>();
            chip._panel = panel;
            chip._viewer = viewer != null ? viewer.transform : null;
            // A small piece of the panel: its frame round its fill, so it reads against bright passthrough as well as dark.
            float radius = sizeMm.y * 0.5f;
            float inset = panel.Style.Frame;
            Image frame = WorldUi.AddImage(canvas.transform, "Frame", panel.Theme.Frame);
            WorldUi.Stretch(frame.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            WorldUi.MakeRounded(frame, radius);
            frame.raycastTarget = false;
            chip.Button = WorldUi.AddButton(canvas.transform, "Show menu", "Menu", panel.Theme, headset ? 36 : 24, UiIcon.Menu, ButtonTone.Normal, headset ? 40 : 30f,
                radius - inset);
            chip.Button.colors = WorldUi.Colors(panel.Theme.Panel);
            WorldUi.Stretch((RectTransform)chip.Button.transform, Vector2.zero, Vector2.one, new Vector2(inset, inset), new Vector2(-inset, -inset));
            if (headset)
            {
                Button Shortcut(string label, UiIcon icon, float x)
                {
                    var shortcut = WorldUi.AddButton(canvas.transform, label, label, panel.Theme, 34,
                        icon, ButtonTone.Normal, 38, 41);
                    WorldUi.Stretch((RectTransform)shortcut.transform, Vector2.zero, new Vector2(0, 1),
                        new Vector2(x, 4), new Vector2(x + 264, -4));
                    return shortcut;
                }
                chip._search = Shortcut("Search", UiIcon.Detect, 281);
                chip._filters = Shortcut("Filters", UiIcon.Tag, 558);
                chip._search.onClick.AddListener(() => chip.SearchRequested?.Invoke());
                chip._filters.onClick.AddListener(() => chip.FiltersRequested?.Invoke());
                chip.ShowShortcuts(false);
            }
            canvas.gameObject.SetActive(false);
            return chip;
        }

        private void OnEnable() => Place();

        private void LateUpdate() => Place();

        /// <summary>Puts the chip at the middle of the panel's lower edge, facing the same way.</summary>
        public void Place()
        {
            if (_panel == null || _panel.Canvas == null) return;
            // The lower panel eases into a turn. Its edge can cross the guide while it catches up.
            // Optical displays have no panel drop and keep the button in their narrower field of view.
            if (Guiding && _viewer != null && (_panel.drop > 0f || OnPhone))
            {
                Vector3 flat = Vector3.ProjectOnPlane(_viewer.forward, Vector3.up);
                if (flat.sqrMagnitude < 1e-6f) flat = Vector3.forward;
                var yaw = Quaternion.LookRotation(flat, Vector3.up);
                // Offset by 22 degrees. The label spans 13 degrees either side and the button another 5.
                Vector3 offset = yaw * GuidingOffset * _panel.distance;
                transform.SetPositionAndRotation(_viewer.position + offset, Quaternion.LookRotation(offset, Vector3.up));
                return;
            }
            var card = (RectTransform)_panel.Canvas.transform;
            var own = (RectTransform)transform;
            float drop = (card.rect.height * card.lossyScale.y - own.rect.height * own.lossyScale.y) * 0.5f;
            Vector3 side = Guiding ? card.right * (card.rect.width * card.lossyScale.x * 0.42f) : Vector3.zero;
            transform.SetPositionAndRotation(card.position - card.up * drop + side, card.rotation);
        }
    }
}

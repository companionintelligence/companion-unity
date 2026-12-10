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

        /// <summary>The chip's button (tests press it).</summary>
        public Button Button { get; private set; }

        public static MenuChip Create(WorldPanel panel, Camera viewer, Vector2 sizeMm)
        {
            Canvas canvas = WorldUi.CreateCanvas("Menu chip", sizeMm, viewer, null, panel.Style.PixelsPerMm);
            var chip = canvas.gameObject.AddComponent<MenuChip>();
            chip._panel = panel;
            // A small piece of the panel: its frame round its fill, so it reads against bright passthrough as well as dark.
            float radius = sizeMm.y * 0.5f;
            float inset = panel.Style.Frame;
            Image frame = WorldUi.AddImage(canvas.transform, "Frame", panel.Theme.Frame);
            WorldUi.Stretch(frame.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            WorldUi.MakeRounded(frame, radius);
            frame.raycastTarget = false;
            chip.Button = WorldUi.AddButton(canvas.transform, "Show menu", "Menu", panel.Theme, 24, UiIcon.Menu, ButtonTone.Normal, 30f,
                radius - inset);
            chip.Button.colors = WorldUi.Colors(panel.Theme.Panel);
            WorldUi.Stretch((RectTransform)chip.Button.transform, Vector2.zero, Vector2.one, new Vector2(inset, inset), new Vector2(-inset, -inset));
            canvas.gameObject.SetActive(false);
            return chip;
        }

        private void OnEnable() => Place();

        private void LateUpdate() => Place();

        /// <summary>Puts the chip at the middle of the panel's lower edge, facing the same way.</summary>
        public void Place()
        {
            if (_panel == null || _panel.Canvas == null) return;
            var card = (RectTransform)_panel.Canvas.transform;
            var own = (RectTransform)transform;
            float drop = (card.rect.height * card.lossyScale.y - own.rect.height * own.lossyScale.y) * 0.5f;
            transform.SetPositionAndRotation(card.position - card.up * drop, card.rotation);
        }
    }
}

using Companion.Core.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Avatar
{
    /// <summary>Small pieces of the avatar's phone screens, in dp on core's screen canvases.</summary>
    internal static class AvatarScreenUi
    {
        private static TextGenerator s_measure;

        /// <summary>
        /// How tall <paramref name="text"/> is, at its full size, wrapped at <paramref name="width"/>; 0 when empty. It is
        /// measured at <paramref name="pixelsPerUnit"/> when given, else at the density its canvas draws it now.
        /// </summary>
        public static float TextHeight(Text text, float width, float pixelsPerUnit = 0f)
        {
            if (string.IsNullOrEmpty(text.text)) return 0f;
            if (s_measure == null) s_measure = new TextGenerator();
            TextGenerationSettings settings = text.GetGenerationSettings(new Vector2(Mathf.Max(1f, width), 0f));
            settings.resizeTextForBestFit = false;
            if (pixelsPerUnit > 0f) settings.scaleFactor = pixelsPerUnit;
            return s_measure.GetPreferredHeight(text.text, settings) / Mathf.Max(0.01f, settings.scaleFactor);
        }

        /// <summary>Puts a rect of the given size at (x, y) from its parent's <paramref name="corner"/> (0 to 1 each way).</summary>
        public static void Place(RectTransform rect, Vector2 corner, float x, float y, float width, float height)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = corner;
            rect.anchoredPosition = new Vector2(x, y);
            rect.sizeDelta = new Vector2(width, height);
        }

        /// <summary>
        /// A vertically scrolling area: a clipping viewport that takes the finger's drags, and its content, which grows
        /// downwards from the top (its height is the caller's to set).
        /// </summary>
        public static ScrollRect AddScroll(Transform parent, string name, Color background)
        {
            Image viewport = WorldUi.AddImage(parent, name, background);
            viewport.gameObject.AddComponent<RectMask2D>();
            var content = new GameObject("Content", typeof(RectTransform));
            content.transform.SetParent(viewport.transform, false);
            var rect = (RectTransform)content.transform;
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(0.5f, 1f);
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            var scroll = viewport.gameObject.AddComponent<ScrollRect>();
            scroll.viewport = viewport.rectTransform;
            scroll.content = rect;
            scroll.horizontal = false;
            scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            return scroll;
        }
    }
}

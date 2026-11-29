using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace Companion.Core.UI
{
    /// <summary>
    /// World-space uGUI for every device. Panels are canvases in the world, drawn by the XR camera, so they show
    /// on headsets and on see-through glasses. Screen-space overlays and IMGUI never reach a headset's eye buffers
    /// (the Aura scaffold's IMGUI HUD probably did not draw on the glasses), so this kit has neither.
    /// <para>Input: XR Interaction Toolkit's <see cref="XRUIInputModule"/> takes controller and hand rays (through
    /// <see cref="TrackedDeviceGraphicRaycaster"/>) as well as touch and the mouse (through
    /// <see cref="GraphicRaycaster"/>), so one panel works on a headset, a phone and a desktop.</para>
    /// </summary>
    public static class WorldUi
    {
        /// <summary>1 canvas unit is 1 mm in the world.</summary>
        public const float MetresPerUnit = 0.001f;

        private static Font s_font;

        /// <summary>The font every label uses: Unity's built-in runtime font, which needs no imported assets.</summary>
        public static Font DefaultFont
        {
            get
            {
                if (s_font == null) s_font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                return s_font;
            }
        }

        /// <summary>Finds or makes the scene's EventSystem, with the XR UI input module and nothing else.</summary>
        public static EventSystem EnsureEventSystem()
        {
            var system = Object.FindAnyObjectByType<EventSystem>();
            if (system == null)
            {
                var go = new GameObject("EventSystem");
                system = go.AddComponent<EventSystem>();
            }
            var module = system.GetComponent<XRUIInputModule>();
            if (module == null)
            {
                foreach (var other in system.GetComponents<BaseInputModule>())
                {
                    if (other is XRUIInputModule) continue;
                    if (Application.isPlaying) Object.Destroy(other);
                    else Object.DestroyImmediate(other);
                }
                module = system.gameObject.AddComponent<XRUIInputModule>();
            }
            module.enableXRInput = true;
            module.enableMouseInput = true;
            module.enableTouchInput = true;
            UsePointerActions(module);
            return system;
        }

        private static InputActionAsset s_pointerActions;

        /// <summary>
        /// Gives the module pointer actions that read a touch or a mouse button alike (<c>&lt;Pointer&gt;/position</c> and
        /// <c>&lt;Pointer&gt;/press</c>). Left on its built-in fallback actions, XR Interaction Toolkit 3.7's module reads a
        /// touchscreen's position but takes "pressed" only from a mouse, so a phone's taps reach no button. The module
        /// picks its mode in OnEnable, so it is switched off and on again around the change; registered rays stay.
        /// </summary>
        public static void UsePointerActions(XRUIInputModule module)
        {
            if (module == null || (module.pointAction != null && module.leftClickAction != null)) return;
            if (s_pointerActions == null)
            {
                s_pointerActions = ScriptableObject.CreateInstance<InputActionAsset>();
                s_pointerActions.name = "Companion UI pointer";
                var map = s_pointerActions.AddActionMap("UI");
                map.AddAction("Point", InputActionType.PassThrough, "<Pointer>/position", expectedControlLayout: "Vector2");
                map.AddAction("Click", InputActionType.PassThrough, "<Pointer>/press", expectedControlLayout: "Button");
                map.AddAction("Scroll Wheel", InputActionType.PassThrough, "<Mouse>/scroll", expectedControlLayout: "Vector2");
            }
            bool wasEnabled = module.enabled;
            module.enabled = false;
            module.pointAction = InputActionReference.Create(s_pointerActions.FindAction("UI/Point", true));
            module.leftClickAction = InputActionReference.Create(s_pointerActions.FindAction("UI/Click", true));
            module.scrollWheelAction = InputActionReference.Create(s_pointerActions.FindAction("UI/Scroll Wheel", true));
            module.enabled = wasEnabled;
        }

        /// <summary>
        /// Makes a world-space canvas of the given size in millimetres, with both raycasters, so XR rays, touch and
        /// the mouse all reach it. <paramref name="eventCamera"/> is the camera that touch and mouse rays start from.
        /// </summary>
        public static Canvas CreateCanvas(string name, Vector2 sizeMm, Camera eventCamera, Transform parent = null)
        {
            var go = new GameObject(name, typeof(RectTransform));
            if (parent != null) go.transform.SetParent(parent, false);
            var canvas = go.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = eventCamera;
            var scaler = go.AddComponent<CanvasScaler>();
            // Rasterise the built-in font at a higher density, so text stays sharp at arm's length.
            scaler.dynamicPixelsPerUnit = 4f;
            go.AddComponent<GraphicRaycaster>();
            go.AddComponent<TrackedDeviceGraphicRaycaster>();
            var rect = (RectTransform)go.transform;
            rect.sizeDelta = sizeMm;
            rect.localScale = Vector3.one * MetresPerUnit;
            return canvas;
        }

        public static Image AddImage(Transform parent, string name, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var image = go.GetComponent<Image>();
            image.color = color;
            Stretch((RectTransform)go.transform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            return image;
        }

        public static Text AddText(Transform parent, string name, string text, int fontSize, Color color,
                                   TextAnchor alignment = TextAnchor.UpperLeft, FontStyle style = FontStyle.Normal)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            var label = go.GetComponent<Text>();
            label.font = DefaultFont;
            label.text = text;
            label.fontSize = fontSize;
            label.fontStyle = style;
            label.color = color;
            label.alignment = alignment;
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.verticalOverflow = VerticalWrapMode.Truncate;
            label.raycastTarget = false;
            label.supportRichText = false;
            return label;
        }

        public static Button AddButton(Transform parent, string name, string text, UiTheme theme, int fontSize = 30)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);
            var image = go.GetComponent<Image>();
            image.color = theme.Button;
            var button = go.GetComponent<Button>();
            var colors = button.colors;
            colors.highlightedColor = Color.Lerp(theme.Button, Color.white, 0.25f);
            colors.pressedColor = Color.Lerp(theme.Button, Color.black, 0.2f);
            button.colors = colors;
            var label = AddText(go.transform, "Label", text, fontSize, theme.ButtonText, TextAnchor.MiddleCenter, FontStyle.Bold);
            Stretch((RectTransform)label.transform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            return button;
        }

        /// <summary>Anchors a rect between two normalised corners, with offsets in canvas units.</summary>
        public static void Stretch(RectTransform rect, Vector2 anchorMin, Vector2 anchorMax, Vector2 offsetMin, Vector2 offsetMax)
        {
            rect.anchorMin = anchorMin;
            rect.anchorMax = anchorMax;
            rect.offsetMin = offsetMin;
            rect.offsetMax = offsetMax;
        }
    }
}

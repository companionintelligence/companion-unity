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
    /// (the Aura scaffold's IMGUI HUD probably did not draw on the glasses), so headsets get world canvases only. The
    /// one exception is a phone or tablet: a flat screen, where a world card in front of the camera would hide the very
    /// view being scanned, so its apps may dock their controls to the screen (<see cref="CreateScreenCanvas"/>).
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

        /// <summary>
        /// Gives the module pointer actions that read a touch or a mouse button alike (<c>&lt;Pointer&gt;/position</c> and
        /// <c>&lt;Pointer&gt;/press</c>). Left on its built-in fallback actions, XR Interaction Toolkit 3.7's module reads a
        /// touchscreen's position but takes "pressed" only from a mouse, so a phone's taps reach no button. The module
        /// picks its mode in OnEnable, so it is switched off and on again around the change; registered rays stay.
        /// <para>Each module gets actions of its own. An action can stay wired to the devices it was first used with: one
        /// set kept for every module still pointed at them after the Input System was reset (as play-mode tests do), read
        /// nothing, and could throw as it was enabled.</para>
        /// </summary>
        public static void UsePointerActions(XRUIInputModule module)
        {
            if (module == null || (module.pointAction != null && module.leftClickAction != null)) return;
            var actions = ScriptableObject.CreateInstance<InputActionAsset>();
            actions.name = "Companion UI pointer";
            var map = actions.AddActionMap("UI");
            var point = map.AddAction("Point", InputActionType.PassThrough, "<Pointer>/position", expectedControlLayout: "Vector2");
            var click = map.AddAction("Click", InputActionType.PassThrough, "<Pointer>/press", expectedControlLayout: "Button");
            var scroll = map.AddAction("Scroll Wheel", InputActionType.PassThrough, "<Mouse>/scroll", expectedControlLayout: "Vector2");
            bool wasEnabled = module.enabled;
            module.enabled = false;
            module.pointAction = InputActionReference.Create(point);
            module.leftClickAction = InputActionReference.Create(click);
            module.scrollWheelAction = InputActionReference.Create(scroll);
            module.enabled = wasEnabled;
        }

        /// <summary>The text density panels had before it depended on distance: 4 pixels per millimetre.</summary>
        public const float DefaultPixelsPerMm = 4f;

        /// <summary>
        /// How many pixels per millimetre to draw text at for a panel read from <paramref name="distanceMetres"/> on a
        /// headset: about twice what a Quest 3 eye buffer resolves there (render scale 1.25 gives about 15.8 pixels per
        /// degree at the centre, so 0.9 pixels per millimetre at a metre). Fewer blurs the glyphs; many more makes them
        /// shimmer, because Unity's dynamic font atlas has no mipmaps and a glyph drawn far larger than it shows is
        /// sampled sparsely. The old fixed 4 drew a 1.2 m panel's text about 6 times larger than it showed.
        /// </summary>
        public static float PixelsPerMm(float distanceMetres) => Mathf.Clamp(1.8f / Mathf.Max(0.1f, distanceMetres), 1f, 6f);

        /// <summary>
        /// Makes a world-space canvas of the given size in millimetres, with both raycasters, so XR rays, touch and
        /// the mouse all reach it. <paramref name="eventCamera"/> is the camera that touch and mouse rays start from;
        /// <paramref name="pixelsPerMm"/> is how densely its text is drawn (see <see cref="PixelsPerMm"/>).
        /// </summary>
        public static Canvas CreateCanvas(string name, Vector2 sizeMm, Camera eventCamera, Transform parent = null,
                                          float pixelsPerMm = DefaultPixelsPerMm)
        {
            var go = new GameObject(name, typeof(RectTransform));
            if (parent != null) go.transform.SetParent(parent, false);
            var canvas = go.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = eventCamera;
            var scaler = go.AddComponent<CanvasScaler>();
            // A world canvas rasterises its dynamic font at this many pixels per unit (1 unit = 1 mm).
            scaler.dynamicPixelsPerUnit = pixelsPerMm;
            go.AddComponent<GraphicRaycaster>();
            go.AddComponent<TrackedDeviceGraphicRaycaster>();
            var rect = (RectTransform)go.transform;
            rect.sizeDelta = sizeMm;
            rect.localScale = Vector3.one * MetresPerUnit;
            return canvas;
        }

        /// <summary>The sorting order of screen canvases: above every world canvas in the raycasts' order.</summary>
        public const int ScreenSortingOrder = 100;

        /// <summary>Tests only: while set, screen canvases draw into its texture through their camera (see <see cref="ScreenTestSurface"/>).</summary>
        internal static ScreenTestSurface ScreenForTests;

        /// <summary>
        /// Makes a canvas over the whole screen of a phone or tablet, measured in dp, with a safe area kept fitted to the
        /// screen as it turns (<see cref="ScreenArea"/>). It is a screen-space overlay: drawn after the camera image and
        /// the scene, so no plane, pin or room mesh can hide it, and at the screen's own resolution rather than the
        /// camera's render scale. Taps and the mouse reach it through its <see cref="GraphicRaycaster"/>; it has no tracked
        /// device raycaster, since a flat screen has no rays. Never for a headset, whose eye buffers an overlay does not
        /// reach. <paramref name="camera"/> is the scene's camera: tests draw the canvas through it into a phone-sized
        /// texture (<see cref="ScreenForTests"/>).
        /// </summary>
        public static Canvas CreateScreenCanvas(string name, Camera camera)
        {
            var go = new GameObject(name, typeof(RectTransform));
            var canvas = go.AddComponent<Canvas>();
            ScreenTestSurface test = ScreenForTests;
            if (test != null && camera != null)
            {
                camera.targetTexture = test.Texture;
                canvas.renderMode = RenderMode.ScreenSpaceCamera;
                canvas.worldCamera = camera;
                canvas.planeDistance = Mathf.Max(0.1f, camera.nearClipPlane * 2f);
            }
            else
            {
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                test = null;
            }
            canvas.sortingOrder = ScreenSortingOrder;
            var scaler = go.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
            go.AddComponent<GraphicRaycaster>();
            go.AddComponent<ScreenArea>().Init(canvas, scaler, test);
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

        public static Button AddButton(Transform parent, string name, string text, UiTheme theme, int fontSize = 30) =>
            AddButton(parent, name, text, theme, fontSize, UiIcon.None);

        /// <summary>
        /// A button with an <paramref name="icon"/> beside its label (<see cref="IconButton"/>), filled and inked for its
        /// <paramref name="tone"/>, with rounded corners of <paramref name="cornerRadius"/> canvas units (0: square).
        /// <paramref name="iconSize"/> is the icon's side (0: 1.5 times the label size). Every button on a world canvas can
        /// be pressed by a ray, a tap, the mouse, and (on headsets) a fingertip or controller tip touching it: the canvas's
        /// <see cref="TrackedDeviceGraphicRaycaster"/> takes the rig's poke interactors as well as its rays.
        /// </summary>
        public static Button AddButton(Transform parent, string name, string text, UiTheme theme, int fontSize, UiIcon icon,
                                       ButtonTone tone = ButtonTone.Normal, float iconSize = 0f, float cornerRadius = 0f)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);
            var image = go.GetComponent<Image>();
            if (cornerRadius > 0f) MakeRounded(image, cornerRadius);
            // The fill's colour comes from the button's colour block (the image stays white), so each state is exact.
            image.color = Color.white;
            var button = go.GetComponent<Button>();
            button.targetGraphic = image;
            button.colors = Colors(theme.FillFor(tone));
            button.navigation = new Navigation { mode = Navigation.Mode.None };

            Color ink = theme.InkFor(tone);
            Image iconImage = null;
            if (icon != UiIcon.None)
            {
                iconImage = AddIcon(go.transform, "Icon", icon, ink, iconSize > 0f ? iconSize : fontSize * 1.5f);
            }
            var label = AddText(go.transform, "Label", text, fontSize, ink, TextAnchor.MiddleCenter, FontStyle.Bold);
            Stretch((RectTransform)label.transform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            label.resizeTextForBestFit = true;
            label.resizeTextMinSize = Mathf.Max(1, Mathf.RoundToInt(fontSize * 0.75f));
            label.resizeTextMaxSize = fontSize;
            var iconButton = go.AddComponent<IconButton>();
            iconButton.Init(button, image, iconImage, label, icon, tone, iconSize > 0f ? iconSize : fontSize * 1.5f, Mathf.Max(1f, fontSize * 0.45f));
            return button;
        }

        /// <summary>The colour block for a fill: brighter under a pointer, darker while pressed, the same when selected.</summary>
        public static ColorBlock Colors(Color fill)
        {
            var colors = ColorBlock.defaultColorBlock;
            colors.normalColor = fill;
            colors.highlightedColor = Color.Lerp(fill, Color.white, 0.2f);
            colors.pressedColor = Color.Lerp(fill, Color.black, 0.25f);
            // A clicked button stays "selected" in uGUI until something else is: it must not look highlighted then.
            colors.selectedColor = fill;
            // IconButton fades the whole button (icon and label too) when it cannot be pressed.
            colors.disabledColor = fill;
            colors.colorMultiplier = 1f;
            colors.fadeDuration = 0.06f;
            return colors;
        }

        /// <summary>An icon of <paramref name="sizeMm"/>, tinted <paramref name="color"/>, centred in its parent.</summary>
        public static Image AddIcon(Transform parent, string name, UiIcon icon, Color color, float sizeMm)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var image = go.GetComponent<Image>();
            image.sprite = UiIcons.Get(icon);
            image.enabled = icon != UiIcon.None;
            image.color = color;
            image.preserveAspect = true;
            image.raycastTarget = false;
            var rect = (RectTransform)go.transform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = new Vector2(sizeMm, sizeMm);
            return image;
        }

        /// <summary>Gives an image rounded corners of <paramref name="radius"/> canvas units (a nine-sliced <see cref="UiIcons.RoundedRect"/>).</summary>
        public static void MakeRounded(Image image, float radius)
        {
            image.sprite = UiIcons.RoundedRect;
            image.type = Image.Type.Sliced;
            image.pixelsPerUnitMultiplier = UiIcons.SliceMultiplier(radius);
        }

        /// <summary>A small square marker (a status light) of <paramref name="sizeMm"/>, anchored at its parent's left middle.</summary>
        public static Image AddDot(Transform parent, string name, Color color, float sizeMm, float leftMm)
        {
            var dot = AddImage(parent, name, color);
            var rect = dot.rectTransform;
            rect.anchorMin = new Vector2(0f, 0.5f);
            rect.anchorMax = new Vector2(0f, 0.5f);
            rect.pivot = new Vector2(0f, 0.5f);
            rect.sizeDelta = new Vector2(sizeMm, sizeMm);
            rect.anchoredPosition = new Vector2(leftMm, 0f);
            dot.raycastTarget = false;
            return dot;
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

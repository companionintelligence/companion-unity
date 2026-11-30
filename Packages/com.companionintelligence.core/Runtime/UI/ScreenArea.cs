using System;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Core.UI
{
    /// <summary>
    /// Keeps a screen canvas (<see cref="WorldUi.CreateScreenCanvas"/>) measured in dp and its <see cref="SafeArea"/>
    /// fitted to the screen: 1 canvas unit is a 160th of an inch (Android's density-independent pixel; an iOS point is
    /// within 2% of it), so a button keeps its size from a phone to a tablet, and the safe area leaves out the notch, the
    /// rounded corners and the system bars. It follows the screen as it turns, and says so (<see cref="Changed"/>), so a
    /// bar docked to the lower edge stays there in portrait and in landscape.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class ScreenArea : MonoBehaviour
    {
        /// <summary>Density-independent pixels per inch.</summary>
        public const float DpPerInch = 160f;
        /// <summary>The short side a screen that reports no density is taken to have, in dp: a phone's.</summary>
        public const float FallbackShortSideDp = 400f;

        public Canvas Canvas { get; private set; }
        /// <summary>The part of the screen nothing of the system's covers; docked bars and cards go in it.</summary>
        public RectTransform SafeArea { get; private set; }
        /// <summary>Screen pixels per dp (the canvas's scale factor).</summary>
        public float PixelsPerDp { get; private set; } = 1f;
        /// <summary>The whole screen, in dp.</summary>
        public Vector2 SizeDp { get; private set; }
        /// <summary>The safe area, in dp from the screen's lower left corner.</summary>
        public Rect SafeDp { get; private set; }
        public bool Portrait => SizeDp.y >= SizeDp.x;
        /// <summary>Raised when the screen's size, its safe area or its density changed (the screen turned).</summary>
        public event Action Changed;

        private CanvasScaler _scaler;
        private ScreenTestSurface _test;
        private Vector2 _pixels;
        private Rect _safePixels;
        private float _pixelsPerDp;

        internal void Init(Canvas canvas, CanvasScaler scaler, ScreenTestSurface test)
        {
            Canvas = canvas;
            _scaler = scaler;
            _test = test;
            var go = new GameObject("Safe Area", typeof(RectTransform));
            go.transform.SetParent(transform, false);
            SafeArea = (RectTransform)go.transform;
            Apply(true);
        }

        private void Update() => Apply(false);

        /// <summary>Measures the screen again; with <paramref name="force"/>, applies and reports even if nothing changed.</summary>
        public void Apply(bool force)
        {
            if (Canvas == null || SafeArea == null) return;
            Vector2 pixels;
            Rect safe;
            float pixelsPerDp;
            Camera camera = Canvas.renderMode == RenderMode.ScreenSpaceCamera ? Canvas.worldCamera : null;
            if (_test != null && camera != null)
            {
                pixels = new Vector2(camera.pixelWidth, camera.pixelHeight);
                safe = _test.SafeArea.width > 0f && _test.SafeArea.height > 0f ? _test.SafeArea : new Rect(Vector2.zero, pixels);
                pixelsPerDp = _test.PixelsPerDp;
            }
            else
            {
                pixels = new Vector2(Screen.width, Screen.height);
                safe = Screen.safeArea;
                pixelsPerDp = PixelsPerDpFor(Screen.dpi, pixels);
            }
            if (pixels.x <= 0f || pixels.y <= 0f) return;
            if (!force && pixels == _pixels && safe == _safePixels && Mathf.Approximately(pixelsPerDp, _pixelsPerDp)) return;
            _pixels = pixels;
            _safePixels = safe;
            _pixelsPerDp = pixelsPerDp;

            PixelsPerDp = pixelsPerDp;
            if (_scaler != null) _scaler.scaleFactor = pixelsPerDp;
            Canvas.scaleFactor = pixelsPerDp;
            Rect clipped = Clip(safe, pixels);
            SizeDp = pixels / pixelsPerDp;
            SafeDp = new Rect(clipped.position / pixelsPerDp, clipped.size / pixelsPerDp);
            AnchorsFor(clipped, pixels, out Vector2 min, out Vector2 max);
            SafeArea.anchorMin = min;
            SafeArea.anchorMax = max;
            SafeArea.offsetMin = Vector2.zero;
            SafeArea.offsetMax = Vector2.zero;
            Changed?.Invoke();
        }

        /// <summary>
        /// Screen pixels per dp for a screen of <paramref name="dpi"/> (Unity's <see cref="Screen.dpi"/>): dpi / 160. A
        /// screen that reports no density is taken to be a phone's, its short side <see cref="FallbackShortSideDp"/> dp.
        /// </summary>
        public static float PixelsPerDpFor(float dpi, Vector2 pixels)
        {
            if (dpi > 0f && !float.IsNaN(dpi) && !float.IsInfinity(dpi)) return Mathf.Max(0.5f, dpi / DpPerInch);
            float shortSide = Mathf.Min(pixels.x, pixels.y);
            return Mathf.Max(1f, shortSide / FallbackShortSideDp);
        }

        /// <summary>The anchors that fit a rect to <paramref name="safe"/> (pixels from the lower left) on a screen of <paramref name="pixels"/>.</summary>
        public static void AnchorsFor(Rect safe, Vector2 pixels, out Vector2 min, out Vector2 max)
        {
            Rect r = Clip(safe, pixels);
            min = new Vector2(r.xMin / pixels.x, r.yMin / pixels.y);
            max = new Vector2(r.xMax / pixels.x, r.yMax / pixels.y);
        }

        private static Rect Clip(Rect safe, Vector2 pixels)
        {
            float xMin = Mathf.Clamp(safe.xMin, 0f, pixels.x), yMin = Mathf.Clamp(safe.yMin, 0f, pixels.y);
            float xMax = Mathf.Clamp(safe.xMax, xMin, pixels.x), yMax = Mathf.Clamp(safe.yMax, yMin, pixels.y);
            if (xMax - xMin < 1f || yMax - yMin < 1f) return new Rect(Vector2.zero, pixels);
            return Rect.MinMaxRect(xMin, yMin, xMax, yMax);
        }
    }

    /// <summary>
    /// Tests only: a phone's screen in the Editor, whose game view has one fixed size. Screen canvases made while it is set
    /// (<see cref="WorldUi.ScreenForTests"/>) are drawn by the given camera into <see cref="Texture"/> (a screen-space camera
    /// canvas instead of an overlay), at <see cref="PixelsPerDp"/>, inside <see cref="SafeArea"/>; the camera renders the
    /// scene at the phone's size and shape too, so portrait and landscape can both be laid out and tapped.
    /// </summary>
    internal sealed class ScreenTestSurface
    {
        /// <summary>A 6.4 inch phone's: 1080 by 2400 pixels at 420 dpi (411 by 914 dp).</summary>
        public const int PhoneShortSide = 1080, PhoneLongSide = 2400;
        public const float PhonePixelsPerDp = 2.625f;

        public RenderTexture Texture { get; }
        public float PixelsPerDp { get; }
        /// <summary>The safe area in pixels from the lower left; empty for the whole texture.</summary>
        public Rect SafeArea { get; }

        public ScreenTestSurface(int width, int height, float pixelsPerDp, Rect safeArea = default)
        {
            Texture = new RenderTexture(width, height, 24) { name = "Screen for tests " + width + "x" + height };
            Texture.Create();
            PixelsPerDp = pixelsPerDp;
            SafeArea = safeArea;
        }

        public static ScreenTestSurface Phone(bool portrait, Rect safeArea = default) =>
            portrait ? new ScreenTestSurface(PhoneShortSide, PhoneLongSide, PhonePixelsPerDp, safeArea)
                     : new ScreenTestSurface(PhoneLongSide, PhoneShortSide, PhonePixelsPerDp, safeArea);

        /// <summary>Gives the texture back; a camera still drawing into it draws to the screen again.</summary>
        public void Release()
        {
            if (Texture == null) return;
            foreach (Camera camera in UnityEngine.Object.FindObjectsByType<Camera>(FindObjectsInactive.Include))
            {
                if (camera.targetTexture == Texture) camera.targetTexture = null;
            }
            Texture.Release();
            if (Application.isPlaying) UnityEngine.Object.Destroy(Texture);
            else UnityEngine.Object.DestroyImmediate(Texture);
        }
    }
}

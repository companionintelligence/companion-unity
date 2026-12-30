using System.Collections;
using Companion.Core.Auth;
using Companion.Core.Devices;
using Companion.Core.Settings;
using Companion.Core.Tests.PlayMode;
using Companion.Core.XR;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Companion.Apps.Scan.Tests.PlayMode
{
    /// <summary>Loads the scan app's own scene as on a given device and finds its panel's buttons.</summary>
    public static class ScanTestScene
    {
        public const string ScenePath = "Assets/Apps/Scan/Scenes/Scan.unity";

        /// <summary>The address tests give the Scan server. None is committed.</summary>
        public const string TestServer = "https://scan.example.org:5173";

        /// <summary>The CI Portal tests sign in to (Companion.Url.Portal): the app's own default is the public Portal.</summary>
        public const string TestPortal = "https://portal.example.org";

        /// <summary>
        /// The CI Portal for this test, in memory (core's FakePortal, its codes polled every second): the device sign-in, the
        /// token's renewal, and the person's Scan servers (<see cref="ScanServers"/>). No request leaves the Editor.
        /// </summary>
        public static FakePortal Portal { get; private set; }

        /// <summary>The Portal's list of the person's Scan servers, which every Portal request goes through.</summary>
        public static PortalWithScanServers ScanServers { get; private set; }

        /// <summary>The settings (PlayerPrefs) for this test, in memory: the Editor's own are never read or written.</summary>
        public static MemorySettingsStore Settings { get; private set; }

        /// <summary>
        /// Loads Scan.unity with the rig built for <paramref name="device"/>, through the rig's own Awake. The settings and the
        /// CI Portal are in memory (<see cref="Settings"/>, <see cref="Portal"/>, at <see cref="TestPortal"/>);
        /// <paramref name="scanServer"/>, when given, is the Scan server's address as typed in Settings,
        /// <paramref name="prepare"/> can put more in the settings before the app starts (a kept sign-in), and
        /// <paramref name="portal"/> can set up the Portal before the app's first request (the device picked, the Scan servers
        /// it lists, replies queued or held: a kept sign-in looks its Scan server up as the app starts).
        /// </summary>
        public static IEnumerator Load(CompanionDevice device, string scanServer = null, System.Action<MemorySettingsStore> prepare = null,
                                       System.Action<PortalWithScanServers> portal = null)
        {
            // No /health requests from a test run, and none from the Place page (its tests answer for the server).
            ScanApp.HealthChecksOffForTests = true;
            ScanApp.PlaceRequestsOffForTests = true;
            Settings = new MemorySettingsStore();
            ConfigOverrides.Store = Settings;
            Settings.SetString(ServiceEndpoints.PrefsKey(CompanionService.Portal), TestPortal);
            if (scanServer != null) Settings.SetString(ServiceEndpoints.PrefsKey(CompanionService.ScanServer), scanServer);
            prepare?.Invoke(Settings);
            Portal = new FakePortal { Interval = 1, Clock = () => System.DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
            ScanServers = new PortalWithScanServers(Portal);
            portal?.Invoke(ScanServers);
            CompanionAccount.TransportForTests = ScanServers;
            ScanApp.PortalTransportForTests = ScanServers;
            CompanionRig.TraitsOverrideForTests = DeviceCatalog.Traits(device);
            try
            {
#if UNITY_EDITOR
                yield return UnityEditor.SceneManagement.EditorSceneManager.LoadSceneAsyncInPlayMode(
                    ScenePath, new LoadSceneParameters(LoadSceneMode.Single));
#else
                Assert.Ignore("Loads the scene by its asset path, which only the Editor can do.");
                // Keeps this an iterator in a player's test build, where the line above is its only statement.
                yield break;
#endif
            }
            finally
            {
                CompanionRig.TraitsOverrideForTests = null;
            }
            Assert.IsNotNull(CompanionRig.Instance, "the scene has a rig");
            Assert.AreEqual(device, CompanionRig.Instance.Traits.Device);
        }

        /// <summary>Removes the scene's objects and every EventSystem, so the next test starts clean.</summary>
        public static void Unload()
        {
            CompanionRig.TraitsOverrideForTests = null;
            foreach (GameObject go in SceneManager.GetActiveScene().GetRootGameObjects()) Object.DestroyImmediate(go);
            QuestInputDriver.DestroyEventSystems();
            CompanionAccount.TransportForTests = null;
            ScanApp.PortalTransportForTests = null;
            ConfigOverrides.ResetToDefaults();
            Portal = null;
            ScanServers = null;
            Settings = null;
        }

        public static IEnumerator WaitForButton(string name, float seconds = 10f)
        {
            float until = Time.realtimeSinceStartup + seconds;
            while (FindButton(name) == null && Time.realtimeSinceStartup < until) yield return null;
            Assert.IsNotNull(FindButton(name), "the scan panel never showed its " + name + " button");
            // One more frame: the panel places itself in front of the viewer in LateUpdate.
            yield return null;
        }

        public static Button FindButton(string name)
        {
            var go = GameObject.Find(name);
            return go != null ? go.GetComponent<Button>() : null;
        }

        /// Shows a page of the app by name, as its buttons would: a tag's pages for the tag <paramref name="tag"/> (the field
        /// page with its default field, the new-field page for an unnamed field).
        public static void ShowPage(ScanApp app, string page, string tag)
        {
            if (page == "Tag") app.ShowTagForTests(tag);
            else if (page.StartsWith("Tag")) app.ShowTagPageForTests(tag, page);
            else app.ShowForTests(page);
        }

        // On a wrist, the summary and the full diagnostics are separate views.
        // Check the text the user actually sees, including the return path.
        public static void AssertSettingsShown(ScanApp app)
        {
            Assert.AreEqual("Settings", app.Page);
            Transform rows = app.Panel.Content.Find("Settings rows");
            if (rows == null)
            {
                Assert.IsTrue(app.Panel.Body.gameObject.activeInHierarchy);
                AssertAllShown(app.Panel.Body);
                return;
            }
            Assert.IsTrue(rows.gameObject.activeInHierarchy);
            Assert.IsFalse(app.Panel.Body.gameObject.activeInHierarchy);
            foreach (var cell in rows.GetComponentsInChildren<Text>())
            {
                Assert.IsNotEmpty(cell.text, cell.transform.parent.name);
                AssertAllShown(cell);
            }
            FindButton("SettingsInfo").onClick.Invoke();
            Assert.AreEqual("Connection", app.Page);
            Assert.IsTrue(app.Panel.Body.gameObject.activeInHierarchy);
            AssertAllShown(app.Panel.Body);
            FindButton("Back").onClick.Invoke();
            Assert.AreEqual("Settings", app.Page);
            Assert.IsTrue(rows.gameObject.activeInHierarchy);
        }

        /// Fails when a text is cut off: some of its characters have no place in its box.
        public static void AssertAllShown(Text text)
        {
            Canvas.ForceUpdateCanvases();
            Assert.GreaterOrEqual(text.cachedTextGenerator.characterCountVisible, text.text.TrimEnd().Length,
                "cut off in " + text.rectTransform.rect.size + " at size " + text.fontSize + ": \"" + text.text + "\"");
        }

        /// The scene's scan app, once its panel is built.
        public static ScanApp App()
        {
            var app = Object.FindAnyObjectByType<ScanApp>();
            Assert.IsNotNull(app, "the scene has a ScanApp");
            return app;
        }

        /// The camera a canvas is seen through for screen positions: none for an overlay (its world space is the screen's).
        private static Camera EventCamera(Canvas canvas)
        {
            Canvas root = canvas.rootCanvas;
            return root.renderMode == RenderMode.ScreenSpaceOverlay ? null : root.worldCamera;
        }

        /// The screen a canvas is drawn on, in pixels: a camera's (its target texture's), or the game view's.
        public static Rect ScreenOf(Canvas canvas)
        {
            Camera camera = EventCamera(canvas);
            return camera != null ? camera.pixelRect : new Rect(0f, 0f, Screen.width, Screen.height);
        }

        /// Where a UI element is on its screen, in pixels from the lower left.
        public static Rect ScreenRect(RectTransform rect)
        {
            Camera camera = EventCamera(rect.GetComponentInParent<Canvas>());
            var corners = new Vector3[4];
            rect.GetWorldCorners(corners);
            Vector2 min = new Vector2(float.MaxValue, float.MaxValue), max = new Vector2(float.MinValue, float.MinValue);
            foreach (Vector3 corner in corners)
            {
                Vector2 p = RectTransformUtility.WorldToScreenPoint(camera, corner);
                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
            }
            return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        }

        /// Where a finger taps a UI element on its screen: inside it, a little left of and below its centre. Not the exact
        /// centre, which is on the rect's diagonals: there RectTransformUtility.RectangleContainsScreenPoint, which the UI's
        /// raycaster asks, answered no for one chip of the iPhone's TagAdd page, though that point is the chip's own (0, 0),
        /// and yes a pixel to any side of it (Unity 6000.6.10f1).
        public static Vector2 ScreenPoint(RectTransform rect)
        {
            Rect r = ScreenRect(rect);
            return new Vector2(r.xMin + r.width * 0.45f, r.yMin + r.height * 0.4f);
        }

        /// How much of a screen the visible UI covers.
        public struct Coverage
        {
            /// The share of the whole screen under some visible part of the UI.
            public float Screen;
            /// The share of the screen's middle (<see cref="MiddleX"/> across, <see cref="MiddleY"/> up) that is covered.
            public float Middle;
            public string Parts;
        }

        public static readonly Vector2 MiddleX = new Vector2(0.2f, 0.8f);
        public static readonly Vector2 MiddleY = new Vector2(0.25f, 0.75f);

        /// <summary>
        /// Measures what the visible parts of the given canvases cover on <paramref name="screen"/>, on a grid of 8 pixel
        /// cells: every active, enabled graphic that draws something (an image with some opacity, a text with some text),
        /// its whole rect, so a label counts as wide as its box.
        /// </summary>
        public static Coverage Measure(Rect screen, params Canvas[] canvases)
        {
            const float cell = 8f;
            int columns = Mathf.CeilToInt(screen.width / cell), rows = Mathf.CeilToInt(screen.height / cell);
            var covered = new bool[columns, rows];
            var parts = new System.Text.StringBuilder();
            foreach (Canvas canvas in canvases)
            {
                foreach (Graphic graphic in canvas.GetComponentsInChildren<Graphic>(false))
                {
                    if (!graphic.enabled || !graphic.gameObject.activeInHierarchy) continue;
                    if (graphic is Text text && string.IsNullOrEmpty(text.text)) continue;
                    if (graphic.color.a <= 0.02f || graphic.canvasRenderer.GetInheritedAlpha() <= 0.02f) continue;
                    Rect r = ScreenRect(graphic.rectTransform);
                    int x0 = Mathf.Max(0, Mathf.FloorToInt((r.xMin - screen.xMin) / cell)), x1 = Mathf.Min(columns - 1, Mathf.CeilToInt((r.xMax - screen.xMin) / cell) - 1);
                    int y0 = Mathf.Max(0, Mathf.FloorToInt((r.yMin - screen.yMin) / cell)), y1 = Mathf.Min(rows - 1, Mathf.CeilToInt((r.yMax - screen.yMin) / cell) - 1);
                    if (x1 < x0 || y1 < y0) continue;
                    // The log names the outermost visible pieces (a bar, a chip, a card), not every label inside them.
                    Transform parent = graphic.transform.parent;
                    if (parent == null || parent.GetComponent<Graphic>() == null)
                        parts.Append(graphic.name).Append(' ').Append(Mathf.RoundToInt(r.width)).Append('x').Append(Mathf.RoundToInt(r.height)).Append("; ");
                    for (int x = x0; x <= x1; x++)
                    for (int y = y0; y <= y1; y++)
                        covered[x, y] = true;
                }
            }
            int all = 0, middle = 0, middleCells = 0;
            for (int x = 0; x < columns; x++)
            for (int y = 0; y < rows; y++)
            {
                float u = (x + 0.5f) / columns, v = (y + 0.5f) / rows;
                bool inMiddle = u >= MiddleX.x && u <= MiddleX.y && v >= MiddleY.x && v <= MiddleY.y;
                if (inMiddle) middleCells++;
                if (!covered[x, y]) continue;
                all++;
                if (inMiddle) middle++;
            }
            return new Coverage
            {
                Screen = (float)all / (columns * rows),
                Middle = middleCells > 0 ? (float)middle / middleCells : 0f,
                Parts = parts.ToString(),
            };
        }
    }
}

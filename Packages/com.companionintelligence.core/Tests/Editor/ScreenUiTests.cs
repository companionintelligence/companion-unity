using Companion.Core.Devices;
using Companion.Core.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace Companion.Core.Tests
{
    /// <summary>The phone's screen mode: a canvas measured in dp over the screen's safe area, and a card on it that shows only while a page is open.</summary>
    public class ScreenUiTests
    {
        private GameObject _root;
        private ScreenTestSurface _surface;

        [SetUp]
        public void SetUp() => _root = new GameObject("Screen UI under test");

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_root);
            WorldUi.ScreenForTests = null;
            _surface?.Release();
            _surface = null;
        }

        private Camera NewCamera()
        {
            var camera = new GameObject("Camera", typeof(Camera)).GetComponent<Camera>();
            camera.transform.SetParent(_root.transform, false);
            return camera;
        }

        [Test]
        public void ScreenCanvas_IsAnOverlay_TouchAndMouseReach_AndRaysDoNot()
        {
            Canvas canvas = WorldUi.CreateScreenCanvas("Companion Scan", NewCamera());
            canvas.transform.SetParent(_root.transform, false);
            Assert.AreEqual(RenderMode.ScreenSpaceOverlay, canvas.renderMode, "over the camera image and the scene, at the screen's resolution");
            Assert.IsNotNull(canvas.GetComponent<GraphicRaycaster>(), "taps and the mouse");
            Assert.IsNull(canvas.GetComponent<TrackedDeviceGraphicRaycaster>(), "a flat screen has no rays");
            Assert.AreEqual(WorldUi.ScreenSortingOrder, canvas.sortingOrder, "above every world canvas");
            var area = canvas.GetComponent<ScreenArea>();
            Assert.IsNotNull(area);
            Assert.AreSame(area.SafeArea.parent, canvas.transform);
        }

        [TestCase(420f, 1080f, 2400f, 2.625f)]
        [TestCase(160f, 720f, 1280f, 1f)]
        [TestCase(96f, 1920f, 1080f, 0.6f)]
        [TestCase(0f, 1080f, 2400f, 2.7f)]
        [TestCase(0f, 640f, 480f, 1.2f)]
        public void PixelsPerDp_FollowTheScreensDensity_OrAPhonesWithoutOne(float dpi, float width, float height, float expected)
        {
            Assert.AreEqual(expected, ScreenArea.PixelsPerDpFor(dpi, new Vector2(width, height)), 1e-4f);
        }

        [Test]
        public void TheSafeArea_LeavesOutTheNotchAndTheSystemBars()
        {
            // A portrait phone: 32 dp at the top for the camera cutout, 24 dp at the bottom for the gesture bar.
            ScreenArea.AnchorsFor(new Rect(0f, 63f, 1080f, 2400f - 63f - 84f), new Vector2(1080f, 2400f), out Vector2 min, out Vector2 max);
            Assert.AreEqual(0f, min.x, 1e-5f);
            Assert.AreEqual(63f / 2400f, min.y, 1e-5f);
            Assert.AreEqual(1f, max.x, 1e-5f);
            Assert.AreEqual((2400f - 84f) / 2400f, max.y, 1e-5f);
            // A safe area off the screen or empty falls back to the whole screen.
            ScreenArea.AnchorsFor(new Rect(0f, 0f, 0f, 0f), new Vector2(1080f, 2400f), out min, out max);
            Assert.AreEqual(Vector2.zero, min);
            Assert.AreEqual(Vector2.one, max);
        }

        [Test]
        public void AScreenPanel_FillsTheSafeArea_InDp_AndHidesItsCardAlone()
        {
            _surface = new ScreenTestSurface(1080, 2400, 2.625f, new Rect(0f, 63f, 1080f, 2400f - 63f - 84f));
            WorldUi.ScreenForTests = _surface;
            Camera camera = NewCamera();
            WorldPanel panel = WorldPanel.CreateOnScreen("Companion Scan", DisplayKind.Screen, camera, PanelStyle.Screen);
            panel.transform.SetParent(_root.transform, false);

            Assert.IsTrue(panel.OnScreen);
            Assert.IsFalse(panel.autoPlace, "nothing places it in the world");
            Assert.AreEqual(RenderMode.ScreenSpaceCamera, panel.Canvas.renderMode, "tests draw the phone's screen into a texture");
            Assert.AreSame(_surface.Texture, camera.targetTexture);
            ScreenArea area = panel.ScreenArea;
            Assert.AreEqual(2.625f, area.PixelsPerDp, 1e-5f);
            Assert.AreEqual(2.625f, panel.Canvas.scaleFactor, 1e-5f, "1 canvas unit is 1 dp");
            Assert.IsTrue(area.Portrait);
            Assert.AreEqual(1080f / 2.625f, area.SizeDp.x, 1e-3f);
            Assert.AreEqual(24f, area.SafeDp.yMin, 1e-3f, "the gesture bar stays clear");
            Assert.AreEqual(2400f / 2.625f - 32f, area.SafeDp.yMax, 1e-3f, "and the cutout");

            Assert.AreSame(panel.SafeArea, panel.Card.parent, "the card lies in the safe area");
            float margin = PanelStyle.Screen.ScreenMargin;
            Assert.AreEqual(area.SafeDp.width - 2f * margin, panel.Card.sizeDelta.x, 1e-3f, "a phone's card is as wide as the screen allows");
            Assert.AreEqual(-2f * margin, panel.Card.sizeDelta.y, 1e-3f, "and as tall");
            Assert.AreSame(panel.Card, panel.Fill.transform.parent);

            var docked = new GameObject("Bar", typeof(RectTransform), typeof(Image));
            docked.transform.SetParent(panel.SafeArea, false);
            panel.SetCardVisible(false);
            Assert.IsFalse(panel.CardVisible);
            Assert.IsFalse(panel.Title.gameObject.activeInHierarchy);
            Assert.IsTrue(docked.activeInHierarchy, "what the app docks to the screen stays");
            Assert.IsTrue(panel.Canvas.enabled);
            panel.SetCardVisible(true);
            Assert.IsTrue(panel.Title.gameObject.activeInHierarchy);

            Vector3 before = panel.transform.position;
            panel.PlaceInFront();
            Assert.AreEqual(before, panel.transform.position, "a screen panel never moves into the world");
        }

        [Test]
        public void AScreenPanel_OnATablet_KeepsItsLinesReadable()
        {
            // A landscape tablet: 1280 by 800 dp. The card stops at the style's width, centred.
            _surface = new ScreenTestSurface(2560, 1600, 2f);
            WorldUi.ScreenForTests = _surface;
            WorldPanel panel = WorldPanel.CreateOnScreen("Companion Scan", DisplayKind.Screen, NewCamera(), PanelStyle.Screen);
            panel.transform.SetParent(_root.transform, false);
            Assert.IsFalse(panel.ScreenArea.Portrait);
            Assert.AreEqual(PanelStyle.Screen.MaxWidth, panel.Card.sizeDelta.x, 1e-3f);
            Assert.AreEqual(new Vector2(0.5f, 0f), panel.Card.anchorMin);
            Assert.AreEqual(new Vector2(0.5f, 1f), panel.Card.anchorMax);
        }

        [Test]
        public void AStackedIconButton_PutsItsIconAboveItsLabel()
        {
            WorldPanel panel = WorldPanel.Create("Companion Scan", new Vector2(300f, 260f), DisplayKind.Screen, NewCamera(), PanelStyle.Handheld);
            panel.transform.SetParent(_root.transform, false);
            Button button = WorldUi.AddButton(panel.Content, "Start", "Start scan", panel.Theme, 12, UiIcon.Record, ButtonTone.Primary, 24f, 12f);
            WorldUi.Stretch((RectTransform)button.transform, Vector2.zero, Vector2.zero, Vector2.zero, new Vector2(90f, 52f));
            var icon = button.GetComponent<IconButton>();
            icon.SetStacked(true);
            Assert.IsTrue(icon.Stacked);
            RectTransform iconRect = icon.Icon.rectTransform, labelRect = icon.Label.rectTransform;
            Assert.Greater(iconRect.anchoredPosition.y, labelRect.anchoredPosition.y + labelRect.rect.height - 1e-3f, "the icon is above the label");
            Assert.AreEqual(45f, iconRect.anchoredPosition.x, 1e-3f, "both centred across the button");
            Assert.AreEqual(45f, labelRect.anchoredPosition.x, 1e-3f);
            Assert.AreEqual(TextAnchor.MiddleCenter, icon.Label.alignment);
            float top = iconRect.anchoredPosition.y + iconRect.rect.height, bottom = labelRect.anchoredPosition.y;
            Assert.AreEqual(52f - top, bottom, 1e-3f, "centred up and down as a group");
            Assert.LessOrEqual(top, 52f);
            icon.SetStacked(false);
            Assert.AreEqual(TextAnchor.MiddleLeft, icon.Label.alignment, "side by side again");
        }
    }
}

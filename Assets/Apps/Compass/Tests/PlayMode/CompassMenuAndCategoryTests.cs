using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Companion.Core.Auth;
using Companion.Core.Settings;
using Companion.Core.Tests.PlayMode;
using Companion.Core.UI;
using Companion.Core.XR;
using Companion.Geo;
using Companion.Geo.Places;
using Companion.Geo.Unity;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace Companion.Apps.Compass.Tests.PlayMode
{
    /// <summary>
    /// Compass's panel put away and brought back on a Quest rig facing north: by its minimise button and the Menu chip left
    /// in its place, by the left controller's menu button and the left hand's palm-up pinch, and by pressing a place's card,
    /// which shows the place. And places in their categories' colours and icons: on their cards in the world, which also
    /// look smaller and hazier the farther the place is, on the place's page, and in the Categories filter, the legend.
    /// </summary>
    public class CompassMenuAndCategoryTests : InputTestFixture
    {
        private static readonly GeoPoint Palace = new GeoPoint(37.8029, -122.4484);

        private MemorySettingsStore _settings;
        private GameObject _root;
        private CompassSettings _compass;
        private CompassApp _app;

        public override void Setup()
        {
            base.Setup();
            _settings = new MemorySettingsStore();
            ConfigOverrides.Store = _settings;
            ConfigOverrides.EnvironmentReader = _ => null;
            CompassApp.PortalTransportForTests = new FakePortal();
            GeoWeb.TransportForTests = new FakeMemoryServer();
        }

        public override void TearDown()
        {
            if (_root != null) UnityEngine.Object.DestroyImmediate(_root);
            if (_compass != null)
            {
                UnityEngine.Object.DestroyImmediate(_compass.endpoints);
                UnityEngine.Object.DestroyImmediate(_compass);
            }
            foreach (Canvas canvas in UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsInactive.Include))
            {
                if (canvas != null && canvas.isRootCanvas) UnityEngine.Object.DestroyImmediate(canvas.gameObject);
            }
            QuestInputDriver.DestroyEventSystems();
            GeoWeb.TransportForTests = null;
            CompassApp.PortalTransportForTests = null;
            ConfigOverrides.ResetToDefaults();
            base.TearDown();
        }

        // ---- The menu ----------------------------------------------------------------------------------------------

        [UnityTest]
        public IEnumerator TheMinimiseButton_PutsThePanelAway_LeavingAMenuChipThatBringsItBack()
        {
            yield return StartCompass();
            CompassUi ui = _app.Ui;
            Assert.IsFalse(ui.Minimised);
            Assert.IsFalse(ui.Chip.gameObject.activeSelf, "no chip while the panel shows");
            AssertInTheTitleBand(ui);
            var changes = new List<bool>();
            ui.MinimisedChanged += changes.Add;

            yield return Press(ui.MinimiseButton);
            Assert.IsTrue(ui.Minimised);
            Assert.IsFalse(ui.Panel.ContentVisible, "the panel's contents hidden");
            Assert.IsFalse(ui.Panel.Fill.gameObject.activeInHierarchy, "nothing on it can be pressed");
            Assert.IsTrue(ui.Chip.Button.gameObject.activeInHierarchy, "the chip shows");
            yield return Frames(2);
            AssertOnThePanelsLowerEdge(ui);

            // The hidden panel goes on following the head, and the chip with it.
            Transform panel = ui.Panel.transform;
            panel.SetPositionAndRotation(panel.position + new Vector3(0.4f, -0.1f, 0.2f), panel.rotation * Quaternion.Euler(0f, 25f, 0f));
            yield return Frames(1);
            AssertOnThePanelsLowerEdge(ui);

            // A page that finishes loading meanwhile waits behind the chip.
            ui.Show(new CompassUi.Screen { Title = "Loaded meanwhile" });
            yield return Frames(2);
            Assert.IsTrue(ui.Minimised, "a new page does not bring the panel back by itself");
            Assert.IsFalse(ui.Panel.ContentVisible);

            yield return Press(ui.Chip.Button);
            Assert.IsFalse(ui.Minimised);
            Assert.IsTrue(ui.Panel.ContentVisible);
            Assert.IsFalse(ui.Chip.gameObject.activeSelf, "the chip goes");
            Assert.AreEqual("Loaded meanwhile", ui.Panel.Title.text, "showing the page that came meanwhile");
            Assert.IsFalse(ui.Panel.transform.Find("Fill/Content/Picture Frame").gameObject.activeSelf, "hidden parts stay hidden");
            CollectionAssert.AreEqual(new[] { true, false }, changes);
        }

        [UnityTest]
        public IEnumerator TheLeftMenuButton_AndThePalmUpPinch_PutThePanelAwayAndBringItBack()
        {
            yield return StartCompass();
            Assert.IsNotNull(_app.GetComponent<MenuToggle>(), "a headset's menu button and gesture toggle the panel");
            var driver = new QuestInputDriver(this);
            driver.RegisterOpenXrLayouts();
            QuestInputDriver.Hand left = driver.AddTouchController(right: false);
            yield return driver.HoldGripAt(left, Head().position + new Vector3(-0.15f, -0.45f, 0.4f));
            yield return driver.PressMenu(left);
            Assert.IsTrue(_app.Ui.Minimised, "the left menu button puts it away");
            yield return driver.PressMenu(left);
            Assert.IsFalse(_app.Ui.Minimised, "and brings it back");

            InputDevice aim = driver.AddMetaAimHand(right: false);
            yield return driver.MenuGesture(aim);
            Assert.IsTrue(_app.Ui.Minimised, "the left hand's palm-up pinch puts it away");
            yield return driver.MenuGesture(aim);
            Assert.IsFalse(_app.Ui.Minimised, "and brings it back");
        }

        [UnityTest]
        public IEnumerator ARay_PressesTheMinimiseButton_AndThenTheChip()
        {
            yield return StartCompass();
            CompanionRig rig = CompanionRig.Instance;
            var driver = new QuestInputDriver(this);
            driver.RegisterOpenXrLayouts();
            QuestInputDriver.Hand hand = driver.AddTouchPlusController(right: true);
            yield return driver.AimAt(hand, _app.Ui.MinimiseButton.transform.position);
            yield return driver.Click(hand);
            yield return Frames(2);
            Assert.IsTrue(_app.Ui.Minimised, "the minimise button: " + QuestInputDriver.Describe(rig, hand));

            // The chip is a canvas of its own, low in the view; the hidden panel's canvas no longer takes a ray.
            yield return driver.AimAt(hand, _app.Ui.Chip.Button.transform.position);
            yield return driver.Click(hand);
            yield return Frames(2);
            Assert.IsFalse(_app.Ui.Minimised, "the chip: " + QuestInputDriver.Describe(rig, hand));
        }

        [UnityTest]
        public IEnumerator PressingAPlacesCard_BringsTheMinimisedPanelBack_ShowingThePlace()
        {
            yield return StartCompass();
            _app.Feed.Put("Test", new List<Place> { At("tower", "North Tower", PlaceSource.Wikipedia, PlaceCategories.Wikipedia, 0, 500) });
            yield return Frames(3);
            yield return Press(_app.Ui.MinimiseButton);
            Assert.IsTrue(_app.Ui.Minimised);

            Button card = Label("tower").Card.GetComponentInChildren<Button>();
            Assert.IsNotNull(card, "a card can be pressed");
            card.onClick.Invoke();
            yield return Frames(2);
            Assert.IsFalse(_app.Ui.Minimised, "the panel comes back for the place");
            StringAssert.Contains("North Tower", _app.Ui.Panel.Title.text);
            Assert.IsTrue(Label("tower").Selected);
        }

        // ---- Categories --------------------------------------------------------------------------------------------

        [UnityTest]
        public IEnumerator ACard_WearsItsCategory_AndFartherCardsLookSmallerAndHazier()
        {
            yield return StartCompass();
            _app.Feed.Put("Test", new List<Place>
            {
                At("near", "Fountain", PlaceSource.OpenStreetMap, PlaceCategories.Parks, 0, 20),
                At("mid", "East Pier", PlaceSource.Wikipedia, PlaceCategories.Wikipedia, 500, 0),
                At("far", "Far Hill", PlaceSource.OpenStreetMap, PlaceCategories.Mountains, -4800, 0),
                At("bench", "The bench", PlaceSource.Memory, PlaceCategories.Memories, -14, 26, "A place you know"),
            });
            _app.Filters.SetRadius(10);
            yield return Frames(3);

            foreach (var (id, category) in new[] { ("near", PlaceCategories.Parks), ("mid", PlaceCategories.Wikipedia), ("far", PlaceCategories.Mountains) })
            {
                PlaceLabel label = Label(id);
                Color colour = PlaceStyle.Colour(category);
                // A border: nothing coloured under the fill, which would show through it and tint the whole card.
                Transform frame = label.Card.Find("Frame");
                Assert.IsNull(frame.GetComponent<Image>(), id + ": a border, not a rectangle under the fill");
                Image[] edges = frame.GetComponentsInChildren<Image>();
                Assert.AreEqual(4, edges.Length, id + "'s four edges");
                foreach (Image edge in edges) AssertColour(colour, edge.color, id + "'s frame");
                Image tile = label.Card.GetComponentsInChildren<Image>(true).Single(i => i.name == "Category");
                AssertColour(colour, tile.color, id + "'s tile");
                Assert.AreEqual(UiIcons.Get(PlaceStyle.Icon(category)), tile.transform.Find("Icon").GetComponent<Image>().sprite, id + "'s icon");
                AssertColour(colour, label.Stem.startColor, id + "'s stem");
            }

            // Every card is drawn at the angle that keeps it readable, times DepthScale: the farther, the smaller.
            Vector3 eye = Head().position;
            float Angle(PlaceLabel l)
            {
                var corners = new Vector3[4];
                ((RectTransform)l.Card).GetWorldCorners(corners);
                return Vector3.Distance(corners[0], corners[1]) / Vector3.Distance(l.Card.position, eye);
            }
            PlaceLabel near = Label("near"), mid = Label("mid"), far = Label("far");
            Assert.Greater(Angle(near), Angle(mid));
            Assert.Greater(Angle(mid), Angle(far));
            Assert.AreEqual(PlaceLabel.DepthScale(far.DistanceM) / PlaceLabel.DepthScale(near.DistanceM), Angle(far) / Angle(near), 0.02);

            // And fainter past 200 m, the farther the fainter.
            float Alpha(PlaceLabel l) => l.Card.GetComponent<CanvasGroup>().alpha;
            Assert.AreEqual(1f, Alpha(near), 1e-3, "20 m: clear");
            Assert.AreEqual(PlaceLabel.HazeAlpha(mid.DistanceM), Alpha(mid), 0.01);
            Assert.AreEqual(PlaceLabel.HazeAlpha(far.DistanceM), Alpha(far), 0.01);
            Assert.Less(Alpha(far), Alpha(mid));

            // A description too long for the line at 16 gets smaller rather than losing its end.
            yield return new WaitForSecondsRealtime(0.6f);
            Text detail = Label("bench").Card.GetComponentsInChildren<Text>().First(t => t.name == "Detail");
            StringAssert.EndsWith("A place you know", detail.text);
            Assert.GreaterOrEqual(detail.cachedTextGenerator.characterCountVisible, detail.text.Length - 1, "all of it shows");
            Assert.AreEqual("30m", Label("bench").Card.GetComponentsInChildren<Text>().First(t => t.name == "Distance").text, "the distance first");

            // A selected card is never hazy.
            yield return SelectBySearch("far hill");
            Assert.IsTrue(far.Selected);
            Assert.AreEqual(1f, Alpha(far), 1e-3, "selected: clear");
        }

        [UnityTest]
        public IEnumerator APlacesPage_ShowsItsCategorysIcon_InItsColour()
        {
            yield return StartCompass();
            _app.Feed.Put("Test", new List<Place> { At("peak", "Far Hill", PlaceSource.OpenStreetMap, PlaceCategories.Mountains, 0, 4000) });
            yield return Frames(2);
            yield return SelectBySearch("far hill");
            Image icon = _app.Ui.Panel.TitleIcon;
            Assert.IsTrue(icon.enabled, "an icon before the name");
            Assert.AreEqual(UiIcons.Get(UiIcon.Mountain), icon.sprite);
            AssertColour(PlaceStyle.Colour(PlaceCategories.Mountains), icon.color, "in the category's colour");
            StringAssert.Contains("OpenStreetMap · Peaks", _app.Ui.Panel.Body.text, "and its category in words");

            yield return Press("Back");
            Assert.IsFalse(icon.enabled, "the results page has no icon");
            AssertColour(_app.Ui.Panel.Theme.Accent, icon.color, "and the next page's own icon is in the accent again");
        }

        [UnityTest]
        public IEnumerator TheCategoriesFilter_IsAlsoTheLegend()
        {
            yield return StartCompass();
            yield return Press("Filters");
            yield return Press("Categories");
            List<Button> rows = ListButtons();
            Assert.AreEqual(PlaceCategories.All.Count, rows.Count);
            var corners = new Vector3[4];
            foreach (string category in PlaceCategories.All)
            {
                Button row = rows.Single(b => b.name == CompassFilters.CategoryName(category));
                Image tile = row.transform.Find("Category").GetComponent<Image>();
                AssertColour(PlaceStyle.Colour(category), tile.color, category);
                Assert.AreEqual(UiIcons.Get(PlaceStyle.Icon(category)), tile.transform.Find("Icon").GetComponent<Image>().sprite, category);
                // At the row's right end, inside it.
                Rect inRow = WorldRectIn(row.transform as RectTransform, tile.rectTransform, corners);
                Rect rowRect = ((RectTransform)row.transform).rect;
                Assert.IsTrue(rowRect.Contains(inRow.min) && rowRect.Contains(inRow.max), category + "'s tile inside its row");
                Assert.Greater(inRow.center.x, rowRect.center.x + rowRect.width * 0.3f, category + "'s tile at the right end");
            }

            // Turning a category off keeps its tile: the legend stays whole.
            yield return Press(CompassFilters.CategoryName(PlaceCategories.Parks));
            Assert.IsNotNull(ListButtons().Single(b => b.name == CompassFilters.CategoryName(PlaceCategories.Parks)).transform.Find("Category"));
        }

        // ---- Helpers -----------------------------------------------------------------------------------------------

        /// <summary>The minimise button sits inside the title band's right end, clear of the title.</summary>
        private static void AssertInTheTitleBand(CompassUi ui)
        {
            RectTransform fill = ui.Panel.Fill.rectTransform;
            var corners = new Vector3[4];
            Rect button = WorldRectIn(fill, (RectTransform)ui.MinimiseButton.transform, corners);
            Rect title = WorldRectIn(fill, ui.Panel.Title.rectTransform, corners);
            Assert.IsTrue(fill.rect.Contains(button.min) && fill.rect.Contains(button.max), "on the panel");
            Assert.LessOrEqual(title.xMax, button.xMin, "the title stops short of it");
            Assert.AreEqual(title.center.y, button.center.y, 1f, "level with the title");
        }

        /// <summary>The chip stands at the middle of the panel's lower edge, facing the same way.</summary>
        private static void AssertOnThePanelsLowerEdge(CompassUi ui)
        {
            var corners = new Vector3[4];
            ((RectTransform)ui.Panel.Canvas.transform).GetWorldCorners(corners);
            Vector3 panelBottom = (corners[0] + corners[3]) * 0.5f;
            ((RectTransform)ui.Chip.transform).GetWorldCorners(corners);
            Vector3 chipBottom = (corners[0] + corners[3]) * 0.5f;
            Assert.Less(Vector3.Distance(panelBottom, chipBottom), 0.002f, "the chip's lower edge on the panel's");
            Assert.Less(Quaternion.Angle(ui.Panel.Canvas.transform.rotation, ui.Chip.transform.rotation), 0.1f, "facing the same way");
        }

        /// <summary><paramref name="rect"/>'s corners in <paramref name="space"/>'s own coordinates.</summary>
        private static Rect WorldRectIn(RectTransform space, RectTransform rect, Vector3[] corners)
        {
            rect.GetWorldCorners(corners);
            Vector3 min = space.InverseTransformPoint(corners[0]), max = space.InverseTransformPoint(corners[2]);
            return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        }

        private static void AssertColour(Color expected, Color actual, string what)
        {
            Assert.AreEqual(expected.r, actual.r, 0.01f, what + " (red)");
            Assert.AreEqual(expected.g, actual.g, 0.01f, what + " (green)");
            Assert.AreEqual(expected.b, actual.b, 0.01f, what + " (blue)");
        }

        private IEnumerator SelectBySearch(string query)
        {
            // The search's results show from any page, as the keyboard hands its words back.
            _app.TypedSearchForTests(query);
            yield return Frames(2);
            yield return Press(ListButtons()[0]);
            yield return Frames(3);
        }

        private static Place At(string id, string name, PlaceSource source, string category, double east, double north,
            string description = null)
        {
            GeoPoint p = new EnuFrame(Palace.LatitudeDeg, Palace.LongitudeDeg).ToGeodetic(east, north, 0);
            return new Place(id, name, source, category, p.LatitudeDeg, p.LongitudeDeg) { Description = description };
        }

        private IEnumerator StartCompass()
        {
            _settings.SetString(LaunchOptions.PositionPrefsKey,
                Palace.LatitudeDeg.ToString("R", CultureInfo.InvariantCulture) + "," + Palace.LongitudeDeg.ToString("R", CultureInfo.InvariantCulture) + ",20");
            QuestInputDriver.BuildQuestRig(out _root);
            _compass = ScriptableObject.CreateInstance<CompassSettings>();
            _compass.wikipedia = false;
            _compass.openStreetMap = false;
            _compass.memories = false;
            _compass.endpoints = ServiceEndpoints.CreateEmpty();
            _app = _root.AddComponent<CompassApp>();
            _app.settings = _compass;
            yield return Until(() => Find("Settings") != null && _app.Session != null && _app.Session.Estimate.HasPosition, 5f, "Compass's home screen");
            yield return Press("Aim at a place");
            yield return Press("I face north");
            Assert.IsTrue(_app.Session.Estimate.IsPlaced);
        }

        private static Transform Head() => CompanionRig.Instance.Head;

        private PlaceLabel Label(string id)
        {
            PlaceLabel label = UnityEngine.Object.FindObjectsByType<PlaceLabel>(FindObjectsSortMode.None).FirstOrDefault(l => l.Place.Id == id);
            Assert.IsNotNull(label, "no label for " + id);
            return label;
        }

        private static IEnumerator Frames(int n)
        {
            for (int i = 0; i < n; i++) yield return null;
        }

        private static IEnumerator Until(Func<bool> condition, float seconds, string what)
        {
            float deadline = Time.realtimeSinceStartup + seconds;
            while (!condition())
            {
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("timed out waiting for " + what);
                yield return null;
            }
            yield return null;
        }

        private static Button Find(string name)
        {
            GameObject go = GameObject.Find(name);
            return go != null ? go.GetComponent<Button>() : null;
        }

        private IEnumerator Press(string name)
        {
            Button button = Find(name);
            Assert.IsNotNull(button, name + " is not on the panel (" + _app.Ui.Panel.Title.text + ")");
            yield return Press(button);
        }

        private static IEnumerator Press(Button button)
        {
            Assert.IsTrue(button.IsInteractable(), button.name + " is not interactable");
            button.onClick.Invoke();
            yield return null;
            yield return null;
        }

        private List<Button> ListButtons() =>
            _app.Ui.List.Cast<Transform>().Select(t => t.GetComponent<Button>()).Where(b => b != null && b.gameObject.activeInHierarchy).ToList();
    }
}

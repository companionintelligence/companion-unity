using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Companion.Core.Auth;
using Companion.Core.Devices;
using Companion.Core.Settings;
using Companion.Core.Tests.PlayMode;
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
    public class DepthLifecycleTests
    {
        [UnityTest]
        public IEnumerator NearPinsCanLeaveAndReturnWithoutAnOcclusionProvider()
        {
            var rig = new GameObject("Camera without environment depth");
            try
            {
                var depth = EnvironmentDepthSource.Create(rig.AddComponent<Camera>(), rig.transform);
                for (int i = 0; i < 2; i++)
                {
                    depth.Active = true;
                    yield return new WaitForSecondsRealtime(EnvironmentDepthSource.ReadEvery + .05f);
                    depth.Active = false;
                    Assert.IsNull(depth.Latest);
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(rig); }
        }
    }

    /// <summary>
    /// Compass's pins on a Quest rig facing north: a near place is a 3D pin (a ring on the ground, a stem, the card at the
    /// place), a mid one a card pulled in with a stem, a far one a compact label on the horizon; a near pin behind a real
    /// surface fades (environment depth stands in as a fixed snapshot); crowded bearings keep the selected place, then
    /// memories, then Wikipedia, then OpenStreetMap, with leader lines; and an arrow on the panel's edge points to a selected
    /// place out of view.
    /// </summary>
    public class CompassPinsTests : InputTestFixture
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

        // ---- The flows ---------------------------------------------------------------------------------------------

        [UnityTest]
        public IEnumerator NearMidAndFar_AreAPin_ACardWithAStem_AndACompactLabelOnTheHorizon()
        {
            yield return StartCompass();
            _app.Feed.Put("Test", new List<Place>
            {
                At("near", "Fountain", PlaceSource.OpenStreetMap, PlaceCategories.Parks, 0, 20),
                At("mid", "East Pier", PlaceSource.Wikipedia, PlaceCategories.Wikipedia, 500, 0),
                At("far", "Far Hill", PlaceSource.OpenStreetMap, PlaceCategories.Mountains, -4800, 0),
            });
            _app.Filters.SetRadius(10);
            yield return Frames(3);
            Vector3 eye = Head().position;

            PlaceLabel near = Label("near");
            Assert.AreEqual(PinBand.Near, near.Band);
            Assert.IsTrue(near.Ring.enabled && near.Stem.enabled, "a ring and a stem");
            Assert.AreEqual(20, Flat(near.Card.position - eye).magnitude, 0.5, "the card stands at the place itself");
            float ground = GroundInWorld();
            Assert.AreEqual(ground, near.Ring.GetPosition(0).y, 0.05, "the ring lies on the ground");
            Assert.AreEqual(ground, near.Stem.GetPosition(0).y, 0.05, "the stem rises from it");
            Assert.Greater(near.Card.position.y, eye.y, "the card above the eyes, like a sign");

            PlaceLabel mid = Label("mid");
            Assert.AreEqual(PinBand.Mid, mid.Band);
            Assert.AreEqual(60, Vector3.Distance(mid.Card.position, eye), 0.5, "pulled in to the render distance");
            Assert.IsTrue(mid.Stem.enabled && !mid.Ring.enabled, "a short stem, no ring");
            Assert.Less(mid.Stem.GetPosition(1).y, mid.Stem.GetPosition(0).y, "below the card");
            Assert.Less(Vector3.Angle(Flat(mid.Card.position - eye), Flat(_app.Session.ContentRoot.TransformDirection(Vector3.right))), 1f,
                "on its true bearing, east");

            PlaceLabel far = Label("far");
            Assert.AreEqual(PinBand.Far, far.Band);
            Assert.AreEqual(eye.y, far.Card.position.y, 0.05, "on the horizon, at eye level");
            Assert.IsFalse(far.Stem.enabled || far.Ring.enabled);
            Assert.Less(far.Card.lossyScale.x, mid.Card.lossyScale.x, "compact");
            yield return new WaitForSecondsRealtime(0.6f);
            Assert.AreEqual("4.8km", far.GetComponentsInChildren<Text>().First(t => t.name == "Detail").text, "its distance only");
        }

        [UnityTest]
        public IEnumerator ANearPinBehindARealSurface_Fades_AndOthersDoNot()
        {
            yield return StartCompass();
            _app.Feed.Put("Test", new List<Place>
            {
                At("near", "Fountain", PlaceSource.OpenStreetMap, PlaceCategories.Parks, 0, 20),
                At("mid", "North Tower", PlaceSource.Wikipedia, PlaceCategories.Wikipedia, 0, 500),
            });
            yield return Frames(3);
            Assert.IsFalse(Label("near").Hidden, "no depth: never hidden");

            // A wall 4 m in front of the viewer, filling the view.
            Transform head = Head();
            var metres = Enumerable.Repeat(4f, 32 * 24).ToArray();
            var wall = new DepthSnapshot(32, 24, metres, head.position, Quaternion.LookRotation(Flat(head.forward), Vector3.up), -1.2f, 1.2f, 0.9f, -0.9f,
                Time.realtimeSinceStartup);
            _app.DepthForTests = new FixedDepthSource(wall);
            yield return new WaitForSecondsRealtime(0.5f);
            PlaceLabel near = Label("near");
            Assert.IsTrue(near.Hidden, "20 m away, behind a wall 4 m away");
            Assert.AreEqual(PlaceLabel.HiddenAlpha, near.Card.GetComponent<CanvasGroup>().alpha, 1e-4);
            Assert.AreEqual(PlaceLabel.HiddenAlpha, near.Stem.startColor.a, 0.01, "lines keep their colours in 8 bits");
            Assert.IsFalse(Label("mid").Hidden, "a pulled-in card is never hidden by depth");

            // The wall moves 30 m away: the pin is in front of it again.
            for (int i = 0; i < metres.Length; i++) metres[i] = 30f;
            yield return new WaitForSecondsRealtime(0.5f);
            Assert.IsFalse(near.Hidden);
            Assert.AreEqual(1f, near.Card.GetComponent<CanvasGroup>().alpha, 1e-4);
        }

        [UnityTest]
        public IEnumerator ACrowdedBearing_KeepsTheSelectedThenMemoriesThenWikipediaThenOsm_WithLeaderLines()
        {
            yield return StartCompass();
            // Five places within 3° of each other, north: only three stack there.
            _app.Feed.Put("Test", new List<Place>
            {
                At("osm_near", "Nearest OSM", PlaceSource.OpenStreetMap, PlaceCategories.Buildings, 2, 300),
                At("osm_next", "Next OSM", PlaceSource.OpenStreetMap, PlaceCategories.Buildings, -3, 320),
                At("wiki", "An article", PlaceSource.Wikipedia, PlaceCategories.Wikipedia, 5, 600),
                At("ciserver_place_mem", "A place I know", PlaceSource.Memory, PlaceCategories.Memories, -5, 900),
                At("osm_far", "Far OSM", PlaceSource.OpenStreetMap, PlaceCategories.Buildings, 8, 1000),
            });
            yield return Frames(3);
            Assert.AreEqual(0, Label("ciserver_place_mem").Stack, "memories first");
            Assert.AreEqual(1, Label("wiki").Stack, "then Wikipedia");
            Assert.AreEqual(2, Label("osm_near").Stack, "then the nearest OpenStreetMap place");
            Assert.IsNull(LabelOrNull("osm_next"), "the rest are left out of the stack");
            Assert.IsFalse(Label("ciserver_place_mem").Leader.enabled, "the base card needs no leader");
            Assert.IsTrue(Label("wiki").Leader.enabled && Label("osm_near").Leader.enabled, "stacked cards have leader lines");

            // The selected place goes first, whatever it is.
            yield return Press("Search");
            _app.TypedSearchForTests("far osm");
            yield return Frames(2);
            yield return Press(ListButtons()[0]);
            yield return Frames(3);
            Assert.AreEqual("osm_far", _app.Selected.Id);
            Assert.AreEqual(0, Label("osm_far").Stack, "the selected place first");
            Assert.AreEqual(1, Label("ciserver_place_mem").Stack);
        }

        [UnityTest]
        public IEnumerator ASelectedPlaceTheFiltersHide_StacksAboveTheLabelsItWouldCover()
        {
            yield return StartCompass();
            // A memory and an OpenStreetMap place either side of north, and between them an article the filters hide.
            _app.Feed.Put("Test", new List<Place>
            {
                At("ciserver_place_mem", "A place I know", PlaceSource.Memory, PlaceCategories.Memories, -40, 900),
                At("osm_near", "Nearest OSM", PlaceSource.OpenStreetMap, PlaceCategories.Buildings, 20, 300),
                At("wiki", "An article", PlaceSource.Wikipedia, PlaceCategories.Wikipedia, 0, 600),
            });
            _app.Filters.Toggle(CompassFilters.Source.Wikipedia);
            yield return Frames(3);
            Assert.IsNull(LabelOrNull("wiki"), "Wikipedia is filtered out");
            Assert.AreEqual(0, Label("ciserver_place_mem").Stack);
            Assert.AreEqual(1, Label("osm_near").Stack);

            // Picked in Search, the article keeps its pin whatever the filters say. It was put at the ground level, on the
            // memory's card (code review of #27).
            yield return Press("Search");
            _app.TypedSearchForTests("an article");
            yield return Frames(2);
            yield return Press(ListButtons()[0]);
            yield return Frames(3);
            Assert.AreEqual("wiki", _app.Selected.Id);
            Assert.AreEqual(2, Label("wiki").Stack, "above both labels it would cover");
            Assert.AreEqual(0, Label("ciserver_place_mem").Stack, "the others keep their levels");
            Assert.AreEqual(1, Label("osm_near").Stack);
        }

        [UnityTest]
        public IEnumerator ALabel60mAway_IsPressedByTheRay_ThroughThePanelsEmptyParts()
        {
            yield return PressDistantLabel(CompanionDevice.Quest3);
        }

        [UnityTest]
        public IEnumerator SteamFrame_OpensThePlaceCardInsteadOfAimingThroughAnOpaqueView()
        {
            yield return PressDistantLabel(CompanionDevice.SteamFrame);
        }

        [UnityTest]
        public IEnumerator AHeadsetWithoutAViewOfTheSurroundings_OffersNoAimAndNoWalk_AndSaysWhy(
            [Values(CompanionDevice.Pico4Pro, CompanionDevice.SteamFrame)] CompanionDevice device)
        {
            yield return StartCompass(device);
            StringAssert.Contains(CompassApp.NoSurroundings, _app.Ui.Panel.Body.text);
            Assert.IsNull(Find("Aim at a place"));
            Assert.IsNull(Find("Aim at the sun"));
            Assert.IsNotNull(Find("I face north"), "a known north needs no view");

            _app.Feed.Put("Test", new List<Place> { At("pier", "East Pier", PlaceSource.OpenStreetMap, PlaceCategories.Buildings, 60, 0) });
            yield return OpenCard("east pier");
            Assert.AreEqual("East Pier", _app.Ui.Panel.Title.text);
            Assert.IsNull(Find("Walk"));
            Assert.IsNull(Find("Calibrate"));
            yield return Press("Details");
            Assert.IsNull(Find("Walk"));
            Assert.IsNull(_app.Walks);
        }

        [UnityTest]
        public IEnumerator AQuest_StillOffersAimAndWalk()
        {
            yield return StartCompass();
            StringAssert.DoesNotContain(CompassApp.NoSurroundings, _app.Ui.Panel.Body.text);
            Assert.IsNotNull(Find("Aim at a place"));
            _app.Feed.Put("Test", new List<Place> { At("pier", "East Pier", PlaceSource.OpenStreetMap, PlaceCategories.Buildings, 60, 0) });
            yield return OpenCard("east pier");
            Assert.IsNotNull(Find("Walk"));
            Assert.IsNotNull(Find("Calibrate"));
        }

        private IEnumerator OpenCard(string words)
        {
            yield return Press("Search");
            _app.TypedSearchForTests(words);
            yield return null;
            yield return Press(_app.Ui.Panel.Content.GetComponentsInChildren<Button>().First(b => b.name.StartsWith("East Pier", StringComparison.Ordinal)));
        }

        private IEnumerator PressDistantLabel(CompanionDevice device)
        {
            yield return StartCompass(device);
            // 1 km north: the card is pulled in to 60 m, straight ahead and just above the horizon, so a ray from the
            // hand to it crosses the panel (simulator, 2026-12-01: the 20 m ray stopped short, or hit the panel's fill).
            _app.Feed.Put("Test", new List<Place> { At("ahead", "North Tower", PlaceSource.Wikipedia, PlaceCategories.Wikipedia, 0, 1000) });
            yield return Frames(3);
            PlaceLabel label = Label("ahead");
            CompanionRig rig = CompanionRig.Instance;
            float distance = Vector3.Distance(Head().position, label.Card.position);
            Assert.AreEqual(60f, distance, 1f);
            Assert.Greater(rig.RightRay.maxRaycastDistance, distance, "the ray reaches the farthest label");
            Assert.IsFalse(_app.Ui.Panel.Fill.raycastTarget, "the panel's fill lets a ray through");
            Assert.IsTrue(Find("Settings").targetGraphic.raycastTarget, "its buttons still stop one");

            var driver = new QuestInputDriver(this);
            driver.RegisterOpenXrLayouts();
            QuestInputDriver.Hand hand = driver.AddTouchPlusController(right: true);
            yield return driver.AimAt(hand, label.Card.position);
            yield return driver.Click(hand);
            yield return Frames(2);
            if (device == CompanionDevice.SteamFrame)
            {
                Assert.AreEqual("North Tower", _app.Ui.Panel.Title.text, QuestInputDriver.Describe(rig, hand));
                Assert.IsNull(Find("Calibrate"));
                Assert.AreEqual("ahead", _app.Selected.Id);
            }
            else
            {
                Assert.AreEqual("North Tower", _app.Ui.Panel.Title.text, QuestInputDriver.Describe(rig, hand));
                Assert.IsNull(Find("Aim here"), "a second navigation-like action is ambiguous");
                Assert.IsNotNull(Find("Calibrate"), "alignment remains an explicit choice");
            }
            Assert.AreEqual("ahead", _app.Selected.Id);
            Assert.IsNotNull(Find("Follow guide"));
            yield return Press("Follow guide");
            Assert.IsTrue(_app.Ui.Minimised);
            Assert.IsTrue(_app.Session.Estimate.IsPlaced);
        }

        [UnityTest]
        public IEnumerator PinsOnOneBearing_AtDifferentDistances_StackWithoutCoveringEachOther()
        {
            yield return StartCompass();
            // Two memories 3 m and 6 m away and a far hill, all within 3° of north. With the cards 0.3 m above the eyes,
            // the memory 3 m away covered the one above it (simulator, 2026-12-01).
            _app.Feed.Put("Test", new List<Place>
            {
                At("m3", "Photo here", PlaceSource.Memory, PlaceCategories.Memories, 0.3, 3),
                At("m6", "Visit here", PlaceSource.Memory, PlaceCategories.Memories, 0.6, 6),
                At("hill", "Far Hill", PlaceSource.OpenStreetMap, PlaceCategories.Mountains, 200, 4000),
            });
            _app.Filters.SetRadius(10);
            yield return Frames(3);
            var labels = new[] { "m3", "m6", "hill" }.Select(Label).ToList();
            CollectionAssert.AreEquivalent(new[] { 0, 1, 2 }, labels.Select(l => l.Stack));
            Vector3 eye = Head().position;
            var corners = new Vector3[4];
            var spans = labels.Select(l =>
            {
                ((RectTransform)l.Card).GetWorldCorners(corners);
                float[] up = corners.Select(c => Mathf.Atan2(c.y - eye.y, Flat(c - eye).magnitude) * Mathf.Rad2Deg).ToArray();
                return (name: l.Place.Name, low: up.Min(), high: up.Max());
            }).OrderBy(s => s.low).ToList();
            for (int i = 1; i < spans.Count; i++)
                Assert.GreaterOrEqual(spans[i].low, spans[i - 1].high, $"{spans[i].name} starts above {spans[i - 1].name}");
            Assert.Greater(Label("m3").Card.position.y, eye.y, "the first card stays above the eyes");
            Assert.Greater(Label("m6").Card.position.y, eye.y);
            Assert.Less(Label("hill").Card.position.y, eye.y, "the third label uses the space below the crowded bearing");
            var cardText = Label("hill").Card.GetComponentInChildren<Text>();
            Assert.Less(Label("m3").Stem.sharedMaterial.renderQueue, cardText.materialForRendering.renderQueue,
                "the nearer pin's stem must render behind the lower card's text");
        }

        [UnityTest]
        public IEnumerator APinWhereYouStand_KeepsItsCard2mOut_NotInYourFace()
        {
            yield return StartCompass();
            // A memory where the person stands: with its card at the place itself and cards placed by angle, the card
            // stood at the eyes and filled the view (simulator, 2026-12-01).
            _app.Feed.Put("Test", new List<Place>
            {
                At("underfoot", "Where I stand", PlaceSource.Memory, PlaceCategories.Memories, 0, 0),
                At("step", "One step north", PlaceSource.Memory, PlaceCategories.Memories, 0, 0.5),
            });
            yield return Frames(3);
            Vector3 eye = Head().position;
            foreach (string id in new[] { "underfoot", "step" })
            {
                PlaceLabel label = Label(id);
                Assert.AreEqual(PinBand.Near, label.Band);
                Assert.GreaterOrEqual(Flat(label.Card.position - eye).magnitude, 1.99f, id + ": never nearer than 2 m");
                Assert.Greater(label.Card.position.y, eye.y, id + ": above the eyes");
            }
            Vector3 north = _app.Session.ContentRoot.TransformDirection(Vector3.forward);
            Assert.Less(Vector3.Angle(Flat(Label("step").Card.position - eye), Flat(north)), 2f, "out on its own bearing");
        }

        [UnityTest]
        public IEnumerator TheStatusBand_GrowsToFitItsText_SoTheCreditAlwaysShows()
        {
            yield return StartCompass();
            const string credit = "Places from Wikipedia, © OpenStreetMap contributors and your Memory";
            string status = "Position ±20 m (set by hand) · north ±20° (aimed) · declination 12.8°E\n30 labels · Memories 54 · Wikipedia 50 · " +
                            "OpenStreetMap nature failed (Request timeout), infrastructure failed (HTTP 502), buildings failed (HTTP 429)\n" + credit;
            float before = _app.Ui.Panel.Card.rect.height;
            // Checked at once: Compass writes its own status every half second.
            _app.Ui.SetStatus(status);
            Text text = _app.Ui.Status;
            Assert.LessOrEqual(text.preferredHeight, text.rectTransform.rect.height + 0.5f, "every line fits in the band");
            Assert.Greater(_app.Ui.Panel.Card.rect.height, before, "the panel grew to hold it");
        }

        [UnityTest]
        public IEnumerator ASelectedPlaceOutOfView_GetsAnArrowOnThePanelsEdge()
        {
            yield return StartCompass();
            _app.Feed.Put("Test", new List<Place>
            {
                At("ahead", "North Tower", PlaceSource.Wikipedia, PlaceCategories.Wikipedia, 0, 500),
                At("behind", "South Gate", PlaceSource.Wikipedia, PlaceCategories.Wikipedia, 100, -500),
                At("right", "East Pier", PlaceSource.Wikipedia, PlaceCategories.Wikipedia, 600, 0),
            });
            yield return Frames(2);
            Assert.IsFalse(_app.Offscreen.IsShown, "nothing selected");

            yield return SelectBySearch("north tower");
            Assert.IsFalse(_app.Offscreen.IsShown, "ahead: in view");

            yield return SelectBySearch("east pier");
            Assert.IsTrue(_app.Offscreen.IsShown, "90° to the right: out of view");
            Assert.AreEqual(0, _app.Offscreen.AngleDeg, 10, "pointing right");

            yield return SelectBySearch("south gate");
            Assert.IsTrue(_app.Offscreen.IsShown, "behind");
            Assert.AreEqual(0, _app.Offscreen.AngleDeg, 10, "the shorter way round: right, as the gate is a little east");
        }

        [UnityTest]
        public IEnumerator TheGround_IsTheFloorOfAHeadsetsTracking_ElseEyeHeight()
        {
            yield return StartCompass();
            float eyeHeight = _app.Ground.GroundY();
            Assert.AreEqual("eye height", _app.Ground.Source, "the test rig's head is at the tracking origin, not on a floor");
            Assert.AreEqual(_app.Session.ContentRoot.InverseTransformPoint(Head().position).y - _app.Session.eyeHeightM, eyeHeight, 1e-3);

            // Stand the head 1.7 m above the tracking origin, as a Quest tracked from the floor has it.
            Transform offset = CompanionRig.Instance.Origin.CameraFloorOffsetObject.transform;
            offset.localPosition = new Vector3(0, 1.7f, 0);
            yield return Frames(2);
            float floor = _app.Ground.GroundY();
            Assert.AreEqual("the floor", _app.Ground.Source);
            Assert.AreEqual(_app.Session.ContentRoot.InverseTransformPoint(_app.Session.trackingSpace.position).y, floor, 0.01, "the tracking space's y = 0");
        }

        // ---- Helpers -----------------------------------------------------------------------------------------------

        private IEnumerator SelectBySearch(string query)
        {
            // The search's results show from any page, as the keyboard hands its words back.
            _app.TypedSearchForTests(query);
            yield return Frames(2);
            yield return Press(ListButtons()[0]);
            yield return Frames(3);
        }

        private static Place At(string id, string name, PlaceSource source, string category, double east, double north)
        {
            GeoPoint p = new EnuFrame(Palace.LatitudeDeg, Palace.LongitudeDeg).ToGeodetic(east, north, 0);
            return new Place(id, name, source, category, p.LatitudeDeg, p.LongitudeDeg);
        }

        private IEnumerator StartCompass(CompanionDevice device = CompanionDevice.Quest3)
        {
            _settings.SetString(LaunchOptions.PositionPrefsKey,
                Palace.LatitudeDeg.ToString("R", CultureInfo.InvariantCulture) + "," + Palace.LongitudeDeg.ToString("R", CultureInfo.InvariantCulture) + ",20");
            QuestInputDriver.BuildRig(device, out _root);
            _compass = ScriptableObject.CreateInstance<CompassSettings>();
            _compass.wikipedia = false;
            _compass.openStreetMap = false;
            _compass.memories = false;
            _compass.endpoints = ServiceEndpoints.CreateEmpty();
            _app = _root.AddComponent<CompassApp>();
            _app.settings = _compass;
            yield return Until(() => Find("Settings") != null && _app.Session != null && _app.Session.Estimate.HasPosition, 5f, "Compass's home screen");
            if (_app.SeesSurroundings) yield return Press("Aim at a place");
            yield return Press("I face north");
            Assert.IsTrue(_app.Session.Estimate.IsPlaced);
        }

        private static Transform Head() => CompanionRig.Instance.Head;

        private float GroundInWorld() => _app.Session.ContentRoot.TransformPoint(new Vector3(0, _app.Ground.GroundY(), 0)).y;

        private static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

        private PlaceLabel Label(string id)
        {
            PlaceLabel label = LabelOrNull(id);
            Assert.IsNotNull(label, "no label for " + id);
            return label;
        }

        private static PlaceLabel LabelOrNull(string id) =>
            UnityEngine.Object.FindObjectsByType<PlaceLabel>(FindObjectsSortMode.None).FirstOrDefault(l => l.Place.Id == id);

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

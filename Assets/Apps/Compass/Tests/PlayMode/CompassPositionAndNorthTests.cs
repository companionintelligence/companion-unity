using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Companion.Core.Auth;
using Companion.Core.Devices;
using Companion.Core.Settings;
using Companion.Core.Tests.PlayMode;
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
    /// Compass's position and north on a Quest rig, pressed with a controller's ray, as the Meta XR Simulator run of
    /// 2026-12-01 did them: a position given at launch (in the settings, as <c>--es position</c> gives it), places put
    /// straight into the feed (its own sources are off, so nothing is fetched), north from "I face north". The settings are
    /// in memory, so the remembered position never reaches the Editor's PlayerPrefs.
    /// </summary>
    public class CompassPositionAndNorthTests : InputTestFixture
    {
        private const string LaunchKey = "Companion.Compass.Position";
        private static readonly GeoPoint Launch = new GeoPoint(37.8047, -122.443);

        private QuestInputDriver _driver;
        private QuestInputDriver.Hand _controller;
        private MemorySettingsStore _settings;
        private GameObject _root;
        private CompassSettings _compass;
        private CompassApp _app;

        public override void Setup()
        {
            base.Setup();
            _driver = new QuestInputDriver(this);
            _driver.RegisterOpenXrLayouts();
            _settings = new MemorySettingsStore();
            ConfigOverrides.Store = _settings;
            // Nothing from this process's environment (a COMPANION_COMPASS_POSITION left set, say) reaches the app.
            ConfigOverrides.EnvironmentReader = _ => null;
            CompassApp.PortalTransportForTests = new FakePortal();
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
            CompassApp.PortalTransportForTests = null;
            GeoWeb.TransportForTests = null;
            CompassApp.OpenLocationSettings = LocationSettings.Open;
            ConfigOverrides.ResetToDefaults();
            base.TearDown();
        }

        // ---- The flows ---------------------------------------------------------------------------------------------

        [TestCase(false)]
        [TestCase(true)]
        public void MissingSystemKeyboard_LeavesNoPendingField(bool throws)
        {
            bool secureRequested = false;
            var keyboard = new SystemKeyboard((text, type, secure, placeholder) =>
            {
                secureRequested = secure;
                if (throws) throw new NotSupportedException();
                return null;
            });
            Assert.IsFalse(keyboard.Open("memory key", "", TouchScreenKeyboardType.Default, true, "", _ => Assert.Fail("No input")));
            keyboard.Update();
            Assert.IsTrue(secureRequested);
            Assert.IsFalse(keyboard.IsOpen);
            Assert.IsNull(keyboard.Field);
        }

        // Frame traits and the Touch fallback with synthetic ray input. No physical Lepton runtime is involved.
        [UnityTest]
        public IEnumerator SteamFrame_RequiresPositionAndNorth_AndAcceptsSignedControllerInput()
        {
            yield return StartCompass(null, false, CompanionDevice.SteamFrame);
            Assert.IsFalse(_app.Session.Estimate.HasPosition, "no desktop example position");
            Assert.IsFalse(_app.Session.Estimate.HasYaw, "no automatic north");
            Assert.IsNull(FindButton("Aim at the sun"));
            Assert.IsNull(FindButton("Aim at a place"));
            yield return Press("Refresh");
            StringAssert.Contains("Set your position", _app.Ui.Panel.Body.text);
            yield return Press("Position");
            yield return Press("Enter coordinates");
            Assert.AreEqual(12, ListButtons().Count);
            AssertTheListIsClear();
            yield return Press("9");
            yield return Press("1");
            yield return Press("Next");
            Assert.AreEqual("Latitude", _app.Ui.Panel.Title.text);
            yield return Press("Cancel");
            Assert.IsNull(_settings.GetString(GeoSession.ManualPositionPrefsKey));
            yield return Press("Enter coordinates");
            foreach (string key in new[] { "3", "7", ".", "5", "Next", "1", "8", "1", "Set" })
                yield return Press(key);
            Assert.AreEqual("Longitude", _app.Ui.Panel.Title.text);
            AssertTheListIsClear();
            yield return Press("Clear");
            foreach (string key in new[] { "1", "2", "2", ".", "5" }) yield return Press(key);
            // A slash in a button name has path semantics in GameObject.Find.
            yield return PressButton(ListButtons().Single(b => b.name == "+/−"));
            yield return Press("Set");
            Assert.AreEqual(37.5, Here().LatitudeDeg, 0.00001);
            Assert.AreEqual(-122.5, Here().LongitudeDeg, 0.00001);
            Assert.IsNotNull(_settings.GetString(GeoSession.ManualPositionPrefsKey));
            yield return Press("Back");
            yield return Press("I face north");
            Assert.IsTrue(_app.Session.Estimate.IsPlaced);
            Assert.IsNotNull(FindButton("Show places"));
            StringAssert.Contains("No nearby pins yet", _app.Ui.Panel.Body.text);
            StringAssert.Contains("±20°", _app.Ui.Panel.Body.text);
            _app.RecentredForTests();
            yield return null;
            Assert.IsTrue(_app.Session.Estimate.HasPosition);
            Assert.IsFalse(_app.Session.Estimate.HasYaw);
            StringAssert.Contains("Now find north", _app.Ui.Panel.Body.text);
            Assert.IsTrue(FindButton("I face north").IsInteractable());
            yield return Press("I face north");
            Assert.IsTrue(_app.Session.Estimate.IsPlaced);
        }

        [UnityTest]
        public IEnumerator HeadsetSample_UsesItsLaunchPositionWithoutStartingAnUnapprovedAndroidProvider()
        {
            yield return StartCompass(Launch, withPlaces: false, CompanionDevice.XrealAura);
            Assert.IsFalse(_app.Session.LocationSources.OfType<AndroidLocationSource>().Any());
            Assert.Less(Geodesy.HaversineDistanceM(Here(), Launch), 1.0);
        }

        [UnityTest]
        public IEnumerator OpticalHeadset_ShowsHomeAndPositionInALevelNarrowView()
        {
            yield return StartCompass(Launch, withPlaces: false, CompanionDevice.XrealAura);
            AssertInALevelNarrowView("Home");
            yield return Press("Position");
            AssertInALevelNarrowView("Position");
        }

        [UnityTest]
        public IEnumerator ThePlacesNotice_ShowsWhole_AndTheRayGetsPastIt_OnAQuest() => ThePlacesNotice(CompanionDevice.Quest3);

        [UnityTest]
        public IEnumerator ThePlacesNotice_ShowsWhole_AndTheRayGetsPastIt_OnAnAura() => ThePlacesNotice(CompanionDevice.XrealAura);

        /// At the first start the notice stands in Home's place, so every headset has to get past it.
        private IEnumerator ThePlacesNotice(CompanionDevice device)
        {
            yield return StartCompass(null, withPlaces: false, device, publicServices: true, "Continue");
            AssertTheScreenIsWhole(device);
            yield return Press("OpenStreetMap");
            Assert.IsFalse(_app.Filters.Has(CompassFilters.Source.OsmNature), "the ray reached the switch");
            yield return Press("Continue");
            Assert.AreEqual("Companion Compass", _app.Ui.Panel.Title.text);
        }

        [UnityTest]
        public IEnumerator ARefusedLocation_IsSaidOnHome_AndTheRayOpensTheSettings_OnAQuest() => ARefusedLocation(CompanionDevice.Quest3);

        [UnityTest]
        public IEnumerator ARefusedLocation_IsSaidOnHome_AndTheRayOpensTheSettings_OnAnAura() => ARefusedLocation(CompanionDevice.XrealAura);

        private IEnumerator ARefusedLocation(CompanionDevice device)
        {
            yield return StartCompass(null, withPlaces: false, device);
            int opened = 0;
            CompassApp.OpenLocationSettings = () => { opened++; return true; };
            _app.Session.AddLocationSource(new AndroidLocationSource(() => false, answered => answered(), () => { }));
            yield return Until(() => FindButton("Location settings") != null, 2f, "the way to the settings");
            StringAssert.Contains("Location is off for Compass.", _app.Ui.Panel.Body.text);
            AssertTheScreenIsWhole(device);
            yield return Press("Location settings");
            Assert.AreEqual(1, opened);
        }

        [UnityTest]
        public IEnumerator InvalidSample_StillStartsTheNormalAndroidProvider()
        {
            _settings.SetString(LaunchKey, "not a coordinate");
            yield return StartCompass(null, withPlaces: false);
            Assert.IsTrue(_app.Session.LocationSources.OfType<AndroidLocationSource>().Any());
        }

        [UnityTest]
        public IEnumerator MoveTenMetres_MovesThePosition_AndKeepsNorth_FromTheLaunchPosition_AndFromIAmAt()
        {
            yield return StartCompass(Launch, withPlaces: true);
            yield return FaceNorth();

            yield return Press("Position");
            Assert.AreEqual(8, ListButtons().Count, "four places to be at and four moves");
            AssertTheListIsClear();

            GeoPoint before = Here();
            yield return Press("Move 10 m north");
            AssertMoved(before, east: 0, north: 10, "from the launch position");
            yield return Press("Details");
            StringAssert.Contains("from set by hand", _app.Ui.Panel.Body.text);
            yield return Press("Back");
            StringAssert.Contains("Moved 10 m north.", _app.Ui.Panel.Body.text);
            Assert.IsNotNull(_settings.GetString(GeoSession.ManualPositionPrefsKey), "the moved position is remembered");

            yield return Press("I am at North Tower");
            Assert.Less(Geodesy.HaversineDistanceM(Here(), Places()[0].Point), 1.0, "at the place");
            before = Here();
            yield return Press("Move 10 m east");
            AssertMoved(before, east: 10, north: 0, "from a place the person is at");
            before = Here();
            yield return Press("Move 10 m south");
            AssertMoved(before, east: 0, north: -10, "and back");

            yield return Press("Back");
            yield return new WaitForSecondsRealtime(0.6f); // the status line is refreshed twice a second
            Assert.IsTrue(_app.Session.Estimate.IsPlaced);
            Assert.AreEqual(20, _app.Session.Estimate.YawSigmaDeg, 0.1);
            StringAssert.DoesNotContain("declination", Status());
            Assert.IsNotNull(FindButton("Show places"));
        }

        [UnityTest]
        public IEnumerator ForgetSetPosition_LeavesTheLaunchPosition()
        {
            yield return StartCompass(Launch, withPlaces: true);
            yield return FaceNorth();
            yield return Press("Position");
            yield return Press("I am at East Pier");
            Assert.Greater(Geodesy.HaversineDistanceM(Here(), Launch), 500, "set by hand at the pier");

            yield return Press("Forget set position");
            Assert.IsTrue(_app.Session.Estimate.HasPosition, "the launch position still applies");
            Assert.IsTrue(_app.Session.Estimate.HasYaw, "and north is kept");
            Assert.Less(Geodesy.HaversineDistanceM(Here(), Launch), 1.0, "back at the launch position");
            yield return Press("Details");
            StringAssert.Contains("from Launch position", _app.Ui.Panel.Body.text);
            yield return Press("Back");
            Assert.IsNull(_settings.GetString(GeoSession.ManualPositionPrefsKey), "nothing remembered for next time");
            Assert.IsNotNull(FindButton("Move 10 m north"), "so the moves are still offered");

            // Forgetting again, with nothing set by hand, keeps it too.
            yield return Press("Forget set position");
            Assert.IsTrue(_app.Session.Estimate.HasPosition);
            yield return Press("Back");
            yield return new WaitForSecondsRealtime(0.6f); // the status line is refreshed twice a second
            Assert.AreEqual(20, _app.Session.Estimate.PositionSigmaM, 0.1);
            StringAssert.DoesNotContain("Position ±", Status());
        }

        [UnityTest]
        public IEnumerator Quest_EnterPositionAndAlignOnce_ThenFindSearchInTheDock()
        {
            yield return StartCompass(null, false);
            Assert.IsNull(FindButton("Show places"));
            yield return Press("Enter coordinates");
            yield return Press("Cancel");
            Assert.IsFalse(_app.Session.Estimate.HasPosition);
            yield return Press("Enter coordinates");
            foreach (string key in new[] { "3", "7", "Next", "4", "Set" }) yield return Press(key);
            Assert.AreEqual(37, Here().LatitudeDeg, 0.00001);
            Assert.AreEqual(4, Here().LongitudeDeg, 0.00001);
            Assert.IsNotNull(FindButton("I face north"));
            yield return Press("I face north");
            yield return Until(() => FindButton("Show places") != null, 3f, "Ready to explore");
            Assert.IsTrue(_app.Session.Estimate.IsPlaced);
            Assert.IsFalse(string.IsNullOrEmpty(_app.Ui.Panel.Fill.transform.Find("Heading").GetComponent<Text>().text));
            yield return Press("Show places");
            Assert.IsTrue(_app.Ui.Minimised);
            yield return Press("Search");
            Assert.IsFalse(_app.Ui.Minimised);
            Assert.IsNotNull(FindButton("Find"));
            yield return Press("Cancel");
            yield return Press("Show places");
            yield return Press("Filters");
            Assert.AreEqual("Filters", _app.Ui.Panel.Title.text);
            yield return Press("Back");
            yield return Press("Show places");
            _app.RecentredForTests();
            yield return null;
            Assert.IsFalse(_app.Ui.Minimised);
            Assert.IsNotNull(FindButton("I face north"));
            Assert.IsNull(FindButton("Show places"));
        }

        [UnityTest]
        public IEnumerator AHeadsetWithNoPosition_TypesOne()
        {
            yield return StartCompass(null, withPlaces: false);
            StringAssert.Contains("Enter latitude and longitude", _app.Ui.Panel.Body.text);
            Assert.IsNotNull(FindButton("Enter coordinates"), "a headset with no keyboard can start from Home");
            StringAssert.DoesNotContain("a place you are at", _app.Ui.Panel.Body.text, "not with a list that needs a position first");

            yield return Press("Position");
            Assert.IsNull(FindButton("Move 10 m north"), "no position to move yet");
            yield return Press("Type position");
            if (!TouchScreenKeyboard.isSupported)
                StringAssert.Contains("no system keyboard here", _app.Ui.Panel.Body.text, "the Editor has no keyboard, and says so");

            // What the headset's keyboard would hand back.
            _app.TypedPositionForTests("37.8047, -122.443");
            yield return null;
            yield return null;
            Assert.IsTrue(_app.Session.Estimate.HasPosition, "a typed position");
            Assert.Less(Geodesy.HaversineDistanceM(Here(), Launch), 1.0);
            StringAssert.Contains("Set by hand at 37.80470, -122.44300 (±15 m).", _app.Ui.Panel.Body.text);
            Assert.IsNotNull(FindButton("Move 10 m north"), "now it can be moved");

            _app.TypedPositionForTests("the marina");
            yield return null;
            yield return null;
            StringAssert.Contains("Not a position", _app.Ui.Panel.Body.text, "what to type instead");
            Assert.Less(Geodesy.HaversineDistanceM(Here(), Launch), 1.0, "the position stays");

            yield return Press("Back");
            StringAssert.Contains("Now find north", _app.Ui.Panel.Body.text, "the next step");
        }

        [UnityTest]
        public IEnumerator AnAimAtTheSunThatCannotBeTaken_SaysWhy_BeforeNorthIsKnown()
        {
            // Somewhere on the equator where the sun is down now, wherever the clock of this run is.
            GeoPoint night = Enumerable.Range(0, 18).Select(i => new GeoPoint(0, -180 + 20 * i))
                .First(p => SunPosition.Compute(p.LatitudeDeg, p.LongitudeDeg, DateTime.UtcNow).ElevationDeg < -20);
            yield return StartCompass(night, withPlaces: false);
            StringAssert.Contains("Now find north", _app.Ui.Panel.Body.text);

            yield return Press("Aim at a place");
            yield return Press("Aim at the sun");
            Assert.AreEqual("Companion Compass", _app.Ui.Panel.Title.text, "it stays on Home");
            StringAssert.Contains("The sun is too low to aim at", _app.Ui.Panel.Body.text, "why, although north is not known yet");
            StringAssert.Contains("Now find north", _app.Ui.Panel.Body.text, "and what to do instead");
            yield return new WaitForSecondsRealtime(0.6f); // Home's text is refreshed twice a second
            StringAssert.Contains("The sun is too low to aim at", _app.Ui.Panel.Body.text, "it stays");
        }

        [UnityTest]
        public IEnumerator ARecentreBeforeNorth_SaysNothing_AndOneOnSettings_LeavesSettingsOpen()
        {
            yield return StartCompass(Launch, withPlaces: false);
            // The XR start-up reports a new tracking origin just after Compass starts: every headset launch said "The view
            // was recentred" before anything had happened (Meta XR Simulator, 2026-12-01).
            _app.RecentredForTests();
            yield return null;
            StringAssert.DoesNotContain("recentred", _app.Ui.Panel.Body.text, "nothing was lost");
            StringAssert.Contains("Now find north", _app.Ui.Panel.Body.text);

            yield return FaceNorth();
            yield return Press("Settings");
            _app.RecentredForTests();
            yield return null;
            Assert.AreEqual("Settings", _app.Ui.Panel.Title.text, "a page that does not aim stays open");
            Assert.IsFalse(_app.Session.Estimate.HasYaw, "north is void all the same");
            yield return Press("Back");
            StringAssert.Contains("Now find north", _app.Ui.Panel.Body.text, "Home asks for north again");
        }

        [UnityTest]
        public IEnumerator ARecentre_SaysSo_WhileNorthIsFoundAgain()
        {
            yield return StartCompass(Launch, withPlaces: false);
            yield return FaceNorth();

            _app.RecentredForTests();
            yield return null;
            Assert.IsFalse(_app.Session.Estimate.HasYaw, "a recentre voids north");
            Assert.IsTrue(_app.Session.Estimate.HasPosition, "the position stays");
            StringAssert.Contains("The view was recentred", _app.Ui.Panel.Body.text);
            StringAssert.Contains("Now find north", _app.Ui.Panel.Body.text);
            yield return new WaitForSecondsRealtime(0.6f);
            StringAssert.Contains("The view was recentred", _app.Ui.Panel.Body.text, "it stays");

            yield return Press("Settings");
            yield return Press("Back");
            StringAssert.DoesNotContain("The view was recentred", _app.Ui.Panel.Body.text, "until another screen was opened");
        }

        [UnityTest]
        public IEnumerator Calibration_ReceivesLandmarksAfterOpeningAndPreservesTheChosenTarget()
        {
            yield return StartCompass(Launch, withPlaces: false);
            yield return Press("Aim at a place");
            Assert.IsEmpty(ListButtons());
            _app.Feed.Put("Delayed", Places());
            yield return null;
            Assert.AreEqual(6, ListButtons().Count, "the waiting list must update without closing and reopening");
            yield return PressButton(ListButtons()[0]);
            _app.Feed.Put("Delayed", new List<Place>());
            yield return null;
            Assert.AreEqual("Aim at North Tower", _app.Ui.Panel.Title.text);
            yield return Press("Set");
            Assert.IsTrue(_app.Session.Estimate.HasYaw);
            StringAssert.Contains("North set from North Tower", _app.Ui.Panel.Body.text);
        }

        [UnityTest]
        public IEnumerator SixPlaces_FitTheList_AndEachCanBePicked()
        {
            yield return StartCompass(Launch, withPlaces: true);
            yield return Press("Aim at a place");
            List<Button> listed = ListButtons();
            Assert.AreEqual(6, listed.Count);
            AssertTheListIsClear();

            foreach (Place place in Places())
            {
                Button button = ListButtons().FirstOrDefault(b => b.name.StartsWith(place.Name + " · ", StringComparison.Ordinal));
                Assert.IsNotNull(button, place.Name + " is listed");
                yield return PressButton(button);
                Assert.AreEqual("Aim at " + place.Name, _app.Ui.Panel.Title.text, "the ray picked " + place.Name + ", not what is drawn near it");
                yield return Press("Cancel");
                yield return Press("Aim at a place");
            }
        }

        // ---- Helpers -----------------------------------------------------------------------------------------------

        /// Six places 500 m to 1 km away, each in its own direction: the list's three rows, nearest first.
        private static List<Place> Places()
        {
            var frame = new EnuFrame(Launch.LatitudeDeg, Launch.LongitudeDeg);
            Place At(string id, string name, double east, double north)
            {
                GeoPoint p = frame.ToGeodetic(east, north, 0);
                return new Place(id, name, PlaceSource.Wikipedia, PlaceCategories.Wikipedia, p.LatitudeDeg, p.LongitudeDeg);
            }
            return new List<Place>
            {
                At("test_1", "North Tower", 0, 500),
                At("test_2", "East Pier", 600, 0),
                At("test_3", "South Gate", 0, -700),
                At("test_4", "West Mill", -800, 0),
                At("test_5", "Far Hill", 640, 640),
                At("test_6", "Old Fort", -710, -710),
            };
        }

        private IEnumerator StartCompass(GeoPoint? launch, bool withPlaces, CompanionDevice device = CompanionDevice.Quest3, bool publicServices = false,
            string button = "Settings")
        {
            if (publicServices) GeoWeb.TransportForTests = new FakeMemoryServer(); // nothing leaves this computer
            if (launch.HasValue)
                _settings.SetString(LaunchKey, launch.Value.LatitudeDeg.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "," +
                                               launch.Value.LongitudeDeg.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + ",20");
            QuestInputDriver.BuildRig(device, out _root);
            _compass = ScriptableObject.CreateInstance<CompassSettings>();
            _compass.wikipedia = publicServices;
            _compass.openStreetMap = publicServices;
            _compass.memories = false;
            _compass.endpoints = ServiceEndpoints.CreateEmpty();
            _app = _root.AddComponent<CompassApp>();
            _app.settings = _compass;
            yield return Until(() => FindButton(button) != null && _app.Session != null, 5f, "Compass's first screen, with " + button);
            if (launch.HasValue) yield return Until(() => _app.Session.Estimate.HasPosition, 5f, "the launch position");
            if (withPlaces) _app.Feed.Put("Test", Places());
            yield return null; // the panel places itself in front of the viewer in LateUpdate
            _controller = _driver.AddTouchPlusController(right: true);
        }

        private IEnumerator FaceNorth()
        {
            yield return Press("Aim at a place");
            yield return Press("I face north");
            Assert.IsTrue(_app.Session.Estimate.HasYaw, "north from I face north");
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

        private static Button FindButton(string name)
        {
            GameObject go = GameObject.Find(name);
            return go != null ? go.GetComponent<Button>() : null;
        }

        private IEnumerator Press(string name)
        {
            Button button = FindButton(name);
            Assert.IsNotNull(button, name + " is not on the panel (" + _app.Ui.Panel.Title.text + ")");
            yield return PressButton(button);
        }

        /// Points the controller's ray at the middle of the button and pulls the trigger: whatever is drawn there on top gets
        /// the press, as on a headset.
        private IEnumerator PressButton(Button button)
        {
            Assert.IsTrue(button.IsInteractable(), button.name + " is not interactable");
            yield return _driver.AimAt(_controller, button.transform.position);
            yield return _driver.Click(_controller);
            yield return null;
            yield return null; // Compass rebuilds a screen's buttons; the old ones go at the end of the frame
        }

        private List<Button> ListButtons() =>
            _app.Ui.List.Cast<Transform>().Select(t => t.GetComponent<Button>()).Where(b => b != null && b.gameObject.activeInHierarchy).ToList();

        private List<Button> ActionButtons() =>
            _app.Ui.Actions.Cast<Transform>().Select(t => t.GetComponent<Button>()).Where(b => b != null && b.gameObject.activeInHierarchy).ToList();

        /// Every button of the list lies on the panel's fill, and none is under an action, so a ray reaches each one.
        private void AssertTheListIsClear()
        {
            Canvas.ForceUpdateCanvases();
            Transform canvas = _app.Ui.Panel.Canvas.transform;
            Rect fill = CanvasRect(_app.Ui.Panel.Fill.rectTransform, canvas);
            List<Rect> actions = ActionButtons().Select(b => CanvasRect((RectTransform)b.transform, canvas)).ToList();
            Rect status = CanvasRect(_app.Ui.Panel.Content.Find("Status") as RectTransform, canvas);
            foreach (Button button in ListButtons())
            {
                Rect r = CanvasRect((RectTransform)button.transform, canvas);
                Assert.IsTrue(fill.Contains(r.min) && fill.Contains(r.max), button.name + " " + r + " lies on the panel " + fill);
                foreach (Rect a in actions) Assert.IsFalse(r.Overlaps(a), button.name + " " + r + " is clear of the action at " + a);
                Assert.IsFalse(r.Overlaps(status), button.name + " is clear of the status line");
            }
        }

        /// The whole text shows, a ray reaches every button of the list, and on the Aura nothing leaves the display.
        private void AssertTheScreenIsWhole(CompanionDevice device)
        {
            AssertTheListIsClear();
            Text body = _app.Ui.Panel.Body;
            Assert.LessOrEqual(body.preferredHeight, body.rectTransform.rect.height + 1f, "the text is cut off:\n" + body.text);
            if (device == CompanionDevice.XrealAura) AssertInALevelNarrowView(_app.Ui.Panel.Title.text);
        }

        private void AssertInALevelNarrowView(string page)
        {
            Canvas.ForceUpdateCanvases();
            var corners = new Vector3[4];
            _app.Ui.Panel.Card.GetWorldCorners(corners);
            // Check a level 16:10 view with a 30 degree vertical field, without aiming the camera at the card.
            foreach (Vector3 corner in corners)
            {
                Vector3 point = _app.Session.viewer.InverseTransformPoint(corner);
                float halfHeight = point.z * Mathf.Tan(15f * Mathf.Deg2Rad);
                Assert.Greater(point.z, 0, page);
                Assert.Less(Mathf.Abs(point.y), halfHeight, page + " vertical bounds");
                Assert.Less(Mathf.Abs(point.x), halfHeight * 1.6f, page + " horizontal bounds");
            }
        }

        private static Rect CanvasRect(RectTransform rect, Transform canvas)
        {
            var corners = new Vector3[4];
            rect.GetWorldCorners(corners);
            Vector2 min = new Vector2(float.MaxValue, float.MaxValue), max = new Vector2(float.MinValue, float.MinValue);
            foreach (Vector3 corner in corners)
            {
                Vector3 p = canvas.InverseTransformPoint(corner);
                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
            }
            // A hair inside, so edges that touch are not counted as overlapping.
            return Rect.MinMaxRect(min.x + 0.01f, min.y + 0.01f, max.x - 0.01f, max.y - 0.01f);
        }

        private GeoPoint Here()
        {
            GeoPoint? here = _app.Session.DevicePosition;
            Assert.IsTrue(here.HasValue, "the session has a position");
            return here.Value;
        }

        private void AssertMoved(GeoPoint before, double east, double north, string from)
        {
            Assert.IsTrue(_app.Session.Estimate.HasPosition, "a move keeps a position (" + from + ")");
            Assert.IsTrue(_app.Session.Estimate.HasYaw, "a move keeps north (" + from + ")");
            Enu moved = new EnuFrame(before.LatitudeDeg, before.LongitudeDeg).ToEnu(Here().WithHeight(0));
            Assert.AreEqual(east, moved.East, 0.5, "east, " + from);
            Assert.AreEqual(north, moved.North, 0.5, "north, " + from);
        }

        private string Status() => _app.Ui.Panel.Content.Find("Status").GetComponent<Text>().text;
    }
}

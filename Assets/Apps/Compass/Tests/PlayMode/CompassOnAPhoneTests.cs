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
using Companion.Geo.Registration;
using Companion.Geo.Unity;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace Companion.Apps.Compass.Tests.PlayMode
{
    /// <summary>
    /// Compass on an Android phone's rig, as the phone emulator run of 2026-12-01 had it: the rig's camera draws a 6.4 inch
    /// phone's screen held upright (1080 by 2400 pixels) into a texture, and the panel is the same world card as on a
    /// headset, 1.1 m in front. Buttons are pressed through their click events (the phone's taps are core's touch input,
    /// tested elsewhere): these tests are about what the card shows and where. The settings are in memory and the place
    /// sources are off, so nothing is fetched or written to the Editor's PlayerPrefs.
    /// </summary>
    public class CompassOnAPhoneTests : InputTestFixture
    {
        private static readonly GeoPoint Launch = new GeoPoint(37.8047, -122.443);

        private MemorySettingsStore _settings;
        private GameObject _root;
        private CompassSettings _compass;
        private CompassApp _app;
        private RenderTexture _screen;
        private Func<bool> _approximateOnly;

        public override void Setup()
        {
            base.Setup();
            _approximateOnly = CompassApp.ApproximateLocationOnly;
            _settings = new MemorySettingsStore();
            ConfigOverrides.Store = _settings;
            ConfigOverrides.EnvironmentReader = _ => null;
            CompassApp.PortalTransportForTests = new FakePortal();
        }

        public override void TearDown()
        {
            if (_screen != null)
            {
                foreach (Camera camera in UnityEngine.Object.FindObjectsByType<Camera>(FindObjectsInactive.Include))
                {
                    if (camera.targetTexture == _screen) camera.targetTexture = null;
                }
                _screen.Release();
                UnityEngine.Object.DestroyImmediate(_screen);
            }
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
            CompassApp.ApproximateLocationOnly = _approximateOnly;
            ConfigOverrides.ResetToDefaults();
            base.TearDown();
        }

        // ---- The flows ---------------------------------------------------------------------------------------------

        [UnityTest]
        public IEnumerator OnAPhoneScreen_EveryListFitsTheCard_AndTheCardFitsTheScreen()
        {
            yield return StartOnAPhone(placeCount: 4);
            yield return Press("Aim at a place");
            Assert.AreEqual(4, ListButtons().Count);
            AssertClearAndOnScreen("Aim at a place, four places");
            yield return Press("Cancel");

            _app.Feed.Put("Test", Places(6));
            yield return null;
            yield return Press("Aim at a place");
            Assert.AreEqual(6, ListButtons().Count);
            AssertClearAndOnScreen("Aim at a place, six places");
            yield return Press("Cancel");

            yield return Press("Position");
            Assert.AreEqual(8, ListButtons().Count, "four places to be at and four moves");
            AssertClearAndOnScreen("Your position");
        }

        [UnityTest]
        public IEnumerator OnAPhone_TheAimingRing_IsDrawnOverTheCard()
        {
            yield return StartOnAPhone(placeCount: 4);
            yield return Press("Aim at a place");
            yield return Press(ListButtons()[0]);
            StringAssert.StartsWith("Aim at ", _app.Ui.Panel.Title.text);
            Canvas ring = _app.Ui.Reticle;
            Assert.IsTrue(ring.gameObject.activeInHierarchy, "the ring shows while aiming");
            Assert.Greater(ring.sortingOrder, _app.Ui.Panel.Canvas.sortingOrder, "drawn after the card, which covers the middle of a phone's view");
            Rect ringOnScreen = ScreenRect((RectTransform)ring.transform);
            Rect cardOnScreen = ScreenRect((RectTransform)_app.Ui.Panel.Canvas.transform);
            Assert.IsTrue(new Rect(0, 0, _screen.width, _screen.height).Contains(ringOnScreen.center), "the ring is in the middle of the screen");
            // Why the order matters: on a phone the card is over the ring's spot (it hid the ring on the emulator).
            Debug.Log("[CompassOnAPhoneTests] ring " + ringOnScreen + ", card " + cardOnScreen);
        }

        [UnityTest]
        public IEnumerator OnAPhone_ATrackingOriginChange_SaysNothingAboutARecentre()
        {
            yield return StartOnAPhone(placeCount: 0);
            yield return Press("Aim at a place");
            yield return Press("I face north");
            Assert.IsTrue(_app.Session.Estimate.HasYaw);

            // A phone's AR session reports a new tracking origin as it starts; the emulator then read "The view was
            // recentred" at every launch, though the phone's compass gave north.
            _app.RecentredForTests();
            yield return null;
            StringAssert.DoesNotContain("recentred", _app.Ui.Panel.Body.text);
            StringAssert.Contains("Finding north", _app.Ui.Panel.Body.text, "the phone's own next step");
        }

        [UnityTest]
        public IEnumerator OnAPhoneWithGps_AMoveSaysTheGpsIsUsed()
        {
            yield return StartOnAPhone(placeCount: 4);
            var gps = new FixedLocationSource("Test GPS", FixKind.Gnss);
            gps.Set(Launch, 3);
            _app.Session.AddLocationSource(gps);
            yield return null;
            yield return null;
            Assert.AreEqual(FixKind.Gnss, _app.Session.Estimate.PositionKind);
            Assert.AreEqual(3, _app.Session.Estimate.PositionSigmaM, 0.01, "as accurate as the GPS fix");

            yield return Press("Position");
            GeoPoint before = _app.Session.DevicePosition.Value;
            yield return Press("Move 10 m east");
            Assert.Less(Geodesy.HaversineDistanceM(before, _app.Session.DevicePosition.Value), 0.5, "the GPS outweighs the move");
            Assert.IsTrue(_app.Session.ManualPositionSetAside);
            string page = _app.Ui.Panel.Body.text;
            StringAssert.Contains("Moved 10 m east. GPS is more accurate here, so it is used while it lasts.", page);
            StringAssert.Contains("from Test GPS", page, "the source in use, not \"set by hand\"");
            StringAssert.Contains("The position set by hand is set aside while Test GPS (Test GPS) is better.", page);
        }

        [UnityTest]
        public IEnumerator OnAPhone_WithApproximateLocationOnly_HomeSaysSo_AndAResetKeepsThePosition()
        {
            CompassApp.ApproximateLocationOnly = () => true;
            yield return StartOnAPhone(placeCount: 0);
            _app.Session.Registration.ClearManualPosition();
            yield return Until(() => !_app.Session.Estimate.HasPosition, 2f, "no position");
            yield return Until(() => _app.Ui.Panel.Body.text.Contains("Only approximate location is allowed, so this can take 10 minutes."), 2f,
                               "why it takes long");
            AssertClearAndOnScreen("Home while it waits for an approximate position");

            var network = new FixedLocationSource("Test network", FixKind.Network);
            network.Set(Launch, 2000);
            _app.Session.AddLocationSource(network);
            yield return Until(() => _app.Session.Estimate.HasPosition, 2f, "the approximate position");
            _app.RecentredForTests(); // what a phone's AR session does as it starts
            yield return null;
            yield return null;
            Assert.IsTrue(_app.Session.Estimate.HasPosition, "the next approximate position is 10 minutes away");

            yield return Press("Aim at a place");
            yield return Press("I face north");
            yield return Until(() => _app.Ui.Panel.Body.text.Contains("labels can sit off their places. Allow precise location in the system settings."), 2f,
                               "how to get better labels");
            AssertClearAndOnScreen("Home with an approximate position");
        }

        // ---- Helpers -----------------------------------------------------------------------------------------------

        /// Places 500 m to 1 km away, each in its own direction, nearest first.
        private static List<Place> Places(int count)
        {
            var frame = new EnuFrame(Launch.LatitudeDeg, Launch.LongitudeDeg);
            var all = new[]
            {
                ("North Tower", 0.0, 500.0), ("East Pier", 600.0, 0.0), ("South Gate", 0.0, -700.0),
                ("West Mill", -800.0, 0.0), ("Far Hill", 640.0, 640.0), ("Old Fort", -710.0, -710.0),
            };
            return all.Take(count).Select((p, i) =>
            {
                GeoPoint at = frame.ToGeodetic(p.Item2, p.Item3, 0);
                return new Place("phone_" + i, p.Item1, PlaceSource.Wikipedia, PlaceCategories.Wikipedia, at.LatitudeDeg, at.LongitudeDeg);
            }).ToList();
        }

        private IEnumerator StartOnAPhone(int placeCount)
        {
            _settings.SetString("Companion.Compass.Position",
                Launch.LatitudeDeg.ToString("R", CultureInfo.InvariantCulture) + "," + Launch.LongitudeDeg.ToString("R", CultureInfo.InvariantCulture) + ",20");
            QuestInputDriver.BuildRig(CompanionDevice.AndroidPhone, out _root);
            Assert.IsNotNull(CompanionRig.Instance.Camera, "the phone rig has a camera");
            _screen = new RenderTexture(1080, 2400, 24) { name = "Phone screen for tests 1080x2400" };
            _screen.Create();
            CompanionRig.Instance.Camera.targetTexture = _screen;

            _compass = ScriptableObject.CreateInstance<CompassSettings>();
            _compass.wikipedia = false;
            _compass.openStreetMap = false;
            _compass.memories = false;
            _compass.endpoints = ServiceEndpoints.CreateEmpty();
            _app = _root.AddComponent<CompassApp>();
            _app.settings = _compass;
            yield return Until(() => Find("Settings") != null && _app.Session != null && _app.Session.Estimate.HasPosition, 5f,
                               "Compass's home screen with the launch position");
            if (placeCount > 0) _app.Feed.Put("Test", Places(placeCount));
            yield return null;
            yield return null; // the panel places itself in front of the viewer in LateUpdate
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
            Assert.IsNotNull(button, name + " is not on the card (" + _app.Ui.Panel.Title.text + ")");
            yield return Press(button);
        }

        private static IEnumerator Press(Button button)
        {
            Assert.IsTrue(button.IsInteractable(), button.name + " is not interactable");
            button.onClick.Invoke();
            yield return null;
            yield return null; // Compass rebuilds a screen's buttons; the old ones go at the end of the frame
        }

        private List<Button> ListButtons() =>
            _app.Ui.List.Cast<Transform>().Select(t => t.GetComponent<Button>()).Where(b => b != null && b.gameObject.activeInHierarchy).ToList();

        private List<Button> ActionButtons() =>
            _app.Ui.Actions.Cast<Transform>().Select(t => t.GetComponent<Button>()).Where(b => b != null && b.gameObject.activeInHierarchy).ToList();

        /// Where a UI element is on the phone's screen, in pixels from the lower left, a hair inside its edges.
        private Rect ScreenRect(RectTransform rect)
        {
            Camera camera = CompanionRig.Instance.Camera;
            var corners = new Vector3[4];
            rect.GetWorldCorners(corners);
            Vector2 min = new Vector2(float.MaxValue, float.MaxValue), max = new Vector2(float.MinValue, float.MinValue);
            foreach (Vector3 corner in corners)
            {
                Vector2 p = RectTransformUtility.WorldToScreenPoint(camera, corner);
                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
            }
            return Rect.MinMaxRect(min.x + 0.5f, min.y + 0.5f, max.x - 0.5f, max.y - 0.5f);
        }

        /// On the phone's screen: no button of the list is under another or under an action, and every button is on screen.
        private void AssertClearAndOnScreen(string screenName)
        {
            Canvas.ForceUpdateCanvases();
            Camera camera = CompanionRig.Instance.Camera;
            var screen = new Rect(0, 0, camera.pixelWidth, camera.pixelHeight);
            Assert.AreEqual(1080, (int)screen.width, "the phone's screen");
            List<(string name, Rect rect)> list = ListButtons().Select(b => (b.name, ScreenRect((RectTransform)b.transform))).ToList();
            List<(string name, Rect rect)> actions = ActionButtons().Select(b => (b.name, ScreenRect((RectTransform)b.transform))).ToList();
            string where = screenName + " (camera " + camera.fieldOfView.ToString("0", CultureInfo.InvariantCulture) + "° tall, card " +
                           ScreenRect((RectTransform)_app.Ui.Panel.Canvas.transform) + ")";
            foreach (var (name, rect) in list.Concat(actions))
            {
                Assert.IsTrue(screen.Contains(rect.min) && screen.Contains(rect.max), name + " " + rect + " is on the screen, " + where);
            }
            for (int i = 0; i < list.Count; i++)
            {
                foreach (var action in actions)
                    Assert.IsFalse(list[i].rect.Overlaps(action.rect), list[i].name + " is clear of " + action.name + ", " + where);
                for (int j = i + 1; j < list.Count; j++)
                    Assert.IsFalse(list[i].rect.Overlaps(list[j].rect), list[i].name + " is clear of " + list[j].name + ", " + where);
            }
        }
    }
}

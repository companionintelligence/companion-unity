using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Companion.Core.Auth;
using Companion.Core.Devices;
using Companion.Core.Net;
using Companion.Core.Settings;
using Companion.Core.Tests.PlayMode;
using Companion.Core.UI;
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
            PhoneSystem.Reset();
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
            GeoWeb.TransportForTests = null;
            CompassApp.OpenLocationSettings = LocationSettings.Open;
            CompassApp.PortalTransportForTests = null;
            PhoneSystem.Reset();
            CompassApp.ApproximateLocationOnly = _approximateOnly;
            ThirdPartyNotices.TextForTests = null;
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
        public IEnumerator OnAPhoneWithoutACameraPicture_NothingToAimAtIsOffered_AndHomeSaysWhy()
        {
            yield return StartOnAPhone(placeCount: 4);
            Assert.IsNotNull(Find("Aim at the sun"));
            yield return Press("Aim at a place");

            bool allowed = false;
            var asked = new List<Action<bool>>();
            int opened = 0;
            PhoneSystem.CameraAllowed = () => allowed;
            PhoneSystem.AskForCamera = asked.Add;
            CompassApp.OpenLocationSettings = () => { opened++; return true; };
            yield return Until(() => Find("Allow camera") != null, 2f, "Home, in place of aiming without a view");
            Assert.AreEqual("Companion Compass", _app.Ui.Panel.Title.text);
            StringAssert.Contains("Without the camera you cannot see your surroundings here, so aiming is not offered.", _app.Ui.Panel.Body.text);
            Assert.IsNull(Find("Aim at a place"));
            Assert.IsNull(Find("Aim at the sun"));
            AssertClearAndOnScreen("Home without the camera");

            yield return Press("I face north");
            _app.TypedSearchForTests("north tower");
            yield return null;
            yield return Press(ListButtons()[0]);
            Assert.AreEqual("North Tower", _app.Ui.Panel.Title.text);
            Assert.IsNull(Find("Aim here"));
            yield return Press("Back");
            yield return Press("Back");

            yield return Press("Allow camera");
            Assert.AreEqual(1, asked.Count, "Android's own question");
            yield return new WaitForSecondsRealtime(0.5f);
            asked[0](false);
            Assert.AreEqual(0, opened, "a refusal is an answer");
            yield return Press("Allow camera");
            Assert.AreEqual(1, asked.Count);
            Assert.AreEqual(1, opened, "Android does not ask for ever: the settings are the other way");
            allowed = true;
            yield return Until(() => Find("Aim at a place") != null && Find("Aim at the sun") != null, 2f, "aiming, with the camera");
            StringAssert.DoesNotContain("camera", _app.Ui.Panel.Body.text);
        }

        [UnityTest]
        public IEnumerator OnAPhoneWithoutAr_HomeSaysThatLabelsDoNotFollowSteps()
        {
            yield return StartOnAPhone(placeCount: 4);
            StringAssert.DoesNotContain("AR", _app.Ui.Panel.Body.text);
            // As the start-up check leaves it on a phone without ARCore. In the Editor it would start this computer's camera.
            typeof(PhoneTrackingFallback).GetMethod("SetModeForTests", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(CompanionRig.Instance.Fallback, new object[] { PhoneTrackingFallback.Mode.ThreeDof, "AR tracking unavailable (None)" });
            yield return Until(() => _app.Ui.Panel.Body.text.Contains("No AR on this phone: labels turn with it, but do not follow your steps."), 2f, "why");
            StringAssert.Contains("There is no camera picture here, so you cannot aim at a place or the sun.", _app.Ui.Panel.Body.text);
            Assert.IsNull(Find("Aim at a place"));
            Assert.IsNull(Find("Allow camera"), "it is allowed");
            Text body = _app.Ui.Panel.Body;
            Assert.LessOrEqual(body.preferredHeight, body.rectTransform.rect.height + 1f, "the text is cut off:\n" + body.text);
            AssertClearAndOnScreen("Home without AR");
        }

        [UnityTest]
        public IEnumerator OnAPhone_AndroidsBack_ClosesOnePageAtATime_AndLeavesFromHome()
        {
            int left = 0;
            PhoneSystem.Leave = () => left++;
            Keyboard keys = InputSystem.AddDevice<Keyboard>(); // Unity reports Android's Back as the Escape key
            IEnumerator Back()
            {
                Press(keys.escapeKey);
                yield return null;
                Release(keys.escapeKey);
                yield return null;
            }
            yield return StartOnAPhone(placeCount: 4);

            yield return Press("Filters");
            yield return Press("Sources");
            string sources = _app.Ui.Panel.Title.text;
            yield return Back();
            Assert.AreNotEqual(sources, _app.Ui.Panel.Title.text);
            Assert.AreNotEqual("Companion Compass", _app.Ui.Panel.Title.text, "one step, not two");
            yield return Back();
            Assert.AreEqual("Companion Compass", _app.Ui.Panel.Title.text);

            yield return Press("Settings");
            yield return Press(LicencesPage.Title);
            yield return Back();
            Assert.AreEqual("Settings", _app.Ui.Panel.Title.text);
            yield return Back();
            Assert.AreEqual("Companion Compass", _app.Ui.Panel.Title.text);

            yield return Press("Aim at a place");
            yield return Press(ListButtons()[0]);
            yield return Back(); // Cancel, on a page that has no Back
            Assert.AreEqual("Companion Compass", _app.Ui.Panel.Title.text);

            yield return Press("Position");
            _app.Ui.Minimised = true;
            yield return Back();
            Assert.IsFalse(_app.Ui.Minimised);
            Assert.AreEqual("Your position", _app.Ui.Panel.Title.text);
            yield return Back();
            Assert.AreEqual(0, left);
            yield return Back();
            Assert.AreEqual(1, left, "Home is the first page");
        }

        [UnityTest]
        public IEnumerator OnAPhone_TheVeryFirstBack_Counts()
        {
            yield return StartOnAPhone(placeCount: 0);
            yield return Press("Settings");
            // Unity adds Android's keyboard with its first key, and Back goes down and up at once.
            Keyboard keys = InputSystem.AddDevice<Keyboard>();
            Press(keys.escapeKey, queueEventOnly: true);
            Release(keys.escapeKey, queueEventOnly: true);
            yield return null;
            yield return null;
            Assert.AreEqual("Companion Compass", _app.Ui.Panel.Title.text);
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
        public IEnumerator OnAPhone_NothingGoesToWikipediaOrOpenStreetMap_BeforeThePersonIsTold()
        {
            var web = new Recorder();
            GeoWeb.TransportForTests = web;
            _settings.SetString("Companion.Compass.Position", "37.804712,-122.443456,20");
            yield return StartWith(publicServices: true, "Continue");
            Assert.IsTrue(_app.Session.Estimate.HasPosition, "a position is known");
            yield return new WaitForSecondsRealtime(1.2f);
            Assert.IsEmpty(web.Asked, "nothing is sent before the notice is answered");
            string notice = _app.Ui.Panel.Body.text;
            StringAssert.Contains("sends your position, rounded to about 100 m, to Wikipedia and an OpenStreetMap service (overpass-api.de)", notice);
            StringAssert.Contains("again after 500 m or 15 minutes, and sooner when a service did not answer.", notice, "a failed source is asked again before that");
            StringAssert.Contains("Filters > Sources", notice);
            AssertClearAndOnScreen("the places notice");
            Text body = _app.Ui.Panel.Body;
            Assert.LessOrEqual(body.preferredHeight, body.rectTransform.rect.height + 1f, "the text is cut off:\n" + notice);
            Assert.AreEqual(2, ListButtons().Count, "a switch for each service");

            yield return Press("Continue");
            Assert.AreEqual("Companion Compass", _app.Ui.Panel.Title.text);
            yield return Until(() => web.Asked.Count >= 4, 5f, "Wikipedia and the three OpenStreetMap queries");
            Assert.AreEqual(1, web.Asked.Count(a => a.Contains("en.wikipedia.org") && a.Contains("gscoord=37.805%7C-122.443&")), string.Join("\n", web.Asked));
            Assert.AreEqual(3, web.Asked.Count(a => a.Contains("overpass-api.de") && a.Contains(",37.805,-122.443)")), string.Join("\n", web.Asked));
            Assert.IsEmpty(web.Asked.Where(a => a.Contains("37.8047") || a.Contains("122.4434")), "the exact position goes to neither");

            // Told once: the next start goes straight to Home.
            UnityEngine.Object.DestroyImmediate(_root);
            yield return StartWith(publicServices: true, "Settings");
            Assert.AreEqual("Companion Compass", _app.Ui.Panel.Title.text);
        }

        [UnityTest]
        public IEnumerator OnAPhone_AServiceTurnedOffInTheNotice_IsNeverAsked()
        {
            var web = new Recorder();
            GeoWeb.TransportForTests = web;
            _settings.SetString("Companion.Compass.Position", "37.804712,-122.443456,20");
            yield return StartWith(publicServices: true, "Continue");
            yield return Press("OpenStreetMap");
            yield return Press("Continue");
            yield return Until(() => web.Asked.Count > 0, 5f, "Wikipedia");
            yield return new WaitForSecondsRealtime(0.5f);
            Assert.AreEqual(1, web.Asked.Count, string.Join("\n", web.Asked));
            StringAssert.Contains("en.wikipedia.org", web.Asked[0]);
            Assert.IsFalse(_app.Filters.Has(CompassFilters.Source.OsmNature) || _app.Filters.Has(CompassFilters.Source.OsmInfrastructure) ||
                           _app.Filters.Has(CompassFilters.Source.OsmBuildings), "the same switches as in Filters");
            Assert.IsNotNull(_settings.GetString(CompassFilters.SourcesKey), "and kept");
        }

        [UnityTest]
        public IEnumerator OnAPhone_WikipediaTurnedOffLater_IsNotAskedForAPictureEither()
        {
            var web = new Recorder { Articles = "[{\"pageid\":7,\"title\":\"Fort Mason\",\"lat\":37.8051,\"lon\":-122.4431}]" };
            GeoWeb.TransportForTests = web;
            _settings.SetString("Companion.Compass.Position", "37.804712,-122.443456,20");
            yield return StartWith(publicServices: true, "Continue");
            yield return Press("Continue");
            yield return Until(() => web.Asked.Count >= 4 && _app.Feed.Places().Any(p => p.Source == PlaceSource.Wikipedia), 5f, "the article near here");
            _app.Filters.Set(false, CompassFilters.Source.Wikipedia); // what the switch in Filters > Sources does
            yield return new WaitForSecondsRealtime(0.5f);
            web.Asked.Clear();

            // Search still finds what the feed already had: neither its card nor "Photos here" may ask for its picture.
            yield return Press("History"); // off Home, which draws itself again as the compass moves
            _app.Search.ShowCard(_app.Feed.Places().First(p => p.Source == PlaceSource.Wikipedia), () => { });
            yield return new WaitForSecondsRealtime(0.5f);
            Assert.AreEqual("Fort Mason", _app.Ui.Panel.Title.text);
            Assert.IsNull(Find("Photos"), "there is none to show");
            _app.History.ShowPhotosHere();
            yield return new WaitForSecondsRealtime(0.5f);
            StringAssert.EndsWith("and Wikipedia is off.", _app.Ui.Panel.Body.text);
            Assert.IsEmpty(web.Asked.Where(a => a.Contains("wikipedia.org")), string.Join("\n", web.Asked));
        }

        [UnityTest]
        public IEnumerator OnAPhone_StartedWithoutANetwork_HomeSaysSo_AndPlacesLoadWhenItIsBack()
        {
            bool online = false;
            var web = new Recorder { Offline = true, Articles = "[{\"pageid\":7,\"title\":\"Fort Mason\",\"lat\":37.8051,\"lon\":-122.4431}]" };
            GeoWeb.TransportForTests = web;
            PhoneSystem.Online = () => online;
            _settings.SetString("Companion.Compass.Position", "37.804712,-122.443456,20");
            yield return StartWith(publicServices: true, "Continue");
            yield return Press("Continue");
            yield return Until(() => web.Asked.Count > 0 && !_app.Feed.IsRefreshing, 5f, "the refresh that fails");
            yield return Press("Aim at a place");
            yield return Press("I face north");
            yield return Until(() => _app.Ui.Panel.Body.text.Contains("No places: there is no internet connection."), 2f, "why there are none");
            int before = web.Asked.Count;
            yield return new WaitForSecondsRealtime(1f);
            Assert.AreEqual(before, web.Asked.Count, "nothing to ask without a network");

            online = true; // the network is back a little before addresses resolve
            yield return Until(() => web.Asked.Count > before && !_app.Feed.IsRefreshing, 3f, "a try at once, without a press");
            web.Offline = false;
            yield return Until(() => _app.Feed.Places().Any(p => p.Name == "Fort Mason"), 8f, "the places, soon after");
            yield return Until(() => !_app.Ui.Panel.Body.text.Contains("No places"), 2f, "Home without the reason");
        }

        [UnityTest]
        public IEnumerator OnAPhone_ARefusedLocation_IsSaidOnHome_AndStartsOnceItIsAllowed()
        {
            yield return StartWith(publicServices: false, "Settings");
            StringAssert.Contains("Waiting for your position.", _app.Ui.Panel.Body.text);

            // Android asks for two permissions in one dialog and answers each.
            bool allowed = false;
            int begun = 0, opened = 0;
            var dialogs = new List<Action>();
            var source = new AndroidLocationSource(() => allowed, dialogs.Add, () => begun++);
            CompassApp.OpenLocationSettings = () => { opened++; return true; };
            _app.Session.AddLocationSource(source);
            Assert.AreEqual(1, dialogs.Count);
            dialogs[0]();
            dialogs[0]();
            Assert.AreEqual("location permission refused", source.Status);
            yield return Until(() => Find("Location settings") != null, 2f, "the way to the settings");
            StringAssert.Contains("Location is off for Compass. Allow it in the system settings", _app.Ui.Panel.Body.text);
            AssertClearAndOnScreen("Home without location");

            yield return Press("Location settings");
            Assert.AreEqual(1, opened);
            _app.Session.SendMessage("OnApplicationPause", false);
            Assert.AreEqual(1, dialogs.Count, "coming back does not ask again");
            Assert.AreEqual(0, begun);

            allowed = true;
            _app.Session.SendMessage("OnApplicationPause", false);
            Assert.AreEqual(1, begun, "allowed in the settings, it starts on coming back");
            _app.Session.SendMessage("OnApplicationFocus", true);
            dialogs[0]();
            dialogs[0]();
            Assert.AreEqual(1, begun, "once, not once per permission or per return");
            yield return Until(() => Find("Location settings") == null, 2f, "Home without the settings button");
            StringAssert.Contains("Waiting for your position.", _app.Ui.Panel.Body.text);
        }

        [UnityTest]
        public IEnumerator OnAPhone_LocationSwitchedOffForTheWholePhone_IsNamed()
        {
            bool off = true;
            int opened = 0;
            CompassApp.ApproximateLocationOnly = () => true;
            PhoneSystem.LocationSwitchedOff = () => off;
            PhoneSystem.OpenLocationSwitch = () => { opened++; return true; };
            yield return StartWith(publicServices: false, "Location settings");
            StringAssert.Contains("Location is switched off for the whole phone.", _app.Ui.Panel.Body.text);
            StringAssert.DoesNotContain("approximate", _app.Ui.Panel.Body.text, "that is not the reason");
            AssertClearAndOnScreen("Home with location switched off");
            yield return Press("Location settings");
            Assert.AreEqual(1, opened, "the phone's switch, not the app's permissions");
            off = false;
            yield return Until(() => Find("Location settings") == null, 2f, "Home once it is switched on");
        }

        [UnityTest]
        public IEnumerator OnAPhone_TheLocationQuestion_WaitsForTheAnswerToTheNotice()
        {
            yield return StartWith(publicServices: true, "Continue");
            Assert.IsFalse(_app.Session.LocationSources.Any(s => s is AndroidLocationSource), "it asks as soon as it starts");
            _app.Filters.Set(false, CompassFilters.Source.Wikipedia, CompassFilters.Source.OsmNature, CompassFilters.Source.OsmInfrastructure,
                             CompassFilters.Source.OsmBuildings);
            yield return Press("Continue");
            Assert.AreEqual(1, _app.Session.LocationSources.Count(s => s is AndroidLocationSource));
        }

        [UnityTest]
        public IEnumerator OnAPhone_PositionsAreNotAskedFor_WhileAnotherAppIsInFront()
        {
            yield return StartWith(publicServices: false, "Settings");
            int begun = 0, asked = 0;
            var source = new AndroidLocationSource(() => true, _ => asked++, () => begun++);
            _app.Session.AddLocationSource(source);
            Assert.AreEqual(1, begun);
            _app.SendMessage("OnApplicationPause", true);
            Assert.AreEqual("stopped", source.Status);
            _app.SendMessage("OnApplicationPause", false);
            Assert.AreEqual(2, begun, "it starts again on coming back");
            _app.SendMessage("OnApplicationPause", false);
            Assert.AreEqual(2, begun, "once");
            Assert.AreEqual(0, asked);
        }

        [UnityTest]
        public IEnumerator OnAPhone_AimAtAPlace_SaysThatThePositionIsTooRough()
        {
            yield return StartOnAPhone(placeCount: 4);
            _app.Session.SetManualPosition(Launch, 2000);
            yield return null;
            yield return Press("Aim at a place");
            Assert.AreEqual(0, ListButtons().Count);
            StringAssert.Contains("Your position is only good to ±2000 m", _app.Ui.Panel.Body.text);
            StringAssert.DoesNotContain("Wait for places to load", _app.Ui.Panel.Body.text, "they are loaded");
            yield return Press("Cancel");

            CompassApp.ApproximateLocationOnly = () => true;
            yield return Press("Aim at a place");
            StringAssert.Contains("Aiming at a place needs your precise location, and only approximate location is allowed.", _app.Ui.Panel.Body.text);
            Assert.IsNotNull(Find("Location settings"));
            AssertClearAndOnScreen("Aim at a place with an approximate position");
        }

        [UnityTest]
        public IEnumerator OnAPhone_SettingsShowsTheLicences()
        {
            ThirdPartyNotices.TextForTests = "==== Astronomy Engine\n\nMIT License\n\nCopyright (c) Don Cross\n";
            yield return StartWith(publicServices: false, "Settings");
            yield return Press("Settings");
            AssertClearAndOnScreen("Settings");

            yield return Press(LicencesPage.Title);
            Assert.AreEqual(LicencesPage.Title, _app.Ui.Panel.Title.text);
            Assert.AreEqual("Astronomy Engine\nMIT License\n\nCopyright (c) Don Cross", LicencesShown());
            Assert.IsNull(Find("Memory address"), "in place of Settings");
            Rect card = ScreenRect((RectTransform)_app.Ui.Panel.Canvas.transform), back = ScreenRect((RectTransform)_app.Ui.Licences.BackButton.transform);
            Assert.IsTrue(card.Contains(back.min) && card.Contains(back.max), "Back is on the card");
            _app.Ui.SetStatus(string.Join("\n", Enumerable.Repeat("The sources' status goes on changing behind the page.", 6)));
            yield return null;
            Assert.AreEqual(card, ScreenRect((RectTransform)_app.Ui.Panel.Canvas.transform), "which leaves the card alone");

            yield return Press(LicencesPage.BackName);
            Assert.AreEqual("Settings", _app.Ui.Panel.Title.text);
            Assert.IsNotNull(Find("Memory address"));
            Assert.IsFalse(_app.Ui.Licences.Visible);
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

        [UnityTest]
        public IEnumerator OnAPhone_TheCard_ComesBackIntoTheView_AfterATurnOf30Degrees()
        {
            yield return StartOnAPhone(placeCount: 0);
            Transform head = CompanionRig.Instance.Head;
            CompanionRig.Instance.Camera.GetComponent<UnityEngine.InputSystem.XR.TrackedPoseDriver>().enabled = false;
            foreach (float turn in new[] { 30f, 45f, 15f })
            {
                head.localRotation = Quaternion.Euler(0f, turn, 0f);
                yield return Until(() => Mathf.Abs(ScreenRect((RectTransform)_app.Ui.Panel.Canvas.transform).center.x - 540f) < 30f, 4f,
                                   "the card in the middle, turned to " + turn + "°");
                AssertClearAndOnScreen("Home, turned to " + turn + "°");
            }
        }

        [UnityTest]
        public IEnumerator OnAPhoneHeldSideways_TheCardFillsTheHeight_SoItsButtonsCanBeTapped()
        {
            yield return StartOnAPhone(placeCount: 4);
            RenderTexture upright = _screen;
            float before = ScreenRect((RectTransform)Find("Settings").transform).height;
            _screen = new RenderTexture(2400, 1080, 24) { name = "Phone screen for tests 2400x1080" };
            _screen.Create();
            CompanionRig.Instance.Camera.targetTexture = _screen;
            upright.Release();
            UnityEngine.Object.DestroyImmediate(upright);
            yield return null;
            yield return null;
            foreach (string page in new[] { null, "Position" })
            {
                if (page != null) yield return Press(page);
                yield return null;
                Rect card = ScreenRect((RectTransform)_app.Ui.Panel.Canvas.transform);
                Assert.GreaterOrEqual(card.yMin, 0f, page);
                Assert.LessOrEqual(card.yMax, 1080f, page);
                Assert.Greater(card.height, 850f, page);
            }
            Transform head = CompanionRig.Instance.Head;
            CompanionRig.Instance.Camera.GetComponent<UnityEngine.InputSystem.XR.TrackedPoseDriver>().enabled = false;
            foreach (float tilt in new[] { 12f, 3f, -10f, 35f })
            {
                head.localRotation = Quaternion.Euler(tilt, 0f, 0f);
                yield return null;
                yield return null;
                Rect card = ScreenRect((RectTransform)_app.Ui.Panel.Canvas.transform);
                Assert.GreaterOrEqual(card.yMin, -1f, "tilted by " + tilt + "°");
                Assert.LessOrEqual(card.yMax, 1081f, "tilted by " + tilt + "°");
            }
            head.localRotation = Quaternion.identity;
            yield return null;
            yield return Press("Back");
            float after = ScreenRect((RectTransform)Find("Settings").transform).height;
            Assert.Greater(after, 80f, "a third of an inch or so at 420 dpi was 38 pixels; upright it is " + before);
        }

        [UnityTest]
        public IEnumerator OnAPhone_TheGuideArrow_ShowsOnceTheCardIsPutAway()
        {
            yield return StartOnAPhone(placeCount: 4);
            yield return Press("Aim at a place");
            yield return Press("I face north");
            _app.TypedSearchForTests("north tower");
            yield return null;
            yield return Press(ListButtons()[0]);
            yield return null;
            Assert.IsFalse(_app.Arrow.IsShown, "it covered the card's lower buttons");
            StringAssert.DoesNotContain("arrow below", _app.Ui.Panel.Body.text);
            AssertClearAndOnScreen("a place's card");
            yield return Press("Back");
            yield return Press("Back");
            Assert.IsFalse(_app.Arrow.IsShown, "nor Home's");
            StringAssert.Contains("Heading to North Tower. Put this card away to see the arrow.", _app.Ui.Panel.Body.text);

            _app.TypedSearchForTests("north tower");
            yield return null;
            yield return Press(ListButtons()[0]);
            yield return Press("Show bearing");
            yield return Until(() => _app.Arrow.IsShown, 2f, "the arrow");
            Rect chip = ScreenRect((RectTransform)_app.Ui.Chip.transform);
            Rect label = ScreenRect((RectTransform)GameObject.Find("Guide label").transform);
            Assert.IsTrue(new Rect(0, 0, 1080, 2400).Contains(chip.min) && new Rect(0, 0, 1080, 2400).Contains(chip.max), "the way back is on the screen: " + chip);
            Assert.IsFalse(chip.Overlaps(label), chip + " is clear of the arrow's label " + label);
        }

        [UnityTest]
        public IEnumerator OnAPhone_ALongStatus_IsShortened_AndKeepsTheCredit()
        {
            yield return StartOnAPhone(placeCount: 4);
            StringAssert.DoesNotContain("·\n", _app.Ui.Status.text, "no dot with nothing after it");
            const string credit = "Places from Wikipedia, © OpenStreetMap contributors and your Memory";
            string why = " failed (no server answered: Cannot resolve destination host; Request timeout)";
            _app.Ui.SetStatus("Position ±20 m (set by hand) · north ±20° (aimed) · declination 12.8°E\n0 labels · Memories failed (CI-Server at memory.example.org " +
                              "did not answer in time: Request timeout) · Wikipedia" + why + " · OpenStreetMap nature" + why + ", infrastructure" + why +
                              ", buildings" + why, credit);
            Text status = _app.Ui.Status;
            StringAssert.EndsWith("…\n" + credit, status.text);
            StringAssert.Contains("Memories failed", status.text);
            Assert.LessOrEqual(status.preferredHeight, status.rectTransform.rect.height + 0.5f, "every line fits in the band");
            AssertClearAndOnScreen("Home with a long status");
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
            yield return StartWith(publicServices: false, "Settings");
            yield return Until(() => _app.Session.Estimate.HasPosition, 5f, "the launch position");
            if (placeCount > 0) _app.Feed.Put("Test", Places(placeCount));
            yield return null;
            yield return null; // the panel places itself in front of the viewer in LateUpdate
        }

        /// <summary>Compass on the phone, with the settings as they are, up to the page that has <paramref name="button"/>.</summary>
        private IEnumerator StartWith(bool publicServices, string button)
        {
            QuestInputDriver.BuildRig(CompanionDevice.AndroidPhone, out _root);
            Assert.IsNotNull(CompanionRig.Instance.Camera, "the phone rig has a camera");
            _screen = new RenderTexture(1080, 2400, 24) { name = "Phone screen for tests 1080x2400" };
            _screen.Create();
            CompanionRig.Instance.Camera.targetTexture = _screen;

            _compass = ScriptableObject.CreateInstance<CompassSettings>();
            _compass.wikipedia = publicServices;
            _compass.openStreetMap = publicServices;
            _compass.memories = false;
            _compass.endpoints = ServiceEndpoints.CreateEmpty();
            _app = _root.AddComponent<CompassApp>();
            _app.settings = _compass;
            yield return Until(() => Find(button) != null && _app.Session != null, 5f, "Compass's page with " + button);
            yield return null;
            yield return null; // the panel places itself in front of the viewer in LateUpdate
        }

        /// <summary>Notes what is asked of the network, address and body, and answers with no places.</summary>
        private sealed class Recorder : IHttpTransport
        {
            public readonly List<string> Asked = new List<string>();
            public string Articles = "[]";
            public bool Offline;

            public Task<HttpReply> SendAsync(HttpCall call, CancellationToken cancellationToken = default)
            {
                Asked.Add(call.Url + " " + (call.Body != null ? Encoding.UTF8.GetString(call.Body) : string.Empty));
                if (Offline) return Task.FromResult(new HttpReply { Error = "Cannot resolve destination host" });
                string text = call.Body != null ? "{\"elements\":[]}" : "{\"query\":{\"geosearch\":" + Articles + "}}";
                return Task.FromResult(new HttpReply { Status = 200, Text = text });
            }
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

        private string LicencesShown() =>
            string.Join("\n", _app.Ui.Licences.Scroll.content.GetComponentsInChildren<Text>().Select(t => t.text));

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

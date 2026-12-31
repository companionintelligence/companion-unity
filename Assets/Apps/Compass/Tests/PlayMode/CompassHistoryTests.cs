using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Companion.Core.Auth;
using Companion.Core.Settings;
using Companion.Core.Tests.PlayMode;
using Companion.Geo;
using Companion.Geo.History;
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
    /// History and photos in Compass on a Quest rig, against a mock Companion Memory (<see cref="FakeMemoryServer"/>, in
    /// memory: nothing is sent anywhere): the days, a day's events, an event's card with its thumbnail, "Here, before",
    /// the trail on the ground, the photo viewer with Memory's and Wikipedia's pictures, and the key typed in Settings.
    /// The settings are in memory and the place sources are off. Buttons are pressed through their click events; ray
    /// presses are covered by <see cref="CompassPositionAndNorthTests"/>.
    /// </summary>
    public class CompassHistoryTests : InputTestFixture
    {
        private static readonly GeoPoint Palace = new GeoPoint(37.8029, -122.4484);

        private MemorySettingsStore _settings;
        private FakeMemoryServer _server;
        private GameObject _root;
        private CompassSettings _compass;
        private CompassApp _app;
        private readonly List<string> _logs = new List<string>();
        private readonly List<string> _opened = new List<string>();

        public override void Setup()
        {
            base.Setup();
            _settings = new MemorySettingsStore();
            ConfigOverrides.Store = _settings;
            ConfigOverrides.EnvironmentReader = _ => null;
            CompassApp.PortalTransportForTests = new FakePortal();
            _server = new FakeMemoryServer();
            GeoWeb.TransportForTests = _server;
            PhotoViewer.OpenUrl = url => _opened.Add(url);
            _logs.Clear();
            _opened.Clear();
            Application.logMessageReceived += OnLog;
        }

        public override void TearDown()
        {
            Application.logMessageReceived -= OnLog;
            CloseCompass();
            SignInStores.Keychain = null;
            GeoWeb.TransportForTests = null;
            PhotoViewer.OpenUrl = Application.OpenURL;
            CompassApp.PortalTransportForTests = null;
            ConfigOverrides.ResetToDefaults();
            base.TearDown();
        }

        /// The app ends; what it kept on the device stays.
        private void CloseCompass()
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
        }

        private void OnLog(string message, string stack, LogType type) => _logs.Add(message + "\n" + stack);

        // ---- The flows ---------------------------------------------------------------------------------------------

        [UnityTest]
        public IEnumerator AKeyTypedInSettings_IsKept_UsedAtOnce_AndNeverShownOrLogged()
        {
            yield return StartCompass(withKey: false);
            yield return Press("Settings");
            StringAssert.Contains("Memory address: memory.example.org (set in Settings)", Body());
            StringAssert.Contains("Memory key: none set", Body());
            StringAssert.Contains("Sign in to see your history, or use a read-only Memory key and address.", Body(),
                "no claim of a key that is missing (F10)");

            yield return Press("Memory key");
            if (!SystemKeyboard.IsSupported) StringAssert.Contains("no system keyboard here: give the key at launch", Body());
            // What the headset's keyboard would hand back.
            _app.TypedMemoryKeyForTests("  " + FakeMemoryServer.Key + " ");
            yield return null;
            Assert.AreEqual(FakeMemoryServer.Key, _settings.GetString(CompassApp.MemoryKeyPrefsKey), "kept in the shared settings store");
            Assert.AreEqual(FakeMemoryServer.Key, _app.Memory.ApiKey, "and used at once");
            StringAssert.Contains("Memory key saved.", Body());
            StringAssert.Contains("Memory key: set in Settings", Body());

            yield return Press("Back");
            yield return Press("History");
            yield return Until(() => ListButtons().Count > 0, 5f, "the days, asked with the new key");
            FakeMemoryServer.Request days = _server.Operations("CompanionCompassActivityDays").Single();
            Assert.AreEqual(FakeMemoryServer.Key, days.Header("x-api-key"));

            yield return Press("Back");
            yield return Press("Settings");
            StringAssert.DoesNotContain(FakeMemoryServer.Key, Body(), "the key is never shown");
            foreach (string log in _logs) StringAssert.DoesNotContain(FakeMemoryServer.Key, log, "the key is never logged");

            _app.TypedMemoryKeyForTests("");
            yield return null;
            Assert.IsNull(_settings.GetString(CompassApp.MemoryKeyPrefsKey), "an empty key removes it");
            Assert.IsFalse(_app.Memory.IsConfigured);
            StringAssert.Contains("The Memory key is removed.", Body());
        }

        [UnityTest]
        public IEnumerator OnAPhone_TheKeyIsKeptWithTheSignIn_NotInPlayerPrefs([Values(true, false)] bool keptByAnOlderVersion)
        {
            // A stand-in for the iPhone's Keychain or the Android Keystore. The version before kept the key in PlayerPrefs,
            // which an iPhone's backups carry to other phones as plain text.
            var keychain = new MemoryKeychain();
            SignInStores.Keychain = keychain;
            yield return StartCompass(withKey: keptByAnOlderVersion);
            if (!keptByAnOlderVersion) _app.TypedMemoryKeyForTests(FakeMemoryServer.Key);
            yield return Until(() => _app.Memory.ApiKey == FakeMemoryServer.Key, 5f, "the key to be used");
            AssertNoKeyInPlayerPrefs();

            CloseCompass();
            yield return StartCompass(withKey: false);
            yield return Until(() => _app.Memory.ApiKey == FakeMemoryServer.Key, 5f, "the key at the next start");
            yield return Press("Settings");
            StringAssert.Contains("Memory key: set in Settings", Body());
            AssertNoKeyInPlayerPrefs();

            _app.TypedMemoryKeyForTests("");
            yield return null;
            CollectionAssert.IsEmpty(keychain.Items, "an empty key removes it");
            CloseCompass();
            yield return StartCompass(withKey: false);
            yield return Press("Settings");
            StringAssert.Contains("Memory key: none set", Body());
        }

        private void AssertNoKeyInPlayerPrefs()
        {
            foreach (string key in _settings.Keys) StringAssert.DoesNotContain(FakeMemoryServer.Key, _settings.GetString(key), key);
        }

        [UnityTest]
        public IEnumerator AnAddressTypedInSettings_IsChecked_AndKept()
        {
            yield return StartCompass(withKey: true, withAddress: false);
            yield return Press("Settings");
            StringAssert.Contains("Memory address: none set", Body());
            _app.TypedMemoryAddressForTests("not an address at all");
            yield return null;
            StringAssert.Contains("Not an address", Body());
            Assert.IsNull(_settings.GetString(CompassApp.MemoryUrlPrefsKey));
            _app.TypedMemoryAddressForTests("https://memory.example.org/graphql");
            yield return null;
            Assert.AreEqual("https://memory.example.org", _settings.GetString(CompassApp.MemoryUrlPrefsKey), "kept without /graphql");
            StringAssert.Contains("Memory address: memory.example.org (set in Settings)", Body());
            Assert.IsFalse(_app.Memory.IsConfigured, "an unbound saved key cannot follow a newly typed address");
            _app.TypedMemoryKeyForTests(FakeMemoryServer.Key);
            Assert.IsTrue(_app.Memory.IsConfigured);
            _app.TypedMemoryAddressForTests("https://other.example.org");
            Assert.IsFalse(_app.Memory.IsConfigured, "a key cannot follow an address change");
        }

        [UnityTest]
        public IEnumerator History_ListsTheDays_ADayListsItsPlaces_InTimeOrder_AndAnEventShowsItsCard()
        {
            yield return StartCompass();
            yield return Press("History");
            yield return Until(() => ListButtons().Count > 0, 5f, "the days");
            List<string> days = ListButtons().Select(b => b.name).ToList();
            Assert.AreEqual(FakeMemoryServer.Days.Length, days.Count, "every day with events in the last 30");
            Assert.AreEqual(DateTime.Today.ToString("ddd d MMM", CultureInfo.InvariantCulture) + " · 6 events", days[0], "newest first");
            FakeMemoryServer.Request asked = _server.Operations("CompanionCompassActivityDays").Single();
            Assert.AreEqual(DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), asked.Variables["end"].AsString());
            Assert.AreEqual(DateTime.Today.AddDays(-29).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), asked.Variables["start"].AsString());

            yield return Press(ListButtons()[0]);
            yield return Until(() => ListButtons().Count > 0, 5f, "the day's events");
            Assert.AreEqual(DateTime.Today.ToString("dddd d MMMM yyyy", CultureInfo.InvariantCulture), Title());
            StringAssert.Contains("5 events with a place, in time order.", Body());
            List<string> times = ListButtons().Select(b => b.name.Substring(0, 5)).ToList();
            CollectionAssert.AreEqual(times.OrderBy(t => t, StringComparer.Ordinal).ToList(), times, "in time order");
            FakeMemoryServer.Request events = _server.Operations("CompanionCompassEvents").Single();
            Assert.IsTrue(events.Variables["input"]["hasLocation"].AsBool());
            Assert.AreEqual("asc", events.Variables["input"]["sortOrder"].AsString());
            Assert.AreEqual(CiIso(DateTime.Today.ToUniversalTime()), events.Variables["input"]["startTime"].AsString(), "from local midnight");

            yield return Press(ListButtons()[0]);
            StringAssert.StartsWith("Photo at Palace of Fine Arts", Title());
            StringAssert.Contains("When: " + DateTime.Today.ToString("dddd d MMMM yyyy", CultureInfo.InvariantCulture) + ", 08:00", Body());
            StringAssert.Contains("Where: Palace of Fine Arts (", Body());
            StringAssert.Contains("Source: synthetic-photos · photo", Body());
            yield return Until(() => _app.Ui.Picture.texture != null, 5f, "the thumbnail");
            Texture thumbnail = _app.Ui.Picture.texture;
            Assert.LessOrEqual(Mathf.Max(thumbnail.width, thumbnail.height), CompassMedia.ThumbnailPixels, "a card's picture is at most 256 px");

            FakeMemoryServer.Request photo = _server.StaticRequests().Single();
            StringAssert.StartsWith(FakeMemoryServer.Origin + "/static/photos/", photo.Url, "from the origin's /static, not /api");
            Assert.IsNull(photo.Header("Authorization"), "no credentials to /static");
            Assert.IsNull(photo.Header("x-api-key"), "not even the key");

            yield return Press("Back");
            Assert.AreEqual(DateTime.Today.ToString("dddd d MMMM yyyy", CultureInfo.InvariantCulture), Title(), "back to the day");
            Assert.AreEqual(1, _server.Operations("CompanionCompassEvents").Count, "the day is kept, not asked again");
        }

        [UnityTest]
        public IEnumerator ADayWithMoreThanAPage_IsReadAPageAtATime()
        {
            yield return StartCompass();
            yield return Press("History");
            yield return Until(() => ListButtons().Count > 0, 5f, "the days");
            yield return Press(ListButtons().First(b => b.name.EndsWith("· 40 events", StringComparison.Ordinal)));
            yield return Until(() => ListButtons().Count > 0, 5f, "the first page");
            StringAssert.Contains("30 events so far with a place", Body());
            for (int i = 0; i < 3; i++) yield return Press("Later");
            Assert.IsNull(Find("Later"), "the last page of the 30 asked");
            yield return Press("More");
            yield return Until(() => _server.Operations("CompanionCompassEvents").Count == 2 && Body().Contains("40 events with a place"), 5f, "the next page");
            Assert.AreEqual("offset-30", _server.Operations("CompanionCompassEvents")[1].Variables["input"]["after"].AsString(), "Memory's cursor");
            Assert.IsNull(Find("More"), "nothing more to ask");
        }

        [UnityTest]
        public IEnumerator APhoto_IsReSignedOnceItsLinkIsFiveMinutesOld_AndShownInTheViewer()
        {
            yield return StartCompass();
            yield return OpenTodaysFirstEvent();
            yield return Until(() => _app.Ui.Picture.texture != null, 5f, "the thumbnail");
            Assert.AreEqual(0, _server.Operations("CompanionCompassRefreshMedia").Count, "a fresh link is used as it is");

            _server.NowUtc = _server.NowUtc.AddMinutes(6);
            yield return Press("Photos");
            StringAssert.StartsWith("Photos · 1 of 4", Title(), "the day's four pictures, from this one");
            yield return Until(() => _app.Ui.Picture.texture != null && !_app.Ui.Caption.text.StartsWith("Loading", StringComparison.Ordinal), 5f, "the photo");
            Assert.AreEqual(1, _server.Operations("CompanionCompassRefreshMedia").Count, "re-signed before use");
            FakeMemoryServer.Request refresh = _server.Operations("CompanionCompassRefreshMedia")[0];
            FakeMemoryServer.Request fetched = _server.StaticRequests().Last();
            Assert.Greater(_server.Requests.IndexOf(fetched), _server.Requests.IndexOf(refresh), "fetched after the re-signing");
            Assert.AreNotEqual(refresh.Variables["urls"][0].AsString().Split('?')[1], fetched.Query.TrimStart('?'), "with the new signature");
            Assert.LessOrEqual(Mathf.Max(_app.Ui.Picture.texture.width, _app.Ui.Picture.texture.height), CompassMedia.ViewerPixels);
            StringAssert.StartsWith("From your Memory · synthetic-photos", _app.Ui.Caption.text, "its source line");

            yield return Press("Next");
            StringAssert.StartsWith("Photos · 2 of 4", Title());
            yield return Press("Previous");
            yield return Press("Previous");
            StringAssert.StartsWith("Photos · 4 of 4", Title(), "round to the last");
            yield return Press("Back");
            StringAssert.StartsWith("Photo at Palace of Fine Arts", Title(), "back to the card");
        }

        [UnityTest]
        public IEnumerator TheTrailOfADay_IsAtMost2000Points_OnTheGround_WithItsPlacesAsPins()
        {
            yield return StartCompass();
            yield return FaceNorth();
            yield return Press("History");
            yield return Until(() => ListButtons().Count > 0, 5f, "the days");
            yield return Press(ListButtons()[0]);
            yield return Until(() => ListButtons().Count > 0, 5f, "the day's events");
            yield return Press("Trail of the day");
            TrailRibbon ribbon = _app.History.Ribbon;
            yield return Until(() => ribbon.IsShown && Body().Contains("Showing your trail"), 5f, "the trail");

            FakeMemoryServer.Request asked = _server.Operations("CompanionCompassTrail").Single();
            Assert.AreEqual(2000, asked.Variables["input"]["first"].AsInt(), "never more than 2,000 points");
            Assert.AreEqual(1999, asked.Variables["input"]["maxPoints"].AsInt(), "one bucket fewer: Memory's grid can add one");
            Assert.AreEqual(CiIso(DateTime.Today.ToUniversalTime()), asked.Variables["input"]["startTime"].AsString());
            // A day in buckets of 44 s: 1,964 or 1,965 of them, by where the day starts on Memory's grid.
            Assert.LessOrEqual(ribbon.PointCount, 2000);
            Assert.Greater(ribbon.PointCount, 1900);
            Assert.LessOrEqual(ribbon.VertexCount, 2 * 2000);
            Assert.GreaterOrEqual(ribbon.StripCount, 1);
            StringAssert.Contains("Showing your trail for this day: " + ribbon.PointCount.ToString("N0", CultureInfo.InvariantCulture) + " points", Body());
            StringAssert.DoesNotContain("more than one page holds", Body(), "the whole day on its page");
            Assert.IsFalse(_server.Requests.Any(r => r.Path.Contains("/position/range")), "never the unbounded route");

            // On the ground: the floor under the viewer, not at eye level.
            yield return null;
            Renderer drawn = ribbon.GetComponent<MeshRenderer>();
            Assert.IsTrue(drawn.enabled, "drawn once there is a position and north");
            float eye = _app.Session.ContentRoot.InverseTransformPoint(CompanionRigHead().position).y;
            Assert.AreEqual(eye - _app.Session.eyeHeightM + TrailRibbon.LiftM, ribbon.GetComponent<MeshFilter>().sharedMesh.bounds.center.y, 0.05,
                "the ribbon lies on the ground");

            // The day's places are pins.
            yield return new WaitForSecondsRealtime(0.6f);
            List<Place> pins = _app.Feed.Places().Where(p => p.Id.StartsWith("ciserver_event_ev-0-", StringComparison.Ordinal)).ToList();
            Assert.AreEqual(5, pins.Count, "the five events of the day with a place");
            Assert.GreaterOrEqual(UnityEngine.Object.FindObjectsByType<PlaceLabel>(FindObjectsSortMode.None).Count(l => l.Place.Id.StartsWith("ciserver_event_", StringComparison.Ordinal)), 3,
                "labelled in the world");

            yield return Press("Back");
            yield return Press("Trail");
            yield return Press("Hide trail");
            Assert.IsFalse(ribbon.IsShown);
            Assert.AreEqual(0, _app.Feed.Places().Count(p => p.Id.StartsWith("ciserver_event_ev-0-", StringComparison.Ordinal)), "and its pins go");
        }

        [UnityTest]
        public IEnumerator TheLast30DaysTrail_KeepsItsNewestBucket_AndPinsTheNewestEvents()
        {
            yield return StartCompass();
            yield return Press("History");
            yield return Press("Trail");
            yield return Press("Last 30 days");
            TrailRibbon ribbon = _app.History.Ribbon;
            yield return Until(() => ribbon.IsShown && Body().Contains("Showing your trail"), 5f, "the trail");

            // Memory's buckets lie on its own grid, so a window can touch maxPoints + 1 of them. Asked for 2,000 on a page of
            // 2,000, the 30 days came to 2,001 and the newest, where the user is now, was cut (code review, 2026-12-02).
            FakeMemoryServer.Request asked = _server.Operations("CompanionCompassTrail").Single();
            Assert.AreEqual(1999, asked.Variables["input"]["maxPoints"].AsInt());
            Assert.AreEqual(2000, asked.Variables["input"]["first"].AsInt());
            StringAssert.DoesNotContain("more than one page holds", Body(), "the newest bucket is on the page");
            Assert.LessOrEqual(ribbon.PointCount, 2000);
            Assert.Greater(ribbon.PointCount, 1990);

            // The pins are the window's newest events. Its first page in time order pinned the oldest 30: the events of
            // ten days ago and three days ago, and none of yesterday's.
            FakeMemoryServer.Request events = _server.Operations("CompanionCompassEvents").Single();
            Assert.AreEqual("desc", events.Variables["input"]["sortOrder"].AsString(), "newest first");
            Assert.AreEqual(MemoryHistory.PageSize, events.Variables["input"]["first"].AsInt());
            List<string> pinned = _app.Feed.Places().Where(p => p.Id.StartsWith("ciserver_event_", StringComparison.Ordinal)).Select(p => p.Id).ToList();
            Assert.AreEqual(MemoryHistory.PageSize, pinned.Count, "a page of pins");
            Assert.AreEqual(3, pinned.Count(id => id.StartsWith("ciserver_event_ev-1-", StringComparison.Ordinal)), "yesterday's three");
            Assert.AreEqual(0, pinned.Count(id => id.StartsWith("ciserver_event_ev-10-", StringComparison.Ordinal)), "none from ten days ago");
        }

        [UnityTest]
        public IEnumerator ATrailAskedForBeforeThereIsAPosition_IsLaidOutAtTheFirstOne()
        {
            yield return StartCompass(withPosition: false);
            Assert.IsFalse(_app.Session.Estimate.HasPosition, "no position yet");
            yield return Press("History");
            yield return Press("Trail");
            yield return Press("Last 24 hours");
            TrailRibbon ribbon = _app.History.Ribbon;
            yield return Until(() => ribbon.IsShown && Body().Contains("Showing your trail"), 5f, "the trail");
            StringAssert.Contains("It shows once Compass has your position and north.", Body());
            Assert.IsTrue(ribbon.WaitingForPosition, "its points are kept for the first position");
            Assert.AreEqual(0, ribbon.StripCount);
            Assert.AreEqual(0, ribbon.VertexCount);

            // The first fix makes the floating origin without moving it, so OriginMoved never came, and the ribbon stayed
            // empty until the origin next moved, 1 km later (code review, 2026-12-02).
            _app.TypedPositionForTests("37.8029, -122.4484");
            yield return Until(() => _app.Session.Estimate.HasPosition, 5f, "the position");
            yield return null;
            Assert.IsFalse(ribbon.WaitingForPosition);
            Assert.GreaterOrEqual(ribbon.StripCount, 1, "laid out");
            Assert.Greater(ribbon.VertexCount, 0);
        }

        [UnityTest]
        public IEnumerator AnOriginalNoDecoderReads_IsShownByItsPreview_AndTheSourceLineSaysSo()
        {
            _server.OriginalsUndecodable = true;
            yield return StartCompass();
            yield return OpenTodaysFirstEvent();
            yield return Until(() => _app.Ui.Picture.texture != null, 5f, "the thumbnail");
            yield return Press("Photos");
            yield return Until(() => _app.Ui.Picture.texture != null && !_app.Ui.Caption.text.StartsWith("Loading", StringComparison.Ordinal), 5f, "the photo");
            StringAssert.StartsWith("From your Memory · synthetic-photos", _app.Ui.Caption.text);
            StringAssert.EndsWith(" · " + PhotoItem.PreviewNote, _app.Ui.Caption.text, "the preview, said as such");
            StringAssert.DoesNotContain("could not be loaded", _app.Ui.Caption.text);
        }

        [UnityTest]
        public IEnumerator HereBefore_AfterAMove_NeverShowsTheLastPlacesMemories_WhenMemoryFails()
        {
            yield return StartCompass();
            yield return Press("History");
            yield return Press("Here, before");
            yield return Until(() => ListButtons().Count > 0, 5f, "the memories at the Palace");

            // At the Ferry Building, 4.6 km away, with Memory down: the failed ask moved "here" onto the Palace's answer,
            // which then read as memories within 200 m of the Ferry Building, and it was never asked again (code review,
            // 2026-12-02).
            _server.Failing.Add("CompanionCompassHereBefore");
            _app.TypedPositionForTests("37.7955, -122.3937");
            yield return Until(() => _app.Session.DevicePosition.HasValue && Geodesy.HaversineDistanceM(_app.Session.DevicePosition.Value, Palace) > 4000, 5f,
                "the new position");
            yield return Press("Back");
            yield return Press("Here, before");
            yield return Until(() => Body().Contains("Your Memory did not answer"), 5f, "the failure");
            Assert.AreEqual(0, ListButtons().Count, "none of the Palace's memories");
            StringAssert.DoesNotContain("Memories within", Body());
            Assert.AreEqual(2, _server.Operations("CompanionCompassHereBefore").Count);

            // Not asked again by itself where it just failed; Refresh asks.
            yield return Press("Back");
            yield return Press("Here, before");
            StringAssert.Contains("Your Memory did not answer", Body());
            Assert.AreEqual(0, ListButtons().Count);
            Assert.AreEqual(2, _server.Operations("CompanionCompassHereBefore").Count, "not asked again by itself");

            _server.Failing.Remove("CompanionCompassHereBefore");
            yield return Press("Refresh");
            yield return Until(() => ListButtons().Count > 0, 5f, "the memories at the Ferry Building");
            StringAssert.Contains("Memories within " + Geodesy.FormatDistance(200) + " of here", Body());
            Assert.AreEqual(3, _server.Operations("CompanionCompassHereBefore").Count);
            Assert.AreEqual(37.7955, _server.Operations("CompanionCompassHereBefore").Last().Variables["lat"].AsDouble(), 0.001, "asked where the user is");
        }

        [UnityTest]
        public IEnumerator ADayWhosePageFailed_CanBeAskedAgain()
        {
            _server.Failing.Add("CompanionCompassEvents");
            yield return StartCompass();
            yield return Press("History");
            yield return Until(() => ListButtons().Count > 0, 5f, "the days");
            yield return Press(ListButtons()[0]);
            yield return Until(() => Body().Contains("Your Memory did not answer"), 5f, "the failure");
            Assert.AreEqual(0, ListButtons().Count);

            // One failed page ended the day: it was not asked again until Refresh forgot every day (code review, 2026-12-02).
            _server.Failing.Remove("CompanionCompassEvents");
            yield return Press("Try again");
            yield return Until(() => ListButtons().Count > 0, 5f, "the day's events");
            StringAssert.Contains("5 events with a place, in time order.", Body());
            Assert.AreEqual(2, _server.Operations("CompanionCompassEvents").Count);
            Assert.IsNull(Find("Try again"), "nothing left to try again");
        }

        [UnityTest]
        public IEnumerator HereBefore_ListsMemoriesNearYou_NewestFirst_AndPhotosHereAddsWikipedias()
        {
            yield return StartCompass();
            // Wikipedia's article for where the user stands, as its geosearch would list it.
            _app.Feed.Put("Wikipedia (test)", new List<Place>
            {
                new Place("wiki_1", "Palace of Fine Arts", PlaceSource.Wikipedia, PlaceCategories.Wikipedia, Palace.LatitudeDeg, Palace.LongitudeDeg)
                {
                    Description = "Wikipedia",
                },
            });
            yield return Press("History");
            yield return Press("Here, before");
            yield return Until(() => ListButtons().Count > 0, 5f, "the memories here");
            StringAssert.Contains("Memories within " + Geodesy.FormatDistance(200) + " of here, newest first", Body());
            StringAssert.Contains("Places you know here: Palace of Fine Arts", Body());
            // Memory may answer with a place beyond the 200 m (the fake adds 400 m, as a place's own area would): it is
            // nearby, not here.
            StringAssert.Contains("Nearby: Marina Green", Body());
            StringAssert.DoesNotContain("Palace of Fine Arts (0m), Marina Green", Body());
            StringAssert.StartsWith(DateTime.Today.ToString("d MMM yyyy", CultureInfo.InvariantCulture), ListButtons()[0].name, "today's first");
            FakeMemoryServer.Request asked = _server.Operations("CompanionCompassHereBefore").Single();
            Assert.AreEqual("desc", asked.Variables["input"]["sortOrder"].AsString());
            Assert.AreEqual(4, asked.Variables["input"]["bbox"].Count);

            yield return Press("Photos here");
            yield return Until(() => Title().StartsWith("Photos here · 1 of ", StringComparison.Ordinal), 5f, "the viewer");
            int count = _app.Viewer.Count;
            Assert.Greater(count, 1);
            yield return Press("Previous");
            Assert.AreEqual("Photos here · " + count + " of " + count, Title(), "Wikipedia's picture comes last");
            yield return Until(() => _app.Ui.Caption.text.StartsWith(WikiSummary.Attribution, StringComparison.Ordinal), 5f, "Wikipedia's picture");
            Assert.AreEqual("Wikipedia, CC BY-SA · en.wikipedia.org/wiki/Palace_of_Fine_Arts", _app.Ui.Caption.text, "the credit and the article's link");
            Assert.IsNotNull(_app.Ui.Picture.texture);
            StringAssert.Contains("public landmark in San Francisco", Body(), "the article's opening");
            yield return Press("Open article");
            CollectionAssert.AreEqual(new[] { "https://en.wikipedia.org/wiki/Palace_of_Fine_Arts" }, _opened);
            Assert.IsNull(_server.Requests.Where(r => r.Host == "upload.wikimedia.org").Select(r => r.Header("x-api-key")).FirstOrDefault(),
                "Memory's key goes nowhere else");
        }

        [UnityTest]
        public IEnumerator MemoryDisconnect_ClearsTheSelectedSearchResultAndItsGuide()
        {
            yield return StartCompass();
            yield return FaceNorth();
            yield return Press("Search");
            _app.TypedSearchForTests("palace");
            yield return Until(() => ListButtons().Any(b => b.name.StartsWith("Photo at Palac", StringComparison.Ordinal)),
                5f, "the fake Memory search result");
            yield return Press(ListButtons().First(b => b.name.StartsWith("Photo at Palac", StringComparison.Ordinal)));
            Assert.AreEqual(PlaceSource.Memory, _app.Selected.Source);
            string id = _app.Selected.Id;
            Assert.AreEqual(id, _app.Arrow.Target.Id);
            yield return Press("Back");
            yield return Press("Back");
            yield return Press("Settings");
            _app.TypedMemoryKeyForTests("");
            yield return null;
            yield return null;
            Assert.IsFalse(_app.Memory.IsConfigured);
            var stale = new List<string>();
            if (_app.Selected != null) stale.Add("selection");
            if (_app.Arrow.Target != null) stale.Add("guide");
            if (_app.Feed.Places().Any(p => p.Id == id)) stale.Add("feed pin");
            if (_app.Search.Results.Any(r => r.Place.Id == id)) stale.Add("search result");
            Assert.IsEmpty(stale, "Memory disconnected but retained " + string.Join(", ", stale));
        }

        [UnityTest]
        public IEnumerator DelayedFailedDays_StaysOnTheErrorUntilRefresh()
        {
            const string operation = "CompanionCompassActivityDays";
            yield return StartCompass();
            _server.Held.Add(operation);
            _server.Failing.Add(operation);
            yield return Press("History");
            Assert.AreEqual(1, _server.Operations(operation).Count(), "one initial request");
            // The fake captures its response before waiting. Keep the next request held,
            // so a bug cannot run an unbounded retry loop, even on a very fast machine.
            _server.Failing.Remove(operation);
            _server.Release();
            yield return Until(() => Body().Contains("did not answer") || _server.Operations(operation).Count() > 1,
                5f, "a visible failure or a duplicate request");
            for (int i = 0; i < 3; i++) yield return null;
            int calls = _server.Operations(operation).Count();
            string errorBody = Body();
            _server.Held.Remove(operation);
            _server.Release();
            yield return null;
            Assert.AreEqual(1, calls, "History requested days again before the user pressed Refresh");
            StringAssert.Contains("did not answer", errorBody);
            yield return Press("Refresh");
            yield return Until(() => ListButtons().Count > 0, 5f, "the days after deliberate refresh");
            Assert.AreEqual(2, _server.Operations(operation).Count());
        }

        [UnityTest]
        public IEnumerator DelayedKindsRefusal_WaitsForRefresh_AndSwitchingKeysDropsTheKinds()
        {
            const string kinds = "CompanionCompassEventTypes";
            yield return StartCompass();
            yield return Press("Filters");
            _server.AcceptedKey = "different";
            _server.Held.Add(kinds);
            yield return Press("Kinds of memory");
            _server.Release();
            yield return Until(() => Body().Contains("refused the key") || _server.Operations(kinds).Count > 1,
                5f, "the refusal of the old key");
            for (int i = 0; i < 3; i++) yield return null;
            Assert.AreEqual(1, _server.Operations(kinds).Count);
            _server.AcceptedKey = FakeMemoryServer.Key;
            _server.Held.Clear();
            yield return Press("Refresh");
            Assert.AreEqual(2, _server.Operations(kinds).Count);
            yield return Press("photo");
            Assert.IsNotNull(_app.Filters.EventTypes);
            _app.TypedMemoryKeyForTests("different");
            yield return null;
            Assert.IsNull(_app.Filters.EventTypes);
            Assert.IsNull(_settings.GetString(CompassFilters.EventTypesKey));
            yield return Press("Filters");
            yield return Press("Kinds of memory");
            Assert.AreEqual(3, _server.Operations(kinds).Count);
            Assert.IsEmpty(ListButtons());
            StringAssert.Contains("refused the key", Body());
        }

        [UnityTest]
        public IEnumerator ASecondKeyAtTheSameAddress_CannotReceiveOldHistoryOrAnIdenticalSearch()
        {
            yield return StartCompass();
            _server.Held.Add("CompanionCompassActivityDays");
            _server.Held.Add("CompanionCompassSearch");
            yield return Press("History");
            yield return Press("Back");
            yield return Press("Search");
            _app.TypedSearchForTests("palace");
            Assert.AreEqual(1, _server.Operations("CompanionCompassSearch").Count);
            _app.TypedMemoryKeyForTests("different");
            yield return null;
            Assert.IsNull(_app.Search.Query);
            _server.Held.Clear();
            yield return Press("Search");
            _app.TypedSearchForTests("palace");
            yield return Until(() => Body().Contains("refused the key"), 5f, "the second key's response");
            _server.Release();
            for (int i = 0; i < 4; i++) yield return null;
            Assert.IsNull(_app.History.Days);
            Assert.IsEmpty(_app.Search.Results);
            StringAssert.Contains("refused the key", Body());
        }

        [UnityTest]
        public IEnumerator ReplacingATrail_ClearsOldPinsAndGeometry_AndIgnoresLateEvents()
        {
            const string events = "CompanionCompassEvents";
            yield return StartCompass();
            yield return Press("History");
            yield return Press("Trail");
            yield return Press("Last 30 days");
            Assert.IsTrue(_app.History.Ribbon.IsShown);
            Assert.IsNotEmpty(_app.Feed.Places());
            _server.Failing.Add("CompanionCompassTrail");
            yield return Press("Last hour");
            Assert.IsFalse(_app.History.Ribbon.IsShown);
            Assert.IsEmpty(_app.Feed.Places());
            Assert.AreEqual(1, _server.Operations(events).Count, "failed trail did not ask for pins");
            _server.Failing.Clear();
            _server.Held.Add(events);
            yield return Press("Last 30 days");
            Assert.AreEqual(2, _server.Operations(events).Count);
            _server.TrailPointsOnServer = 1;
            yield return Press("Last hour");
            _server.Release();
            for (int i = 0; i < 4; i++) yield return null;
            Assert.IsFalse(_app.History.Ribbon.IsShown);
            Assert.IsEmpty(_app.Feed.Places());
            StringAssert.Contains("no trail", Body());
        }

        [UnityTest]
        public IEnumerator DisconnectWhileTrailPinsArePending_DropsTheWholeWindow()
        {
            yield return StartCompass();
            _server.Held.Add("CompanionCompassEvents");
            yield return Press("History");
            yield return Press("Trail");
            yield return Press("Last 30 days");
            Assert.AreEqual(1, _server.Operations("CompanionCompassEvents").Count);
            _app.TypedMemoryKeyForTests("");
            _server.Release();
            for (int i = 0; i < 4; i++) yield return null;
            Assert.IsNull(_app.History.TrailNote);
            Assert.IsFalse(_app.History.Ribbon.IsShown);
            Assert.IsEmpty(_app.Feed.Places());
            Assert.AreEqual("Companion Compass", Title());
        }

        [UnityTest]
        public IEnumerator ChangingKeys_DropsPreloadedPhotos_AndNeverFetchesTheOldResignedLink()
        {
            yield return StartCompass();
            yield return OpenTodaysFirstEvent();
            yield return Until(() => _app.Ui.Picture.texture != null, 5f, "the first thumbnail");
            string path = _server.StaticRequests().Single().Path;
            _server.NowUtc = _server.NowUtc.AddMinutes(6);
            _server.Held.Add("CompanionCompassRefreshMedia");
            yield return Press("Photos");
            Assert.AreEqual(1, _server.Operations("CompanionCompassRefreshMedia").Count);
            _server.AcceptedKey = "second";
            _app.TypedMemoryKeyForTests("second");
            _server.Release();
            for (int i = 0; i < 4; i++) yield return null;
            Assert.AreEqual(0, _app.Viewer.Count);
            Assert.AreEqual(0, _app.Media.Count);
            Assert.IsNull(_app.Ui.Picture.texture);
            Assert.AreEqual(1, _server.StaticRequests().Count(), "no old link was fetched");
            yield return OpenTodaysFirstEvent();
            yield return Until(() => _app.Ui.Picture.texture != null, 5f, "the second thumbnail");
            Assert.AreEqual(2, _server.StaticRequests().Count(r => r.Path == path), "same file key was fetched anew");
        }

        [UnityTest]
        public IEnumerator PairedPosition_IsRemovedOnDisconnect_AndLateReadingsCannotRestoreIt()
        {
            const string latest = "CompanionCompassLatestPosition";
            _server.HasPhonePosition = true;
            yield return StartCompass(withPosition: false);
            yield return Until(() => _app.Session.DevicePosition.HasValue, 5f, "the paired position");
            _server.NowUtc = _server.NowUtc.AddSeconds(1);
            _server.Held.Add(latest);
            _app.Session.LocationSources.OfType<TrailLocationSource>().Single().PollNow();
            Assert.AreEqual(2, _server.Operations(latest).Count);
            _app.TypedMemoryKeyForTests("");
            Assert.IsFalse(_app.Session.DevicePosition.HasValue);
            _server.Release();
            for (int i = 0; i < 4; i++) yield return null;
            Assert.IsFalse(_app.Session.DevicePosition.HasValue);
            Assert.IsNull(_app.Feed.LastCentre);
        }

        [UnityTest]
        public IEnumerator AKeyMemoryRefuses_SaysSo()
        {
            _server.AcceptedKey = "another key";
            yield return StartCompass();
            yield return Press("History");
            yield return Until(() => Body().Contains("refused the key"), 5f, "the refusal");
            StringAssert.Contains("Settings > Memory key", Body());
        }

        [UnityTest]
        public IEnumerator WithoutAMemory_HistorySaysWhatToSet()
        {
            yield return StartCompass(withKey: false, withAddress: false);
            yield return Press("History");
            StringAssert.Contains("Sign in with your Companion Account in Settings and pick your Memory", Body());
            StringAssert.Contains("set its address and a read-only key there (Memory address, Memory key)", Body());
            Assert.AreEqual(0, _server.Requests.Count, "nothing asked");
            yield return Press("Settings");
            Assert.AreEqual("Settings", Title());
        }

        // ---- Helpers -----------------------------------------------------------------------------------------------

        private IEnumerator StartCompass(bool withKey = true, bool withAddress = true, bool withPosition = true)
        {
            if (withPosition)
                _settings.SetString(LaunchOptions.PositionPrefsKey,
                    Palace.LatitudeDeg.ToString("R", CultureInfo.InvariantCulture) + "," + Palace.LongitudeDeg.ToString("R", CultureInfo.InvariantCulture) + ",20");
            if (withAddress) _settings.SetString(LaunchOptions.MemoryUrlPrefsKey, FakeMemoryServer.Origin);
            if (withKey) _settings.SetString(LaunchOptions.MemoryApiKeyPrefsKey, FakeMemoryServer.Key);
            QuestInputDriver.BuildQuestRig(out _root);
            _compass = ScriptableObject.CreateInstance<CompassSettings>();
            _compass.wikipedia = false;
            _compass.openStreetMap = false;
            _compass.memories = false;
            _compass.endpoints = ServiceEndpoints.CreateEmpty();
            _app = _root.AddComponent<CompassApp>();
            _app.settings = _compass;
            yield return Until(() => Find("Settings") != null && _app.Portal?.Address.Source != null &&
                _app.Session != null && (!withPosition || _app.Session.Estimate.HasPosition), 5f,
                "Compass's home screen");
            _app.Memory.UtcNow = _server.Clock;
            yield return null; // the panel places itself in front of the viewer in LateUpdate
        }

        private IEnumerator FaceNorth()
        {
            yield return Press("Aim at a place");
            yield return Press("I face north");
            Assert.IsTrue(_app.Session.Estimate.HasYaw);
        }

        private IEnumerator OpenTodaysFirstEvent()
        {
            yield return Press("History");
            yield return Until(() => ListButtons().Count > 0, 5f, "the days");
            yield return Press(ListButtons()[0]);
            yield return Until(() => ListButtons().Count > 0, 5f, "the day's events");
            yield return Press(ListButtons()[0]);
        }

        private Transform CompanionRigHead() => Companion.Core.XR.CompanionRig.Instance.Head;

        private string Title() => _app.Ui.Panel.Title.text;
        private string Body() => _app.Ui.Panel.Body.text;

        private static string CiIso(DateTime utc) => utc.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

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
            Assert.IsNotNull(button, name + " is not on the panel (" + Title() + ": " + Body() + ")");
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
    }
}

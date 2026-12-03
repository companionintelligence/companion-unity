using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Companion.Core.Auth;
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
            PhotoViewer.OpenUrl = Application.OpenURL;
            CompassApp.PortalTransportForTests = null;
            ConfigOverrides.ResetToDefaults();
            base.TearDown();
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
            StringAssert.Contains("History and your memories need your Companion Account, or a Memory address and a read-only key.", Body(),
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
            Assert.IsTrue(_app.Memory.IsConfigured);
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
            Assert.AreEqual(2000, asked.Variables["input"]["maxPoints"].AsInt(), "never more than 2,000 points");
            Assert.AreEqual(CiIso(DateTime.Today.ToUniversalTime()), asked.Variables["input"]["startTime"].AsString());
            Assert.AreEqual(2000, ribbon.PointCount);
            Assert.LessOrEqual(ribbon.VertexCount, 2 * 2000);
            Assert.GreaterOrEqual(ribbon.StripCount, 1);
            StringAssert.Contains("Showing your trail for this day: 2,000 points", Body());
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

        private IEnumerator StartCompass(bool withKey = true, bool withAddress = true)
        {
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
            yield return Until(() => Find("Settings") != null && _app.Session != null && _app.Session.Estimate.HasPosition, 5f, "Compass's home screen");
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

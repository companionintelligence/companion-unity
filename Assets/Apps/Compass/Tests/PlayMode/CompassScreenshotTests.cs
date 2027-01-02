using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Companion.Core.Auth;
using Companion.Core.Devices;
using Companion.Core.Net;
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
using UnityEngine.XR.ARFoundation;

namespace Companion.Apps.Compass.Tests.PlayMode
{
    /// <summary>
    /// Pictures of Compass's pages, from synthetic data only (<see cref="FakeMemoryServer"/>, core's <see cref="FakePortal"/>
    /// for the Companion Account, public landmarks): on a Quest 3 rig, seen from the viewer's eye by a camera of its own,
    /// and on a phone's screen through core's screen test surface (<see cref="WorldUi.ScreenForTests"/>, a 6.4 inch phone
    /// held upright). They are written as PNGs under
    /// <c>COMPASS_SCREENSHOT_DIR</c> when it is set; either way each picture must show the page (it is not one colour).
    /// </summary>
    public partial class CompassScreenshotTests : InputTestFixture
    {
        private const string DirectoryVariable = "COMPASS_SCREENSHOT_DIR";
        private static readonly GeoPoint Palace = new GeoPoint(37.8029, -122.4484);
        private static readonly Color Background = new Color(0.10f, 0.11f, 0.13f, 1f);

        private MemorySettingsStore _settings;
        private FakeMemoryServer _server;
        private GameObject _root;
        private CompassSettings _compass;
        private CompassApp _app;
        private ScreenTestSurface _surface;
        private ScreenTestSurface _captureScreen;
        private FakePortal _portal;
        private PortalWithMemories _portalLists;
        private readonly List<string> _written = new List<string>();

        public override void Setup()
        {
            base.Setup();
            _settings = new MemorySettingsStore();
            ConfigOverrides.Store = _settings;
            ConfigOverrides.EnvironmentReader = _ => null;
            CompassApp.PortalTransportForTests = new FakePortal();
            _server = new FakeMemoryServer();
            GeoWeb.TransportForTests = _server;
            PhotoViewer.OpenUrl = _ => { };
            _written.Clear();
        }

        public override void TearDown()
        {
#if UNITY_EDITOR
            FinishCapture();
#endif
            if (_surface != null)
            {
                _surface.Release();
                _surface = null;
            }
            WorldUi.ScreenForTests = null;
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
            CompassApp.PortalSettingsForTests = null;
            ConfigOverrides.ResetToDefaults();
            if (_written.Count > 0) Debug.Log("[CompassScreenshots] wrote " + _written.Count + " pictures:\n" + string.Join("\n", _written));
            base.TearDown();
        }

        [UnityTest]
        public IEnumerator NearbyServices_Quest() => NearbyServices(CompanionDevice.Quest3, "quest");

        [UnityTest]
        public IEnumerator NearbyServices_Aura() => NearbyServices(CompanionDevice.XrealAura, "aura");

        [UnityTest]
        public IEnumerator NearbyServices_Pico() => NearbyServices(CompanionDevice.Pico4Pro, "pico");

        [UnityTest]
        public IEnumerator NearbyServices_Frame() => NearbyServices(CompanionDevice.SteamFrame, "steamframe");

        // Synthetic OpenXR controller input and mapped fixtures only. Never request a route or a real location.
        private IEnumerator NearbyServices(CompanionDevice device, string folder)
        {
            var driver = new QuestInputDriver(this);
            driver.RegisterOpenXrLayouts();
            yield return StartCompass(device, memoryAddress: false);
            var controller = driver.AddTouchPlusController(right: true);
            IEnumerator Trigger(Button button)
            {
                Assert.IsNotNull(button, Title());
                yield return driver.AimAt(controller, button.transform.position);
                yield return driver.Click(controller);
                yield return null;
                yield return null;
            }
            IEnumerator Panel(string name)
            {
                Canvas.ForceUpdateCanvases();
                if (device == CompanionDevice.XrealAura)
                {
                    var corners = new Vector3[4];
                    _app.Ui.Panel.Card.GetWorldCorners(corners);
                    foreach (var corner in corners)
                    {
                        Vector3 point = _app.Session.viewer.InverseTransformPoint(corner);
                        float half = point.z * Mathf.Tan(15f * Mathf.Deg2Rad);
                        Assert.Less(Mathf.Abs(point.y), half, name + " vertical fit in a level optical display");
                        Assert.Less(Mathf.Abs(point.x), half * 1.6f, name + " horizontal fit");
                    }
                }
                if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(DirectoryVariable)))
                    yield return CaptureQuest(folder, name);
            }

            var frame = new EnuFrame(Palace.LatitudeDeg, Palace.LongitudeDeg);
            Place Tap(int id, string name, int east, int north)
            {
                GeoPoint point = frame.ToGeodetic(east, north, 0);
                return new Place("osm_node_" + id, name, PlaceSource.OpenStreetMap, PlaceCategories.Buildings,
                    point.LatitudeDeg, point.LongitudeDeg) { Amenity = "drinking_water", Access = "yes", Fee = "no" };
            }
            var fountain = Tap(1, "Lagoon refill station", 130, 85);
            fountain.Address = "Marina Green path";
            fountain.OpeningHours = "Mo-Su 07:00-20:00";
            fountain.Wheelchair = "yes";
            var facility = Tap(6, "Ferry terminal", 220, 320);
            facility.Amenity = "toilets";
            facility.Address = "West promenade";
            facility.FacilityLocation = "Indoors · Level 1";
            facility.Wheelchair = "yes";
            facility.Fee = "yes";
            facility.Charge = "0.50 USD";
            facility.OpeningHours = "Mo-Su 07:00-20:00";
            _app.Feed.Put("fixtures", new[] { fountain, facility, Tap(2, "Garden gate", -320, 40), Tap(3, "East pavilion", 380, 190),
                Tap(4, "Marina steps", -25, -695), Tap(5, "Picnic lawn", 970, -140) });
            yield return Trigger(Find("I face north"));
            yield return Trigger(Find("Search"));
            yield return Panel("services-search");
            yield return Trigger(Find("Restroom"));
            StringAssert.Contains(facility.Charge, ListButtons().Single().name);
            yield return Trigger(ListButtons().Single());
            StringAssert.Contains(facility.FacilityLocation, Body());
            StringAssert.Contains(facility.Charge, Body());
            yield return Panel("services-restroom");
            yield return Trigger(Find("Back"));
            yield return Trigger(Find("Water"));
            Assert.AreEqual(4, ListButtons().Count);
            yield return Panel("services-water");
            yield return Trigger(Find("Next"));
            Assert.AreEqual(1, ListButtons().Count);
            yield return Trigger(Find("Previous"));
            yield return Trigger(ListButtons().First());
            Assert.AreSame(fountain, _app.Selected);
            StringAssert.Contains(fountain.Address, Body());
            Assert.AreEqual(_app.SeesSurroundings, Find("Walk") != null);
            Assert.AreEqual(_app.SeesSurroundings, Find("Calibrate") != null);
            yield return Panel("services-place");
            yield return Trigger(Find("Show bearing"));
            Assert.IsTrue(_app.Ui.Minimised);
            Assert.AreSame(fountain, _app.Arrow.Target);
            if (Environment.GetEnvironmentVariable("COMPASS_PAN_CAPTURE") != "1") yield break;
            // Optional motion evidence. Move the actual viewer while the arrow and service stay selected.
            var head = CompanionRig.Instance.Head;
            var initial = head.rotation;
            try
            {
                for (int i = 0; i < 60; ++i)
                {
                    var yaw = 42f * (1 - Mathf.Cos(i * 2 * Mathf.PI / 59f));
                    head.rotation = Quaternion.Euler(0, yaw, 0) * initial;
                    yield return null;
                    yield return null;
                    Assert.IsTrue(_app.Arrow.IsShown);
                    Assert.AreSame(fountain, _app.Arrow.Target);
                    var frameView = Render(960, 720, 76f, head.position, head.rotation * Quaternion.Euler(14, 0, 0));
                    Keep(folder + "/pan", i.ToString("D3", CultureInfo.InvariantCulture), frameView, 2000);
                }
            }
            finally { head.rotation = initial; }
        }

        [UnityTest]
        public IEnumerator SkyAndTransport_OnAQuest()
        {
            yield return StartCompass(CompanionDevice.Quest3);
            yield return Press("Filters");
            yield return Press("Sky & transport");
            yield return Press("Stars");
            yield return Press("Planets");
            yield return Until(() => _app.Layers.Targets.Count > 0, 5f, "local sky");
            yield return CaptureQuest("quest", "sky-and-transport");
            yield return Press("Bearings");
            StringAssert.Contains("elevation", Body());
            yield return CaptureQuest("quest", "layer-bearings");
            yield return Press("Next");
            StringAssert.Contains("Page 2", Body());
            yield return Press("Back");
            yield return Press("Weather");
            yield return CaptureQuest("quest", "weather-feed");
            yield return Press("Back");
            yield return Press("Turn all off");
            Assert.IsEmpty(_app.Layers.Targets);
        }

        [UnityTest]
        public IEnumerator SteamFrame_CoordinateEntryAndAlignment()
        {
            yield return StartCompass(CompanionDevice.SteamFrame, memoryAddress: false);
            yield return CaptureQuest("steamframe", "01-align");
            yield return Press("Position");
            yield return Press("Enter coordinates");
            yield return Press("3");
            yield return Press("7");
            yield return CaptureQuest("steamframe", "02-latitude");
            yield return Press("Next");
            yield return CaptureQuest("steamframe", "03-longitude");
            yield return Press("Cancel");
            yield return Press("Back");
            yield return Press("I face north");
            yield return CaptureQuest("steamframe", "04-aligned");
        }

        [UnityTest]
        public IEnumerator HistoryAndPhotos_OnAQuest()
        {
            yield return StartCompass(CompanionDevice.Quest3);
            yield return WalkTheHistoryPages("quest", CaptureQuest);
        }

        [UnityTest]
        public IEnumerator HistoryAndPhotos_OnAPhone()
        {
            yield return StartCompass(CompanionDevice.AndroidPhone);
            yield return WalkTheHistoryPages("phone", CapturePhone);
        }

        [UnityTest]
        public IEnumerator LoginAndMemory_OnAPicoRig()
        {
            yield return StartCompassSignedOut(CompanionDevice.Pico4Pro);
            yield return WalkTheAccountPages("pico", CaptureQuest);
        }

        [UnityTest]
        public IEnumerator SearchAndFilters_OnAPicoRig()
        {
            yield return StartCompass(CompanionDevice.Pico4Pro);
            yield return WalkTheSearchAndFilterPages("pico", CaptureQuest);
        }

        [UnityTest]
        public IEnumerator LoginAndMemory_OnAnAuraRig()
        {
            yield return StartCompassSignedOut(CompanionDevice.XrealAura);
            yield return WalkTheAccountPages("aura", CaptureQuest);
        }

        [UnityTest]
        public IEnumerator SearchAndFilters_OnAnAuraRig()
        {
            yield return StartCompass(CompanionDevice.XrealAura);
            Assert.GreaterOrEqual(_app.Ui.Panel.Fill.color.a, 0.95f, "keep the bright frame behind the body text");
            yield return WalkTheSearchAndFilterPages("aura", CaptureQuest);
        }

        [UnityTest]
        public IEnumerator SearchAndFilters_OnAQuest()
        {
            yield return StartCompass(CompanionDevice.Quest3);
            yield return WalkTheSearchAndFilterPages("quest", CaptureQuest);
        }

        [UnityTest]
        public IEnumerator SearchAndFilters_OnAPhone()
        {
            yield return StartCompass(CompanionDevice.AndroidPhone);
            yield return WalkTheSearchAndFilterPages("phone", CapturePhone);
        }

        /// <summary>Filters (each page), a search and its results, a place's card, and the guide arrow in the world.</summary>
        private IEnumerator WalkTheSearchAndFilterPages(string device, Func<string, string, IEnumerator> capture)
        {
            if (_app.SeesSurroundings) yield return Press("Aim at a place");
            yield return Press("I face north");
            _app.TypedMemoryKeyForTests(FakeMemoryServer.Key);
            var frame = new EnuFrame(Palace.LatitudeDeg, Palace.LongitudeDeg);
            Place At(string id, string name, PlaceSource source, string category, double east, double north)
            {
                GeoPoint p = frame.ToGeodetic(east, north, 0);
                return new Place(id, name, source, category, p.LatitudeDeg, p.LongitudeDeg) { Description = source == PlaceSource.Wikipedia ? "Wikipedia" : category };
            }
            _app.Feed.Put("Places (test)", new List<Place>
            {
                At("wiki_1", "Palace of Fine Arts", PlaceSource.Wikipedia, PlaceCategories.Wikipedia, 40, 60),
                At("wiki_2", "Marina Green", PlaceSource.Wikipedia, PlaceCategories.Wikipedia, 480, 160),
                At("osm_1", "Lyon Street Steps", PlaceSource.OpenStreetMap, PlaceCategories.History, -900, -700),
                At("osm_2", "Crissy Field", PlaceSource.OpenStreetMap, PlaceCategories.Parks, -1400, 300),
                At("osm_3", "Fort Mason", PlaceSource.OpenStreetMap, PlaceCategories.Buildings, 1500, 400),
            });
            if (device != "phone")
                StringAssert.DoesNotContain("No nearby pins yet", _app.Ui.Panel.Body.text,
                    "the Home count must update on the same frame as the first populated feed");
            yield return capture(device, "12-home-with-search-and-filters");
            if (_app.SeesSurroundings)
            {
                yield return Press("Aim at a place");
                yield return capture(device, "35-calibrate-landmarks");
                yield return Press(ListButtons()[0]);
                yield return capture(device, "36-calibrate-reticle");
                yield return Press("Cancel");
            }

            yield return Press("Filters");
            yield return capture(device, "13-filters");
            yield return Press("Sources");
            yield return Press("Buildings and local services");
            yield return capture(device, "14-filters-sources");
            yield return Press("Buildings and local services");
            yield return Press("Back");
            yield return Press("Categories");
            yield return Press("Airports");
            yield return capture(device, "15-filters-categories");
            yield return Press("All");
            yield return Press("Back");
            yield return Press("Radius: 5 km");
            yield return capture(device, "16-filters-radius");
            yield return Press("Back");
            yield return Press("Memories from: any time");
            yield return Press("The past month");
            yield return capture(device, "17-filters-memories-from");
            yield return Press("Any time");
            yield return Press("Back");
            yield return Press("Kinds of memory");
            yield return Until(() => ListButtons().Count > 0, 5f, "the kinds");
            yield return capture(device, "18-filters-kinds");
            yield return Press("Back");
            yield return Press("Back");

            yield return Press("Search");
            if (!_app.Ui.Headset) yield return Press("Letters");
            foreach (string key in new[] { "P", "A", "L", "A", "C", "E" }) yield return Press(key);
            yield return capture(device, "37-controller-keyboard");
            yield return Press("Find");
            yield return Until(() => ListButtons().Any(b => b.name.StartsWith("Photo at", StringComparison.Ordinal)), 5f, "the results");
            yield return capture(device, "19-search-results");
            yield return Press(ListButtons()[0]);
            yield return Until(() => _app.Ui.Picture.texture != null, 5f, "the article's picture");
            yield return capture(device, "20-place-card");
            yield return CaptureArrow(device, "21-guide-arrow-and-selected-pin");
        }

        [UnityTest]
        public IEnumerator Pins_OnAQuest()
        {
            yield return StartCompass(CompanionDevice.Quest3);
            yield return WalkThePins("quest");
        }

        [UnityTest]
        public IEnumerator Pins_OnAPhone()
        {
            yield return StartCompass(CompanionDevice.AndroidPhone);
            yield return WalkThePins("phone");
        }

        /// <summary>
        /// Near pins (a ring, a stem, the card), a mid card with its stem, a far label on the horizon, a crowded bearing
        /// with leader lines, near pins behind a wall (environment depth standing in), and the off-screen arrow.
        /// </summary>
        private IEnumerator WalkThePins(string device)
        {
            yield return Press("Aim at a place");
            yield return Press("I face north");
            var frame = new EnuFrame(Palace.LatitudeDeg, Palace.LongitudeDeg);
            Place At(string id, string name, PlaceSource source, string category, double east, double north)
            {
                GeoPoint p = frame.ToGeodetic(east, north, 0);
                return new Place(id, name, source, category, p.LatitudeDeg, p.LongitudeDeg)
                {
                    Description = source == PlaceSource.Wikipedia ? "Wikipedia" : source == PlaceSource.Memory ? "A place you know" : CompassFilters.CategoryName(category),
                };
            }
            _app.Filters.SetRadius(10);
            _app.Feed.Put("Places (test)", new List<Place>
            {
                At("osm_fountain", "Fountain", PlaceSource.OpenStreetMap, PlaceCategories.Parks, 3, 15),
                At("ciserver_place_bench", "The bench", PlaceSource.Memory, PlaceCategories.Memories, -14, 26),
                At("wiki_tower", "North Tower", PlaceSource.Wikipedia, PlaceCategories.Wikipedia, 260, 300),
                At("osm_hill", "Far Hill", PlaceSource.OpenStreetMap, PlaceCategories.Mountains, -2600, 3000),
                At("ciserver_place_cafe", "Our café", PlaceSource.Memory, PlaceCategories.Memories, -300, 520),
                At("wiki_steps", "Lyon Street Steps", PlaceSource.Wikipedia, PlaceCategories.Wikipedia, -480, 830),
                At("osm_mill", "Old Mill", PlaceSource.OpenStreetMap, PlaceCategories.History, -640, 1110),
                At("osm_gate", "South Gate", PlaceSource.OpenStreetMap, PlaceCategories.Buildings, 60, -500),
            });
            yield return new WaitForSecondsRealtime(0.7f);
            yield return CaptureWorld(device, "22-pins-near-mid-and-far", 0f, 6f);
            yield return CaptureWorld(device, "23-crowded-bearing-with-leader-lines", -30f, 2f);
            yield return CaptureMinimised(device, "34-menu-minimised-to-a-chip");

            // A wall 8 m ahead, filling the view: the near pins behind it fade.
            Transform head = CompanionRig.Instance.Head;
            Vector3 north = _app.Session.ContentRoot.TransformDirection(Vector3.forward);
            north.y = 0f;
            float[] wall = Enumerable.Repeat(8f, 48 * 36).ToArray();
            _app.DepthForTests = new FixedDepthSource(new DepthSnapshot(48, 36, wall, head.position, Quaternion.LookRotation(north.normalized, Vector3.up),
                -1.5f, 1.5f, 1.2f, -1.2f, Time.realtimeSinceStartup));
            yield return new WaitForSecondsRealtime(0.5f);
            yield return CaptureWorld(device, "24-near-pins-behind-a-wall", 0f, 6f);
            _app.DepthForTests = null;

            yield return Press("Search");
            _app.TypedSearchForTests("south gate");
            yield return null;
            yield return Press(ListButtons()[0]);
            yield return Until(() => _app.Offscreen.IsShown, 5f, "the off-screen arrow");
            yield return CaptureShown(device, "25-off-screen-arrow-on-the-panel");
            yield return Press("Back");
            yield return Press("Back");
            yield return Press("Position");
            yield return CaptureShown(device, "26-position-with-ground-and-depth");
            Assert.IsNotNull(_app.Arrow.Target, "opening Position keeps the destination");
            Assert.IsFalse(_app.Arrow.IsShown, "the guide must not cover the position controls");
            _app.Ui.Minimised = true;
            yield return null;
            yield return null;
            Assert.IsTrue(_app.Arrow.IsShown, "putting away the panel restores guidance");
        }

        [UnityTest]
        public IEnumerator AccountPages_OnAQuest()
        {
            yield return StartCompassSignedOut(CompanionDevice.Quest3);
            yield return WalkTheAccountPages("quest", CaptureQuest);
        }

        [UnityTest]
        public IEnumerator AccountPages_OnAPhone()
        {
            yield return StartCompassSignedOut(CompanionDevice.AndroidPhone);
            yield return WalkTheAccountPages("phone", CapturePhone);
        }

        /// <summary>
        /// Settings > Companion Account on the public CI Portal to the Memory read with the sign-in: the code at once (with
        /// its QR code on a phone, none in a headset), signed in for a Memory the Portal does not list (Retry), signed
        /// in with it found, Settings after, and the page for a typed address Compass can't use.
        /// </summary>
        private IEnumerator WalkTheAccountPages(string device, Func<string, string, IEnumerator> capture)
        {
            IEnumerator Shot(string name)
            {
                yield return capture(device, name);
                AssertTheTextFits(device, name);
            }

            yield return Press("Settings");
            yield return Shot("27-settings-not-signed-in");
            yield return Press("Companion Account");
            yield return Until(() => _app.Ui.Lead.text.Length > 0 && (device != "phone" || _app.AccountPage.Qr != null), 5f, "the code");
            yield return Shot("28-account-code");
            if (device != "phone")
            {
                yield return Press("QR for cast");
                Assert.IsNotNull(_app.Ui.Picture.texture);
                yield return Shot("29-account-qr");
            }

            _portal.Approve();
            yield return Until(() => _app.Portal.SignedIn && _app.Portal.State == CompassPortal.MemoryState.Failed, 5f, "the sign-in, its Memory not listed");
            yield return Shot("30-account-memory-not-found");

            _portalLists.ListsTheMemory = true;
            yield return Press("Retry");
            yield return Until(() => _app.Portal.State == CompassPortal.MemoryState.Found && _app.Memory.UsesPortalSignIn, 5f, "the Memory");
            yield return Shot("31-account-signed-in");

            yield return Press("Back");
            yield return Shot("32-settings-signed-in");

            // Plain http to a host off the local network, which every build refuses.
            _app.TypedPortalAddressForTests("http://portal.example.org");
            yield return Press("Companion Account");
            yield return Until(() => _app.Ui.Panel.Body.text.StartsWith("The CI Portal address can't be used.", StringComparison.Ordinal), 5f, "the refused address");
            yield return Shot("33-account-address-cant-be-used");
        }

        /// <summary>
        /// The page's text all shows. The panel cuts its body off past a greatest height, with no sign that it did (the
        /// sign-in page lost its last lines that way), so a page keeps its text within it.
        /// </summary>
        private void AssertTheTextFits(string device, string name)
        {
            Text body = _app.Ui.Panel.Body;
            Assert.LessOrEqual(body.preferredHeight, body.rectTransform.rect.height + 1f, name + " on " + device + ": the text is cut off:\n" + body.text);
        }

        /// <summary>
        /// Compass with no CI Portal named, so the public one, and no Memory yet: the Portal is core's, with the person's
        /// Memories, and its page at the public Portal's address.
        /// </summary>
        private IEnumerator StartCompassSignedOut(CompanionDevice device, bool seedPosition = true)
        {
            // The Portal's clock is the wall clock, as the sign-in's is, so the tokens' iat and exp are real times.
            _portal = new FakePortal
            {
                Interval = 1, PickedMemory = "dev-2", Clock = () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                VerificationUri = CompassPortal.PublicAddress + "/device",
            };
            _portalLists = new PortalWithMemories(_portal) { ListsTheMemory = false };
            CompassApp.PortalTransportForTests = _portalLists;
            CompassApp.PortalSettingsForTests = _settings;
            _server.AcceptsToken = token => token == _portal.LastAccessToken;
            yield return StartCompass(device, memoryAddress: false, seedPosition: seedPosition);
            yield return Until(() => _app.Portal.Origin == CompassPortal.PublicAddress, 5f, "the public CI Portal");
        }

        private IEnumerator CaptureShown(string device, string name) =>
            device == "phone" ? CapturePhone(device, name) : CaptureQuest(device, name);

        /// <summary>The world from the viewer's eye, turned <paramref name="turnDeg"/> from north and <paramref name="downDeg"/> down, panel hidden.</summary>
        private IEnumerator CaptureWorld(string device, string name, float turnDeg, float downDeg)
        {
            _app.Ui.Panel.SetContentVisible(false);
            yield return new WaitForSecondsRealtime(0.25f);
            Transform head = CompanionRig.Instance.Head;
            Vector3 north = _app.Session.ContentRoot.TransformDirection(Vector3.forward);
            north.y = 0f;
            Vector3 along = Quaternion.AngleAxis(turnDeg, Vector3.up) * north.normalized;
            Quaternion look = Quaternion.LookRotation(along, Vector3.up) * Quaternion.Euler(downDeg, 0f, 0f);
            Texture2D picture = Render(device == "phone" ? 1080 : 1600, device == "phone" ? 2400 : 1200, device == "phone" ? 100f : 90f, head.position, look);
            Keep(device, name, picture, 2000);
            _app.Ui.Panel.SetContentVisible(true);
        }

        /// <summary>The viewer's view with the panel minimised: the horizon's labels in the clear, the Menu chip low in the view.</summary>
        private IEnumerator CaptureMinimised(string device, string name)
        {
            yield return Press(_app.Ui.MinimiseButton);
            yield return new WaitForSecondsRealtime(0.25f);
            Transform head = CompanionRig.Instance.Head;
            Vector3 forward = head.forward;
            forward.y = 0f;
            Quaternion look = Quaternion.LookRotation(forward.normalized, Vector3.up) * Quaternion.Euler(12f, 0f, 0f);
            Texture2D picture = Render(device == "phone" ? 1080 : 1600, device == "phone" ? 2400 : 1200, device == "phone" ? 100f : 90f, head.position, look);
            Keep(device, name, picture, 2000);
            yield return Press(_app.Ui.Chip.Button);
        }

        /// <summary>The viewer's view with the panel out of the way: the guide arrow below the line of sight, the selected pin.</summary>
        private IEnumerator CaptureArrow(string device, string name)
        {
            if (_app.Ui.Headset || _app.Ui.OnPhone) yield return Press("Show bearing");
            else _app.Ui.Minimised = true;
            Assert.IsTrue(_app.Ui.Minimised);
            Assert.IsNotNull(_app.Arrow.Target);
            yield return new WaitForSecondsRealtime(0.25f);
            Transform head = CompanionRig.Instance.Head;
            Vector3 forward = head.forward;
            forward.y = 0f;
            Quaternion look = Quaternion.LookRotation(forward.normalized, Vector3.up) * Quaternion.Euler(18f, 0f, 0f);
            Texture2D picture = Render(device == "phone" ? 1080 : 1600, device == "phone" ? 2400 : 1200, device == "phone" ? 100f : 90f, head.position, look);
            Assert.IsTrue(_app.Arrow.IsShown, "The selected marker must also show a guide");
            // Compare the same frame with the arrow mesh suppressed. A pin or the guide label
            // alone cannot satisfy this assertion. Restore the renderer even on a failed capture.
            var renderer = _app.Arrow.transform.Find("Arrow").GetComponent<MeshRenderer>();
            Texture2D noArrow = null;
            try
            {
                renderer.enabled = false;
                noArrow = Render(picture.width, picture.height, device == "phone" ? 100f : 90f, head.position, look);
                var on = picture.GetPixels32();
                var off = noArrow.GetPixels32();
                int pixels = 0;
                for (int i = 0; i < on.Length; i++)
                    if (Mathf.Abs(on[i].r - off[i].r) + Mathf.Abs(on[i].g - off[i].g) + Mathf.Abs(on[i].b - off[i].b) > 24) pixels++;
                Debug.Log($"[CompassArrow] {device} {pixels} visible arrow pixels");
                Assert.Greater(pixels, 80, name + " must show more than the pin and label");
            }
            finally
            {
                renderer.enabled = true;
                if (noArrow != null) UnityEngine.Object.Destroy(noArrow);
            }
            Keep(device, name, picture, 2000);
            _app.Ui.Minimised = false;
        }

        // ---- The walk ----------------------------------------------------------------------------------------------

        private IEnumerator WalkTheHistoryPages(string device, Func<string, string, IEnumerator> capture)
        {
            yield return Press("Aim at a place");
            yield return Press("I face north");
            yield return capture(device, "01-home");

            yield return Press("Settings");
            _app.TypedMemoryKeyForTests(FakeMemoryServer.Key);
            yield return null;
            yield return capture(device, "02-settings-memory-key");
            yield return Press("Back");

            yield return Press("History");
            yield return Until(() => ListButtons().Count > 0, 5f, "the days");
            yield return capture(device, "03-history-days");

            yield return Press(ListButtons()[0]);
            yield return Until(() => ListButtons().Count > 0, 5f, "the day's events");
            yield return capture(device, "04-history-day");

            yield return Press(ListButtons()[0]);
            yield return Until(() => _app.Ui.Picture.texture != null, 5f, "the thumbnail");
            yield return capture(device, "05-event-card");

            yield return Press("Photos");
            yield return Until(() => _app.Ui.Picture.texture != null && !_app.Ui.Caption.text.StartsWith("Loading", StringComparison.Ordinal), 5f, "the photo");
            yield return capture(device, "06-photo-viewer-memory");
            yield return Press("Back");
            yield return Press("Back");

            yield return Press("Trail of the day");
            yield return Until(() => _app.History.Ribbon.IsShown && Body().Contains("Showing your trail"), 5f, "the trail");
            yield return capture(device, "07-history-day-trail");
            yield return CaptureGround(device, "08-trail-ribbon-on-the-ground");

            yield return Press("Back");
            _app.Feed.Put("Wikipedia (test)", new List<Place>
            {
                new Place("wiki_1", "Palace of Fine Arts", PlaceSource.Wikipedia, PlaceCategories.Wikipedia, Palace.LatitudeDeg, Palace.LongitudeDeg)
                {
                    Description = "Wikipedia",
                },
            });
            yield return Press("Here, before");
            yield return Until(() => ListButtons().Count > 0, 5f, "the memories here");
            yield return capture(device, "09-here-before");

            yield return Press("Photos here");
            yield return Until(() => Title().StartsWith("Photos here · 1 of ", StringComparison.Ordinal), 5f, "the viewer");
            yield return Press("Previous");
            yield return Until(() => _app.Ui.Caption.text.StartsWith(WikiSummary.Attribution, StringComparison.Ordinal), 5f, "Wikipedia's picture");
            yield return capture(device, "10-photo-viewer-wikipedia");
            yield return Press("Back");
            yield return Press("Back");

            yield return Press("Trail");
            yield return capture(device, "11-trail-windows");
        }

        // ---- Pictures ----------------------------------------------------------------------------------------------

        /// <summary>The headset's view of the panel: a camera at the viewer's eye, turned to the panel, over a dark room.</summary>
        private IEnumerator CaptureQuest(string device, string name)
        {
            // Buttons fade in over 60 ms after a page is built: let them settle.
            yield return new WaitForSecondsRealtime(0.25f);
            Canvas.ForceUpdateCanvases();
            Transform head = CompanionRig.Instance.Head;
            Transform panel = _app.Ui.Panel.transform;
            Texture2D picture = Render(1600, 1200, 62f, head.position, Quaternion.LookRotation(panel.position - head.position, Vector3.up));
            Keep(device, name, picture);
        }

        /// <summary>The phone's own camera, drawing a 1080 x 2400 screen through core's test surface.</summary>
        private IEnumerator CapturePhone(string device, string name)
        {
            yield return new WaitForSecondsRealtime(0.25f);
            Canvas.ForceUpdateCanvases();
            Camera camera = CompanionRig.Instance.Camera;
            camera.Render();
            Texture2D picture = Read(_surface.Texture);
            Keep(device, name, picture);
        }

        /// <summary>
        /// The trail from the viewer's eye, looking down the way it went (east-north-east, to Fort Mason) at the ground, with
        /// the panel out of the way.
        /// </summary>
        private IEnumerator CaptureGround(string device, string name)
        {
            _app.Ui.Panel.SetContentVisible(false);
            yield return null;
            Transform head = CompanionRig.Instance.Head;
            Transform root = _app.Session.ContentRoot;
            Vector3 north = root.TransformDirection(Vector3.forward);
            north.y = 0f;
            Vector3 along = Quaternion.AngleAxis(70f, Vector3.up) * north.normalized;
            Quaternion look = Quaternion.LookRotation(along, Vector3.up) * Quaternion.Euler(15f, 0f, 0f);
            Texture2D picture = Render(device == "phone" ? 1080 : 1600, device == "phone" ? 2400 : 1200, device == "phone" ? 100f : 90f, head.position, look);
            Keep(device, name, picture, 2000);
            _app.Ui.Panel.SetContentVisible(true);
        }

        private static Texture2D Render(int width, int height, float fieldOfView, Vector3 position, Quaternion rotation)
        {
            var go = new GameObject("Screenshot camera");
            try
            {
                var camera = go.AddComponent<Camera>();
                camera.enabled = false;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Background;
                camera.fieldOfView = fieldOfView;
                camera.nearClipPlane = 0.05f;
                camera.farClipPlane = 200f;
                go.transform.SetPositionAndRotation(position, rotation);
                var target = new RenderTexture(width, height, 24) { antiAliasing = 4 };
                camera.targetTexture = target;
                camera.Render();
                camera.targetTexture = null;
                Texture2D picture = Read(target);
                target.Release();
                UnityEngine.Object.Destroy(target);
                return picture;
            }
            finally
            {
                UnityEngine.Object.Destroy(go);
            }
        }

        private static Texture2D Read(RenderTexture target)
        {
            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = target;
            var picture = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
            picture.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
            picture.Apply();
            RenderTexture.active = previous;
            return picture;
        }

        /// <summary>
        /// Checks the picture shows something (a page fills a 200th of it at least; a view of the world, with a few pins in
        /// a dark room, a 2,000th), and writes it when the directory is set.
        /// </summary>
        private void Keep(string device, string name, Texture2D picture, int share = 200)
        {
            try
            {
                Color32[] pixels = picture.GetPixels32();
                int differing = pixels.Count(p => Mathf.Abs(p.r - pixels[0].r) + Mathf.Abs(p.g - pixels[0].g) + Mathf.Abs(p.b - pixels[0].b) > 24);
                Assert.Greater(differing, pixels.Length / share, name + " on " + device + " shows nothing but one colour");
                string directory = Environment.GetEnvironmentVariable(DirectoryVariable);
                if (string.IsNullOrEmpty(directory)) return;
                string folder = Path.Combine(directory, device);
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, name + ".png");
                File.WriteAllBytes(path, picture.EncodeToPNG());
                _written.Add(path);
            }
            finally
            {
                UnityEngine.Object.Destroy(picture);
            }
        }

        // ---- Helpers -----------------------------------------------------------------------------------------------

        private IEnumerator StartCompass(CompanionDevice device, bool memoryAddress = true, bool seedPosition = true)
        {
            if (seedPosition) _settings.SetString(LaunchOptions.PositionPrefsKey,
                Palace.LatitudeDeg.ToString("R", CultureInfo.InvariantCulture) + "," + Palace.LongitudeDeg.ToString("R", CultureInfo.InvariantCulture) + ",20");
            if (memoryAddress) _settings.SetString(LaunchOptions.MemoryUrlPrefsKey, FakeMemoryServer.Origin);
            CompanionRig rig = QuestInputDriver.BuildRig(device, out _root);
            // A long test can exceed the fallback timeout. Stop camera providers before
            // the first Start call so the host webcam can never become the scene.
            if (rig.Fallback != null) rig.Fallback.enabled = false;
            if (rig.Camera.TryGetComponent<ARCameraBackground>(out var live)) live.enabled = false;
            if (rig.CameraManager != null) rig.CameraManager.enabled = false;
            if (rig.Session != null) rig.Session.enabled = false;
            if (device == CompanionDevice.AndroidPhone || device == CompanionDevice.IPhone)
            {
                _surface = _captureScreen ?? ScreenTestSurface.Phone(portrait: true);
                WorldUi.ScreenForTests = _surface;
                CompanionRig.Instance.Camera.targetTexture = _surface.Texture;
                CompanionRig.Instance.Camera.backgroundColor = Background;
            }
            _compass = ScriptableObject.CreateInstance<CompassSettings>();
            if (device == CompanionDevice.MacOS)
            {
                _compass.simulatedLatitude = Palace.LatitudeDeg;
                _compass.simulatedLongitude = Palace.LongitudeDeg;
            }
            _compass.wikipedia = false;
            _compass.openStreetMap = false;
            _compass.memories = false;
            _compass.endpoints = ServiceEndpoints.CreateEmpty();
            _app = _root.AddComponent<CompassApp>();
            _app.settings = _compass;
            yield return Until(() => Find("Settings") != null && _app.Session != null && (!seedPosition || _app.Session.Estimate.HasPosition), 5f, "Compass's home screen");
            _app.Memory.UtcNow = _server.Clock;
            yield return null;
        }

        private string Title() => _app.Ui.Panel.Title.text;
        private string Body() => _app.Ui.Panel.Body.text;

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
            yield return null;
        }

        private List<Button> ListButtons() =>
            _app.Ui.List.Cast<Transform>().Select(t => t.GetComponent<Button>()).Where(b => b != null && b.gameObject.activeInHierarchy).ToList();
    }
}

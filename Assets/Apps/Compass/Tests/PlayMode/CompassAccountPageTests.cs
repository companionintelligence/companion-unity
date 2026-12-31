using System;
using System.Collections;
using System.Linq;
using Companion.Core.Auth;
using Companion.Core.Net;
using Companion.Core.Settings;
using Companion.Core.Tests.PlayMode;
using Companion.Core.UI;
using Companion.Core.XR;
using Companion.Geo.Unity;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace Companion.Apps.Compass.Tests.PlayMode
{
    /// <summary>
    /// Compass's Settings > Companion Account (a CI Portal sign-in, <see cref="PortalAccountPage"/>) on a Quest rig, pressed
    /// with a controller's ray: the code in large type (no QR code in a headset), a new code, the approval, the Memory the sign-in found through the
    /// Portal and reads with its token, and sign-out. Compass starts with its place sources off and no position (the Editor
    /// has no location), so little but the sign-in is fetched. The Portal (core's <see cref="FakePortal"/>, with the
    /// person's list of Memories), the Memory (<see cref="FakeMemoryServer"/>) and the settings are in memory, so nothing
    /// is sent and the Editor's PlayerPrefs stay as they are.
    /// </summary>
    public class CompassAccountPageTests : InputTestFixture
    {
        private const string Portal = "https://portal.example.org";

        private QuestInputDriver _driver;
        private FakePortal _portal;
        private FakeMemoryServer _memory;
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
            // The Portal's clock is the wall clock, as the sign-in's is, so the tokens' iat and exp are real times.
            _portal = new FakePortal { Interval = 1, PickedMemory = "dev-2", Clock = () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
            CompassApp.PortalTransportForTests = new PortalWithMemories(_portal);
            CompassApp.PortalSettingsForTests = _settings;
            _memory = new FakeMemoryServer { AcceptsToken = token => token == _portal.LastAccessToken };
            GeoWeb.TransportForTests = _memory;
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
            CompassApp.PortalSettingsForTests = null;
            GeoWeb.TransportForTests = null;
            ConfigOverrides.ResetToDefaults();
            base.TearDown();
        }

        /// Compass on the Quest rig, with the CI Portal's address as typed in a setting (none: the public Portal's).
        private IEnumerator StartCompass(string portal)
        {
            if (portal != null) _settings.SetString(ServiceEndpoints.PrefsKey(CompanionService.Portal), portal);
            QuestInputDriver.BuildQuestRig(out _root);
            _compass = ScriptableObject.CreateInstance<CompassSettings>();
            _compass.wikipedia = false;
            _compass.openStreetMap = false;
            _compass.memories = false;
            _compass.endpoints = ServiceEndpoints.CreateEmpty();
            _app = _root.AddComponent<CompassApp>();
            _app.settings = _compass;
            yield return Until(() => Find("Settings") != null && _app.Portal != null && PortalResolved(), 5f, "Compass's home screen and its CI Portal address");
            yield return null; // the panel places itself in front of the viewer in LateUpdate
        }

        /// The Portal's address has been looked up (a coroutine reads the build's file first), usable or not: until then it
        /// is the sign-in's empty one, which came from nowhere.
        private bool PortalResolved() => _app.Portal.Address.Source != null;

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

        private IEnumerator Press(QuestInputDriver.Hand hand, string name)
        {
            Button button = Find(name);
            Assert.IsNotNull(button, name + " is not on the panel");
            Assert.IsTrue(button.IsInteractable(), name + " is not interactable");
            yield return _driver.AimAt(hand, button.transform.position);
            yield return _driver.Click(hand);
            yield return null;
            yield return null; // Compass rebuilds a screen's buttons; the old ones go at the end of the frame
        }

        private string Title => _app.Ui.Panel.Title.text;
        private string Body => _app.Ui.Panel.Body.text;
        private Text Lead => _app.Ui.Lead;

        private static float Top(RectTransform rect) => Corners(rect)[1].y;
        private static float Bottom(RectTransform rect) => Corners(rect)[0].y;

        private static Vector3[] Corners(RectTransform rect)
        {
            var corners = new Vector3[4];
            rect.GetWorldCorners(corners);
            return corners;
        }

        private string KeptToken()
        {
            EndpointUrl.TryParse(Portal, out EndpointUrl url, out _);
            return SettingsSignInStore.TokenFor(_settings, DeviceClientIds.Compass, url);
        }

        [UnityTest]
        public IEnumerator ColdStart_DoesNotReenableAPausedKey()
        {
            _settings.SetString(CompassApp.MemoryUrlPrefsKey, FakeMemoryServer.Origin);
            _settings.SetString(CompassApp.MemoryKeyPrefsKey, FakeMemoryServer.Key);
            _settings.SetString(CompassApp.PausedMemoryPrefsKey, "1");
            yield return StartCompass(Portal);
            Assert.IsFalse(_app.Memory.IsConfigured);
            Assert.IsNull(_app.Memory.ApiKey);
            yield return Press(_driver.AddTouchPlusController(right: true), "Settings");
            StringAssert.Contains("Public places only", Body);
            StringAssert.DoesNotContain(FakeMemoryServer.Key, Body);
            Assert.IsFalse(_memory.Requests.Any());
        }

        [UnityTest]
        public IEnumerator StartingACode_SuspendsThePreviousKey_EvenOnCancelAndSignOut()
        {
            yield return StartCompass(Portal);
            var controller = _driver.AddTouchPlusController(right: true);
            _app.TypedMemoryAddressForTests(FakeMemoryServer.Origin);
            _app.TypedMemoryKeyForTests(FakeMemoryServer.Key);
            Assert.IsTrue(_app.Memory.IsConfigured);
            yield return Press(controller, "Settings");
            yield return Press(controller, "Companion Account");
            Assert.IsFalse(_app.Memory.IsConfigured, "pause private reads before approval");
            Assert.IsNull(_app.Memory.ApiKey);
            Assert.AreEqual("1", _settings.GetString(CompassApp.PausedMemoryPrefsKey));
            yield return Press(controller, "Cancel");
            Assert.IsFalse(_app.Memory.IsConfigured);
            StringAssert.Contains("Public places only", Body);
            yield return Press(controller, "Companion Account");
            _portal.Approve();
            yield return Until(() => _app.Memory.UsesPortalSignIn, 5f, "the approved sign-in");
            yield return Press(controller, "Sign out");
            Assert.IsFalse(_app.Memory.IsConfigured, "sign-out never resumes the old key");
            Assert.IsNull(_app.Memory.ApiKey);
            Assert.IsNull(_app.Selected);
            Assert.IsNull(_app.History.Days);
            Assert.AreEqual("1", _settings.GetString(CompassApp.PausedMemoryPrefsKey));
            yield return Press(controller, "Back");
            _app.TypedMemoryKeyForTests(FakeMemoryServer.Key);
            Assert.IsTrue(_app.Memory.IsConfigured, "entering the key explicitly reconnects");
            Assert.IsNull(_settings.GetString(CompassApp.PausedMemoryPrefsKey));
        }

        [UnityTest]
        public IEnumerator Settings_ShowsTheLicences_AndTheirBackTakesTheRay()
        {
            yield return StartCompass(Portal);
            var controller = _driver.AddTouchPlusController(right: true);
            yield return Press(controller, "Settings");
            yield return Press(controller, LicencesPage.Title);
            Assert.AreEqual(LicencesPage.Title, Title);
            Assert.IsNull(Find("Memory key"), "in place of Settings");
            yield return Press(controller, LicencesPage.BackName);
            Assert.AreEqual("Settings", Title);
            Assert.IsNotNull(Find("Memory key"));
        }

        [UnityTest]
        public IEnumerator Settings_SignsInWithACode_ReadsTheMemoryPicked_ThenSignsOut()
        {
            yield return StartCompass(Portal);
            var controller = _driver.AddTouchPlusController(right: true);

            yield return Press(controller, "Settings");
            Assert.AreEqual("Settings", Title);
            StringAssert.Contains("Companion Account: not signed in", Body);
            Assert.IsFalse(_app.Memory.IsConfigured);

            yield return Press(controller, "Companion Account");
            Assert.AreEqual(PortalAccountPage.Title, Title);
            Assert.IsTrue(_app.AccountPage.IsShowing);
            StringAssert.Contains("Sign in and choose your Memory", Body);
            Assert.AreEqual("QR for cast", _app.AccountPage.Build().Primary);
            Assert.AreEqual("WDJB-MJHT", Lead.text, "the code, grouped, in large type");
            Assert.IsTrue(Lead.gameObject.activeInHierarchy);
            Assert.Greater(Lead.fontSize, 2 * _app.Ui.Panel.Body.fontSize, "more than twice the body's size");
            Assert.GreaterOrEqual(Bottom(Lead.rectTransform), Top(_app.Ui.Panel.Body.rectTransform) - 0.0001f, "above the text that says where to enter it");
            StringAssert.DoesNotContain("WDJB-MJHT", Body, "said once, in large type");
            StringAssert.Contains("\nportal.example.org/device\n", Body, "the address as it is typed, on a line of its own");
            Assert.IsNull(_app.AccountPage.Qr, "no QR code: no phone's camera sees inside a headset");
            Assert.IsNull(_app.Ui.Picture.texture);
            Assert.IsNull(Find("Open link"), "a headset opens no browser: the person approves on their phone");
            StringAssert.Contains("\"client_id\":\"companion-unity-compass\"", _portal.To(PortalSignIn.CodePath).Single().Body);

            yield return Press(controller, "QR for cast");
            Assert.IsNotNull(_app.AccountPage.Qr);
            Assert.AreSame(_app.AccountPage.Qr, _app.Ui.Picture.texture);
            yield return Press(controller, "Hide QR");
            Assert.IsNull(_app.Ui.Picture.texture);
            yield return Press(controller, "QR for cast");
            yield return Press(controller, "New code");
            Assert.AreEqual("BCDF-GHJK", Lead.text, "the new code replaces the old one");
            Assert.IsNull(_app.Ui.Picture.texture, "a new code must not leave a previous QR on screen");
            yield return Press(controller, "QR for cast");
            Assert.IsNotNull(_app.AccountPage.Qr);

            _portal.Approve();
            yield return Until(() => _app.Portal.SignedIn && _app.Portal.State == CompassPortal.MemoryState.Found, 5f, "the approved sign-in and its Memory");
            Assert.AreEqual(_portal.LastAccessToken, KeptToken(), "kept for Compass on this Portal");
            Assert.IsTrue(_app.Memory.UsesPortalSignIn, "Compass reads the Memory picked, with the sign-in");
            Assert.AreEqual(FakeMemoryServer.Origin, _app.Memory.ServerUrl);
            Assert.AreEqual(PortalAccountPage.SignedInTitle, Title, "signed in, the page is the account's, not a sign-in");
            StringAssert.Contains("Signed in as Someone Example (someone@example.org).", Body);
            StringAssert.Contains("Your Memory: Office Hub, memory.example.org.", Body);
            Assert.IsNull(_app.AccountPage.Qr, "no code, no QR code");
            Assert.IsFalse(Lead.gameObject.activeSelf, "no code, no lead line");
            foreach (string secret in _portal.Secrets) StringAssert.DoesNotContain(secret, Body);

            // The token reads the history, behind Memory's gateway, with nothing else.
            var days = _app.Memory.ActivityDaysAsync(DateTime.Today.AddDays(-2), DateTime.Today);
            yield return Until(() => days.IsCompleted, 5f, "Memory's answer");
            Assert.IsTrue(days.Result.Ok, days.Result.Error);
            FakeMemoryServer.Request read = _memory.Requests.Last(r => r.Operation == "CompanionCompassActivityDays");
            Assert.AreEqual("/api/graphql", read.Path);
            Assert.AreEqual("Bearer " + _portal.LastAccessToken, read.Header("Authorization"));
            Assert.IsNull(read.Header("x-api-key"));

            // The kinds: a Memory released before Companion-Memory #3757 refuses them to the token; one with it reads them.
            var refused = _app.Memory.EventTypesAsync();
            yield return Until(() => refused.IsCompleted, 5f, "an older Memory's answer on the kinds");
            Assert.IsTrue(refused.Result.IsForbidden, refused.Result.Error);
            _memory.PinsAndKindsInHistoryScope = true;
            var kinds = _app.Memory.EventTypesAsync();
            yield return Until(() => kinds.IsCompleted, 5f, "a newer Memory's answer on the kinds");
            Assert.IsTrue(kinds.Result.HasValue, kinds.Result.Error);
            CollectionAssert.AreEquivalent(new[] { "photo", "visited" }, kinds.Result.Value);
            FakeMemoryServer.Request kindsRead = _memory.Requests.Last(r => r.Operation == "CompanionCompassEventTypes");
            Assert.AreEqual("Bearer " + _portal.LastAccessToken, kindsRead.Header("Authorization"));

            yield return Press(controller, "Sign out");
            Assert.IsNull(KeptToken(), "Sign out drops the tokens");
            Assert.IsFalse(_settings.Keys.Any(k => k.EndsWith(".Session")));
            Assert.AreEqual(PortalAccountPage.Title, Title, "signed out, it asks to sign in again");
            Assert.IsFalse(_app.Memory.UsesPortalSignIn);
            Assert.IsFalse(_app.Memory.IsConfigured, "nothing typed in: no Memory to read");

            yield return Press(controller, "Back");
            Assert.IsFalse(_app.AccountPage.IsShowing);
            Assert.AreEqual("Settings", Title, "Back comes back to Settings");
            StringAssert.Contains("Companion Account: not signed in", Body);
        }

        [UnityTest]
        public IEnumerator OlderPortalMemory_StaysOnTheForbiddenKindsMessage_AndSignOutClearsHistory()
        {
            const string kinds = "CompanionCompassEventTypes";
            yield return StartCompass(Portal);
            var controller = _driver.AddTouchPlusController(right: true);
            yield return Press(controller, "Settings");
            yield return Press(controller, "Companion Account");
            _portal.Approve();
            yield return Until(() => _app.Memory.UsesPortalSignIn, 5f, "the approved sign-in");
            yield return Press(controller, "Back");
            yield return Press(controller, "Back");
            yield return Press(controller, "History");
            yield return Until(() => _app.History.Days != null, 5f, "the first account's days");
            yield return Press(controller, "Back");
            yield return Press(controller, "Filters");
            _memory.Held.Add(kinds);
            yield return Press(controller, "Kinds of memory");
            _memory.Release();
            yield return Until(() => Body.Contains("needs a Memory key") || _memory.Operations(kinds).Count > 1, 5f, "the refusal");
            for (int i = 0; i < 4; i++) yield return null;
            Assert.AreEqual(1, _memory.Operations(kinds).Count);
            _app.Portal.SignOut();
            yield return null;
            Assert.IsNull(_app.History.Days);
            Assert.IsFalse(_app.Memory.IsConfigured);
            Assert.AreEqual("Companion Compass", Title);
        }

        [UnityTest]
        public IEnumerator WithNoPortalNamed_SignInGoesStraightToACode_OnThePublicPortal()
        {
            yield return StartCompass(null);
            Assert.AreEqual(CompassPortal.PublicAddress, _app.Portal.Origin, "the public Portal, when nothing names another");
            Assert.AreEqual(string.Empty, _compass.endpoints.AssetValue(CompanionService.Portal), "the app's own addresses stay as they are");
            var controller = _driver.AddTouchPlusController(right: true);
            yield return Press(controller, "Settings");
            StringAssert.Contains("Companion Account: not signed in", Body);

            yield return Press(controller, "Companion Account");
            Assert.AreEqual(PortalAccountPage.Title, Title);
            Assert.AreEqual("WDJB-MJHT", Lead.text, "a code at once, with no address to type first");
            StringAssert.StartsWith(CompassPortal.PublicAddress + "/", _portal.To(PortalSignIn.CodePath).Single().Url);

            yield return Press(controller, "Cancel");
            Assert.AreEqual("Settings", Title);
        }

        [UnityTest]
        public IEnumerator WithAnAddressItCantUse_ThePageAsksForOne_ThenSignsInThere()
        {
            // Plain http to a host off the local network: refused by every build.
            yield return StartCompass("http://portal.example.org");
            var controller = _driver.AddTouchPlusController(right: true);
            yield return Press(controller, "Settings");
            StringAssert.Contains("Companion Account: needs a CI Portal address", Body);

            yield return Press(controller, "Companion Account");
            StringAssert.StartsWith("The CI Portal address can't be used.\n", Body);
            StringAssert.Contains("Press Portal address to type one, such as hub.ci.computer.", Body);
            Assert.IsFalse(Lead.gameObject.activeSelf, "no code");
            Assert.IsNotNull(Find("Portal address"));
            Assert.IsNull(Find("New code"), "no code to ask for");
            Assert.AreEqual(0, _portal.Requests.Count, "nothing is sent");

            _app.TypedPortalAddressForTests("portal.example.org");
            yield return null;
            yield return null;
            Assert.AreEqual(Portal, _settings.GetString(ServiceEndpoints.PrefsKey(CompanionService.Portal)), "kept, with https:// added");
            Assert.AreEqual(PortalAccountPage.Title, Title);
            Assert.AreEqual("WDJB-MJHT", Lead.text, "a code from the Portal typed");

            yield return Press(controller, "Cancel");
            Assert.AreEqual("Settings", Title);
            StringAssert.Contains("Companion Account: not signed in", Body);

            _app.TypedPortalAddressForTests(string.Empty);
            Assert.AreEqual(CompassPortal.PublicAddress, _app.Portal.Origin, "a blank address goes back to the public Portal");
        }
    }
}

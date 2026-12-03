using System;
using System.Collections;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Companion.Core.Auth;
using Companion.Core.Net;
using Companion.Core.Settings;
using Companion.Core.Tests.PlayMode;
using Companion.Core.XR;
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
    /// Compass's Settings > Companion Account (a CI Portal sign-in, <see cref="PortalAccountPage"/>) on a Quest rig, pressed
    /// with a controller's ray: the code and its QR code, a new code, the approval, the Memory the sign-in found through the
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

        /// Compass on the Quest rig, with the CI Portal's address as typed in a setting (none: no address at all).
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
            yield return Until(() => Find("Settings") != null && _app.Portal != null && PortalResolved(portal != null),
                               5f, "Compass's home screen and its CI Portal address");
            yield return null; // the panel places itself in front of the viewer in LateUpdate
        }

        /// The Portal's address has been looked up (a coroutine reads the build's file first): usable, or none set.
        private bool PortalResolved(bool expected) =>
            expected ? _app.Portal.HasAddress : _app.Portal.Address.Status == EndpointStatus.NotConfigured;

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

        private string KeptToken()
        {
            EndpointUrl.TryParse(Portal, out EndpointUrl url, out _);
            return SettingsSignInStore.TokenFor(_settings, DeviceClientIds.Compass, url);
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
            StringAssert.Contains("WDJB-MJHT", Body, "the code, grouped");
            StringAssert.Contains("https://portal.example.org/device", Body);
            Assert.IsNotNull(_app.AccountPage.Qr, "the QR code of the address with the code in it");
            Assert.AreSame(_app.AccountPage.Qr, _app.Ui.Picture.texture);
            Assert.IsNull(Find("Open link"), "a headset opens no browser: the person approves on their phone");
            StringAssert.Contains("\"client_id\":\"companion-unity-compass\"", _portal.To(PortalSignIn.CodePath).Single().Body);

            yield return Press(controller, "New code");
            StringAssert.Contains("BCDF-GHJK", Body);

            _portal.Approve();
            yield return Until(() => _app.Portal.SignedIn && _app.Portal.State == CompassPortal.MemoryState.Found, 5f, "the approved sign-in and its Memory");
            Assert.AreEqual(_portal.LastAccessToken, KeptToken(), "kept for Compass on this Portal");
            Assert.IsTrue(_app.Memory.UsesPortalSignIn, "Compass reads the Memory picked, with the sign-in");
            Assert.AreEqual(FakeMemoryServer.Origin, _app.Memory.ServerUrl);
            Assert.AreEqual(PortalAccountPage.SignedInTitle, Title, "signed in, the page is the account's, not a sign-in");
            StringAssert.Contains("Signed in as Someone Example (someone@example.org).", Body);
            StringAssert.Contains("Your Memory: Office Hub, memory.example.org.", Body);
            Assert.IsNull(_app.AccountPage.Qr, "no code, no QR code");
            foreach (string secret in _portal.Secrets) StringAssert.DoesNotContain(secret, Body);

            // The token reads the history, behind Memory's gateway, with nothing else.
            var days = _app.Memory.ActivityDaysAsync(DateTime.Today.AddDays(-2), DateTime.Today);
            yield return Until(() => days.IsCompleted, 5f, "Memory's answer");
            Assert.IsTrue(days.Result.Ok, days.Result.Error);
            FakeMemoryServer.Request read = _memory.Requests.Last(r => r.Operation == "CompanionCompassActivityDays");
            Assert.AreEqual("/api/graphql", read.Path);
            Assert.AreEqual("Bearer " + _portal.LastAccessToken, read.Header("Authorization"));
            Assert.IsNull(read.Header("x-api-key"));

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
        public IEnumerator WithoutAPortalAddress_ThePageAsksForOne_ThenSignsInThere()
        {
            yield return StartCompass(null);
            var controller = _driver.AddTouchPlusController(right: true);
            yield return Press(controller, "Settings");
            StringAssert.Contains("Companion Account: needs a CI Portal address", Body);

            yield return Press(controller, "Companion Account");
            StringAssert.StartsWith("No CI Portal address is set.", Body);
            Assert.IsNotNull(Find("Portal address"));
            Assert.IsNull(Find("New code"), "no code to ask for");
            Assert.AreEqual(0, _portal.Requests.Count, "nothing is sent");

            _app.TypedPortalAddressForTests("portal.example.org");
            yield return null;
            yield return null;
            Assert.AreEqual(Portal, _settings.GetString(ServiceEndpoints.PrefsKey(CompanionService.Portal)), "kept, with https:// added");
            Assert.AreEqual(PortalAccountPage.Title, Title);
            StringAssert.Contains("WDJB-MJHT", Body, "a code from the Portal typed");

            yield return Press(controller, "Cancel");
            Assert.AreEqual("Settings", Title);
            StringAssert.Contains("Companion Account: not signed in", Body);
        }

        /// <summary>
        /// The CI Portal with the person's list of Memories (<c>GET /api/users/me/apps</c>, for the last access token only):
        /// the one picked (<c>dev-2</c>) is the in-memory Memory. Every other request goes to core's <see cref="FakePortal"/>.
        /// </summary>
        private sealed class PortalWithMemories : IHttpTransport
        {
            private readonly FakePortal _portal;

            public PortalWithMemories(FakePortal portal) => _portal = portal;

            public Task<HttpReply> SendAsync(HttpCall call, CancellationToken cancellationToken = default)
            {
                if (call.Method != "GET" || FakeSignInServer.PathOf(call.Url) != MemoryLookup.AppsPath) return _portal.SendAsync(call, cancellationToken);
                call.Headers.TryGetValue("Authorization", out string authorization);
                if (authorization != "Bearer " + _portal.LastAccessToken)
                    return Task.FromResult(FakePortal.Json(401, "{\"error\":\"Invalid or expired access token\",\"code\":\"INVALID_TOKEN\"}"));
                return Task.FromResult(FakePortal.Json(200,
                    "{\"apps\":[{\"slug\":\"ci-memory\",\"url\":\"" + FakeMemoryServer.Origin + "\",\"deviceName\":\"Office Hub\",\"deviceSlug\":\"office-hub\"," +
                    "\"resource\":\"urn:ci:device:dev-2\",\"source\":\"hub\"}]}"));
            }
        }
    }
}

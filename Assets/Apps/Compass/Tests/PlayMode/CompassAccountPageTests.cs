using System;
using System.Collections;
using System.Linq;
using Companion.Core.Auth;
using Companion.Core.Net;
using Companion.Core.Settings;
using Companion.Core.Tests.PlayMode;
using Companion.Core.UI;
using Companion.Core.XR;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace Companion.Apps.Compass.Tests.PlayMode
{
    /// <summary>
    /// Compass's Settings > Companion Account (core's AccountPage) on a Quest rig, pressed with a controller's ray. Compass
    /// starts with its place sources off and no position (the Editor has no location), so nothing is fetched; the Scan
    /// server's sign-in routes and the settings are in memory, so nothing is sent and the Editor's PlayerPrefs stay as they are.
    /// </summary>
    public class CompassAccountPageTests : InputTestFixture
    {
        private const string Server = "https://scan.example.org:5173";

        private QuestInputDriver _driver;
        private FakeSignInServer _server;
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
            _server = new FakeSignInServer { Interval = 1 };
            CompanionAccount.TransportForTests = _server;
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
            CompanionAccount.TransportForTests = null;
            ConfigOverrides.ResetToDefaults();
            base.TearDown();
        }

        /// Compass on the Quest rig, with its Scan server address as typed in a setting (none: no address at all).
        private IEnumerator StartCompass(string scanServer)
        {
            if (scanServer != null) _settings.SetString(ServiceEndpoints.PrefsKey(CompanionService.ScanServer), scanServer);
            QuestInputDriver.BuildQuestRig(out _root);
            _compass = ScriptableObject.CreateInstance<CompassSettings>();
            _compass.wikipedia = false;
            _compass.openStreetMap = false;
            _compass.memories = false;
            _compass.endpoints = ServiceEndpoints.CreateEmpty();
            _app = _root.AddComponent<CompassApp>();
            _app.settings = _compass;
            yield return Until(() => Find("Settings") != null && _app.Account != null && _app.Account.Server.IsUsable == (scanServer != null),
                               5f, "Compass's home screen and its Scan server address");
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

        private static string StoredToken()
        {
            EndpointUrl.TryParse(Server, out EndpointUrl url, out _);
            return SettingsSignInStore.TokenFor(ConfigOverrides.Store, DeviceClientIds.Compass, url);
        }

        [UnityTest]
        public IEnumerator Settings_OpensTheSignInPage_WithTheGroupedCode_ThenSignsInAndOut()
        {
            yield return StartCompass(Server);
            var controller = _driver.AddTouchPlusController(right: true);

            yield return Press(controller, "Settings");
            Assert.AreEqual("Settings", _app.Ui.Panel.Title.text);
            StringAssert.Contains("Scan server: " + Server, _app.Ui.Panel.Body.text);
            StringAssert.Contains("Companion Account: not signed in", _app.Ui.Panel.Body.text);

            yield return Press(controller, "Companion Account");
            AccountPage page = _app.Ui.AccountPage;
            Assert.IsNotNull(page);
            Assert.IsTrue(page.Visible);
            Assert.AreEqual(AccountPage.Title, _app.Ui.Panel.Title.text);
            Assert.IsFalse(_app.Ui.Panel.Body.gameObject.activeInHierarchy, "the screen's own text gives way to the page");
            Assert.AreEqual("WDJB-MJHT", page.CodeText.text, "the code, grouped");
            Assert.AreEqual("WDJB-MJHT", page.CodeBesideText.text);
            Assert.AreEqual(Server + "/authenticate/device?user_code=WDJBMJHT", page.QrPayload);
            Assert.IsTrue(page.QrImage.gameObject.activeInHierarchy);
            StringAssert.Contains("Compass does not use your Companion Account yet", page.StatusText.text, "what signing in does in Compass");
            StringAssert.Contains("\"client_id\":\"companion-unity-compass\"", _server.To(DeviceSignIn.CodePath).Single().Body);

            yield return Press(controller, AccountPage.NewCodeName);
            Assert.AreEqual("BCDF-GHJK", page.CodeText.text);

            _server.Approve();
            yield return Until(() => _app.Account.SignIn.State == DeviceSignInState.SignedIn, 5f, "the approved sign-in");
            Assert.AreEqual(_server.LastToken, StoredToken(), "kept for Compass on this Scan server");
            Assert.AreEqual("Signed in", page.HeadlineText.text);
            Assert.AreEqual(AccountPage.SignedInTitle, _app.Ui.Panel.Title.text, "signed in, the page is the account's, not a sign-in");

            yield return Press(controller, AccountPage.SignOutName);
            Assert.IsNull(StoredToken(), "Sign out drops the token");
            Assert.AreEqual(AccountPage.Title, _app.Ui.Panel.Title.text, "signed out, it asks to sign in again");
            Assert.IsFalse(_settings.Keys.Any(k => k.EndsWith(".Session")));

            yield return Press(controller, AccountPage.CancelName);
            Assert.IsFalse(page.Visible);
            Assert.AreEqual("Settings", _app.Ui.Panel.Title.text, "Back comes back to Settings");
            Assert.IsTrue(_app.Ui.Panel.Body.gameObject.activeInHierarchy);
        }

        [UnityTest]
        public IEnumerator WithoutAScanServerAddress_ThePageSaysSignInNeedsOne()
        {
            yield return StartCompass(null);
            var controller = _driver.AddTouchPlusController(right: true);
            yield return Press(controller, "Settings");
            StringAssert.Contains("Scan server: none set", _app.Ui.Panel.Body.text);
            StringAssert.Contains("Companion Account: needs a Scan server address", _app.Ui.Panel.Body.text);
            yield return Press(controller, "Companion Account");
            AccountPage page = _app.Ui.AccountPage;
            Assert.AreEqual("No Scan server set", page.HeadlineText.text);
            StringAssert.Contains("Sign-in needs a Scan server address", page.StatusText.text);
            Assert.IsNull(Find(AccountPage.NewCodeName), "no code to ask for");
            Assert.AreEqual(0, _server.Requests.Count, "nothing is sent");
            yield return Press(controller, AccountPage.CancelName);
            Assert.AreEqual("Settings", _app.Ui.Panel.Title.text);
        }
    }
}

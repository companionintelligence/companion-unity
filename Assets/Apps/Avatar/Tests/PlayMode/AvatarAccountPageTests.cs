using System;
using System.Collections;
using System.Linq;
using Companion.AI.Unity;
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

namespace Companion.Avatar.Tests.PlayMode
{
    /// <summary>
    /// The avatar's Settings > Companion Account row and its sign-in page (core's AccountPage), on a Quest rig, pressed with a
    /// controller's ray. The settings panel runs on an AI config with no servers and no language model, so nothing reaches
    /// an LLM or speech server; CI Portal's device grant and the settings are in memory, so nothing is sent and the
    /// Editor's PlayerPrefs stay as they are.
    /// </summary>
    public class AvatarAccountPageTests : InputTestFixture
    {
        private const string Server = "https://portal.example.org";

        private QuestInputDriver _driver;
        private FakePortal _server;
        private MemorySettingsStore _settings;
        private GameObject _root;
        private GameObject _host;
        private AiConfig _config;
        private AvatarSettingsPanel _panel;

        public override void Setup()
        {
            base.Setup();
            _driver = new QuestInputDriver(this);
            _driver.RegisterOpenXrLayouts();
            _settings = new MemorySettingsStore();
            ConfigOverrides.Store = _settings;
            _server = new FakePortal { Interval = 1, VerificationUri = Server + "/device" };
            CompanionAccount.TransportForTests = _server;
        }

        public override void TearDown()
        {
            if (_host != null) UnityEngine.Object.DestroyImmediate(_host);
            if (_root != null) UnityEngine.Object.DestroyImmediate(_root);
            if (_config != null)
            {
                UnityEngine.Object.DestroyImmediate(_config.llm);
                UnityEngine.Object.DestroyImmediate(_config.voice);
                UnityEngine.Object.DestroyImmediate(_config);
            }
            QuestInputDriver.DestroyEventSystems();
            CompanionAccount.TransportForTests = null;
            ConfigOverrides.ResetToDefaults();
            base.TearDown();
        }

        /// The settings panel on the Quest rig, open, with the Portal address as typed in a setting.
        private IEnumerator OpenSettings(string portalServer)
        {
            if (portalServer != null) _settings.SetString(ServiceEndpoints.PrefsKey(CompanionService.Portal), portalServer);
            QuestInputDriver.BuildQuestRig(out _root);
            _config = ScriptableObject.CreateInstance<AiConfig>();
            _config.llm = ScriptableObject.CreateInstance<LlmConfig>();
            _config.voice = ScriptableObject.CreateInstance<VoiceConfig>();
            _host = new GameObject("Avatar settings under test");
            _panel = _host.AddComponent<AvatarSettingsPanel>();
            _panel.Configure(_config, null);
            bool expectedUsable = EndpointUrl.TryParse(portalServer ?? Server, out _, out _);
            yield return Until(() =>
            {
                EndpointCheck server = _panel.Account.Server;
                return expectedUsable ? server.IsUsable : !server.IsUsable && !string.IsNullOrEmpty(server.Message);
            }, 5f, "the account's CI Portal address");
            _panel.Open();
            yield return Until(() => Find("Account") != null, 5f, "the account row");
            yield return null; // placed in front of the viewer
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
            yield return null; // the rows are rebuilt on a change; the old ones go at the end of the frame
        }

        private static string PersistentToken()
        {
            EndpointUrl.TryParse(Server, out EndpointUrl url, out _);
            return SettingsSignInStore.TokenFor(ConfigOverrides.Store, DeviceClientIds.Avatar, url);
        }

        [UnityTest]
        public IEnumerator TheAccountRow_OpensTheSignInPage_WithTheGroupedCode_ThenSignsInAndOut()
        {
            yield return OpenSettings(Server);
            var controller = _driver.AddTouchPlusController(right: true);
            StringAssert.Contains("Companion Account:  not signed in", GameObject.Find("CompanionAccount").GetComponentInChildren<Text>().text);

            yield return Press(controller, "Account");
            AccountPage page = _panel.AccountPage;
            Assert.IsNotNull(page);
            Assert.IsTrue(page.Visible);
            Assert.AreEqual(AccountPage.Title, _panel.Panel.Title.text);
            Assert.IsNull(Find("Close"), "the rows and Close give way to the page");
            Assert.AreEqual("WDJB-MJHT", page.CodeText.text, "the code, grouped");
            Assert.AreEqual(Server + "/device?user_code=WDJBMJHT", page.QrPayload);
            StringAssert.Contains("profile only", page.StatusText.text, "what signing in does in the avatar");
            StringAssert.Contains("\"client_id\":\"companion-unity-avatar\"", _server.To(PortalSignIn.CodePath).Single().Body);

            yield return Press(controller, AccountPage.NewCodeName);
            Assert.AreEqual("BCDF-GHJK", page.CodeText.text);

            _server.Approve();
            yield return Until(() => _panel.Account.SignIn.State == DeviceSignInState.SignedIn, 5f, "the approved sign-in");
            Assert.IsTrue(_panel.Account.Portal.HasSession, "the approved session is active for this app run");
            Assert.IsNull(PersistentToken(), "Portal tokens stay in memory, not PlayerPrefs");
            Assert.AreEqual(AccountPage.SignedInTitle, _panel.Panel.Title.text, "signed in, the page is the account's, not a sign-in");

            yield return Press(controller, AccountPage.SignOutName);
            Assert.IsFalse(_panel.Account.Portal.HasSession, "sign out drops the session");
            Assert.IsNull(PersistentToken(), "sign out leaves no persistent token");
            Assert.AreEqual(AccountPage.Title, _panel.Panel.Title.text, "signed out, it asks to sign in again");
            Assert.IsFalse(_settings.Keys.Any(k => k.EndsWith(".Session")));

            yield return Press(controller, AccountPage.CancelName);
            Assert.IsFalse(page.Visible);
            Assert.AreEqual("Settings", _panel.Panel.Title.text, "Back comes back to the settings");
            Assert.IsNotNull(Find("Close"));
        }

        [UnityTest]
        public IEnumerator WithAnInvalidPortalAddress_ThePageSaysSignInNeedsOne()
        {
            yield return OpenSettings("ftp://not-a-portal-url");
            Assert.IsFalse(_panel.Account.Server.IsUsable, _panel.Account.Server.ToString());
            var controller = _driver.AddTouchPlusController(right: true);
            StringAssert.Contains("needs a CI Portal address", GameObject.Find("CompanionAccount").GetComponentInChildren<Text>().text);
            yield return Press(controller, "Account");
            AccountPage page = _panel.AccountPage;
            StringAssert.Contains("CI Portal", page.HeadlineText.text);
            StringAssert.Contains("CI Portal address", page.StatusText.text);
            Assert.IsNull(Find(AccountPage.NewCodeName));
            Assert.AreEqual(0, _server.Requests.Count, "nothing is sent");
            yield return Press(controller, AccountPage.CancelName);
            Assert.AreEqual("Settings", _panel.Panel.Title.text);
        }
    }
}

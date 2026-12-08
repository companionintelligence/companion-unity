using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Companion.AI.Unity;
using Companion.Core.Auth;
using Companion.Core.Devices;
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
    /// Pictures of the avatar's panels on a Quest rig, for a development contact sheet (tools/contact-sheet.ps1): the
    /// first-run notice about the answers, the main panel, Settings (also while an address is typed, and with long server
    /// addresses saved), and the Companion Account's sign-in, each seen from the viewer's eye
    /// (<see cref="PanelPictures"/>); Settings and the sign-in again on an XREAL Aura rig, which has its own panel size.
    /// The app runs with an AI config and a conversation that have no servers, its settings are in memory and CI Portal's
    /// sign-in is the in-memory FakePortal, so nothing is sent. They are written as PNGs under
    /// <c>AVATAR_SCREENSHOT_DIR</c> when it is set; either way each picture must show the panel.
    /// </summary>
    public class AvatarScreenshotTests : InputTestFixture
    {
        private const string DirectoryVariable = "AVATAR_SCREENSHOT_DIR";
        private const string Portal = "https://portal.example.org";

        private QuestInputDriver _driver;
        private MemorySettingsStore _settings;
        private GameObject _root;
        private GameObject _host;
        private GameObject _settingsHost;
        private AiConfig _config;
        private string _device;
        private readonly List<string> _written = new List<string>();

        public override void Setup()
        {
            base.Setup();
            _driver = new QuestInputDriver(this);
            _driver.RegisterOpenXrLayouts();
            _settings = new MemorySettingsStore();
            ConfigOverrides.Store = _settings;
            _settings.SetString(ServiceEndpoints.PrefsKey(CompanionService.Portal), Portal);
            CompanionAccount.TransportForTests = new FakePortal { Interval = 1, VerificationUri = Portal + "/device" };
            _written.Clear();
            _device = "quest";
        }

        public override void TearDown()
        {
            if (_settingsHost != null) UnityEngine.Object.DestroyImmediate(_settingsHost);
            if (_host != null) UnityEngine.Object.DestroyImmediate(_host);
            if (_root != null) UnityEngine.Object.DestroyImmediate(_root);
            if (_config != null)
            {
                UnityEngine.Object.DestroyImmediate(_config.llm);
                UnityEngine.Object.DestroyImmediate(_config.voice);
                UnityEngine.Object.DestroyImmediate(_config);
            }
            foreach (Canvas canvas in UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsInactive.Include))
            {
                if (canvas != null && canvas.isRootCanvas) UnityEngine.Object.DestroyImmediate(canvas.gameObject);
            }
            QuestInputDriver.DestroyEventSystems();
            CompanionAccount.TransportForTests = null;
            ConfigOverrides.ResetToDefaults();
            if (_written.Count > 0) Debug.Log("[AvatarScreenshots] wrote " + _written.Count + " pictures:\n" + string.Join("\n", _written));
            base.TearDown();
        }

        [UnityTest]
        public IEnumerator EveryPanel_OnAQuest()
        {
            QuestInputDriver.BuildQuestRig(out _root);
            CreateConfig();
            _host = new GameObject("Avatar for pictures");
            _host.SetActive(false);
            ConversationRunner runner = _host.AddComponent<ConversationRunner>();
            AvatarApp app = _host.AddComponent<AvatarApp>();
            app.ConfigureForTests(_config, runner);
            _host.SetActive(true);
            // The app's Awake installs the runtime (AiRuntime.Install), which makes the Editor's PlayerPrefs the settings
            // store again. The in-memory store goes back before Start reads it, so the notice shows on every machine and
            // nothing this test does is kept in the Editor's PlayerPrefs.
            ConfigOverrides.Store = _settings;
            yield return null;
            yield return null;

            // A first run shows the notice about the answers before the main panel.
            Button understood = Find("Understood");
            if (understood != null)
            {
                yield return CaptureShown("01-notice-about-the-answers");
                understood.onClick.Invoke();
                yield return null;
                yield return null;
            }
            yield return CaptureShown("02-main");

            yield return CaptureSettings();
        }

        [UnityTest]
        public IEnumerator Settings_OnAnAura()
        {
            _device = "aura";
            QuestInputDriver.BuildRig(CompanionDevice.XrealAura, out _root);
            CreateConfig();
            yield return CaptureSettings();
        }

        private void CreateConfig()
        {
            _config = ScriptableObject.CreateInstance<AiConfig>();
            _config.llm = ScriptableObject.CreateInstance<LlmConfig>();
            _config.voice = ScriptableObject.CreateInstance<VoiceConfig>();
        }

        /// <summary>Settings, then an address being typed there, then long addresses saved (and the list's end, if it has to
        /// scroll), then the Companion Account's sign-in, against CI Portal's in-memory device grant.</summary>
        private IEnumerator CaptureSettings()
        {
            _settingsHost = new GameObject("Avatar settings for pictures");
            AvatarSettingsPanel settings = _settingsHost.AddComponent<AvatarSettingsPanel>();
            settings.Configure(_config, null);
            yield return Until(() => settings.Account.Server.IsUsable, 5f, "the account's CI Portal address");
            settings.Open();
            yield return Until(() => Find("Account") != null, 5f, "the account row");
            yield return Capture("03-settings", settings.Panel);
            GameObject.Find("LlmEndpoint").transform.Find("Edit").GetComponent<Button>().onClick.Invoke();
            yield return Capture("03-settings-typing-an-address", settings.Panel);
            yield return Save(settings, AvatarSettingsLayoutTests.LongLlm);
            GameObject.Find("SpeechServer").transform.Find("Edit").GetComponent<Button>().onClick.Invoke();
            yield return Save(settings, AvatarSettingsLayoutTests.LongSpeech);
            yield return Capture("03-settings-long-addresses", settings.Panel);
            if (settings.Scroll.enabled)
            {
                settings.Scroll.verticalNormalizedPosition = 0f;
                yield return Capture("03-settings-long-addresses-end", settings.Panel);
            }
            settings.OpenAccount();
            yield return Until(() => settings.AccountPage != null && settings.AccountPage.CodeText.text.Length > 0, 5f, "the sign-in code");
            yield return Capture("04-account-sign-in", settings.Panel);
        }

        /// <summary>Types <paramref name="address"/> in the field shown and saves it.</summary>
        private static IEnumerator Save(AvatarSettingsPanel settings, string address)
        {
            settings.Editor.text = address;
            settings.Panel.Content.Find("Save").GetComponent<Button>().onClick.Invoke();
            yield return null;
            yield return null; // the rows are rebuilt; the old ones go at the end of the frame
        }

        /// <summary>Every panel shown now but Settings, each in a picture of its own (named after its title when there are several).</summary>
        private IEnumerator CaptureShown(string name)
        {
            yield return new WaitForSecondsRealtime(0.3f);
            List<WorldPanel> shown = UnityEngine.Object.FindObjectsByType<WorldPanel>(FindObjectsSortMode.None)
                .Where(p => p.isActiveAndEnabled && p.Canvas != null && p.Canvas.gameObject.activeInHierarchy)
                .ToList();
            Assert.IsNotEmpty(shown, "no panel is shown for " + name);
            foreach (WorldPanel panel in shown)
            {
                string picture = shown.Count == 1 ? name : name + "-" + Slug(panel.Title != null ? panel.Title.text : panel.name);
                yield return Capture(picture, panel);
            }
        }

        private IEnumerator Capture(string name, WorldPanel panel)
        {
            // Buttons fade in over 60 ms after a page is built: let them settle.
            yield return new WaitForSecondsRealtime(0.3f);
            Canvas.ForceUpdateCanvases();
            Texture2D picture = PanelPictures.RenderPanel(panel.Canvas, CompanionRig.Instance.Head.position);
            string path = PanelPictures.Keep(DirectoryVariable, _device, name, picture);
            if (path != null) _written.Add(path);
        }

        private static string Slug(string text)
        {
            var sb = new StringBuilder();
            foreach (char c in (text ?? "").ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(c)) sb.Append(c);
                else if (sb.Length > 0 && sb[sb.Length - 1] != '-') sb.Append('-');
            }
            return sb.ToString().Trim('-');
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
    }
}

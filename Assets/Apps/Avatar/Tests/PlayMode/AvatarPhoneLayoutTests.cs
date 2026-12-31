using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Companion.AI;
using Companion.AI.Avatar;
using Companion.AI.Unity;
using Companion.Core.Auth;
using Companion.Core.Devices;
using Companion.Core.Net;
using Companion.Core.Settings;
using Companion.Core.Tests.PlayMode;
using Companion.Core.UI;
using Companion.Core.XR;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace Companion.Avatar.Tests.PlayMode
{
    /// <summary>
    /// The Avatar scene started as on an iPhone (ARKit rig), on a 6.4 inch phone's screen (1080 by 2400 pixels, 411 by
    /// 914 dp) held upright or sideways and on a small iPhone's (375 by 667 points), and driven by a simulated
    /// touchscreen: the screen around the avatar, the first run, Settings (which opens by itself, since no server is built
    /// in) and typing a server there. The settings are in memory, the avatar choice and its model address are put back
    /// after each test (no model is downloaded), CI Portal's sign-in is the in-memory FakePortal and the language model's
    /// requests go to a recording transport, so nothing is sent or kept. Set <c>AVATAR_SCREENSHOT_DIR</c> to keep a
    /// picture of each screen.
    /// </summary>
    public class AvatarPhoneLayoutTests : InputTestFixture
    {
        private const string ScenePath = "Assets/Apps/Avatar/Scenes/Avatar.unity";
        private const string Llm = "https://llm.example.invalid:11443";
        private const string Speech = "https://speech.example.invalid:18000";
        private const string Portal = "https://portal.example.org";
        private const string ScreenshotVariable = "AVATAR_SCREENSHOT_DIR";
        private const string Question = "What can you help me with while I cook?";
        private const string Answer = "I can talk you through a recipe, keep track of the steps you tell me, and suggest what to " +
                                      "do with what you have. Ask me one thing at a time.";

        private Touchscreen _touch;
        private ScreenTestSurface _surface;
        private MemorySettingsStore _settings;
        private RecordingTransport _transport;
        private AvatarApp _app;
        private string _savedStyle;
        private string _savedModelUrl;

        private float Dp => _surface.PixelsPerDp;

        /// <summary>An iPhone SE's screen: 375 by 667 points at 2x, upright.</summary>
        private static ScreenTestSurface SmallPhone() => new ScreenTestSurface(750, 1334, 2f);

        public override void Setup()
        {
            base.Setup();
            // The avatar choice and its model address are kept in PlayerPrefs itself, not in the settings store: keep what
            // the Editor has, and start every test from the bundled model, which needs no download.
            _savedStyle = PlayerPrefs.HasKey(AvatarStyles.PreferenceKey) ? PlayerPrefs.GetString(AvatarStyles.PreferenceKey) : null;
            PlayerPrefs.DeleteKey(AvatarStyles.PreferenceKey);
            _savedModelUrl = PlayerPrefs.HasKey(AvatarModelSourcePreference.PreferenceKey)
                ? PlayerPrefs.GetString(AvatarModelSourcePreference.PreferenceKey)
                : null;
            PlayerPrefs.DeleteKey(AvatarModelSourcePreference.PreferenceKey);
            _settings = new MemorySettingsStore();
            ConfigOverrides.Store = _settings;
            // The Companion Account is on CI Portal: its address as typed in Settings, and its sign-in in memory.
            _settings.SetString(ServiceEndpoints.PrefsKey(CompanionService.Portal), Portal);
            CompanionAccount.TransportForTests = new FakePortal { VerificationUri = Portal + "/device" };
            _transport = new RecordingTransport();
        }

        public override void TearDown()
        {
            SceneManager.sceneLoaded -= KeepSettingsAndModelOffline;
            CompanionRig.TraitsOverrideForTests = null;
            PhoneBack.DeviceForTests = null;
            PhoneBack.LeaveForTests = null;
            foreach (GameObject root in SceneManager.GetActiveScene().GetRootGameObjects()) Object.DestroyImmediate(root);
            QuestInputDriver.DestroyEventSystems();
            WorldUi.ScreenForTests = null;
            _surface?.Release();
            _surface = null;
            CompanionAccount.TransportForTests = null;
            ConfigOverrides.ResetToDefaults();
            if (_savedStyle == null) PlayerPrefs.DeleteKey(AvatarStyles.PreferenceKey);
            else PlayerPrefs.SetString(AvatarStyles.PreferenceKey, _savedStyle);
            if (_savedModelUrl == null) PlayerPrefs.DeleteKey(AvatarModelSourcePreference.PreferenceKey);
            else PlayerPrefs.SetString(AvatarModelSourcePreference.PreferenceKey, _savedModelUrl);
            PlayerPrefs.Save();
            base.TearDown();
        }

        [UnityTest]
        public IEnumerator TheMainScreen_LeavesTheAvatarInView_Upright() => TheMainScreen(ScreenTestSurface.Phone(true), "portrait");

        [UnityTest]
        public IEnumerator TheMainScreen_LeavesTheAvatarInView_Sideways() => TheMainScreen(ScreenTestSurface.Phone(false), "landscape");

        [UnityTest]
        public IEnumerator TheMainScreen_LeavesTheAvatarInView_SmallPhone() => TheMainScreen(SmallPhone(), "small");

        private IEnumerator TheMainScreen(ScreenTestSurface surface, string way)
        {
            bool portrait = surface.Texture.height > surface.Texture.width;
            yield return Load(surface);
            AvatarPhoneDock dock = _app.Dock;
            Assert.IsTrue(dock.Visible);
            Assert.IsFalse(_app.MainPanel.CardVisible, "no card lies over the view");
            Assert.IsFalse(_app.SettingsPanel.IsOpen, "the servers are set, so Settings stays shut");
            dock.SetTranscript("You: " + Question + "\nCompanion: " + Answer);
            yield return null;
            yield return null;

            foreach (Selectable control in new Selectable[] { dock.Talk, dock.Settings, dock.Recenter, dock.Typed })
                AssertFingerSizedOnScreen(control, way);
            AssertOnScreen(dock.StatusCard, way + " status");
            AssertOnScreen(dock.TranscriptCard, way + " transcript");

            // The avatar is placed in front of the phone: its head is on the screen and under no part of the dock, and the
            // middle of the screen is clear.
            var avatar = Object.FindAnyObjectByType<AvatarRig>();
            Assert.IsTrue(avatar.AvatarRoot.gameObject.activeInHierarchy, "the model is shown");
            Assert.IsNotNull(avatar.Head, "the model has a head");
            Vector3 head = CompanionRig.Instance.Camera.WorldToScreenPoint(avatar.Head.position);
            Assert.Greater(head.z, 0f, "in front of the camera");
            Assert.IsTrue(PhoneScreen().Contains((Vector2)head), way + ": the avatar's head is off the screen at " + head);
            var parts = new Dictionary<string, RectTransform>
            {
                { "bar", dock.Bar }, { "field", (RectTransform)dock.Typed.transform },
                { "status", dock.StatusCard }, { "transcript", dock.TranscriptCard },
            };
            Rect screen = PhoneScreen();
            var middle = new Rect(screen.width * 0.4f, screen.height * 0.4f, screen.width * 0.2f, screen.height * 0.25f);
            foreach (KeyValuePair<string, RectTransform> part in parts)
            {
                Rect rect = ScreenRect(part.Value);
                Assert.IsFalse(rect.Contains((Vector2)head), way + ": the " + part.Key + " covers the avatar's head: " + rect + " holds " + head);
                Assert.IsFalse(rect.Overlaps(middle), way + ": the " + part.Key + " covers the middle of the screen: " + rect);
            }
            if (portrait)
            {
                float safe = _app.MainPanel.ScreenArea.SafeDp.height;
                Assert.LessOrEqual(ScreenRect(dock.TranscriptCard).height / Dp, safe * AvatarPhoneDock.TranscriptMaxShare + 1f,
                                   "a long reply scrolls in its card");
            }
            else
            {
                Assert.LessOrEqual(ScreenRect(dock.TranscriptCard).xMax, ScreenRect(dock.Bar).xMin, "the transcript is a column left of the controls");
            }
            yield return Capture("main-" + way);

            yield return Tap(dock.Settings, "Settings");
            Assert.IsTrue(_app.SettingsPanel.IsOpen, "a tap on Settings opens it");
            Assert.IsFalse(dock.Visible, "and the dock gives way");
            yield return Capture("settings-" + way);
            yield return Tap(CloseButton(), "Close");
            Assert.IsFalse(_app.SettingsPanel.IsOpen);
            Assert.IsTrue(dock.Visible);
            yield return Tap(dock.Recenter, "Recenter");
            CollectionAssert.IsEmpty(_transport.Urls.Where(u => !u.StartsWith(Llm)), "only the language model's own server is asked");
        }

        [UnityTest]
        public IEnumerator FirstRun_TheNotice_ThenSettings_WhereBothServersCanBeTyped()
        {
            yield return Load(ScreenTestSurface.Phone(true), servers: false, firstRun: true);
            Assert.IsTrue(_app.IsNoticeOpen, "the AI notice comes first");
            Assert.IsFalse(_app.Dock.Visible);
            Button understood = _app.NoticePanel.Content.Find("Understood").GetComponent<Button>();
            AssertFingerSizedOnScreen(understood, "the notice");
            yield return Capture("notice-portrait");
            yield return Tap(understood, "Understood");
            Assert.IsFalse(_app.IsNoticeOpen);

            AvatarSettingsPanel settings = _app.SettingsPanel;
            Assert.IsTrue(settings.IsOpen, "no server is built in, so Settings opens by itself");
            // The account is CI Portal's, not a Scan server's: Settings always has its row, and no one is signed in yet.
            Transform account = settings.Scroll.content.Find("CompanionAccount");
            Assert.IsNotNull(account, "the Companion Account row");
            StringAssert.Contains("Companion Account:  not signed in", account.Find("Label").GetComponent<Text>().text);
            yield return Capture("settings-first-run-portrait");

            yield return TypeServer(SettingId.LlmEndpoint, Llm, "settings-typing-portrait");
            Assert.AreEqual(Llm, _settings.GetString(AiKeys.LlmEndpoint.PrefsKey));
            yield return Until(() => _transport.Urls.Any(u => u.StartsWith(Llm)), "a request to the typed language model server");
            yield return TypeServer(SettingId.SpeechServer, Speech, null);
            Assert.AreEqual(Speech, _settings.GetString(AiKeys.SpeechUrl.PrefsKey));
            Assert.IsFalse(_app.Config.Configuration.NeedsSetup(false, new string[0]), "a release build can use what was typed");

            yield return Tap(CloseButton(), "Close");
            Assert.IsFalse(settings.IsOpen);
            Assert.IsTrue(_app.Dock.Visible);
        }

        [UnityTest]
        public IEnumerator AServerThatDoesNotAnswer_IsNotCalledOk_AndItsLateAnswerIsNotTheNextOnes()
        {
            const string other = "https://other.example.invalid:11443";
            yield return Load(ScreenTestSurface.Phone(true));
            var late = new TaskCompletionSource<HttpReply>();
            _transport.Answer = call => call.Url.StartsWith(Llm) && call.Url.EndsWith("/api/tags") ? late.Task : null;
            yield return Tap(_app.Dock.Settings, "Settings");
            StringAssert.Contains("not answered yet", LlmServerDetail());

            yield return TypeServer(SettingId.LlmEndpoint, other, null);
            StringAssert.StartsWith("Not working:", LlmServerDetail(), "nothing answers at the new address");
            late.SetResult(new HttpReply { Status = 200, Text = "{\"models\":[{\"name\":\"llava:7b\"}]}" });
            yield return null;
            yield return null;
            StringAssert.StartsWith("Not working:", LlmServerDetail(), "the answer came from the server before");
        }

        private string LlmServerDetail() =>
            _app.SettingsPanel.Scroll.content.Find(SettingId.LlmEndpoint.ToString()).Find("Detail").GetComponent<Text>().text;

        // On the 6.4 inch phone, upright, the rows all fit: the two screens where the list has to scroll.
        [UnityTest]
        public IEnumerator Settings_ScrollsUnderAFinger_AndEveryButtonCanBeReached_SmallPhone() => EveryButtonCanBeReached(SmallPhone(), "settings-small-end");

        [UnityTest]
        public IEnumerator Settings_ScrollsUnderAFinger_AndEveryButtonCanBeReached_Sideways() => EveryButtonCanBeReached(ScreenTestSurface.Phone(false), null);

        private IEnumerator EveryButtonCanBeReached(ScreenTestSurface surface, string picture)
        {
            yield return Load(surface);
            yield return Tap(_app.Dock.Settings, "Settings");
            AvatarSettingsPanel settings = _app.SettingsPanel;
            ScrollRect scroll = settings.Scroll;
            AssertOnScreen(settings.Panel.Card, "the Settings card");
            AssertFingerSizedOnScreen(CloseButton(), "Close");
            AssertFingerSizedOnScreen(settings.Panel.Content.Find(LicencesPage.Title).GetComponent<Button>(), LicencesPage.Title);
            Assert.Greater(scroll.content.rect.height, scroll.viewport.rect.height, "more rows than fit: the list scrolls");

            // A finger drags the list up, even starting on a row's button, and does not press it.
            Rect view = ScreenRect(scroll.viewport);
            Vector2 from = scroll.content.GetComponentsInChildren<Button>()
                                 .Select(b => ScreenRect((RectTransform)b.transform).center)
                                 .Where(view.Contains).OrderBy(c => c.y).First(); // the lowest button in view
            string notice = settings.NoticeShown;
            yield return Swipe(from, from + new Vector2(0f, view.height * 0.35f));
            Assert.Greater(scroll.content.anchoredPosition.y, 0f, "the list followed the finger");
            Assert.AreEqual(notice, settings.NoticeShown, "the drag pressed nothing");

            var reached = new List<string>();
            foreach (RectTransform row in Rows())
            {
                foreach (Button button in row.GetComponentsInChildren<Button>())
                {
                    yield return ScrollTo(row);
                    Rect rect = ScreenRect((RectTransform)button.transform);
                    view = ScreenRect(scroll.viewport);
                    string what = row.name + "/" + button.name;
                    Assert.IsTrue(view.Contains(rect.min + Vector2.one) && view.Contains(rect.max - Vector2.one),
                                  what + " cannot be scrolled into view: " + rect + " in " + view);
                    AssertFingerSizedOnScreen(button, what);
                    reached.Add(what);
                }
            }
            CollectionAssert.IsSubsetOf(new[] { "AvatarStyle/<", "AvatarStyle/>", "LlmEndpoint/Edit", "SpeechServer/Edit", "ResetAll/Reset" }, reached,
                                        string.Join(", ", reached));
            if (picture != null) yield return Capture(picture); // scrolled to the last row

            // A tap that moves a few dp is still a tap. From the bundled model, < goes to the Green Orb: > would choose the
            // catalog's first model and download it.
            yield return ScrollTo((RectTransform)scroll.content.Find("AvatarStyle"));
            Button previous = scroll.content.Find("AvatarStyle/<").GetComponent<Button>();
            Vector2 point = ScreenRect((RectTransform)previous.transform).center;
            yield return Swipe(point, point + new Vector2(0f, 4f * Dp), 2);
            StringAssert.Contains("The avatar is now the Green Orb", settings.NoticeShown, "a slightly moving tap pressed <");
            Assert.AreEqual(string.Empty, AvatarModelSourcePreference.Url, "no model address was chosen");
        }

        [UnityTest]
        public IEnumerator AnAvatarWhoseFileIsGone_IsCalledNotAvailable_InSettingsToo()
        {
            yield return Load(ScreenTestSurface.Phone(true));
            yield return Tap(_app.Dock.Settings, "Settings");
            LogAssert.ignoreFailingMessages = true; // Unity's web request may log the missing file itself
            Assert.IsTrue(AvatarModelSourcePreference.TrySetUrl(GoneAvatar(), out string message), message);
            yield return Until(() => _app.SettingsPanel.NoticeShown.StartsWith("This avatar is not available"), "the notice in Settings");
            StringAssert.EndsWith("The current avatar is still active.", _app.SettingsPanel.NoticeShown);
            Assert.IsTrue(Object.FindAnyObjectByType<AvatarRig>().AvatarRoot.gameObject.activeInHierarchy, "the bundled model stays");
            Assert.IsTrue(AvatarModelSourcePreference.TrySetUrl(string.Empty, out _));
            StringAssert.StartsWith("Bundled model.", AvatarDetail(), "the reason goes with the next choice");
        }

        [UnityTest]
        public IEnumerator AnAvatarThatFailedWhileSettingsWasClosed_HasItsReasonInItsRow()
        {
            yield return Load(ScreenTestSurface.Phone(true));
            Assert.IsFalse(_app.SettingsPanel.IsOpen);
            LogAssert.ignoreFailingMessages = true;
            Assert.IsTrue(AvatarModelSourcePreference.TrySetUrl(GoneAvatar(), out string message), message);
            yield return Until(() => _app.StatusShown.StartsWith("This avatar is not available"), "the reason in the status line");
            yield return Tap(_app.Dock.Settings, "Settings");
            StringAssert.StartsWith("This avatar is not available", AvatarDetail());
        }

        [UnityTest]
        public IEnumerator ADownloadThatEndsWhileAnAddressIsTyped_LeavesTheHint()
        {
            yield return Load(ScreenTestSurface.Phone(true));
            yield return Tap(_app.Dock.Settings, "Settings");
            AvatarSettingsPanel settings = _app.SettingsPanel;
            yield return Tap(settings.Scroll.content.Find("AvatarStyle/URL").GetComponent<Button>(), "URL");
            Assert.IsTrue(settings.Editor.gameObject.activeSelf);
            string hint = settings.NoticeShown;
            LogAssert.ignoreFailingMessages = true;
            Assert.IsTrue(AvatarModelSourcePreference.TrySetUrl(GoneAvatar(), out string message), message);
            yield return Until(() => AvatarDetail().StartsWith("This avatar is not available"), "the reason in the avatar's row");
            Assert.AreEqual(hint, settings.NoticeShown);
            Assert.IsTrue(settings.Editor.gameObject.activeSelf, "the address can still be typed");
        }

        /// <summary>An address without a file. The Editor also takes a file on this computer, so the tests need no network.</summary>
        private static string GoneAvatar() =>
            new System.Uri(Path.Combine(Path.GetTempPath(), "companion-no-such-avatar.vrm")).AbsoluteUri;

        private string AvatarDetail() => _app.SettingsPanel.Scroll.content.GetComponentsInChildren<Text>()
            .Last(t => t.name == "Detail" && t.transform.parent.name == "AvatarStyle").text;

        [UnityTest]
        public IEnumerator ComputerMuseum_VisitAndReturnFromPhoneSettings()
        {
            yield return Load(ScreenTestSurface.Phone(true));
            yield return Tap(_app.Dock.Settings, "Settings");
            var row = (RectTransform)_app.SettingsPanel.Scroll.content.Find("ComputerMuseum");
            Assert.IsNotNull(row);
            yield return ScrollTo(row);
            yield return Tap(row.Find("Visit").GetComponent<Button>(), "Visit");
            for (int i = 0; i < 600 && SceneManager.GetActiveScene().path != MuseumRoute.Museum; i++) yield return null;
            Assert.AreEqual(MuseumRoute.Museum,SceneManager.GetActiveScene().path);
            yield return null;
            var guide = Object.FindAnyObjectByType<MuseumGuide>();
            Assert.IsNotNull(guide);
            Assert.AreEqual("museum-1960s",guide.Current.id);
            var panel = guide.GetComponent<MuseumControls>().Display.transform.Find("Selection");
            panel.Find("1980s").GetComponent<Button>().onClick.Invoke();
            panel.Find("Demonstrate").GetComponent<Button>().onClick.Invoke();
            Assert.IsTrue(guide.Running);
            Assert.AreEqual("museum-1980s",guide.Current.id);
            Assert.AreEqual("amiga",guide.Current.things[guide.Selected].id);
            CompanionRig.TraitsOverrideForTests = DeviceCatalog.Traits(CompanionDevice.IPhone);
            panel.Find("Avatar").GetComponent<Button>().onClick.Invoke();
            for (int i = 0; i < 600 && SceneManager.GetActiveScene().path != ScenePath; i++) yield return null;
            Assert.AreEqual(ScenePath,SceneManager.GetActiveScene().path);
            if (CompanionRig.Instance.Fallback != null) Object.Destroy(CompanionRig.Instance.Fallback);
            yield return null;
            Assert.IsNotNull(Object.FindAnyObjectByType<AvatarApp>().Dock);
        }

        [UnityTest]
        public IEnumerator AndroidsBack_ClosesOneThingAtATime_AndThenLeavesTheApp()
        {
            int left = 0;
            PhoneBack.DeviceForTests = CompanionDevice.AndroidPhone;
            PhoneBack.LeaveForTests = () => left++;
            yield return Load(ScreenTestSurface.Phone(true));
            AvatarSettingsPanel settings = _app.SettingsPanel;
            yield return Tap(_app.Dock.Settings, "Settings");

            var row = (RectTransform)settings.Scroll.content.Find(SettingId.LlmEndpoint.ToString());
            yield return ScrollTo(row);
            yield return Tap(row.Find("Edit").GetComponent<Button>(), "Edit");
            Assert.IsTrue(settings.Editor.gameObject.activeInHierarchy);
            yield return PressBack();
            Assert.IsFalse(settings.Editor.gameObject.activeInHierarchy, "Back puts the address field away");
            Assert.IsTrue(settings.IsOpen, "and nothing more");
            Assert.AreEqual(Llm, _settings.GetString(AiKeys.LlmEndpoint.PrefsKey), "the address stays as it was");

            settings.OpenLicences();
            yield return PressBack();
            Assert.IsFalse(settings.LicencesPage.Visible, "Back closes the licences");
            Assert.IsTrue(settings.IsOpen && settings.Scroll.gameObject.activeInHierarchy, "and shows the rows again");

            settings.OpenAccount();
            yield return PressBack();
            Assert.IsFalse(settings.AccountPage.Visible, "Back closes the sign-in page");
            Assert.IsTrue(settings.IsOpen);

            yield return PressBack();
            Assert.IsFalse(settings.IsOpen, "Back closes Settings");
            Assert.IsTrue(_app.Dock.Visible);
            Assert.AreEqual(0, left, "the app stayed in front until now");

            yield return PressBack();
            Assert.AreEqual(1, left, "with nothing left to close, Back leaves the app");
        }

        [UnityTest]
        public IEnumerator AndroidsBack_OnTheFirstRunNotice_LeavesTheApp_AndTheNoticeStays()
        {
            int left = 0;
            PhoneBack.DeviceForTests = CompanionDevice.AndroidPhone;
            PhoneBack.LeaveForTests = () => left++;
            yield return Load(ScreenTestSurface.Phone(true), firstRun: true);
            yield return PressBack();
            Assert.AreEqual(1, left);
            Assert.IsTrue(_app.IsNoticeOpen, "only Understood closes the notice");
        }

        [UnityTest]
        public IEnumerator AndroidsBack_InTheMuseum_GoesFromAnExhibitToTheRoom_AndThenToAvatar()
        {
            int left = 0;
            PhoneBack.DeviceForTests = CompanionDevice.AndroidPhone;
            PhoneBack.LeaveForTests = () => left++;
            yield return Load(ScreenTestSurface.Phone(true));
            MuseumRoute.Open(MuseumRoute.Museum);
            for (int i = 0; i < 600 && SceneManager.GetActiveScene().path != MuseumRoute.Museum; i++) yield return null;
            yield return null;
            var guide = Object.FindAnyObjectByType<MuseumGuide>();
            guide.View(1);
            yield return PressBack();
            Assert.AreEqual(-1, guide.Selected, "from the exhibit back to the room");

            CompanionRig.TraitsOverrideForTests = DeviceCatalog.Traits(CompanionDevice.IPhone);
            yield return PressBack();
            for (int i = 0; i < 600 && SceneManager.GetActiveScene().path != ScenePath; i++) yield return null;
            Assert.AreEqual(ScenePath, SceneManager.GetActiveScene().path, "from the room back to Avatar");
            if (CompanionRig.Instance.Fallback != null) Object.Destroy(CompanionRig.Instance.Fallback);
            yield return null;
            Assert.AreEqual(0, left, "the app stayed in front");
        }

        [UnityTest]
        public IEnumerator WithoutAr_TheAvatarIsPlacedAgainOnce_WhenThePhonesOwnHeadingTurnsTheView()
        {
            var sensor = InputSystem.AddDevice<AttitudeSensor>();
            yield return Load(ScreenTestSurface.Phone(true), keepFallback: true);
            PhoneTrackingFallback fallback = CompanionRig.Instance.Fallback;
            Transform camera = CompanionRig.Instance.Camera.transform;
            Transform avatar = Object.FindAnyObjectByType<AvatarRig>().transform;
            Assert.Less(AngleTo(camera, avatar), 5f, "in front at the start");

            // The phone has no AR: the view follows the phone's own attitude from now on. It faces another way than the
            // view did, held upright.
            InputSystem.EnableDevice(sensor);
            fallback.SetModeForTests(PhoneTrackingFallback.Mode.ThreeDof, "no AR in this test");
            camera.GetComponent<UnityEngine.InputSystem.XR.TrackedPoseDriver>().enabled = false;
            camera.localPosition = new Vector3(0f, 1.5f, 0f);
            Turn(sensor, 120f);
            yield return null;
            yield return null;
            Assert.Greater(AngleTo(camera, avatar), 60f, "the view has turned away from the avatar");
            yield return Until(() => AngleTo(camera, avatar) < 5f, "the avatar in front of the phone again");
            Assert.AreEqual(1.5f - 1.4f, avatar.position.y, 0.01f, "on the floor of the new view");

            Turn(sensor, 200f);
            yield return new WaitForSecondsRealtime(1.5f);
            Assert.Greater(AngleTo(camera, avatar), 60f, "after that it stays where it is when the person turns");
        }

        [UnityTest]
        public IEnumerator TalkIsOff_WhileSettingsIsOpen()
        {
            var keyboard = InputSystem.AddDevice<Keyboard>();
            yield return Load(ScreenTestSurface.Phone(true));
            yield return Tap(_app.Dock.Settings, "Settings");
            Press(keyboard.spaceKey);
            yield return null;
            yield return null;
            Assert.IsFalse(_app.Conversation.IsListening, "nothing records behind Settings");
            Release(keyboard.spaceKey);
            yield return null;
        }

        [UnityTest]
        public IEnumerator TheDockAndSettings_KeepToTheSafeArea()
        {
            // An iPhone's: 47 pt for the camera housing at the top, 34 pt for the home indicator at the bottom.
            const float perDp = ScreenTestSurface.PhonePixelsPerDp;
            var safe = new Rect(0f, 34f * perDp, ScreenTestSurface.PhoneShortSide, ScreenTestSurface.PhoneLongSide - 81f * perDp);
            yield return Load(ScreenTestSurface.Phone(true, safe));
            Rect bar = ScreenRect(_app.Dock.Bar);
            Rect status = ScreenRect(_app.Dock.StatusCard);
            Assert.AreEqual(safe.yMin + AvatarPhoneDock.Margin * Dp, bar.yMin, 1f, "the bar sits above the home indicator");
            Assert.AreEqual(safe.yMax - AvatarPhoneDock.Margin * Dp, status.yMax, 1f, "the status sits below the camera");
            yield return Tap(_app.Dock.Settings, "Settings");
            Rect card = ScreenRect(_app.SettingsPanel.Panel.Card);
            Assert.GreaterOrEqual(card.yMin, safe.yMin - 1f);
            Assert.LessOrEqual(card.yMax, safe.yMax + 1f);
        }

        // ── Helpers ──────────────────────────────────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Loads Avatar.unity as on an iPhone with this screen. The AI notice has been seen unless
        /// <paramref name="firstRun"/>; <paramref name="servers"/> keeps LLM and speech addresses in the settings, as typed
        /// there before (without them Settings opens by itself).
        /// </summary>
        private IEnumerator Load(ScreenTestSurface surface, bool servers = true, bool firstRun = false, bool keepFallback = false)
        {
            _touch = InputSystem.AddDevice<Touchscreen>();
            _surface = surface;
            WorldUi.ScreenForTests = _surface;
            if (!firstRun) AiDisclosure.Acknowledge();
            if (servers)
            {
                ConfigOverrides.SetOverride(AiKeys.LlmEndpoint, Llm);
                ConfigOverrides.SetOverride(AiKeys.SpeechUrl, Speech);
            }
            SceneManager.sceneLoaded += KeepSettingsAndModelOffline;
            CompanionRig.TraitsOverrideForTests = DeviceCatalog.Traits(CompanionDevice.IPhone);
#if UNITY_EDITOR
            yield return UnityEditor.SceneManagement.EditorSceneManager.LoadSceneAsyncInPlayMode(
                ScenePath, new LoadSceneParameters(LoadSceneMode.Single));
#else
            Assert.Ignore("Loads the scene by its asset path, which only the Editor can do.");
#endif
            CompanionRig.TraitsOverrideForTests = null;
            Assert.AreSame(_settings, ConfigOverrides.Store, "the Editor's own settings are never touched");
            Assert.AreEqual(CompanionDevice.IPhone, CompanionRig.Instance.Traits.Device);
            // With no AR session the rig would fall back to the webcam after 20 s: no camera starts in a test.
            if (keepFallback) CompanionRig.Instance.Fallback.StopAllCoroutines();
            else if (CompanionRig.Instance.Fallback != null) Object.Destroy(CompanionRig.Instance.Fallback);
            _app = Object.FindAnyObjectByType<AvatarApp>();
            // The app builds its screens in Start, places the avatar a few frames later, and canvases lay out after that.
            for (int i = 0; i < 6; i++) yield return null;
            Assert.IsNotNull(_app.Dock, "a phone's main screen is the dock");
        }

        private void KeepSettingsAndModelOffline(Scene scene, LoadSceneMode mode)
        {
            // Between Awake and Start. The app's Awake (AiRuntime.Install) makes PlayerPrefs the settings store again, so
            // the test's goes back in before anything reads or writes it; the warm-up goes to the recording transport.
            ConfigOverrides.Store = _settings;
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (LanguageModelBackend backend in root.GetComponentsInChildren<LanguageModelBackend>(true))
                    backend.Configure(backend.Config, _transport);
            }
        }

        /// <summary>
        /// Android's Back as Unity reports it: a press of Escape and its release within one frame, from a keyboard that is
        /// not there before the first one.
        /// </summary>
        private IEnumerator PressBack()
        {
            Keyboard keyboard = InputSystem.GetDevice<Keyboard>() ?? InputSystem.AddDevice<Keyboard>();
            Press(keyboard.escapeKey, queueEventOnly: true);
            Release(keyboard.escapeKey, queueEventOnly: true);
            yield return null;
            yield return null;
        }

        /// <summary>The attitude of a phone held upright and turned to <paramref name="heading"/> degrees.</summary>
        private void Turn(AttitudeSensor sensor, float heading)
        {
            // The inverse of PhoneTrackingFallback.AttitudeToUnity.
            Quaternion q = Quaternion.Inverse(Quaternion.Euler(90f, 0f, 0f)) * Quaternion.Euler(0f, heading, 0f);
            Set(sensor.attitude, new Quaternion(q.x, q.y, -q.z, -q.w), queueEventOnly: true);
        }

        /// <summary>Degrees, over the floor, between where the camera looks and where the avatar stands.</summary>
        private static float AngleTo(Transform camera, Transform avatar) =>
            Vector3.Angle(Vector3.ProjectOnPlane(camera.forward, Vector3.up), Vector3.ProjectOnPlane(avatar.position - camera.position, Vector3.up));

        private IEnumerator TypeServer(SettingId id, string url, string picture)
        {
            var row = (RectTransform)_app.SettingsPanel.Scroll.content.Find(id.ToString());
            Assert.IsNotNull(row, id.ToString());
            yield return ScrollTo(row);
            yield return Tap(row.Find("Edit").GetComponent<Button>(), id + "/Edit");
            InputField editor = _app.SettingsPanel.Editor;
            Assert.IsTrue(editor.gameObject.activeInHierarchy, "the address field opens");
            Assert.AreEqual(TouchScreenKeyboardType.URL, editor.keyboardType);
            AssertFingerSizedOnScreen(editor, "the address field");
            editor.text = url;
            if (picture != null) yield return Capture(picture);
            Button save = _app.SettingsPanel.Panel.Content.Find("Save").GetComponent<Button>();
            AssertFingerSizedOnScreen(save, "Save");
            yield return Tap(save, "Save");
            Assert.IsFalse(editor.gameObject.activeInHierarchy, "saved: " + _app.SettingsPanel.NoticeShown);
        }

        private IEnumerable<RectTransform> Rows() => _app.SettingsPanel.Scroll.content.Cast<RectTransform>().ToList();

        private Button CloseButton() => _app.SettingsPanel.Panel.Content.Find("Close").GetComponent<Button>();

        /// <summary>Scrolls the list, as far as it goes, until the row's top is the view's.</summary>
        private IEnumerator ScrollTo(RectTransform row)
        {
            ScrollRect scroll = _app.SettingsPanel.Scroll;
            float most = Mathf.Max(0f, scroll.content.rect.height - scroll.viewport.rect.height);
            scroll.StopMovement();
            scroll.content.anchoredPosition = new Vector2(0f, Mathf.Min(-row.offsetMax.y, most));
            yield return null;
        }

        private Rect PhoneScreen() => new Rect(0f, 0f, _surface.Texture.width, _surface.Texture.height);

        /// <summary>Where a UI element is on the phone's screen, in pixels from the lower left.</summary>
        private static Rect ScreenRect(RectTransform rect)
        {
            Camera camera = rect.GetComponentInParent<Canvas>().rootCanvas.worldCamera;
            var corners = new Vector3[4];
            rect.GetWorldCorners(corners);
            Vector2[] points = corners.Select(c => RectTransformUtility.WorldToScreenPoint(camera, c)).ToArray();
            return Rect.MinMaxRect(points.Min(p => p.x), points.Min(p => p.y), points.Max(p => p.x), points.Max(p => p.y));
        }

        private void AssertOnScreen(RectTransform rect, string what)
        {
            Rect r = ScreenRect(rect);
            Rect screen = PhoneScreen();
            Assert.IsTrue(r.xMin >= screen.xMin - 1f && r.yMin >= screen.yMin - 1f && r.xMax <= screen.xMax + 1f && r.yMax <= screen.yMax + 1f,
                          what + " is not wholly on the screen: " + r + " in " + screen);
        }

        private void AssertFingerSizedOnScreen(Selectable control, string what)
        {
            Assert.IsTrue(control.gameObject.activeInHierarchy, what + " " + control.name + " is not shown");
            var rect = (RectTransform)control.transform;
            AssertOnScreen(rect, what + " " + control.name);
            Rect r = ScreenRect(rect);
            Assert.GreaterOrEqual(Mathf.Min(r.width, r.height) / Dp, 44f - 0.01f, what + " " + control.name + " is smaller than a fingertip's 44 dp");
        }

        private IEnumerator Tap(Selectable target, string what)
        {
            Assert.IsTrue(target.gameObject.activeInHierarchy && target.IsInteractable(), what + " cannot be pressed");
            Vector2 point = ScreenRect((RectTransform)target.transform).center;
            Assert.IsTrue(PhoneScreen().Contains(point), what + " is off the screen at " + point);
            BeginTouch(1, point, screen: _touch);
            yield return null;
            yield return null;
            EndTouch(1, point, screen: _touch);
            for (int i = 0; i < 3; i++) yield return null;
        }

        private IEnumerator Swipe(Vector2 from, Vector2 to, int steps = 8)
        {
            BeginTouch(1, from, screen: _touch);
            yield return null;
            for (int i = 1; i <= steps; i++)
            {
                MoveTouch(1, Vector2.Lerp(from, to, i / (float)steps), screen: _touch);
                yield return null;
            }
            EndTouch(1, to, screen: _touch);
            for (int i = 0; i < 3; i++) yield return null;
            _app.SettingsPanel.Scroll?.StopMovement();
            yield return null;
        }

        private static IEnumerator Until(System.Func<bool> condition, string what, float seconds = 5f)
        {
            float deadline = Time.realtimeSinceStartup + seconds;
            while (!condition())
            {
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("timed out waiting for " + what);
                yield return null;
            }
        }

        /// <summary>Writes what the phone shows to the screenshot folder, when one is set.</summary>
        private IEnumerator Capture(string name)
        {
            string folder = System.Environment.GetEnvironmentVariable(ScreenshotVariable);
            if (string.IsNullOrEmpty(folder)) yield break;
            yield return new WaitForSecondsRealtime(0.3f);
            Canvas.ForceUpdateCanvases();
            CompanionRig.Instance.Camera.Render();
            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = _surface.Texture;
            var picture = new Texture2D(_surface.Texture.width, _surface.Texture.height, TextureFormat.RGB24, false);
            picture.ReadPixels(new Rect(0, 0, picture.width, picture.height), 0, 0);
            picture.Apply();
            RenderTexture.active = previous;
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, name + ".png"), picture.EncodeToPNG());
            Object.Destroy(picture);
        }

        /// <summary>
        /// Records what the language model's client would send, and answers that nothing is there, unless the test has an
        /// answer of its own.
        /// </summary>
        private sealed class RecordingTransport : IHttpTransport
        {
            public readonly List<string> Urls = new List<string>();
            public System.Func<HttpCall, Task<HttpReply>> Answer;

            public Task<HttpReply> SendAsync(HttpCall call, CancellationToken cancellationToken = default)
            {
                Urls.Add(call.Url);
                return Answer?.Invoke(call) ?? Task.FromResult(HttpReply.Refused("offline in this test"));
            }
        }
    }
}

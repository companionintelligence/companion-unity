using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Companion.AI;
using Companion.AI.Avatar;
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
    /// The avatar's Settings as a world panel, a Quest's and an XREAL Aura's: every row, the notice, the address field with
    /// Save while one is typed, and Close each have a place of their own on the panel, every word of theirs shows (a long
    /// server address too), and a controller's ray reaches every button over its whole face. The Aura's panel is within the
    /// glasses' view, and rows that do not all fit scroll under a hand's pinch. The AI config and CI Portal's sign-in are
    /// in memory with no servers, so nothing is sent, and the avatar choice that Reset writes is put back.
    /// </summary>
    public class AvatarSettingsLayoutTests : InputTestFixture
    {
        private const string Portal = "https://portal.example.org";
        // The avatar, account, personality and voice rows, and the ten of the AI settings with an LLM and speech.
        private const int Rows = 14;
        // Addresses longer than a line of either panel.
        internal const string LongLlm = "https://ollama.the-workstation-in-the-upstairs-study.home.example.org:11434/behind/the/companion/avatar/proxy";
        internal const string LongSpeech = "https://speech.the-workstation-in-the-upstairs-study.home.example.org:8000/behind/the/companion/avatar/speech/proxy";

        /// <summary>Where a button is aimed at, across and up its face: the middle and near its corners.</summary>
        private static readonly Vector2[] Aims =
        {
            new Vector2(0.5f, 0.5f), new Vector2(0.08f, 0.15f), new Vector2(0.92f, 0.15f), new Vector2(0.08f, 0.85f), new Vector2(0.92f, 0.85f),
        };

        private QuestInputDriver _driver;
        private GameObject _root;
        private GameObject _host;
        private AiConfig _config;
        private AvatarSettingsPanel _panel;
        private string _savedStyle;
        private string _savedModelUrl;

        public override void Setup()
        {
            base.Setup();
            _driver = new QuestInputDriver(this);
            _driver.RegisterOpenXrLayouts();
            _savedStyle = PlayerPrefs.HasKey(AvatarStyles.PreferenceKey) ? PlayerPrefs.GetString(AvatarStyles.PreferenceKey) : null;
            _savedModelUrl = PlayerPrefs.HasKey(AvatarModelSourcePreference.PreferenceKey)
                ? PlayerPrefs.GetString(AvatarModelSourcePreference.PreferenceKey)
                : null;
            var settings = new MemorySettingsStore();
            ConfigOverrides.Store = settings;
            settings.SetString(ServiceEndpoints.PrefsKey(CompanionService.Portal), Portal);
            CompanionAccount.TransportForTests = new FakePortal { Interval = 1, VerificationUri = Portal + "/device" };
            AiReplies.Clear(); // the report row says "no reply yet", whatever ran before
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
            AiReplies.Clear();
            ThirdPartyNotices.TextForTests = null;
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
        public IEnumerator EveryRowAndClose_StandApart_AndTakeTheRay_OnAQuest() => EverythingStandsApart(CompanionDevice.Quest3);

        [UnityTest]
        public IEnumerator EveryRowAndClose_StandApart_AndTakeTheRay_OnAnAura() => EverythingStandsApart(CompanionDevice.XrealAura);

        private IEnumerator EverythingStandsApart(CompanionDevice device)
        {
            yield return Open(device);
            if (device == CompanionDevice.XrealAura) AssertWithinTheAurasView();
            var controller = _driver.AddTouchPlusController(right: true);
            AssertApart();
            Assert.IsFalse(_panel.Scroll.enabled, "every row is in view at once");
            yield return AssertEveryButtonTakesTheRay(controller);

            // Typing an address: the field and Save join Close under the rows.
            yield return Press(controller, RowButton("LlmEndpoint", "Edit"));
            Assert.IsTrue(_panel.Editor.gameObject.activeInHierarchy, "the address field shows");
            AssertApart();
            yield return AssertEveryButtonTakesTheRay(controller);

            // A long address, saved: its row grows to hold all of it, and so does the speech server's, whose detail says it too.
            yield return Save(controller, LongLlm);
            yield return Press(controller, RowButton("SpeechServer", "Edit"));
            yield return Save(controller, LongSpeech);
            StringAssert.Contains(LongLlm, RowText("LlmEndpoint", "Label").text);
            StringAssert.Contains(LongSpeech, RowText("SpeechServer", "Label").text);
            StringAssert.Contains(LongSpeech, RowText("SpeechServer", "Detail").text);
            AssertApart();
            yield return AssertEveryButtonTakesTheRay(controller);

            // A reply being reported: its row says what is sent and to whom, with the reasons and Send under that.
            AiReplies.Record(new AiReply("What is on the table?", "A red mug and a book.", "llava:7b"));
            yield return null;
            yield return null;
            yield return Press(controller, RowButton("ReportReply", "Report"));
            StringAssert.Contains("support@companionintelligence.com", RowText("ReportReply", "Detail").text);
            AssertApart();
            yield return AssertEveryButtonTakesTheRay(controller);

            // The last row's Reset is pressed, not Close; then Close closes.
            yield return Press(controller, RowButton("ResetAll", "Reset"));
            Assert.IsTrue(_panel.IsOpen, "Reset leaves Settings open");
            Assert.AreEqual("All changes made here were removed.", _panel.NoticeShown);
            AssertApart();
            yield return Press(controller, Part("Close").GetComponent<Button>());
            Assert.IsFalse(_panel.IsOpen, "Close closes");
        }

        // The avatar's link and the server addresses are typed in one field: each is saved where its row says.
        [UnityTest]
        public IEnumerator AServerAddress_TypedAfterTheAvatarsLinkWasOpened_IsSavedAsTheServer()
        {
            yield return Open(CompanionDevice.Quest3);
            var controller = _driver.AddTouchPlusController(right: true);
            AvatarStylePreference.Current = AvatarStyle.GreenOrb;
            string link = AvatarModelSourcePreference.Url;
            yield return Press(controller, RowButton("AvatarStyle", "URL"));
            yield return Press(controller, RowButton("LlmEndpoint", "Edit"));
            yield return Save(controller, "https://llm.example.org:11434");
            StringAssert.Contains("https://llm.example.org:11434", RowText("LlmEndpoint", "Label").text);
            Assert.AreEqual(link, AvatarModelSourcePreference.Url, "the avatar's link is untouched");
            Assert.AreEqual(AvatarStyle.GreenOrb, AvatarStylePreference.Current, "and so is the avatar");
        }

        [UnityTest]
        public IEnumerator TheLicences_ScrollUnderAPinchInTheRowsPlace_AndBackReturns_OnAnAura()
        {
            ThirdPartyNotices.TextForTests = "==== uLipSync\n\n" + string.Join("\n\n", Enumerable.Range(1, 80).Select(i => "Paragraph " + i)) + "\n\n==== UniVRM\n\nMIT\n";
            yield return Open(CompanionDevice.XrealAura);
            var hand = _driver.AddHand(right: true);
            yield return Press(hand, Part(LicencesPage.Title).GetComponent<Button>());
            LicencesPage page = _panel.LicencesPage;
            Assert.IsTrue(page.Visible);
            Assert.AreEqual(LicencesPage.Title, _panel.Panel.Title.text);
            foreach (string part in new[] { "Rows", "Notice", "Close", LicencesPage.Title }) Assert.IsFalse(Part(part).gameObject.activeSelf, part);
            string words = string.Join("\n", page.Scroll.content.GetComponentsInChildren<Text>().Select(t => t.text));
            StringAssert.StartsWith("uLipSync\nParagraph 1\n\nParagraph 2\n", words);
            StringAssert.EndsWith("Paragraph 80\nUniVRM\nMIT", words);

            Vector3 middle = Centre(page.Scroll.viewport);
            yield return PinchAndMove(hand, middle, middle + _panel.Panel.transform.up * 0.4f);
            Assert.Greater(page.Scroll.content.anchoredPosition.y, 0f, "the text followed the pinch");

            yield return Press(hand, page.BackButton);
            Assert.IsFalse(page.Visible);
            Assert.AreEqual("Settings", _panel.Panel.Title.text);
            AssertApart();
        }

        // Addresses long enough to push rows out of view: a pinch held and moved brings them up, on a row's words or on its
        // button, pressing nothing, and the last row's Reset can then be pinched.
        [UnityTest]
        public IEnumerator ALongList_ScrollsUnderAHandsPinch_OnAnAura()
        {
            string folders = string.Concat(Enumerable.Repeat("companion-avatar/", 12));
            ConfigOverrides.SetOverride(AiKeys.LlmEndpoint, LongLlm + "/" + folders);
            ConfigOverrides.SetOverride(AiKeys.SpeechUrl, LongSpeech + "/" + folders);
            yield return Open(CompanionDevice.XrealAura);
            ScrollRect scroll = _panel.Scroll;
            Assert.IsTrue(scroll.enabled, "more rows than fit: the list scrolls");
            Assert.IsTrue(Part("More").gameObject.activeSelf, "and a bar beside it says so");
            Assert.AreEqual(0f, scroll.content.anchoredPosition.y, "from the top");
            AssertApart();
            var hand = _driver.AddHand(right: true);
            float end = scroll.content.rect.height - scroll.viewport.rect.height;
            // Far enough: a drag starts only past the event system's threshold, about 0.1 m with the test camera's pixels.
            Vector3 up = _panel.Panel.transform.up * 0.4f;

            // Long addresses can push SpeechProvider below the viewport before the first drag.
            RectTransform label = RowText("ReplyCheck", "Label").rectTransform;
            Assert.IsTrue(Within(InContent(label), InContent(Part("Rows"))), "the starting words are in view");
            Vector3 words = Centre(label);
            string notice = _panel.NoticeShown;
            yield return PinchAndMove(hand, words, words + up);
            Assert.AreEqual(end, scroll.content.anchoredPosition.y, 1f, "a pinch on a row's words moved the list to its end");

            Button button = RowButton("LlmModel", ">");
            Assert.IsTrue(Within(InContent((RectTransform)button.transform), InContent(Part("Rows"))), "the model's > is in view");
            Vector3 face = Centre((RectTransform)button.transform);
            yield return PinchAndMove(hand, face, face - up);
            Assert.AreEqual(0f, scroll.content.anchoredPosition.y, 1f, "a pinch on a button moved the list back");
            Assert.AreEqual(notice, _panel.NoticeShown, "and pressed nothing");

            yield return Press(hand, RowButton("ResetAll", "Reset"));
            Assert.AreEqual("All changes made here were removed.", _panel.NoticeShown);
            Assert.IsFalse(scroll.enabled, "the long addresses are gone: every row is in view again");
            Assert.IsFalse(Part("More").gameObject.activeSelf);
            Assert.AreEqual(0f, scroll.content.anchoredPosition.y);
        }

        private IEnumerator Open(CompanionDevice device)
        {
            QuestInputDriver.BuildRig(device, out _root);
            _config = ScriptableObject.CreateInstance<AiConfig>();
            _config.llm = ScriptableObject.CreateInstance<LlmConfig>();
            _config.voice = ScriptableObject.CreateInstance<VoiceConfig>();
            _host = new GameObject("Avatar settings under test");
            _panel = _host.AddComponent<AvatarSettingsPanel>();
            _panel.Configure(_config, null);
            yield return Until(() => _panel.Account.Server.IsUsable, 5f, "the account's CI Portal address");
            _panel.Open();
            yield return null;
            yield return null; // placed in front of the viewer
        }

        private RectTransform Part(string name) => (RectTransform)_panel.Panel.Content.Find(name);

        private List<RectTransform> RowsShown() => _panel.Scroll.content.Cast<RectTransform>().Where(r => r.gameObject.activeSelf).ToList();

        private Button RowButton(string row, string name)
        {
            Transform button = _panel.Scroll.content.Find(row + "/" + name);
            Assert.IsNotNull(button, row + " has no " + name + " button");
            return button.GetComponent<Button>();
        }

        private Text RowText(string row, string name) => _panel.Scroll.content.Find(row + "/" + name).GetComponent<Text>();

        private static Vector3 Centre(RectTransform rect) => rect.TransformPoint(rect.rect.center);

        /// <summary>Scrolls the list, if it must, until the whole row that <paramref name="part"/> is on is in view.</summary>
        private IEnumerator BringIntoView(Transform part)
        {
            RectTransform list = _panel.Scroll.content;
            if (!part.IsChildOf(list)) yield break;
            var row = (RectTransform)part.parent;
            float top = -row.offsetMax.y, bottom = -row.offsetMin.y; // below the list's top
            float y = Mathf.Clamp(list.anchoredPosition.y, bottom - _panel.Scroll.viewport.rect.height, top);
            _panel.Scroll.StopMovement();
            list.anchoredPosition = new Vector2(0f, y);
            yield return null;
        }

        /// <summary>
        /// The list of rows, the notice, the address field, Save, Licences and Close share none of the panel and are all on it. The
        /// rows stand one below the other in the list, none taller than its view, each with its words and buttons apart
        /// inside it. And every word on the panel shows.
        /// </summary>
        private void AssertApart()
        {
            Canvas.ForceUpdateCanvases();
            var problems = new List<string>();

            var places = new[] { "Rows", "Notice", "Editor", "Save", LicencesPage.Title, "Close" }.Select(Part)
                             .Where(p => p.gameObject.activeInHierarchy)
                             .Select(p => (name: p.name, rect: InContent(p)))
                             .Where(p => p.rect.height > 0.5f) // an empty notice takes no room
                             .ToList();
            Rect content = _panel.Panel.Content.rect;
            for (int i = 0; i < places.Count; i++)
            {
                if (!Within(places[i].rect, content)) problems.Add(places[i].name + " runs off the panel: " + places[i].rect + " in " + content);
                for (int j = i + 1; j < places.Count; j++)
                    if (Overlap(places[i].rect, places[j].rect))
                        problems.Add(places[i].name + " " + places[i].rect + " overlaps " + places[j].name + " " + places[j].rect);
            }

            List<RectTransform> rows = RowsShown();
            Assert.GreaterOrEqual(rows.Count, Rows, "rows shown");
            Rect view = InContent(Part("Rows"));
            float above = 0f;
            foreach (RectTransform row in rows)
            {
                float top = -row.offsetMax.y, bottom = -row.offsetMin.y; // below the list's top
                if (top < above - 0.5f) problems.Add(row.name + " overlaps the row above it");
                if (bottom - top > view.height + 0.5f) problems.Add(row.name + " is taller than the list's view");
                above = bottom;

                Rect around = InContent(row);
                if (around.xMin < view.xMin - 0.5f || around.xMax > view.xMax + 0.5f) problems.Add(row.name + " is wider than the list");
                var parts = row.Cast<RectTransform>().Select(p => (name: p.name, rect: InContent(p))).ToList();
                for (int i = 0; i < parts.Count; i++)
                {
                    if (!Within(parts[i].rect, around)) problems.Add(row.name + "'s " + parts[i].name + " runs out of its row");
                    for (int j = i + 1; j < parts.Count; j++)
                        if (Overlap(parts[i].rect, parts[j].rect)) problems.Add(row.name + ": " + parts[i].name + " overlaps " + parts[j].name);
                }
                Words(row.Find("Label").GetComponent<Text>(), row.name + "'s label", problems);
                Words(row.Find("Detail").GetComponent<Text>(), row.name + "'s detail", problems);
            }
            if (above > _panel.Scroll.content.rect.height + 0.5f) problems.Add("the last rows are below the list's end: they cannot be scrolled to");
            if (!_panel.Scroll.enabled && above > view.height + 0.5f) problems.Add("the rows run out of view and the list does not scroll");

            Words(Part("Notice").GetComponent<Text>(), "the notice", problems);
            foreach (Button button in _panel.Panel.Content.GetComponentsInChildren<Button>())
                Words(button.GetComponentInChildren<Text>(), button.transform.parent.name + "'s " + button.name + " button", problems, true);

            Assert.IsEmpty(problems, string.Join("\n", problems));
        }

        /// <summary>
        /// Every character of the text is inside its rect, whether or not it would be cut off at its edge; with
        /// <paramref name="oneLine"/> they are on one line.
        /// </summary>
        private static void Words(Text text, string what, List<string> problems, bool oneLine = false)
        {
            if (string.IsNullOrEmpty(text.text)) return;
            var generator = new TextGenerator();
            Vector2 size = text.rectTransform.rect.size;
            TextGenerationSettings settings = text.GetGenerationSettings(size);
            settings.verticalOverflow = VerticalWrapMode.Truncate;
            generator.Populate(text.text, settings);
            int shown = generator.characterCountVisible;
            int lines = generator.lineCount;
            settings.generationExtents = new Vector2(size.x, 4000f);
            generator.Populate(text.text, settings);
            int all = generator.characterCountVisible;
            if (shown == 0 || shown < all || (oneLine && lines > 1))
                problems.Add(what + " shows " + shown + " of " + all + " characters on " + lines + " lines in " + size + ": " + text.text);
        }

        /// <summary>The whole panel is inside what the XREAL Aura shows: 70° across the diagonal of 1920 x 1200 pixels.</summary>
        private void AssertWithinTheAurasView()
        {
            float perPixel = Mathf.Tan(35f * Mathf.Deg2Rad) / new Vector2(1920f, 1200f).magnitude;
            float across = perPixel * 1920f, up = perPixel * 1200f; // the tangents of the half angles
            Transform head = CompanionRig.Instance.Head;
            Quaternion level = Quaternion.Euler(0f, head.eulerAngles.y, 0f);
            var corners = new Vector3[4];
            ((RectTransform)_panel.Panel.transform).GetWorldCorners(corners);
            foreach (Vector3 corner in corners)
            {
                Vector3 seen = Quaternion.Inverse(level) * (corner - head.position);
                Assert.IsTrue(seen.z > 0f && Mathf.Abs(seen.x) < across * seen.z && Mathf.Abs(seen.y) < up * seen.z,
                              "a corner of the panel is out of the Aura's view: " + seen.ToString("F3"));
            }
        }

        private IEnumerator AssertEveryButtonTakesTheRay(QuestInputDriver.Hand controller)
        {
            var ray = CompanionRig.Instance.RightRay;
            var missed = new List<string>();
            foreach (Button button in _panel.Panel.Content.GetComponentsInChildren<Button>())
            {
                var face = (RectTransform)button.transform;
                yield return BringIntoView(face);
                foreach (Vector2 aim in Aims)
                {
                    yield return _driver.AimAt(controller, face.TransformPoint(Rect.NormalizedToPoint(face.rect, aim)));
                    GameObject hit = ray.TryGetCurrentUIRaycastResult(out var result) ? result.gameObject : null;
                    if (hit != null && hit.transform.IsChildOf(face)) continue;
                    missed.Add(face.parent.name + "'s " + button.name + " at " + aim + ": the ray meets " +
                               (hit == null ? "nothing" : hit.transform.parent.name + "/" + hit.name));
                }
            }
            Assert.IsEmpty(missed, string.Join("\n", missed));
        }

        private IEnumerator Press(QuestInputDriver.Hand controller, Button button)
        {
            yield return BringIntoView(button.transform);
            yield return _driver.AimAt(controller, Centre((RectTransform)button.transform));
            yield return _driver.Click(controller);
            yield return null;
            yield return null; // the rows are rebuilt on a change; the old ones go at the end of the frame
        }

        /// <summary>Types <paramref name="address"/> in the field shown and presses Save.</summary>
        private IEnumerator Save(QuestInputDriver.Hand controller, string address)
        {
            Assert.IsTrue(_panel.Editor.gameObject.activeInHierarchy, "the address field shows");
            _panel.Editor.text = address;
            yield return Press(controller, Part("Save").GetComponent<Button>());
            Assert.IsFalse(_panel.Editor.gameObject.activeInHierarchy, "saved: " + _panel.NoticeShown);
        }

        /// <summary>Pinches at <paramref name="from"/>, moves the ray to <paramref name="to"/> and lets go.</summary>
        private IEnumerator PinchAndMove(QuestInputDriver.Hand hand, Vector3 from, Vector3 to, int steps = 8)
        {
            yield return _driver.AimAt(hand, from);
            Set(hand.SelectValue, 1f);
            Press(hand.Select);
            yield return null;
            for (int i = 1; i <= steps; i++) yield return _driver.AimAt(hand, Vector3.Lerp(from, to, i / (float)steps));
            Set(hand.SelectValue, 0f);
            Release(hand.Select);
            for (int i = 0; i < 3; i++) yield return null;
            _panel.Scroll.StopMovement();
            yield return null;
        }

        /// <summary>A rect on the panel's content, in millimetres.</summary>
        private Rect InContent(RectTransform rect)
        {
            var corners = new Vector3[4];
            rect.GetWorldCorners(corners);
            var points = corners.Select(c => (Vector2)_panel.Panel.Content.InverseTransformPoint(c)).ToList();
            return Rect.MinMaxRect(points.Min(p => p.x), points.Min(p => p.y), points.Max(p => p.x), points.Max(p => p.y));
        }

        private static bool Overlap(Rect a, Rect b) =>
            a.xMin < b.xMax - 0.5f && b.xMin < a.xMax - 0.5f && a.yMin < b.yMax - 0.5f && b.yMin < a.yMax - 0.5f;

        private static bool Within(Rect part, Rect whole) =>
            part.xMin >= whole.xMin - 0.5f && part.xMax <= whole.xMax + 0.5f && part.yMin >= whole.yMin - 0.5f && part.yMax <= whole.yMax + 0.5f;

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
    }
}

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
using Companion.Core.XR;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace Companion.Avatar.Tests.PlayMode
{
    /// <summary>
    /// The avatar's Settings as a world panel, a Quest's and the narrow one of an XREAL Aura: every row, the notice, the
    /// address field with Save while one is typed, and Close each have a place of their own on the panel, their words
    /// show, and a controller's ray reaches every button over its whole face. The AI config and CI Portal's sign-in are
    /// in memory with no servers, so nothing is sent, and the avatar choice that Reset writes is put back.
    /// </summary>
    public class AvatarSettingsLayoutTests : InputTestFixture
    {
        private const string Portal = "https://portal.example.org";
        // The avatar, account, personality and voice rows, and the ten of the AI settings with an LLM and speech.
        private const int Rows = 14;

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
        public IEnumerator EveryRowAndClose_StandApart_AndTakeTheRay_OnAQuest() => EverythingStandsApart(CompanionDevice.Quest3, true);

        // The Aura's panel is narrow: a two-line detail is cut to its first line there, so only that one is required.
        [UnityTest]
        public IEnumerator EveryRowAndClose_StandApart_AndTakeTheRay_OnAnAura() => EverythingStandsApart(CompanionDevice.XrealAura, false);

        private IEnumerator EverythingStandsApart(CompanionDevice device, bool wholeDetails)
        {
            yield return Open(device);
            var controller = _driver.AddTouchPlusController(right: true);
            AssertApart(wholeDetails);
            yield return AssertEveryButtonTakesTheRay(controller);

            // Typing an address: the field and Save join Close under the rows.
            yield return Press(controller, RowButton("LlmEndpoint", "Edit"));
            Assert.IsTrue(_panel.Editor.gameObject.activeInHierarchy, "the address field shows");
            AssertApart(wholeDetails);
            yield return AssertEveryButtonTakesTheRay(controller);

            // The last row's Reset is pressed, not Close; then Close closes.
            yield return Press(controller, RowButton("ResetAll", "Reset"));
            Assert.IsTrue(_panel.IsOpen, "Reset leaves Settings open");
            Assert.AreEqual("All changes made here were removed.", _panel.NoticeShown);
            yield return Press(controller, Part("Close").GetComponent<Button>());
            Assert.IsFalse(_panel.IsOpen, "Close closes");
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

        private List<RectTransform> RowsShown() => Part("Rows").Cast<RectTransform>().Where(r => r.gameObject.activeSelf).ToList();

        private Button RowButton(string row, string name)
        {
            Transform button = Part("Rows").Find(row + "/" + name);
            Assert.IsNotNull(button, row + " has no " + name + " button");
            return button.GetComponent<Button>();
        }

        /// <summary>
        /// No two of the rows, the notice, the address field, Save and Close share any of the panel; all are on it; each
        /// row's buttons are inside its row and apart; and every label and button reads in full.
        /// </summary>
        private void AssertApart(bool wholeDetails)
        {
            Canvas.ForceUpdateCanvases();
            var problems = new List<string>();
            List<RectTransform> rows = RowsShown();
            Assert.GreaterOrEqual(rows.Count, Rows, "rows shown");

            var places = rows.Concat(new[] { "Notice", "Editor", "Save", "Close" }.Select(Part))
                             .Where(p => p.gameObject.activeInHierarchy)
                             .Select(p => (name: p.name, rect: InContent(p)))
                             .ToList();
            Rect content = _panel.Panel.Content.rect;
            for (int i = 0; i < places.Count; i++)
            {
                Rect r = places[i].rect;
                if (r.xMin < content.xMin - 0.5f || r.xMax > content.xMax + 0.5f || r.yMin < content.yMin - 0.5f || r.yMax > content.yMax + 0.5f)
                    problems.Add(places[i].name + " runs off the panel: " + r + " in " + content);
                for (int j = i + 1; j < places.Count; j++)
                    if (Overlap(r, places[j].rect)) problems.Add(places[i].name + " " + r + " overlaps " + places[j].name + " " + places[j].rect);
            }

            foreach (RectTransform row in rows)
            {
                var buttons = row.GetComponentsInChildren<Button>().Select(b => (name: b.name, rect: InContent((RectTransform)b.transform))).ToList();
                Rect around = InContent(row);
                for (int i = 0; i < buttons.Count; i++)
                {
                    Rect b = buttons[i].rect;
                    if (b.yMin < around.yMin - 0.5f || b.yMax > around.yMax + 0.5f)
                        problems.Add(row.name + "'s " + buttons[i].name + " runs out of its row");
                    for (int j = i + 1; j < buttons.Count; j++)
                        if (Overlap(b, buttons[j].rect)) problems.Add(row.name + ": " + buttons[i].name + " overlaps " + buttons[j].name);
                }
                Words(row.Find("Label").GetComponent<Text>(), true, row.name + "'s label", problems);
                Words(row.Find("Detail").GetComponent<Text>(), wholeDetails, row.name + "'s detail", problems);
            }
            foreach (Button button in _panel.Panel.Content.GetComponentsInChildren<Button>())
                Words(button.GetComponentInChildren<Text>(), true, button.transform.parent.name + "'s " + button.name + " button", problems);

            Assert.IsEmpty(problems, string.Join("\n", problems));
        }

        /// <summary>The text shows in its rect: all of it with <paramref name="whole"/>, else at least its first line.</summary>
        private static void Words(Text text, bool whole, string what, List<string> problems)
        {
            var generator = new TextGenerator();
            Vector2 size = text.rectTransform.rect.size;
            generator.Populate(text.text, text.GetGenerationSettings(size));
            int shown = generator.characterCountVisible;
            generator.Populate(text.text, text.GetGenerationSettings(new Vector2(size.x, 4000f)));
            int all = generator.characterCountVisible;
            if (shown == 0 || (whole && shown < all))
                problems.Add(what + " shows " + shown + " of " + all + " characters in " + size + ": " + text.text);
        }

        private IEnumerator AssertEveryButtonTakesTheRay(QuestInputDriver.Hand controller)
        {
            var ray = CompanionRig.Instance.RightRay;
            var missed = new List<string>();
            foreach (Button button in _panel.Panel.Content.GetComponentsInChildren<Button>())
            {
                var face = (RectTransform)button.transform;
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
            yield return _driver.AimAt(controller, button.transform.position);
            yield return _driver.Click(controller);
            yield return null;
            yield return null; // the rows are rebuilt on a change; the old ones go at the end of the frame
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

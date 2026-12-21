using System.Collections;
using Companion.AI.Unity;
using Companion.Core.Devices;
using Companion.Core.Settings;
using UnityEngine.EventSystems;
using Companion.Core.Tests.PlayMode;
using Companion.Core.XR;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;

namespace Companion.Avatar.Tests.PlayMode
{
    /// <summary>
    /// The avatar's talk hint on a Quest rig follows what the hands hold: a tracked hand has no grip button, so it is told
    /// to use Hold to talk (Meta XR Simulator run, 2026-12-01: "Hold a grip button and talk." whatever was tracked). The
    /// app runs with an AI config and a conversation that have no servers, so nothing is sent, and its settings are in
    /// memory.
    /// </summary>
    public class AvatarTalkHintTests : InputTestFixture
    {
        private QuestInputDriver _driver;
        private GameObject _root;
        private GameObject _host;
        private AiConfig _config;
        private AvatarApp _app;

        public override void Setup()
        {
            base.Setup();
            _driver = new QuestInputDriver(this);
            _driver.RegisterOpenXrLayouts();
            ConfigOverrides.Store = new MemorySettingsStore();
        }

        public override void TearDown()
        {
            if (_host != null) Object.DestroyImmediate(_host);
            if (_root != null) Object.DestroyImmediate(_root);
            if (_config != null)
            {
                Object.DestroyImmediate(_config.llm);
                Object.DestroyImmediate(_config.voice);
                Object.DestroyImmediate(_config);
            }
            foreach (Canvas canvas in Object.FindObjectsByType<Canvas>(FindObjectsInactive.Include))
            {
                if (canvas != null && canvas.isRootCanvas) Object.DestroyImmediate(canvas.gameObject);
            }
            QuestInputDriver.DestroyEventSystems();
            ConfigOverrides.ResetToDefaults();
            base.TearDown();
        }

        private IEnumerator StartAvatar(CompanionDevice device = CompanionDevice.Quest3)
        {
            QuestInputDriver.BuildRig(device, out _root);
            _config = ScriptableObject.CreateInstance<AiConfig>();
            _config.llm = ScriptableObject.CreateInstance<LlmConfig>();
            _config.voice = ScriptableObject.CreateInstance<VoiceConfig>();
            _host = new GameObject("Avatar under test");
            _host.SetActive(false);
            ConversationRunner runner = _host.AddComponent<ConversationRunner>();
            _app = _host.AddComponent<AvatarApp>();
            _app.ConfigureForTests(_config, runner);
            _host.SetActive(true);
            // Awake installs the runtime. Keep disclosure state in memory before Start reads it.
            ConfigOverrides.Store = new MemorySettingsStore();
            yield return null;
            yield return null;
            Assert.IsNotNull(_app.StatusShown, "the main panel is built");
        }

        // No SpeechToText is wired. We observe the talk control itself, never a live microphone.
        [UnityTest]
        public IEnumerator Quest_GripPressedBehindNotice_DoesNotStartOnDismissal()
        {
            yield return StartAvatar();
            Assert.IsTrue(_app.IsNoticeOpen);
            var left = _driver.AddTouchPlusController(right: false);
            Press(left.Grip);
            yield return null;
            yield return null;
            Assert.IsFalse(_app.HoldingTalk);
            _app.AcknowledgeNotice();
            yield return null;
            yield return null;
            Assert.IsFalse(_app.HoldingTalk, "a grip already held when the notice closed must not start a turn");
            Release(left.Grip);
            yield return null;
            Press(left.Grip);
            yield return null;
            Assert.IsTrue(_app.HoldingTalk);
            Release(left.Grip);
            yield return null;
            Assert.IsFalse(_app.HoldingTalk);
        }

        [UnityTest]
        public IEnumerator Quest_GripSurvivesAnUnrelatedPointerRelease()
        {
            yield return StartAvatar();
            _app.AcknowledgeNotice();
            var right = _driver.AddTouchPlusController(right: true);
            Press(right.Grip);
            yield return null;
            Assert.IsTrue(_app.HoldingTalk);
            Pointer(3, true);
            Pointer(3, false);
            Assert.IsTrue(_app.HoldingTalk, "only the grip can release a talk it began");
            Release(right.Grip);
            yield return null;
            Assert.IsFalse(_app.HoldingTalk);
        }

        [UnityTest]
        public IEnumerator Quest_HeldGripCannotRestartAfterPauseOrFocusLoss()
        {
            yield return StartAvatar();
            _app.AcknowledgeNotice();
            var right = _driver.AddTouchPlusController(right: true);
            foreach (string action in new[] { "OnApplicationPause", "OnApplicationFocus" })
            {
                bool pause = action == "OnApplicationPause";
                Press(right.Grip);
                yield return null;
                Assert.IsTrue(_app.HoldingTalk);
                _app.SendMessage(action, pause);
                yield return null;
                Assert.IsFalse(_app.HoldingTalk);
                _app.SendMessage(action, !pause);
                yield return null;
                Assert.IsFalse(_app.HoldingTalk, "requires a fresh press after resume");
                Release(right.Grip);
                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator Aura_OnlyThePointerThatBeganTalkingCanSend()
        {
            yield return StartAvatar(CompanionDevice.XrealAura);
            _app.AcknowledgeNotice();
            Pointer(1, true);
            Assert.IsTrue(_app.HoldingTalk);
            Pointer(2, true);
            Pointer(2, false);
            Assert.IsTrue(_app.HoldingTalk, "a second hand cannot submit the first hand's turn");
            Pointer(1, false);
            Assert.IsFalse(_app.HoldingTalk);
        }

        [UnityTest]
        public IEnumerator Aura_FocusLossDiscardsAndAnOldReleaseCannotSendANewTurn()
        {
            yield return StartAvatar(CompanionDevice.XrealAura);
            _app.AcknowledgeNotice();
            Pointer(1, true);
            Assert.IsTrue(_app.HoldingTalk);
            _app.SendMessage("OnApplicationFocus", false);
            Assert.IsFalse(_app.HoldingTalk);
            Pointer(2, true);
            Assert.IsFalse(_app.HoldingTalk);
            _app.SendMessage("OnApplicationFocus", true);
            yield return null;
            yield return null;
            Pointer(2, true);
            Assert.IsTrue(_app.HoldingTalk);
            Pointer(1, false);
            Assert.IsTrue(_app.HoldingTalk, "a delayed release must not submit the next turn");
            Pointer(2, false);
            Assert.IsFalse(_app.HoldingTalk);
        }

        [UnityTest]
        public IEnumerator Aura_DisablingTheAppDiscardsAHold()
        {
            yield return StartAvatar(CompanionDevice.XrealAura);
            _app.AcknowledgeNotice();
            Pointer(6, true);
            Assert.IsTrue(_app.HoldingTalk);
            _app.enabled = false;
            Assert.IsFalse(_app.HoldingTalk);
            Pointer(7, true);
            Assert.IsFalse(_app.HoldingTalk);
            _app.enabled = true;
            yield return null;
            yield return null;
            Pointer(8, true);
            Assert.IsTrue(_app.HoldingTalk);
            Pointer(8, false);
            Assert.IsFalse(_app.HoldingTalk);
        }

        private void Pointer(int id, bool down)
        {
            var target = _app.MainPanel.Content.Find("Talk").gameObject;
            var pointer = new PointerEventData(EventSystem.current) { pointerId = id };
            if (down) ExecuteEvents.Execute(target, pointer, ExecuteEvents.pointerDownHandler);
            else ExecuteEvents.Execute(target, pointer, ExecuteEvents.pointerUpHandler);
        }

        [UnityTest]
        public IEnumerator TheHint_FollowsTheHandsAndControllersTracked()
        {
            yield return StartAvatar();
            Assert.AreEqual("Hold a grip button, or Hold to talk, and talk.", _app.StatusShown, "nothing tracked yet");

            QuestInputDriver.Hand hand = _driver.AddHand(right: true);
            yield return _driver.AimAt(hand, new Vector3(0f, 1.2f, 1f));
            Assert.AreEqual(CompanionRig.HeldInput.Hand, CompanionRig.Instance.Holds(false));
            StringAssert.DoesNotContain("grip", _app.StatusShown, "a tracked hand has no grip button");
            StringAssert.Contains("Hold to talk", _app.StatusShown);

            QuestInputDriver.Hand controller = _driver.AddTouchPlusController(right: false);
            yield return _driver.AimAt(controller, new Vector3(0f, 1.2f, 1f));
            Assert.AreEqual(CompanionRig.HeldInput.Controller, CompanionRig.Instance.Holds(true));
            Assert.AreEqual("Hold a grip button, or Hold to talk, and talk.", _app.StatusShown, "one of each");

            _driver.SetUntracked(hand);
            for (int i = 0; i < 3; i++) yield return null;
            Assert.AreEqual("Hold a grip button and talk.", _app.StatusShown, "controllers only");
        }
    }
}

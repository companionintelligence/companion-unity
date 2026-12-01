using System.Collections;
using Companion.AI.Unity;
using Companion.Core.Settings;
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

        private IEnumerator StartAvatar()
        {
            QuestInputDriver.BuildQuestRig(out _root);
            _config = ScriptableObject.CreateInstance<AiConfig>();
            _config.llm = ScriptableObject.CreateInstance<LlmConfig>();
            _config.voice = ScriptableObject.CreateInstance<VoiceConfig>();
            _host = new GameObject("Avatar under test");
            _host.SetActive(false);
            ConversationRunner runner = _host.AddComponent<ConversationRunner>();
            _app = _host.AddComponent<AvatarApp>();
            _app.ConfigureForTests(_config, runner);
            _host.SetActive(true);
            yield return null;
            yield return null;
            Assert.IsNotNull(_app.StatusShown, "the main panel is built");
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

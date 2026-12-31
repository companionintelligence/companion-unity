using System;
using System.Collections;
using Companion.AI.Unity;
using Companion.Core.Auth;
using Companion.Core.Devices;
using Companion.Core.Settings;
using Companion.Core.Tests.PlayMode;
using Companion.Core.XR;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Companion.Avatar.Tests.PlayMode
{
    /// <summary>
    /// The computer museum on a Quest rig. Its controls choose the room and hold Avatar, the only way back to the chat, and on
    /// a Quest 3 they were nowhere to be seen (2026-12-30): they were placed before the headset had sent a head position,
    /// from a camera that still sat on the floor. The head and a controller are simulated devices, the settings and CI
    /// Portal's sign-in are in memory, and the Avatar scene it goes back to is stopped before it starts, so nothing is sent.
    /// </summary>
    public class MuseumInAHeadsetTests : InputTestFixture
    {
        private const string Portal = "https://portal.example.org";
        // A standing visitor's eyes, in metres above the floor and from the middle of the play space.
        private static readonly Vector3 Eyes = new Vector3(0.2f, 1.6f, -0.1f);

        private QuestInputDriver _driver;
        private AiConfig _config;
        private MuseumGuide _guide;

        public override void Setup()
        {
            base.Setup();
            _driver = new QuestInputDriver(this);
            _driver.RegisterOpenXrLayouts();
            var settings = new MemorySettingsStore();
            ConfigOverrides.Store = settings;
            settings.SetString(ServiceEndpoints.PrefsKey(CompanionService.Portal), Portal);
            CompanionAccount.TransportForTests = new FakePortal { Interval = 1, VerificationUri = Portal + "/device" };
            MuseumGuide.InHeadsetForTests = true;
        }

        public override void TearDown()
        {
            SceneManager.sceneLoaded -= Stop;
            MuseumGuide.InHeadsetForTests = null;
            CompanionRig.TraitsOverrideForTests = null;
            foreach (GameObject root in SceneManager.GetActiveScene().GetRootGameObjects()) Object.DestroyImmediate(root);
            QuestInputDriver.DestroyEventSystems();
            if (_config != null)
            {
                Object.DestroyImmediate(_config.llm);
                Object.DestroyImmediate(_config.voice);
                Object.DestroyImmediate(_config);
            }
            CompanionAccount.TransportForTests = null;
            ConfigOverrides.ResetToDefaults();
            base.TearDown();
        }

        [UnityTest]
        public IEnumerator Visit_BringsTheControlsWithinReach_AndAvatarGoesBack()
        {
            // The visitor is in the chat, with Settings open: the head is tracked from before the visit.
            QuestInputDriver.BuildQuestRig(out _);
            var head = InputSystem.AddDevice<XRHMD>();
            yield return MoveHead(head, Eyes, Quaternion.identity);
            _config = ScriptableObject.CreateInstance<AiConfig>();
            _config.llm = ScriptableObject.CreateInstance<LlmConfig>();
            _config.voice = ScriptableObject.CreateInstance<VoiceConfig>();
            var settings = new GameObject("Avatar settings under test").AddComponent<AvatarSettingsPanel>();
            settings.Configure(_config, null);
            yield return Until(() => settings.Account.Server.IsUsable, 5f, "the account's CI Portal address");
            settings.Open();
            yield return null;
            yield return null;
            var controller = _driver.AddTouchPlusController(right: true);
            CompanionRig.TraitsOverrideForTests = DeviceCatalog.Traits(CompanionDevice.Quest3);
            Transform visit = settings.Scroll.content.Find("ComputerMuseum/Visit");
            yield return BringIntoView(settings.Scroll, visit);
            yield return Press(controller, visit);
            yield return TheMuseum();

            AssertWithinReach();
            yield return Press(controller, Control("1980s"));
            Assert.AreEqual("museum-1980s", _guide.Current.id, "the room is chosen with the controls");

            SceneManager.sceneLoaded += Stop;
            yield return Press(controller, Control("Avatar"));
            yield return Until(() => SceneManager.GetActiveScene().path == MuseumRoute.Avatar, 30f, "the chat's scene");
        }

        [UnityTest]
        public IEnumerator TheControls_WaitForTheFirstHeadPosition_AndThenStay()
        {
            // A build that starts in the museum: the scene runs before the headset sends a position.
            CompanionRig.TraitsOverrideForTests = DeviceCatalog.Traits(CompanionDevice.Quest3);
            MuseumRoute.Open(MuseumRoute.Museum);
            yield return TheMuseum();
            Assert.AreEqual(Vector3.zero, _guide.Viewer.transform.localPosition, "no head position yet");

            // The first one comes while the visitor looks down at the controllers.
            var head = InputSystem.AddDevice<XRHMD>();
            yield return MoveHead(head, Eyes, Quaternion.Euler(50f, 20f, 0f));
            AssertWithinReach();

            Vector3 place = Controls.position;
            Quaternion way = Controls.rotation;
            yield return MoveHead(head, new Vector3(0.6f, 1.5f, 0.4f), Quaternion.Euler(0f, -80f, 0f));
            Assert.AreEqual(place, Controls.position, "the controls stay while the visitor looks round the room");
            Assert.AreEqual(way, Controls.rotation);
        }

        private RectTransform Controls => (RectTransform)_guide.GetComponent<MuseumControls>().Display.transform;

        private Transform Control(string name) => Controls.Find("Selection/" + name);

        /// <summary>The museum's scene, started: its guide has made the rig and the controls.</summary>
        private IEnumerator TheMuseum()
        {
            // By its guide: the test before this one may have left the scene open, with nothing in it.
            yield return Until(() => (_guide = Object.FindAnyObjectByType<MuseumGuide>()) != null, 60f, "the museum");
            yield return Until(() => _guide.GetComponent<MuseumControls>()?.Display != null, 10f, "the museum's controls");
            for (int i = 0; i < 3; i++) yield return null;
        }

        /// <summary>
        /// Every corner of the controls is in front of the visitor, within 45° of the way they stand, at a height between the
        /// waist and the eyes and no farther than a ray or an arm needs.
        /// </summary>
        private void AssertWithinReach()
        {
            Transform head = _guide.Viewer.transform;
            Quaternion level = Quaternion.Euler(0f, head.eulerAngles.y, 0f);
            var corners = new Vector3[4];
            Controls.GetWorldCorners(corners);
            foreach (Vector3 corner in corners)
            {
                Vector3 seen = Quaternion.Inverse(level) * (corner - head.position);
                string where = "a corner of the controls is at " + seen.ToString("F2") + " from the eyes, " + corner.y.ToString("F2") + " m above the floor";
                Assert.IsTrue(seen.z > 0.5f && seen.z < 1.2f && Mathf.Abs(seen.x) < seen.z, where);
                Assert.IsTrue(corner.y > 1f && seen.y < 0f, where);
            }
        }

        private IEnumerator MoveHead(XRHMD head, Vector3 position, Quaternion rotation)
        {
            Set(head.trackingState, QuestInputDriver.TrackedPositionAndRotation);
            Set(head.centerEyePosition, position);
            Set(head.centerEyeRotation, rotation);
            for (int i = 0; i < 3; i++) yield return null;
        }

        /// <summary>Scrolls the list, if it must, until the row that <paramref name="part"/> is on is in view.</summary>
        private static IEnumerator BringIntoView(ScrollRect scroll, Transform part)
        {
            var row = (RectTransform)part.parent;
            float y = Mathf.Clamp(scroll.content.anchoredPosition.y, -row.offsetMin.y - scroll.viewport.rect.height, -row.offsetMax.y);
            scroll.content.anchoredPosition = new Vector2(0f, y);
            yield return null;
        }

        /// <summary>Points the controller at a button and presses the trigger; the ray has to meet the button.</summary>
        private IEnumerator Press(QuestInputDriver.Hand controller, Transform button)
        {
            Assert.IsNotNull(button, "the button is there");
            Assert.IsNotNull(button.GetComponent<Button>(), button.name);
            string name = button.name;
            var face = (RectTransform)button;
            yield return _driver.AimAt(controller, face.TransformPoint(face.rect.center));
            GameObject hit = CompanionRig.Instance.RightRay.TryGetCurrentUIRaycastResult(out var result) ? result.gameObject : null;
            Assert.IsTrue(hit != null && hit.transform.IsChildOf(button), name + " takes the ray; it met " + (hit != null ? hit.name : "nothing"));
            yield return _driver.Click(controller);
        }

        // Between Awake and Start: the chat itself is not what is tested here.
        private static void Stop(Scene scene, LoadSceneMode mode)
        {
            foreach (GameObject root in scene.GetRootGameObjects()) root.SetActive(false);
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
    }
}

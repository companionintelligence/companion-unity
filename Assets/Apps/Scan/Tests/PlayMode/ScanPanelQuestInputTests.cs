using System.Collections;
using Companion.Core.Devices;
using Companion.Core.Tests.PlayMode;
using Companion.Core.XR;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace Companion.Apps.Scan.Tests.PlayMode
{
    /// <summary>
    /// The scan app's own scene, started as on a Quest 3, driven by a simulated controller and a simulated hand. It
    /// presses buttons that change only the panel (Settings, Back), so nothing is sent to a server.
    /// </summary>
    public class ScanPanelQuestInputTests : InputTestFixture
    {
        private QuestInputDriver _driver;

        public override void Setup()
        {
            base.Setup();
            _driver = new QuestInputDriver(this);
            _driver.RegisterOpenXrLayouts();
        }

        public override void TearDown()
        {
            ScanTestScene.Unload();
            base.TearDown();
        }

        private IEnumerator Press(QuestInputDriver.Hand hand, string button)
        {
            Button target = ScanTestScene.FindButton(button);
            Assert.IsNotNull(target, button + " is not on the panel");
            Assert.IsTrue(target.interactable, button + " is not interactable");
            yield return _driver.AimAt(hand, target.transform.position);
            yield return _driver.Click(hand);
        }

        [UnityTest]
        public IEnumerator Controller_OpensSettings_AndComesBack()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3);
            yield return ScanTestScene.WaitForButton("Settings");

            var controller = _driver.AddTouchPlusController(right: true);
            yield return Press(controller, "Settings");
            Assert.IsNotNull(ScanTestScene.FindButton("Back"), "Settings did not open: " + QuestInputDriver.Describe(CompanionRig.Instance, controller));
            Assert.IsNull(ScanTestScene.FindButton("Start"), "the main buttons should be hidden in Settings");

            yield return Press(controller, "Back");
            Assert.IsNotNull(ScanTestScene.FindButton("Start"), "Back did not return to the main panel: " + QuestInputDriver.Describe(CompanionRig.Instance, controller));
        }

        [UnityTest]
        public IEnumerator Hand_OpensSettings()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3);
            yield return ScanTestScene.WaitForButton("Settings");

            var hand = _driver.AddHand(right: true);
            yield return Press(hand, "Settings");
            Assert.IsNotNull(ScanTestScene.FindButton("Back"), "a pinch on Settings did not open it: " + QuestInputDriver.Describe(CompanionRig.Instance, hand));
        }

        [UnityTest]
        public IEnumerator TheSceneHasOneEventSystem_WithTheXrModule()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3);
            yield return ScanTestScene.WaitForButton("Settings");
            var systems = Object.FindObjectsByType<EventSystem>(FindObjectsInactive.Include);
            Assert.AreEqual(1, systems.Length);
            Assert.IsNotNull(systems[0].GetComponent<UnityEngine.XR.Interaction.Toolkit.UI.XRUIInputModule>());
        }
    }
}

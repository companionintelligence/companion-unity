using System.Collections;
using Companion.Core.Devices;
using Companion.Core.Tests.PlayMode;
using Companion.Core.UI;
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
        public IEnumerator ThePanel_HoversAboveTheLeftHand_IsPressedWithTheRight_AndTheGripHidesIt()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3);
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            Assert.IsNotNull(app.Anchor, "on Quest the panel is held above a hand");
            Assert.AreEqual(PanelHand.Left, app.Anchor.Hand, "the left hand holds it; the right one points");
            Assert.AreEqual(ScanApp.HandPanelSize.x * WorldUi.MetresPerUnit, ((RectTransform)app.Panel.transform).rect.width * app.Panel.transform.lossyScale.x, 1e-4f);
            app.Anchor.followTime = 0f;

            CompanionRig rig = CompanionRig.Instance;
            var left = _driver.AddTouchPlusController(right: false);
            yield return _driver.HoldGripAt(left, rig.Head.position + new Vector3(-0.15f, -0.45f, 0.4f));
            Assert.AreEqual(HandPanelAnchor.Placement.OnHand, app.Anchor.State);
            Assert.Greater(app.Panel.transform.position.y, rig.LeftGrip.position.y, "above the hand, not in front of the eyes");

            var right = _driver.AddTouchPlusController(right: true);
            yield return Press(right, "Settings");
            Assert.IsNotNull(ScanTestScene.FindButton("Back"), "Settings did not open: " + QuestInputDriver.Describe(rig, right));
            yield return Press(right, "Back");
            Assert.IsNotNull(ScanTestScene.FindButton("Start"));

            // The left grip hides the panel; nothing on it can be pressed or found. Again, and it is back.
            yield return _driver.SqueezeGrip(left);
            Assert.IsFalse(app.Anchor.Shown);
            Assert.IsNull(ScanTestScene.FindButton("Settings"), "a hidden panel's buttons are inactive");
            yield return _driver.SqueezeGrip(left);
            Assert.IsNotNull(ScanTestScene.FindButton("Settings"));
        }

        [UnityTest]
        public IEnumerator TheMainPage_ShowsTheScansState_BeforeAScan()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3);
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            Assert.IsNotNull(app.Status);
            Assert.AreEqual("READY", app.Status.Badge);
            Assert.AreEqual("none yet", app.Status.Value(ScanStatusView.Frames));
            Assert.AreEqual("nothing sent yet", app.Status.Value(ScanStatusView.Upload));
            Assert.AreEqual(StatusTone.Idle, app.Status.Tone(ScanStatusView.Upload));
            Assert.IsNotEmpty(app.Status.Value(ScanStatusView.Tagging));
            Assert.IsNotEmpty(app.Status.Value(ScanStatusView.Room));
            Assert.IsNotNull(ScanTestScene.FindButton("Start"), "Start shows while no scan records");
            Assert.IsNull(ScanTestScene.FindButton("Stop"), "Stop takes Start's place only while recording");
            StringAssert.Contains("grip", app.Status.Notice, "the panel says how to move and hide it until it has been");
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

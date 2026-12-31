using System.Collections;
using System.Collections.Generic;
using System.Linq;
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
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace Companion.Apps.Scan.Tests.PlayMode
{
    /// <summary>
    /// The scan app's own scene, started as on an XREAL Aura (see-through glasses, Android XR, hands only), and driven by a
    /// simulated hand through the Hand Interaction profile. That is the profile the Aura build enables for each hand's ray
    /// and pinch.
    /// <para>
    /// Google's Android XR emulator does not run Unity or OpenXR apps ("The Android XR emulator is not supported for Unity
    /// or OpenXR apps", developer.android.com/develop/xr/openxr, read 2026-11-30). These tests are therefore what runs of
    /// the Aura build without the glasses: its rig, its panel and a pinch. Only panel buttons are pressed, so nothing is
    /// sent to a server.
    /// </para>
    /// </summary>
    public class ScanPanelAuraInputTests : InputTestFixture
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
            // Header buttons pivot on the right edge. Aim at the actual hit target.
            var rect = (RectTransform)target.transform;
            yield return _driver.AimAt(hand, rect.TransformPoint(rect.rect.center));
            yield return _driver.Click(hand);
        }

        [UnityTest]
        public IEnumerator Sharing_WhenPhotosAlsoGoToDetection_ShowsBothDestinationsUnclipped()
        {
            const string detection = "https://detect.example.org:8010";
            ConfigOverrides.EnvironmentReader = _ => null;
            yield return ScanTestScene.Load(CompanionDevice.XrealAura, ScanTestScene.TestServer,
                settings => settings.SetString(ServiceEndpoints.PrefsKey(CompanionService.Detection), detection));
            yield return ScanTestScene.WaitForButton("Start");
            var app = ScanTestScene.App();
            foreach (var name in new[] { "Settings", "Backend", "Back", "Start" })
                ScanTestScene.FindButton(name).onClick.Invoke();
            yield return null;
            var lines = app.Panel.Content.GetComponentsInChildren<Text>().Where(t => t.name == "Point").ToArray();
            Assert.AreEqual(6, lines.Length);
            StringAssert.Contains(ScanTestScene.TestServer, lines[4].text);
            StringAssert.Contains(detection, lines[5].text);
            foreach (var line in lines) ScanTestScene.AssertAllShown(line);
            ScanTestScene.FindButton("SharingDetails").onClick.Invoke();
            yield return null;
            ScanTestScene.AssertAllShown(app.Panel.Body);
            StringAssert.Contains(detection, app.Panel.Body.text);
            Assert.IsNull(app.Capture.SessionId);
        }

        [UnityTest]
        public IEnumerator Sharing_SummaryDetailsAndDecline_KeepConsentOff()
        {
            yield return ScanTestScene.Load(CompanionDevice.XrealAura, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Start");
            var app = ScanTestScene.App();
            var hand = _driver.AddHand(right: true);
            yield return Press(hand, "Start");
            Assert.AreEqual("Consent", app.Page);
            var lines = app.Panel.Content.GetComponentsInChildren<Text>().Where(t => t.name == "Point").ToArray();
            Assert.AreEqual(5, lines.Length);
            StringAssert.Contains(ScanTestScene.TestServer, lines.Last().text);
            foreach (var line in lines)
            {
                Assert.IsNotNull(line.transform.parent.Find("Symbol").GetComponent<Image>().sprite);
                Assert.IsFalse(line.raycastTarget);
                Assert.LessOrEqual(line.preferredHeight, line.rectTransform.rect.height + 0.5f, line.text);
            }
            Assert.IsFalse(app.Panel.Body.gameObject.activeInHierarchy);
            yield return Press(hand, "SharingDetails");
            Assert.IsTrue(app.Panel.Body.gameObject.activeInHierarchy);
            StringAssert.Contains(ScanTestScene.TestServer, app.Panel.Body.text);
            StringAssert.Contains("Withdrawing", app.Panel.Body.text);
            yield return Press(hand, "SharingDetails");
            Assert.IsFalse(app.Panel.Body.gameObject.activeInHierarchy);
            yield return Press(hand, "Decline");
            Assert.AreEqual("Main", app.Page);
            Assert.IsFalse(ScanConsent.IsGranted(ScanTestScene.TestServer));
            Assert.IsNull(app.Capture.SessionId);
        }

        [UnityTest]
        public IEnumerator DetailsAndBack_SwitchBetweenTwoDisjointControlSets()
        {
            yield return ScanTestScene.Load(CompanionDevice.XrealAura, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Start");
            var first = (RectTransform)ScanTestScene.FindButton("Start").transform;
            Assert.AreEqual(first.rect.width, first.rect.height, 0.01f);
            var hand = _driver.AddHand(right: true);
            yield return Press(hand, "Details");
            foreach (string name in new[] { "Start", "Stop", "AddTag", "Settings", "Detect" })
                Assert.IsNull(ScanTestScene.FindButton(name), name);
            Assert.IsNotNull(ScanTestScene.FindButton("Withdraw"));
            yield return Press(hand, "Back");
            Assert.IsNull(ScanTestScene.FindButton("Withdraw"));
            Assert.IsNotNull(ScanTestScene.FindButton("Start"));
        }

        [UnityTest]
        public IEnumerator TheAura_GetsTheSeeThroughRig_AndAHandPanel()
        {
            yield return ScanTestScene.Load(CompanionDevice.XrealAura);
            yield return ScanTestScene.WaitForButton("Settings");
            CompanionRig rig = CompanionRig.Instance;
            Assert.AreEqual(DisplayKind.OpticalSeeThrough, rig.Traits.Display);
            Assert.AreEqual(XrStack.OpenXR, rig.Traits.Stack);
            Assert.AreEqual(0f, rig.Camera.backgroundColor.a, "black clears to see-through on an additive display");
            // By name: this test assembly does not reference AR Foundation.
            Assert.IsNull(rig.Camera.GetComponent("ARCameraManager"),
                          "no AR Camera Manager: with one, Android XR's camera feature would switch the blend mode to opaque or alpha");
            Assert.IsNotNull(rig.LeftRay, "a ray from each hand");
            Assert.IsNotNull(rig.RightRay, "a ray from each hand");

            ScanApp app = ScanTestScene.App();
            Assert.IsNotNull(app.Anchor, "on the Aura, as on Quest, the panel is held above a hand");
            Assert.AreEqual(PanelHand.Left, app.Anchor.Hand, "the left hand holds it; the right one points");
            Assert.AreEqual(UiTheme.Additive.Frame, app.Panel.Theme.Frame, "the additive display's theme: dark reads as clear");
            Assert.AreEqual("READY", app.Status.Badge);
        }

        [UnityTest]
        public IEnumerator HandSwitch_MovesAPinnedPanelByTouch_AndMirrorsThePointingHand()
        {
            yield return ScanTestScene.Load(CompanionDevice.XrealAura);
            yield return ScanTestScene.WaitForButton("SwitchHand");
            var app = ScanTestScene.App();
            app.Anchor.followTime = 0f; // at once: the panel's glide to the other hand takes real time, not frames
            var rig = CompanionRig.Instance;
            var left = _driver.AddHand(right: false);
            var right = _driver.AddHand(right: true);
            yield return _driver.HoldGripAt(left, rig.Head.position + new Vector3(-0.15f, -0.44f, 0.45f));
            app.Anchor.SetPinned(true);
            var swap = (RectTransform)app.Panel.Content.Find("SwitchHand");
            var visual = swap.GetComponent<IconButton>();
            Assert.AreEqual("Right hand", visual.Label.text);
            yield return _driver.Touch(right, swap, rig);
            Assert.IsFalse(app.Anchor.Pinned);
            var module = Object.FindAnyObjectByType<XRUIInputModule>();
            var active = new List<IUIInteractor>();
            module.GetRegisteredInteractors(active);
            Assert.IsFalse(active.Contains(rig.RightPoke), "XRI still dispatches to the finger holding the menu");
            Assert.AreEqual(PanelHand.Right, app.Anchor.Hand);
            Assert.AreEqual("right", ScanTestScene.Settings.GetString(ScanApp.MenuHandKey));
            Assert.AreEqual("Left hand", visual.Label.text);
            yield return _driver.HoldGripAt(right, rig.Head.position + new Vector3(0.15f, -0.44f, 0.45f));
            Assert.IsTrue(rig.LeftPokePoint.Allowed && !rig.RightPokePoint.Allowed);
            yield return Press(left, "Settings");
            Assert.AreEqual("Settings", app.Page);
            yield return _driver.AimAt(left, swap.TransformPoint(swap.rect.center));
            yield return _driver.Click(left);
            Assert.AreEqual("Settings", app.Page);
            Assert.AreEqual(PanelHand.Left, app.Anchor.Hand);
            Assert.AreEqual("left", ScanTestScene.Settings.GetString(ScanApp.MenuHandKey));
            Assert.IsTrue(!rig.LeftPokePoint.Allowed && rig.RightPokePoint.Allowed);
            module.GetRegisteredInteractors(active);
            Assert.IsFalse(active.Contains(rig.LeftPoke), "the hand holding the menu must not send touches");
        }

        [UnityTest]
        public IEnumerator HandSwitch_RespectsTheSavedHandBeforeTracking_AndExplainsTheOppositeFinger()
        {
            yield return ScanTestScene.Load(CompanionDevice.XrealAura, null,
                store => store.SetString(ScanApp.MenuHandKey, "right"));
            yield return ScanTestScene.WaitForButton("SwitchHand");
            var app = ScanTestScene.App();
            Assert.AreEqual(PanelHand.Right, app.Anchor.Hand);
            Assert.AreEqual(HandPanelAnchor.Placement.InFront, app.Anchor.State);
            Assert.AreEqual("Lift right", app.Panel.Title.text);
            ScanTestScene.FindButton("Help").onClick.Invoke();
            yield return null;
            string HelpText() => string.Join(" ", app.Panel.Content.GetComponentsInChildren<Text>().Select(t => t.text));
            StringAssert.Contains("your left index finger", HelpText());
            ScanTestScene.FindButton("SwitchHand").onClick.Invoke();
            yield return null;
            yield return null;
            Assert.AreEqual("Help", app.Page);
            Assert.AreEqual(HandPanelAnchor.Placement.InFront, app.Anchor.State);
            Assert.AreEqual(PanelHand.Left, app.Anchor.Hand);
            StringAssert.Contains("your right index finger", HelpText());
            ScanTestScene.FindButton("Back").onClick.Invoke();
            Assert.AreEqual("Lift left", app.Panel.Title.text);
        }

        [UnityTest]
        public IEnumerator APinch_OpensSettings_AndComesBack()
        {
            yield return ScanTestScene.Load(CompanionDevice.XrealAura);
            yield return ScanTestScene.WaitForButton("Settings");
            var hand = _driver.AddHand(right: true);
            yield return Press(hand, "Settings");
            Assert.IsNotNull(ScanTestScene.FindButton("Back"), "a pinch on Settings did not open it: " + QuestInputDriver.Describe(CompanionRig.Instance, hand));
            Assert.IsNull(ScanTestScene.FindButton("Start"), "the main buttons should be hidden in Settings");
            yield return Press(hand, "Back");
            Assert.IsNotNull(ScanTestScene.FindButton("Start"), "a pinch on Back did not return to the main panel: " + QuestInputDriver.Describe(CompanionRig.Instance, hand));
        }

        [UnityTest]
        public IEnumerator Aura_FingertipPinsAtContact_EvenWhenTheFingerSlidesOffOnRetraction()
        {
            yield return ScanTestScene.Load(CompanionDevice.XrealAura);
            yield return ScanTestScene.WaitForButton("Settings");
            var app = ScanTestScene.App();
            var rig = CompanionRig.Instance;
            var left = _driver.AddHand(right: false);
            var right = _driver.AddHand(right: true);
            yield return _driver.HoldGripAt(left, rig.Head.position + new Vector3(-0.15f, -0.44f, 0.45f));
            var anchor = (RectTransform)app.Panel.Content.Find("PanelAnchor");
            int changes = 0;
            app.Anchor.PinChanged += _ => changes++;
            Vector3 centre = anchor.TransformPoint(anchor.rect.center);
            Vector3 into = anchor.forward;
            Vector3 lateral = anchor.right;
            Vector3 approach = centre - 0.045f * into - 0.009f * lateral;
            for (int i = 0; i < QuestInputDriver.RestFrames; i++)
                yield return _driver.HoldTipAt(right, approach, into, rig);
            Assert.IsFalse(app.Anchor.Pinned, "hover must not count as touch");
            for (int i = 1; i <= 7; i++)
                yield return _driver.HoldTipAt(right, Vector3.Lerp(approach, centre + into * 0.006f, i / 7f), into, rig);
            yield return null;
            Assert.IsTrue(app.Anchor.Pinned, "lock on contact, before lifting the finger");
            for (int i = 1; i <= 8; i++)
                yield return _driver.HoldTipAt(right, centre + lateral * (0.006f * i) - into * (0.001f * i), into, rig);
            yield return _driver.HoldTipAt(right, centre - into * 0.2f, into, rig);
            Assert.AreEqual(1, changes, "a release off the edge must not undo the lock");
            yield return _driver.Touch(right, anchor, rig);
            Assert.AreEqual(2, changes, "touch and release in the centre toggles only once");
            Assert.IsFalse(app.Anchor.Pinned);
        }

        [UnityTest]
        public IEnumerator UnpinWithTheWristOutOfView_StaysReachableUntilThatHandReturns()
        {
            yield return ScanTestScene.Load(CompanionDevice.XrealAura);
            yield return ScanTestScene.WaitForButton("Settings");
            var app = ScanTestScene.App();
            var rig = CompanionRig.Instance;
            var left = _driver.AddHand(right: false);
            var right = _driver.AddHand(right: true);
            yield return _driver.HoldGripAt(left, rig.Head.position + new Vector3(-0.15f, -0.44f, 0.45f));
            var anchor = (RectTransform)app.Panel.Content.Find("PanelAnchor");
            var check = anchor.Find("Anchored").GetComponent<Image>();
            Assert.IsFalse(check.enabled);
            yield return _driver.AimAt(right, anchor.TransformPoint(anchor.rect.center));
            yield return _driver.Click(right);
            Assert.IsTrue(app.Anchor.Pinned && check.enabled);

            app.Anchor.lostGrace = 0f;
            _driver.SetUntracked(left);
            yield return Press(right, "Help");
            Assert.AreEqual("Help", app.Page);
            Assert.IsTrue(app.Anchor.Pinned);
            yield return _driver.AimAt(right, anchor.TransformPoint(anchor.rect.center));
            yield return _driver.Click(right);
            Assert.AreEqual(HandPanelAnchor.Placement.InFront, app.Anchor.State);
            Assert.IsTrue(anchor.gameObject.activeInHierarchy && !check.enabled);
            yield return _driver.HoldGripAt(left, rig.Head.position + new Vector3(-0.25f, -0.35f, 0.5f));
            Assert.AreEqual(HandPanelAnchor.Placement.OnHand, app.Anchor.State);
            Assert.AreEqual(PanelHand.Left, app.Anchor.Hand);
            Assert.AreEqual("Help", app.Page, "locking or recalling a panel must not navigate away");
        }

        [UnityTest]
        public IEnumerator TheLeftHand_HoldsThePanel_AndTheRightHandPresses()
        {
            yield return ScanTestScene.Load(CompanionDevice.XrealAura);
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            app.Anchor.followTime = 0f;
            CompanionRig rig = CompanionRig.Instance;
            // A hand has no grip button: the Hand Interaction profile's grip pose is the palm, and the panel follows it.
            var left = _driver.AddHand(right: false);
            yield return _driver.AimAt(left, rig.Head.position + new Vector3(-0.15f, -0.45f, 0.6f));
            var right = _driver.AddHand(right: true);
            yield return Press(right, "Settings");
            Assert.IsNotNull(ScanTestScene.FindButton("Back"), "Settings did not open: " + QuestInputDriver.Describe(rig, right));
            yield return Press(right, "Back");
            Assert.IsNotNull(ScanTestScene.FindButton("Start"));
        }
    }
}

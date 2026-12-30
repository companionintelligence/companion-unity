using System.Collections;
using Companion.Core.Devices;
using Companion.Core.Tests.PlayMode;
using Companion.Core.XR;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;

namespace Companion.Apps.Scan.Tests.PlayMode
{
    public class ScanWristRecallTests : InputTestFixture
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

        [TestCase(PanelHand.Left)]
        [TestCase(PanelHand.Right)]
        public void OnlyAFreshContinuousHoldThenReleaseMovesTheMenu(PanelHand hand)
        {
            var g = new ScanApp.WristRecall();
            for (int i = 0; i < 12; i++) Assert.IsFalse(g.Sample(hand, true, i / 10f));
            Assert.IsFalse(g.Sample(hand, false, 1.2f), "already pinching at first sight");
            Assert.IsFalse(g.Sample(hand, true, 1.3f));
            Assert.IsFalse(g.Sample(hand, false, 1.4f), "tap");
            Assert.IsFalse(g.Sample(hand, true, 1.5f));
            Assert.IsFalse(g.Sample(hand, false, 2.7f), "stalled tracking");
            for (int i = 28; i < 40; i++) Assert.IsFalse(g.Sample(hand, true, i / 10f));
            Assert.IsTrue(g.Sample(hand, false, 4f));
            Assert.IsFalse(g.Sample(hand, false, 4.1f), "single action");
            for (int i = 42; i < 54; i++) Assert.IsFalse(g.Sample(hand, true, i / 10f));
            var other = hand == PanelHand.Left ? PanelHand.Right : PanelHand.Left;
            Assert.IsFalse(g.Sample(other, false, 5.4f), "different wrist");
            for (int i = 55; i < 89; i++) Assert.IsFalse(g.Sample(other, true, i / 10f));
            Assert.IsFalse(g.Sample(other, false, 8.9f), "indefinite hold");
        }

        [UnityTest]
        public IEnumerator ParkedAuraMenu_RecallsToTheOnlyTrackedHandAfterRelease()
        {
            yield return ScanTestScene.Load(CompanionDevice.XrealAura);
            yield return ScanTestScene.WaitForButton("Settings");
            var app = ScanTestScene.App();
            var rig = CompanionRig.Instance;
            var left = _driver.AddHand(right: false);
            var right = _driver.AddHand(right: true);
            yield return _driver.HoldGripAt(left, rig.Head.position + new Vector3(-0.15f, -0.44f, 0.45f));
            yield return _driver.HoldGripAt(right, rig.Head.position + new Vector3(0.15f, -0.44f, 0.45f));
            app.Anchor.lostGrace = 0f;
            _driver.SetUntracked(left);
            for (int i = 0; i < 6; i++) yield return null;
            Assert.AreEqual(HandPanelAnchor.Placement.Parked, app.Anchor.State);
            yield return _driver.Click(right);
            Assert.AreEqual(PanelHand.Left, app.Anchor.Hand);
            Set(right.SelectValue, 1f);
            Press(right.Select);
            yield return new WaitForSecondsRealtime(1.3f);
            Assert.AreEqual(PanelHand.Left, app.Anchor.Hand);
            Set(right.SelectValue, 0f);
            Release(right.Select);
            for (int i = 0; i < 5; i++) yield return null;
            Assert.AreEqual(PanelHand.Right, app.Anchor.Hand);
            Assert.AreEqual(HandPanelAnchor.Placement.OnHand, app.Anchor.State);
            Assert.AreEqual("Main", app.Page);
        }
    }
}

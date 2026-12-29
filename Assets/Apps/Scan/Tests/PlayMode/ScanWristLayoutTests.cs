#if UNITY_EDITOR
using System;
using System.Collections;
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

namespace Companion.Apps.Scan.Tests.PlayMode
{
    // Measure the physical menu in its own millimetres. Screen bounds would change
    // with wrist rotation, and cannot tell us whether two fingertip targets touch.
    public class ScanWristLayoutTests : InputTestFixture
    {
        private QuestInputDriver _driver;
        private QuestInputDriver.Hand _right;
        private ScanApp _app;
        private int _reads;

        public override void Setup()
        {
            base.Setup();
            _driver = new QuestInputDriver(this);
            _driver.RegisterOpenXrLayouts();
            _reads = 0;
        }

        public override void TearDown()
        {
            ScanApp.PortalReaderForTests = null;
            ScanTestScene.Unload();
            base.TearDown();
        }

        private IEnumerator LoadWrist()
        {
            ScanApp.PortalReaderForTests = _ => _reads++;
            yield return ScanTestScene.Load(CompanionDevice.XrealAura, ScanTestScene.TestServer,
                settings => settings.SetString(ServiceEndpoints.PrefsKey(CompanionService.Portal), ScanApp.DefaultPortal),
                servers =>
                {
                    servers.Portal.VerificationUri = ScanApp.DefaultPortal + "/device";
                    servers.Portal.PickedMemory = PortalWithScanServers.Device;
                    servers.Apps.Add(PortalWithScanServers.App(PortalWithScanServers.Server));
                });
            yield return ScanTestScene.WaitForButton("PortalQr");
            _app = ScanTestScene.App();
            var left = _driver.AddHand(right: false);
            _right = _driver.AddHand(right: true);
            yield return _driver.HoldGripAt(left, CompanionRig.Instance.Head.position + new Vector3(-0.15f, -0.44f, 0.45f));
        }

        private static RectTransform ButtonRect(string name)
        {
            var button = ScanTestScene.FindButton(name);
            Assert.IsNotNull(button, "Missing wrist button " + name);
            return (RectTransform)button.transform;
        }

        private IEnumerator Pinch(string name)
        {
            var target = ButtonRect(name);
            Assert.IsTrue(target.GetComponent<Button>().IsInteractable(), name + " is disabled");
            yield return _driver.AimAt(_right, target.TransformPoint(target.rect.center));
            yield return _driver.Click(_right);
            yield return null;
        }

        private static IEnumerator Until(Func<bool> ready, string step)
        {
            float deadline = Time.realtimeSinceStartup + 7f;
            while (!ready() && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.IsTrue(ready(), "Timed out waiting for " + step);
            yield return null;
        }

        private Rect Box(RectTransform rect)
        {
            var corners = new Vector3[4];
            rect.GetWorldCorners(corners);
            var local = corners.Select(point => _app.Panel.Content.InverseTransformPoint(point)).ToArray();
            return Rect.MinMaxRect(local.Min(p => p.x), local.Min(p => p.y), local.Max(p => p.x), local.Max(p => p.y));
        }

        private void AssertMargins(Rect bounds, string name)
        {
            var content = _app.Panel.Content.rect;
            Assert.GreaterOrEqual(bounds.xMin, content.xMin - 0.5f, name + " in left margin");
            Assert.LessOrEqual(bounds.xMax, content.xMax + 0.5f, name + " in right margin");
            Assert.GreaterOrEqual(bounds.yMin, content.yMin - 0.5f, name + " in bottom margin");
            // Help, the status badge and the anchor sit in the title band above Content.
            Assert.LessOrEqual(bounds.yMax, content.yMax + _app.Panel.Style.TitleBand + 0.01f, name + " above frame");
        }

        private void AssertLayout()
        {
            Canvas.ForceUpdateCanvases();
            Assert.IsTrue(_app.Panel.ContentVisible);
            Assert.AreEqual(HandPanelAnchor.Placement.OnHand, _app.Anchor.State);
            var controls = _app.Panel.Content.GetComponentsInChildren<Button>().Where(b => b.isActiveAndEnabled).ToArray();
            Assert.IsTrue(controls.Any(b => b.name == "PanelAnchor"));
            Assert.GreaterOrEqual(controls.Length, 2, _app.Page);
            var boxes = controls.Select(b => Box((RectTransform)b.transform)).ToArray();
            for (int i = 0; i < controls.Length; ++i)
            {
                Rect a = boxes[i];
                AssertMargins(a, controls[i].name);
                for (int j = 0; j < i; ++j)
                {
                    Rect b = boxes[j];
                    float horizontal = Mathf.Max(a.xMin - b.xMax, b.xMin - a.xMax);
                    float vertical = Mathf.Max(a.yMin - b.yMax, b.yMin - a.yMax);
                    Assert.GreaterOrEqual(Mathf.Max(horizontal, vertical), 11.5f,
                        $"{_app.Page}: {controls[i].name} crowds {controls[j].name}");
                }
            }

            foreach (var text in _app.Panel.Content.GetComponentsInChildren<Text>())
            {
                if (!text.isActiveAndEnabled || string.IsNullOrWhiteSpace(text.text)) continue;
                if (text.GetComponentInParent<Button>() != null) continue;
                var bounds = Box(text.rectTransform);
                AssertMargins(bounds, text.name);
                ScanTestScene.AssertAllShown(text);
                for (int i = 0; i < controls.Length; ++i)
                {
                    Rect b = boxes[i];
                    bool overlaps = Mathf.Min(bounds.xMax, b.xMax) - Mathf.Max(bounds.xMin, b.xMin) > 0.5f &&
                                    Mathf.Min(bounds.yMax, b.yMax) - Mathf.Max(bounds.yMin, b.yMin) > 0.5f;
                    Assert.IsFalse(overlaps, $"{_app.Page}: {text.name} overlaps {controls[i].name}");
                }
            }
        }

        private IEnumerator Picture(string name)
        {
            const string folder = "SCAN_SCREENSHOT_DIR";
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(folder))) yield break;
            yield return new WaitForSecondsRealtime(0.3f);
            Canvas.ForceUpdateCanvases();
            PanelPictures.Keep(folder, "aura", name,
                PanelPictures.RenderPanel(_app.Panel.Canvas, CompanionRig.Instance.Head.position));
        }

        [UnityTest]
        public IEnumerator CameraHasTwoEqualActionsAndCancelReturnsToTheWrist()
        {
            yield return LoadWrist();
            AssertLayout();
            yield return Pinch("PortalQr");
            yield return Until(() => _reads == 1 && _app.Status.Badge.StartsWith("CAM "), "camera");
            AssertLayout();
            var cancel = Box(ButtonRect(AccountPage.CancelName));
            var manual = Box(ButtonRect("ReadPortalQr"));
            Assert.AreEqual(cancel.width, manual.width, 0.5f);
            Assert.AreEqual(12f, manual.xMin - cancel.xMax, 0.5f, "no empty middle slot");
            yield return Pinch(AccountPage.CancelName);
            yield return ScanTestScene.WaitForButton("PortalQr");
            Assert.AreEqual("Main", _app.Page);
            Assert.AreEqual(1, _reads);
            Assert.IsFalse(_app.Account.SignIn.HasToken);
            Assert.IsNull(_app.Capture.SessionId);
            AssertLayout();
        }

        [UnityTest]
        public IEnumerator ApprovalHelpAndRecordingKeepTheWristActionsSeparate()
        {
            yield return LoadWrist();
            yield return Pinch("PortalQr");
            yield return Until(() => _reads == 1, "camera");
            _app.LinkPortalForTests();
            yield return Until(() => ScanTestScene.FindButton("ReadPortalQr") == null, "approval");
            Assert.IsFalse(_app.Account.SignIn.HasToken);
            AssertLayout();
            ScanTestScene.Portal.Approve();
            yield return Until(() => _app.ScanServerFromAccountForTests && _app.Page == "Main" &&
                _app.Status.Badge == "READY", "approved Scan server");
            Assert.AreEqual("Accepted", _app.AccountServerCheckForTests);
            Assert.IsTrue(_app.Account.SignIn.HasToken);
            Assert.IsNull(_app.Capture.SessionId);
            Assert.IsNull(ScanTestScene.FindButton("PortalQr"));
            Assert.IsNull(ScanTestScene.FindButton("AddTag"));
            Assert.AreEqual("Ask", ButtonRect("AskQuick").GetComponent<IconButton>().Label.text);
            var askPosition = Box(ButtonRect("AskQuick"));
            Assert.IsNotNull(ScanTestScene.FindButton("QuickModel"));
            yield return Picture("wrist-ready");
            AssertLayout();

            yield return Pinch("Help");
            Assert.AreEqual("Help", _app.Page);
            yield return Picture("wrist-help");
            AssertLayout();
            yield return Pinch("Back");

            // Exercise the recording layout only. Do not start a camera session or upload any frames.
            _app.SetPhaseForTests("Recording");
            yield return ScanTestScene.WaitForButton("Stop");
            Assert.AreEqual(askPosition, Box(ButtonRect("AskQuick")), "Ask stays put across the transition");
            Assert.IsNull(ScanTestScene.FindButton("QuickModel"));
            Assert.IsNotNull(ScanTestScene.FindButton("AddTag"));
            Assert.IsNotNull(GameObject.Find("Walk path"), "leaving Ready restores the live map");
            Assert.Greater(ButtonRect("Stop").GetComponent<IconButton>().Icon.rectTransform.rect.width, 25f);
            yield return Picture("wrist-walk");
            AssertLayout();
            Assert.IsNull(_app.Capture.SessionId);
        }
    }
}
#endif

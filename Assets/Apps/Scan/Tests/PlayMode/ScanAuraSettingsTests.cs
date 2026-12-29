#if UNITY_EDITOR
using System.Collections;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Companion.Core.Auth;
using Companion.Core.Devices;
using Companion.Core.Net;
using Companion.Core.Tests.PlayMode;
using Companion.Core.XR;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace Companion.Apps.Scan.Tests.PlayMode
{
    public class ScanAuraSettingsTests : InputTestFixture
    {
        private sealed class Models : IHttpTransport
        {
            public Task<HttpReply> SendAsync(HttpCall call, CancellationToken cancellationToken = default)
            {
                if (call.Method == "GET" && call.Url == PortalWithScanServers.Server + "/capture/ask/models")
                    return Task.FromResult(FakePortal.Json(200, "{\"models\":[\"qwen3.5:4b\",\"qwen3.5:9b\",\"qwen4:35b-a3b\"],\"defaultModel\":\"qwen3.5:4b\"}"));
                return ScanTestScene.ScanServers.SendAsync(call, cancellationToken);
            }
        }

        private QuestInputDriver _driver;
        private QuestInputDriver.Hand _left, _right;
        private ScanApp _app;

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

        private IEnumerator Open(bool signedIn)
        {
            yield return ScanTestScene.Load(CompanionDevice.XrealAura, ScanTestScene.TestServer,
                portal: p => p.Apps.Add(PortalWithScanServers.App(PortalWithScanServers.Server)));
            yield return ScanTestScene.WaitForButton("Settings");
            _app = ScanTestScene.App();
            if (signedIn)
            {
                ScanTestScene.Portal.PickedMemory = PortalWithScanServers.Device;
                _app.Account.SignIn.Begin();
                float end = Time.realtimeSinceStartup + 7f;
                while (_app.Account.SignIn.State != DeviceSignInState.ShowingCode && Time.realtimeSinceStartup < end) yield return null;
                Assert.AreEqual(DeviceSignInState.ShowingCode, _app.Account.SignIn.State);
                ScanTestScene.Portal.Approve();
                while (!_app.ScanServerFromAccountForTests && Time.realtimeSinceStartup < end) yield return null;
                Assert.AreEqual("Accepted", _app.AccountServerCheckForTests);
                ScanApp.PortalTransportForTests = new Models();
            }
            _left = _driver.AddHand(right: false);
            _right = _driver.AddHand(right: true);
            yield return Hold(false);
            yield return Press("Settings");
        }

        private IEnumerator Hold(bool right) => _driver.HoldGripAt(right ? _right : _left,
            CompanionRig.Instance.Head.position + new Vector3(right ? .15f : -.15f, -.44f, .45f));

        private IEnumerator Press(string name)
        {
            var hand = _app.Anchor.Hand == PanelHand.Left ? _right : _left;
            var button = ScanTestScene.FindButton(name);
            Assert.IsNotNull(button, name);
            Assert.IsTrue(button.IsInteractable(), name);
            var rect = (RectTransform)button.transform;
            yield return _driver.AimAt(hand, rect.TransformPoint(rect.rect.center));
            yield return _driver.Click(hand);
            yield return null;
        }

        private IEnumerator Check(string name, string page = "Settings")
        {
            Assert.AreEqual(page, _app.Page);
            yield return ScanAskAccountTests.Picture(_app, "settings-" + name);
            Canvas.ForceUpdateCanvases();
            Assert.IsTrue(_app.Panel.ContentVisible);
            var content = _app.Panel.Content;
            // Compare in panel millimetres even when the wrist is rotated in world space.
            Rect Box(RectTransform t)
            {
                Vector2 a = content.InverseTransformPoint(t.TransformPoint(t.rect.min));
                Vector2 b = content.InverseTransformPoint(t.TransformPoint(t.rect.max));
                return Rect.MinMaxRect(a.x, a.y, b.x, b.y);
            }
            var buttons = content.GetComponentsInChildren<Button>().Where(b => b.isActiveAndEnabled).ToArray();
            Assert.IsTrue(buttons.Any(b => b.name == "Back"));
            for (int i = 0; i < buttons.Length; ++i)
            {
                Rect a = Box((RectTransform)buttons[i].transform);
                Assert.GreaterOrEqual(a.xMin, content.rect.xMin - .5f, buttons[i].name);
                Assert.LessOrEqual(a.xMax, content.rect.xMax + .5f, buttons[i].name);
                Assert.GreaterOrEqual(a.yMin, content.rect.yMin - .5f, buttons[i].name);
                Assert.LessOrEqual(a.yMax, content.rect.yMax + _app.Panel.Style.TitleBand + .5f, buttons[i].name);
                for (int j = 0; j < i; ++j)
                    Assert.IsFalse(a.Overlaps(Box((RectTransform)buttons[j].transform)),
                        $"{name}: {buttons[i].name} overlaps {buttons[j].name}");
            }
            foreach (var text in content.GetComponentsInChildren<Text>())
                if (text.isActiveAndEnabled && !string.IsNullOrWhiteSpace(text.text)) ScanTestScene.AssertAllShown(text);
        }

        [UnityTest]
        public IEnumerator Guest_SwitchesBothWristsWithoutLeavingSettings()
        {
            yield return Open(false);
            Assert.IsFalse(_app.Account.SignIn.HasToken);
            yield return Check("left");
            Assert.IsFalse(ScanTestScene.FindButton("SettingsModel").IsInteractable());
            yield return Press("SettingsInfo");
            yield return Check("info", "Connection");
            StringAssert.Contains(ScanTestScene.TestServer, _app.Panel.Body.text);
            yield return Press("Back");
            Assert.AreEqual("Settings", _app.Page);
            yield return Press("Backend");
            yield return Check("external");
            Assert.IsNotNull(ScanTestScene.FindButton("EditDetection"));
            yield return Press("Backend");
            Assert.IsNull(ScanTestScene.FindButton("ClearDetection"));
            yield return Press("SwitchHand");
            yield return Hold(true);
            Assert.AreEqual(PanelHand.Right, _app.Anchor.Hand);
            yield return Check("right");
            yield return Press("SwitchHand");
            yield return Hold(false);
            Assert.AreEqual(PanelHand.Left, _app.Anchor.Hand);
            Assert.AreEqual("left", ScanTestScene.Settings.GetString(ScanApp.MenuHandKey));
            Assert.AreEqual("Settings", _app.Page);
            yield return Press("Back");
            Assert.AreEqual("Main", _app.Page);
        }

        [UnityTest]
        public IEnumerator Account_ModelPreviewReturnsToSettingsAndLeavesTheWalkAlone()
        {
            yield return Open(true);
            yield return Check("account");
            foreach (string key in new[] { "EditServer", "ResetServer" })
                StringAssert.Contains("fallback", ScanTestScene.FindButton(key).GetComponentInChildren<Text>().text);
            yield return Press("SettingsModel");
            yield return ScanTestScene.WaitForButton("ModelOption1");
            yield return Press("ModelOption1");
            yield return Check("models", "Models");
            yield return Press("Back");
            Assert.AreEqual("Settings", _app.Page);
            Assert.IsNull(_app.AskSelectedModel, "Back must not apply a preview");
            yield return Press("SettingsModel");
            yield return ScanTestScene.WaitForButton("ModelOption1");
            yield return Press("ModelOption1");
            yield return Press("SelectModel");
            Assert.AreEqual("Settings", _app.Page);
            Assert.AreEqual("qwen3.5:9b", _app.AskSelectedModel);
            yield return Check("selected");
            Assert.IsTrue(_app.Panel.Content.GetComponentsInChildren<Text>().Any(t => t.text == _app.AskSelectedModel));
            yield return Press("Back");
            Assert.AreEqual("Main", _app.Page);
            _app.SetPhaseForTests("Recording");
            yield return ScanTestScene.WaitForButton("Stop");
            yield return Press("Settings");
            yield return Check("recording");
            foreach (string key in new[] { "EditServer", "ResetServer", "Backend" })
                Assert.IsFalse(ScanTestScene.FindButton(key).IsInteractable(), key);
            yield return Press("Back");
            Assert.IsNotNull(ScanTestScene.FindButton("Stop"));
            Assert.IsNull(_app.Capture.SessionId, "Only the recording layout was simulated");
        }
    }
}
#endif

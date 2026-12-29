using System;
using System.Collections;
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

namespace Companion.Apps.Scan.Tests.PlayMode
{
    public class ScanAskAccountTests : InputTestFixture
    {
        private sealed class Catalog : IHttpTransport
        {
            internal int Calls;
            internal HttpCall Request;
            internal CancellationToken Cancellation;
            internal TaskCompletionSource<HttpReply> Held;
            internal HttpReply Reply => FakePortal.Json(200, "{\"models\":[\"qwen3.5:4b\",\"qwen3.5:9b\",\"qwen4:35b-a3b\"],\"defaultModel\":\"qwen3.5:4b\"}");

            public Task<HttpReply> SendAsync(HttpCall call, CancellationToken cancellationToken = default)
            {
                Calls++;
                Request = call;
                Cancellation = cancellationToken;
                return Held?.Task ?? Task.FromResult(Reply);
            }
        }

        private QuestInputDriver _driver;

        public override void Setup()
        {
            base.Setup();
            _driver = new QuestInputDriver(this);
            _driver.RegisterOpenXrLayouts();
        }

        private static IEnumerator SignIn(ScanApp app)
        {
            ScanTestScene.Portal.PickedMemory = PortalWithScanServers.Device;
            app.Account.SignIn.Begin();
            float end = Time.realtimeSinceStartup + 7f;
            while (app.Account.SignIn.State != DeviceSignInState.ShowingCode && Time.realtimeSinceStartup < end) yield return null;
            Assert.AreEqual(DeviceSignInState.ShowingCode, app.Account.SignIn.State);
            ScanTestScene.Portal.Approve();
            while (!app.ScanServerFromAccountForTests && Time.realtimeSinceStartup < end) yield return null;
            Assert.AreEqual("Accepted", app.AccountServerCheckForTests);
            yield return null;
        }

        private IEnumerator Press(QuestInputDriver.Hand hand, string name)
        {
            var button = ScanTestScene.FindButton(name);
            Assert.IsNotNull(button, name + " is hidden");
            Assert.IsTrue(button.IsInteractable(), name + " is disabled");
            yield return _driver.AimAt(hand, button.transform.position);
            yield return _driver.Click(hand);
            yield return null;
        }

        private static IEnumerator Picture(ScanApp app, string name)
        {
            const string folder = "SCAN_SCREENSHOT_DIR";
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(folder))) yield break;
            yield return new WaitForSecondsRealtime(0.3f);
            Canvas.ForceUpdateCanvases();
            PanelPictures.Keep(folder, "aura", name,
                PanelPictures.RenderPanel(app.Panel.Canvas, CompanionRig.Instance.Head.position));
        }

        [UnityTest]
        public IEnumerator Aura_ChooseAModelFromSettings_RequiresUseModelAndKeepsChoiceForThisAccount()
        {
            yield return ScanTestScene.Load(CompanionDevice.XrealAura, ScanTestScene.TestServer,
                portal: p => p.Apps.Add(PortalWithScanServers.App(PortalWithScanServers.Server)));
            yield return ScanTestScene.WaitForButton("Settings");
            var app = ScanTestScene.App();
            yield return SignIn(app);
            var catalog = new Catalog();
            ScanApp.PortalTransportForTests = catalog;

            var hand = _driver.AddHand(right: true);
            yield return Press(hand, "Settings");
            yield return Picture(app, "account-settings");
            yield return Press(hand, "AskCompanion");
            Assert.AreEqual("Ask", app.Page);
            Assert.IsFalse(ScanTestScene.FindButton("Ask").interactable, "No room to ask about yet");
            yield return Press(hand, "Models");
            Assert.AreEqual("Models", app.Page);
            Assert.AreEqual(1, catalog.Calls);
            yield return Press(hand, "NextModel");
            Assert.IsNull(app.AskSelectedModel, "Next previews the model");
            yield return Picture(app, "models");
            yield return Press(hand, "SelectModel");
            Assert.AreEqual("Ask", app.Page);
            Assert.AreEqual("qwen3.5:9b", app.AskSelectedModel);
            yield return Picture(app, "ask-ready");
            yield return Press(hand, "Back");
            Assert.AreEqual("Settings", app.Page);
            Assert.AreEqual("qwen3.5:9b", app.AskSelectedModel);
            Assert.AreEqual(1, catalog.Calls, "Selecting a model alone never sends scan facts");
        }

        public override void TearDown()
        {
            ScanTestScene.Unload();
            base.TearDown();
        }

        [UnityTest]
        public IEnumerator OneSignedInServerOnlyAndSignOutCancelsPendingModelLoad()
        {
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer,
                portal: p => p.Apps.Add(PortalWithScanServers.App(PortalWithScanServers.Server)));
            yield return ScanTestScene.WaitForButton("Settings");
            var app = ScanTestScene.App();
            var catalog = new Catalog();
            ScanApp.PortalTransportForTests = catalog;
            string failure = null;
            yield return app.LoadAskModels(error => failure = error);
            Assert.IsNotEmpty(failure);
            Assert.AreEqual(0, catalog.Calls, "No requests to the typed fallback");
            ScanApp.PortalTransportForTests = ScanTestScene.ScanServers;
            yield return SignIn(app);

            ScanApp.PortalTransportForTests = catalog;
            yield return app.LoadAskModels(error => failure = error);
            Assert.IsNull(failure);
            Assert.AreEqual(PortalWithScanServers.Server + "/capture/ask/models", catalog.Request.Url);
            Assert.AreEqual("Bearer " + ScanTestScene.Portal.LastAccessToken, catalog.Request.Headers["Authorization"]);
            Assert.IsTrue(app.SelectAskModel("qwen3.5:9b"));
            Assert.AreEqual("qwen3.5:9b", app.AskSelectedModel);
            yield return app.AskCurrentScan("What next?", result => failure = result);
            Assert.IsNotEmpty(failure);
            Assert.AreEqual(1, catalog.Calls, "No Ask from an idle scan");

            catalog.Held = new TaskCompletionSource<HttpReply>();
            bool applied = false;
            IEnumerator pending = app.LoadAskModels(error => applied = true);
            Assert.IsTrue(pending.MoveNext());
            Assert.AreEqual(2, catalog.Calls);
            app.Account.SignIn.SignOut();
            Assert.IsTrue(catalog.Cancellation.IsCancellationRequested);
            catalog.Held.SetResult(catalog.Reply);
            Assert.IsFalse(pending.MoveNext());
            Assert.IsFalse(applied);
            Assert.IsEmpty(app.AskModels);
            Assert.IsNull(app.AskSelectedModel);
        }
    }
}

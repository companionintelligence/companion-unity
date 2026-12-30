using System;
using System.Collections;
using System.IO;
using System.Text;
using Companion.Capture;
using Companion.Capture.Tests.PlayMode;
using Companion.Core.Settings;
using Companion.Perception;
using UnityEngine.SceneManagement;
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
            internal string FirstPostAuthorization;
            internal const string Answer = "Use the tagged chair as a reading spot.";
            internal CancellationToken Cancellation;
            internal TaskCompletionSource<HttpReply> Held;
            internal HttpReply Reply => FakePortal.Json(200, "{\"models\":[\"qwen3.5:4b\",\"qwen3.5:9b\",\"qwen4:35b-a3b\"],\"defaultModel\":\"qwen3.5:4b\"}");

            public Task<HttpReply> SendAsync(HttpCall call, CancellationToken cancellationToken = default)
            {
                // Owner changes re-run Portal discovery and whoami. Keep those on the simulated Portal.
                string path = FakeSignInServer.PathOf(call.Url);
                if (call.Method == "GET" && (path == ScanServerFinder.AppsPath || path == ScanServer.WhoAmIPath))
                    return ScanTestScene.ScanServers.SendAsync(call, cancellationToken);
                Calls++;
                Request = call;
                Cancellation = cancellationToken;
                if (call.Method == "POST")
                {
                    if (FirstPostAuthorization == null)
                    {
                        FirstPostAuthorization = call.Headers["Authorization"];
                        return Task.FromResult(FakePortal.Json(401, "{}"));
                    }
                    return Task.FromResult(FakePortal.Json(200,
                        "{\"answer\":" + FakePortal.Quote(Answer) + ",\"mode\":\"context\"}"));
                }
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

        internal static IEnumerator Picture(ScanApp app, string name)
        {
            const string folder = "SCAN_SCREENSHOT_DIR";
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(folder))) yield break;
            yield return new WaitForSecondsRealtime(0.3f);
            Canvas.ForceUpdateCanvases();
            var device = CompanionRig.Instance.Traits.Device;
            string profile = device == CompanionDevice.Quest3 ? "quest" : device == CompanionDevice.Pico4Pro ? "pico" :
                device == CompanionDevice.SteamFrame ? "steamframe" : "aura";
            PanelPictures.Keep(folder, profile, name,
                PanelPictures.RenderPanel(app.Panel.Canvas, CompanionRig.Instance.Head.position));
        }

        [UnityTest]
        public IEnumerator ChooseAModelFromSettings_RequiresUseModelAndKeepsChoiceForThisAccount(
            [Values(CompanionDevice.XrealAura, CompanionDevice.Quest3)] CompanionDevice device)
        {
            yield return ScanTestScene.Load(device, ScanTestScene.TestServer,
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
            Assert.IsNull(ScanTestScene.FindButton("Ask"), "No room to ask about yet");
            yield return Press(hand, "Models");
            Assert.AreEqual("Models", app.Page);
            Assert.AreEqual(1, catalog.Calls);
            for (int option = 0; option < 3; option++)
                Assert.IsNotNull(ScanTestScene.FindButton("ModelOption" + option));
            Assert.IsNull(ScanTestScene.FindButton("NextModel"));
            yield return Press(hand, "ModelOption1");
            Assert.IsNull(app.AskSelectedModel, "A named row previews the model");
            yield return Picture(app, "models");
            yield return Press(hand, "SelectModel");
            Assert.AreEqual("Ask", app.Page);
            Assert.AreEqual("qwen3.5:9b", app.AskSelectedModel);
            yield return Picture(app, "ask-ready");
            yield return Press(hand, "Back");
            Assert.AreEqual("Settings", app.Page);
            Assert.AreEqual("qwen3.5:9b", app.AskSelectedModel);
            Assert.AreEqual(1, catalog.Calls, "Selecting a model alone never sends scan facts");
            yield return Press(hand, "Back");
            yield return Picture(app, "quick-actions");
            yield return Press(hand, "QuickModel");
            yield return Press(hand, "ModelOption2");
            yield return Press(hand, "Back");
            Assert.AreEqual("qwen3.5:9b", app.AskSelectedModel, "Back discards the preview");
            yield return Press(hand, "Back");
            yield return Press(hand, "AskQuick");
            Assert.AreEqual("Ask", app.Page);
        }

        private MockScanServer _server;
        private string _root, _queueBefore;

        private static void AllowLoopback(Scene _, LoadSceneMode mode)
        {
            var app = UnityEngine.Object.FindAnyObjectByType<ScanApp>();
            if (app == null) return;
            app.endpoints = UnityEngine.Object.Instantiate(app.endpoints);
            app.endpoints.devCleartextHosts.Add("127.0.0.1");
        }

        [UnityTest]
        public IEnumerator Aura_AskPostsSelectedModelAndLiveCounts_RenewsOnceAndShowsTheAnswer()
        {
            // The scan records against a temporary loopback server, with the Editor's
            // placeholder camera. Only the Portal and scene agent are in memory.
            _server = new MockScanServer();
            _root = Path.Combine(Path.GetTempPath(), "companion-scan-ask-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            _queueBefore = ScanCapture.QueueFolderForTests;
            ScanCapture.QueueFolderForTests = Path.Combine(_root, KeyframeQueue.FolderName);
            DetectionPinner.SessionsRootForTests = _root;
            ScanCapture.SleepTimeoutForTests = _ => { };
            SceneManager.sceneLoaded += AllowLoopback;
            try
            {
                yield return ScanTestScene.Load(CompanionDevice.XrealAura,
                    portal: p => p.Apps.Add(PortalWithScanServers.App(_server.BaseUrl)));
            }
            finally { SceneManager.sceneLoaded -= AllowLoopback; }
            yield return ScanTestScene.WaitForButton("Settings");
            var app = ScanTestScene.App();
            yield return SignIn(app);
            Assert.AreEqual(_server.BaseUrl, app.ScanServerForTests);
            var catalog = new Catalog();
            ScanApp.PortalTransportForTests = catalog;
            app.Pinner.detect = false;
            app.Capture.placeholderFrames = true;
            ScanConsent.Grant(app.Capture.ServerAddress);
            app.Capture.StartScan();
            float end = Time.realtimeSinceStartup + 10f;
            while (app.Capture.CurrentPhase != ScanCapture.Phase.Recording && Time.realtimeSinceStartup < end) yield return null;
            Assert.AreEqual(ScanCapture.Phase.Recording, app.Capture.CurrentPhase, app.Capture.Status);
            Assert.IsNotNull(app.Pinner.Book.AddUser("private-id", "chair", default, null, 0, ""));
            yield return ScanTestScene.WaitForButton("Stop");
            yield return ScanTestScene.WaitForButton("AskQuick");
            Assert.IsNotNull(ScanTestScene.FindButton("AddTag"));
            yield return Picture(app, "wrist-active");
            foreach (string key in new[] { "Settings", "Details", "AskQuick", "AddTag", "Detect", "Stop" })
            {
                var label = ScanTestScene.FindButton(key).GetComponent<Companion.Core.UI.IconButton>().Label;
                Assert.AreEqual(1, label.cachedTextGenerator.lineCount, key + " must fit on one line while scanning");
            }

            var hand = _driver.AddHand(right: true);
            yield return Press(hand, "AskQuick");
            yield return Picture(app, "ask-walk");
            yield return Press(hand, "NextPrompt");
            yield return Press(hand, "NextPrompt");
            app.KeyboardStandInForTests = true;
            yield return Press(hand, "TypeQuestion");
            Assert.IsFalse(ScanTestScene.FindButton("Ask").IsInteractable());
            app.TypeForTests(new string('x', 86));
            Assert.IsFalse(ScanTestScene.FindButton("Ask").IsInteractable());
            yield return Press(hand, "TypeQuestion");
            app.TypeForTests("What can I use the chair for?");
            Assert.AreEqual(0, catalog.Calls, "Typing alone must not send");
            yield return Press(hand, "Models");
            yield return Press(hand, "ModelOption1");
            yield return Press(hand, "SelectModel");
            yield return Picture(app, "ask-typed");
            yield return Press(hand, "Ask");
            end = Time.realtimeSinceStartup + 5f;
            while (app.Panel.Body.text != Catalog.Answer && Time.realtimeSinceStartup < end) yield return null;
            Assert.AreEqual(3, catalog.Calls, "One catalog, one refused POST, one renewed attempt");
            Assert.AreEqual(_server.BaseUrl + "/capture/ask", catalog.Request.Url);
            Assert.AreEqual("Bearer " + ScanTestScene.Portal.LastAccessToken, catalog.Request.Headers["Authorization"]);
            Assert.AreNotEqual(catalog.FirstPostAuthorization, catalog.Request.Headers["Authorization"]);
            string body = Encoding.UTF8.GetString(catalog.Request.Body);
            StringAssert.Contains("What can I use the chair for?", body);
            StringAssert.Contains("\"modelId\":\"qwen3.5:9b\"", body);
            StringAssert.Contains("\"kind\":\"chair\",\"count\":1", body);
            StringAssert.DoesNotContain("private-id", body);
            Assert.AreEqual("qwen3.5:9b", app.AskSelectedModel);
            Assert.AreEqual("Companion Hub", app.Panel.Title.text);
            Assert.AreEqual(Catalog.Answer, app.Panel.Body.text);
            yield return Picture(app, "ask-answer");
            // A renewal for another subject cannot take this walk, even if the
            // endpoint, server audience and display email are all unchanged.
            int previousLookups = ScanTestScene.ScanServers.Lookups.Count;
            ScanTestScene.Portal.Subject = "different-person";
            var renewal = app.Account.Portal.RenewAfterUnauthorizedAsync();
            end = Time.realtimeSinceStartup + 5f;
            while (!renewal.IsCompleted && Time.realtimeSinceStartup < end) yield return null;
            Assert.IsTrue(renewal.IsCompleted && renewal.Result);
            Assert.IsNull(app.AskSelectedModel);
            string error = null;
            yield return app.AskCurrentScan("Same room?", response => error = response);
            Assert.IsNotEmpty(error);
            Assert.Greater(ScanTestScene.ScanServers.Lookups.Count, previousLookups, "Rediscover the new owner's Scan servers");
            Assert.AreEqual(3, catalog.Calls, "A second user cannot ask about the prior walk");
            app.Capture.StopScan();
            end = Time.realtimeSinceStartup + 20f;
            while (app.Capture.CurrentPhase != ScanCapture.Phase.Idle && Time.realtimeSinceStartup < end) yield return null;
            Assert.AreEqual(ScanCapture.Phase.Idle, app.Capture.CurrentPhase);
        }

        public override void TearDown()
        {
            ScanTestScene.Unload();
            if (_root != null)
            {
                ScanCapture.SleepTimeoutForTests = null;
                ScanCapture.QueueFolderForTests = _queueBefore;
                DetectionPinner.SessionsRootForTests = null;
                _server.Dispose();
                if (Directory.Exists(_root)) Directory.Delete(_root, true);
                _root = null;
            }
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

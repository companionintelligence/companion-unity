using System;
using System.Collections;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Companion.Capture;
using Companion.Capture.Tests.PlayMode;
using Companion.Core.Auth;
using Companion.Core.Devices;
using Companion.Core.Net;
using Companion.Core.Tests.PlayMode;
using Companion.Perception;
using Companion.Perception.Scene;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Companion.Apps.Scan.Tests.PlayMode
{
    public class ScanAskSavedRoomTests : InputTestFixture
    {
        private const string Choice = "fleet/gemma:4b@ctx-16k";
        private const string Models = "{\"models\":[\"" + Choice + "\",\"fast\"],\"defaultModel\":\"fast\"}";

        private sealed class Agent : IHttpTransport
        {
            internal int Posts;
            internal HttpCall LastPost;
            internal CancellationToken Cancellation;
            internal TaskCompletionSource<HttpReply> Hold;
            internal static HttpReply Answer => FakePortal.Json(200, "{\"answer\":\"A tagged chair.\",\"mode\":\"evidence\"}");

            public Task<HttpReply> SendAsync(HttpCall call, CancellationToken cancel = default)
            {
                // Owner changes re-run Portal discovery and whoami. Keep those on the simulated Portal.
                string path = FakeSignInServer.PathOf(call.Url);
                if (call.Method == "GET" && (path == ScanServerFinder.AppsPath || path == ScanServer.WhoAmIPath))
                    return ScanTestScene.ScanServers.SendAsync(call, cancel);
                if (call.Method == "GET") return Task.FromResult(FakePortal.Json(200, Models));
                Posts++;
                LastPost = call;
                Cancellation = cancel;
                return Hold?.Task ?? Task.FromResult(Answer);
            }
        }

        private MockScanServer _server;
        private ScanApp _app;
        private Agent _agent;
        private string _root, _queueBefore;

        private static void AllowLoopback(Scene _, LoadSceneMode mode)
        {
            var app = UnityEngine.Object.FindAnyObjectByType<ScanApp>();
            if (app == null) return;
            app.endpoints = UnityEngine.Object.Instantiate(app.endpoints);
            app.endpoints.devCleartextHosts.Add("127.0.0.1");
        }

        private static IEnumerator Until(Func<bool> ready, string what)
        {
            float deadline = Time.realtimeSinceStartup + 20f;
            while (!ready() && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.IsTrue(ready(), what);
        }

        private IEnumerator Open()
        {
            _server = new MockScanServer();
            _root = Path.Combine(Path.GetTempPath(), "scan-saved-ask-" + Guid.NewGuid().ToString("N"));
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
            _app = ScanTestScene.App();
            ScanTestScene.Portal.PickedMemory = PortalWithScanServers.Device;
            _app.Account.SignIn.Begin();
            yield return Until(() => _app.Account.SignIn.State == DeviceSignInState.ShowingCode, "device code");
            ScanTestScene.Portal.Approve();
            yield return Until(() => _app.ScanServerFromAccountForTests, "account server");
            Assert.AreEqual(_server.BaseUrl, _app.ScanServerForTests);
            _agent = new Agent();
            ScanApp.PortalTransportForTests = _agent;
            _app.Pinner.detect = false;
            _app.Capture.placeholderFrames = true;
            ScanConsent.Grant(_app.Capture.ServerAddress);
            yield return StartWalk("chair");
        }

        private IEnumerator StartWalk(string label)
        {
            _app.Capture.StartScan();
            yield return Until(() => _app.Capture.CurrentPhase == ScanCapture.Phase.Recording, "recording");
            Assert.IsNotNull(_app.Pinner.Book.AddUser("private-tag", label, default, null, 0, ""));
        }

        private IEnumerator Save()
        {
            _app.Capture.StopScan();
            yield return Until(() => _app.Capture.CurrentPhase == ScanCapture.Phase.Idle, "Stop");
            Assert.IsFalse(_app.Capture.LastFinalizeFailed);
            Assert.IsNotEmpty(_app.Capture.LastGlbFilename);
        }

        private IEnumerator NoPost()
        {
            int before = _agent.Posts;
            string error = null;
            yield return _app.AskCurrentScan("Any tags?", text => error = text);
            Assert.IsNotEmpty(error);
            Assert.AreEqual(before, _agent.Posts);
        }

        private IEnumerator Renew()
        {
            var renewal = _app.Account.Portal.RenewAfterUnauthorizedAsync();
            yield return Until(() => renewal.IsCompleted, "renewal");
            Assert.IsTrue(renewal.Result);
        }

        [UnityTest]
        public IEnumerator Wrist_StopPickModelAndAsk_AfterSaving()
        {
            var driver = new QuestInputDriver(this);
            driver.RegisterOpenXrLayouts();
            yield return Open();
            var hand = driver.AddHand(right: true);
            IEnumerator Tap(string key)
            {
                yield return ScanTestScene.WaitForButton(key);
                var button = ScanTestScene.FindButton(key);
                Assert.IsTrue(button.IsInteractable(), key);
                yield return driver.AimAt(hand, button.transform.position);
                yield return driver.Click(hand);
                yield return null;
            }
            yield return Tap("Stop");
            yield return Until(() => _app.Capture.CurrentPhase == ScanCapture.Phase.Idle, "saved");
            Assert.IsFalse(_app.Capture.LastFinalizeFailed);
            yield return ScanAskAccountTests.Picture(_app, "wrist-saved");
            yield return Tap("QuickModel");
            yield return Tap("ModelOption1");
            yield return Tap("SelectModel");
            Assert.AreEqual(Choice, _app.AskSelectedModel);
            Assert.AreEqual("LAST SAVED SCAN", _app.Panel.Content.Find("Scan guidance/Step").GetComponent<UnityEngine.UI.Text>().text);
            yield return ScanAskAccountTests.Picture(_app, "ask-saved");
            Assert.Zero(_agent.Posts);
            _app.KeyboardStandInForTests = true;
            yield return Tap("TypeQuestion");
            _app.TypeForTests("How can I arrange the chairs?");
            _agent.Hold = new TaskCompletionSource<HttpReply>();
            yield return Tap("Ask");
            Assert.AreEqual(1, _agent.Posts);
            var sent = _agent.LastPost.Body;
            StringAssert.StartsWith("ASKING HUB", _app.Panel.Content.Find("Scan guidance/Step").GetComponent<UnityEngine.UI.Text>().text);
            yield return ScanAskAccountTests.Picture(_app, "ask-waiting");
            yield return Tap("Ask"); // Cancel
            Assert.IsTrue(_agent.Cancellation.IsCancellationRequested);
            _agent.Hold.SetResult(Agent.Answer);
            yield return null;
            Assert.AreNotEqual("A tagged chair.", _app.Panel.Body.text);
            _agent.Hold = new TaskCompletionSource<HttpReply>();
            _agent.Hold.SetResult(FakePortal.Json(504, "{}"));
            yield return Tap("Ask");
            Assert.AreEqual(2, _agent.Posts);
            CollectionAssert.AreEqual(sent, _agent.LastPost.Body);
            Assert.AreEqual("Retry", ScanTestScene.FindButton("Ask").GetComponent<Companion.Core.UI.IconButton>().Label.text);
            yield return ScanAskAccountTests.Picture(_app, "ask-retry");
            _agent.Hold = null;
            yield return Tap("Ask");
            yield return Until(() => _app.Panel.Body.text == "A tagged chair.", "answer");
            Assert.AreEqual(3, _agent.Posts);
            CollectionAssert.AreEqual(sent, _agent.LastPost.Body);
            string body = Encoding.UTF8.GetString(_agent.LastPost.Body);
            StringAssert.Contains(Choice, body);
            StringAssert.Contains("chair", body);
            StringAssert.DoesNotContain("private-tag", body);
            yield return Tap("Back");
            Assert.AreEqual("Main", _app.Page);
        }

        [UnityTest]
        public IEnumerator StopThenChooseModel_RenewAndAsk_UsesOnlyThatRoom()
        {
            yield return Open();
            _server.HoldFinalizeReplies = true;
            _app.Capture.StopScan();
            yield return Until(() => _server.HeldFinalizeReplies > 0, "waiting for finalize");
            yield return NoPost();
            _server.HoldFinalizeReplies = false;
            yield return Until(() => _app.Capture.CurrentPhase == ScanCapture.Phase.Idle, "saved");

            // First visit to Ask is after Stop. A change to the runtime's room
            // while idle cannot become an observation in this saved walk.
            var box = new OrientedBox(new Vec3(0, 0.4, 1), Quat.Identity, new Vec3(1, 0.8, 0.6));
            _app.Pinner.Book.SetVolume("private-volume", "table", "TABLE", box, 0);
            yield return _app.LoadAskModels(error => Assert.IsNull(error));
            CollectionAssert.AreEqual(new[] { "fast", Choice }, _app.AskModels);
            Assert.IsTrue(_app.SelectAskModel(Choice));
            yield return Renew();
            yield return _app.LoadAskModels(error => Assert.IsNull(error));
            Assert.AreEqual(Choice, _app.AskSelectedModel);
            Assert.AreEqual(0, _agent.Posts);
            string answer = null;
            yield return _app.AskCurrentScan("Any tags?", text => answer = text);
            Assert.AreEqual("A tagged chair.", answer);
            Assert.AreEqual(_server.BaseUrl + "/capture/ask", _agent.LastPost.Url);
            Assert.AreEqual("Bearer " + ScanTestScene.Portal.LastAccessToken, _agent.LastPost.Headers["Authorization"]);
            string body = Encoding.UTF8.GetString(_agent.LastPost.Body);
            StringAssert.Contains("\"modelId\":\"" + Choice + "\"", body);
            StringAssert.Contains("\"kind\":\"chair\",\"count\":1", body);
            StringAssert.DoesNotContain("table", body);
            StringAssert.DoesNotContain("private", body);
            StringAssert.DoesNotContain(_app.Capture.SessionId, body);

            yield return StartWalk("lamp");
            yield return Save();
            yield return _app.AskCurrentScan("New walk?", text => answer = text);
            Assert.AreEqual(2, _agent.Posts);
            Assert.AreEqual(Choice, _app.AskSelectedModel);
            body = Encoding.UTF8.GetString(_agent.LastPost.Body);
            StringAssert.Contains("\"lamp\"", body);
            StringAssert.DoesNotContain("chair", body);

            // Even going back to the original client cannot resurrect this visit.
            var original = _app.Capture.Client;
            using (var other = new MockScanServer())
            {
                var address = CleartextPolicy.Evaluate(other.BaseUrl, true, new[] { "127.0.0.1" }, "test");
                Assert.IsTrue(_app.Capture.SetClient(new ScanServerClient(address, "")));
                yield return NoPost();
                Assert.IsTrue(_app.Capture.SetClient(original));
            }
            Assert.IsEmpty(_app.AskModels);
            yield return NoPost();
        }

        [UnityTest]
        public IEnumerator DifferentOwnerCancelsSavedAnswer_AndRestoringTheSubjectDoesNotRestoreTheRoom()
        {
            yield return Open();
            yield return Save();
            yield return _app.LoadAskModels(error => Assert.IsNull(error));
            Assert.IsTrue(_app.SelectAskModel(Choice));
            _agent.Hold = new TaskCompletionSource<HttpReply>();
            bool applied = false;
            var request = _app.AskCurrentScan("Any tags?", _ => applied = true);
            Assert.IsTrue(request.MoveNext());
            Assert.AreEqual(1, _agent.Posts);
            string previous = ScanTestScene.Portal.Subject;
            ScanTestScene.Portal.Subject = "another-person";
            yield return Renew();
            Assert.IsTrue(_agent.Cancellation.IsCancellationRequested);
            _agent.Hold.SetResult(Agent.Answer);
            Assert.IsFalse(request.MoveNext());
            Assert.IsFalse(applied);
            Assert.IsEmpty(_app.AskModels);
            Assert.IsNull(_app.AskSelectedModel);
            yield return _app.LoadAskModels(error => Assert.IsNull(error));
            yield return NoPost();
            ScanTestScene.Portal.Subject = previous;
            yield return Renew();
            yield return NoPost();
        }

        [UnityTest]
        public IEnumerator FailedFinalizeCannotUseAnOlderSuccessfulRoom()
        {
            yield return Open();
            yield return Save();
            yield return StartWalk("desk");
            _server.FailNextFinalizes(20);
            _app.Capture.StopScan();
            yield return Until(() => _app.Capture.CurrentPhase == ScanCapture.Phase.Idle, "failed finalize");
            Assert.IsTrue(_app.Capture.LastFinalizeFailed);
            yield return NoPost();
        }

        [UnityTest]
        public IEnumerator WithdrawCancelsSavedAnswerAndANewConsentCannotRestoreIt()
        {
            yield return Open();
            yield return Save();
            _agent.Hold = new TaskCompletionSource<HttpReply>();
            bool applied = false;
            var request = _app.AskCurrentScan("Any tags?", _ => applied = true);
            Assert.IsTrue(request.MoveNext());
            Assert.AreEqual(1, _agent.Posts);
            ScanConsent.Withdraw(_app.Capture.ServerAddress);
            _app.Capture.WithdrawConsent();
            Assert.IsTrue(_agent.Cancellation.IsCancellationRequested);
            _agent.Hold.SetResult(Agent.Answer);
            Assert.IsFalse(request.MoveNext());
            Assert.IsFalse(applied);
            yield return Until(() => _app.Capture.CurrentPhase == ScanCapture.Phase.Idle, "withdrawal");
            ScanConsent.Grant(_app.Capture.ServerAddress);
            yield return NoPost();
        }

        public override void TearDown()
        {
            if (_server != null)
            {
                ScanTestScene.Unload();
                ScanCapture.SleepTimeoutForTests = null;
                ScanCapture.QueueFolderForTests = _queueBefore;
                DetectionPinner.SessionsRootForTests = null;
                _server.Dispose();
                if (Directory.Exists(_root)) Directory.Delete(_root, true);
                _server = null;
            }
            base.TearDown();
        }
    }
}

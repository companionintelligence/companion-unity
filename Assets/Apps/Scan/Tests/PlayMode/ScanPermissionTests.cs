using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Companion.Capture;
using Companion.Core.Devices;
using Companion.Core.Settings;
using Companion.Core.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace Companion.Apps.Scan.Tests.PlayMode
{
    /// <summary>
    /// The panel while a permission's prompt waits, and after one nobody answered, in the scan app's own scene on an XREAL
    /// Aura. On the puck (2026-12-03) the camera prompt was drawn on its built-in screen: in the glasses, "Connecting…"
    /// seemed frozen, and a prompt that timed out, or that the system closed, was reported as a refusal. The test's prompts
    /// stand in for the system's.
    /// </summary>
    public class ScanPermissionTests : InputTestFixture
    {
        /// Nothing listens here: a scan that gets as far as opening a session fails at once, without leaving the machine.
        private const string NoServer = "https://127.0.0.1:9";

        private Prompts _prompts;

        public override void Setup()
        {
            base.Setup();
            _prompts = new Prompts();
            RuntimePermissions.AskerForTests = new PermissionAsker(_prompts, () => _prompts.Now);
        }

        public override void TearDown()
        {
            ScanTestScene.Unload();
            RuntimePermissions.AskerForTests = null;
            base.TearDown();
        }

        [UnityTest]
        public IEnumerator WhileTheCameraPromptWaits_ThePanelSaysWhereItMayBe_AndOneTheSystemClosesIsNoRefusal()
        {
            CaptureProfile aura = CaptureProfile.ForDeviceId("aura");
            foreach (string permission in aura.ScenePermissions) _prompts.Granted.Add(permission);
            yield return ScanTestScene.Load(CompanionDevice.XrealAura, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Start");
            ScanApp app = ScanTestScene.App();

            yield return StartAndAllow(app);
            yield return Until(() => app.Capture.AwaitingPermission == CaptureProfile.AndroidCamera, "the wait for the camera's prompt");
            yield return null;
            Assert.AreEqual("WAITING", app.Status.Badge);
            Assert.AreEqual("Waiting…", StartLabel());
            Assert.AreEqual("waiting for the camera permission", app.Status.Value(ScanStatusView.Frames));
            StringAssert.Contains(ScanCapture.CameraWaitingStatusFor(aura), app.Status.Notice);
            StringAssert.Contains("puck's own screen, not in the glasses", app.Status.Notice);
            AssertWristGuidance("puck");

            _prompts.All[0].Settle(PromptAnswer.Closed);
            yield return Until(() => app.Capture.CurrentPhase == ScanCapture.Phase.Idle, "the start to end");
            yield return null;
            Assert.AreEqual("Start scan", StartLabel());
            Assert.IsTrue(ScanTestScene.FindButton("Start").interactable);
            StringAssert.Contains(ScanCapture.CameraUnansweredStatusFor(aura), app.Status.Notice);
            StringAssert.DoesNotContain("refused", app.Status.Notice);
            AssertWristGuidance("retry camera");

            // Start asks again, without a second consent page.
            ScanTestScene.FindButton("Start").onClick.Invoke();
            yield return Until(() => _prompts.All.Count == 2, "the camera asked again");
            Assert.AreEqual("Main", app.Page);
            _prompts.All[1].Settle(PromptAnswer.Refused);
            yield return Until(() => app.Capture.CurrentPhase == ScanCapture.Phase.Idle, "the refusal");
            yield return null;
            StringAssert.Contains(ScanCapture.CameraRefusedStatus, app.Status.Notice);
        }

        [UnityTest]
        public IEnumerator RoomPromptsNobodyAnswersAtLaunch_AreNoRefusal_AndStartAsksForThemAfterTheCamera()
        {
            CaptureProfile aura = CaptureProfile.ForDeviceId("aura");
            yield return ScanTestScene.Load(CompanionDevice.XrealAura, NoServer);
            yield return ScanTestScene.WaitForButton("Start");
            ScanApp app = ScanTestScene.App();
            yield return Until(() => _prompts.All.Count == 1, "the room's prompt");
            yield return null;
            StringAssert.Contains("asking for access to the room's layout; " + aura.PromptElsewhere, app.Status.Notice);
            Assert.AreEqual("waiting for the permission", app.Status.Value(ScanStatusView.Room));
            AssertWristGuidance("puck");

            _prompts.Now += PermissionAsker.WaitSeconds;
            yield return Until(() => app.Status.Notice.Contains(ScanApp.RoomUnansweredNotice), "the wait to run out");
            Assert.AreEqual("permission not answered yet: Start scan asks again", app.Status.Value(ScanStatusView.Room));
            Assert.AreEqual(1, _prompts.All.Count, "nothing queued behind the prompt left open");
            AssertWristGuidance("retry room");

            yield return StartAndAllow(app);
            yield return Until(() => app.Capture.AwaitingPermission == CaptureProfile.AndroidCamera, "the wait for the camera's prompt");
            _prompts.Allow(1, CaptureProfile.AndroidCamera);

            // The room's prompt left open at launch is waited for again, not asked a second time; then the others.
            yield return Until(() => app.Capture.AwaitingPermission == aura.ScenePermissions[0], "the wait for the room's prompt");
            yield return null;
            Assert.AreEqual(2, _prompts.All.Count);
            Assert.AreEqual("waiting for a permission", app.Status.Value(ScanStatusView.Frames));
            Assert.AreEqual("waiting for the permission", app.Status.Value(ScanStatusView.Room));
            StringAssert.Contains(ScanCapture.PermissionWaitingStatus, app.Status.Notice);
            _prompts.Allow(0, aura.ScenePermissions[0]);
            for (int i = 1; i < aura.ScenePermissions.Length; i++)
            {
                int prompt = 1 + i;
                yield return Until(() => _prompts.All.Count == prompt + 1, "the next permission's prompt");
                _prompts.Allow(prompt, aura.ScenePermissions[i]);
            }

            // The scan goes on to its session, which this server never opens.
            yield return Until(() => app.Capture.CurrentPhase == ScanCapture.Phase.Idle && app.Capture.Status.StartsWith("could not open a session",
                                                                                                                         StringComparison.Ordinal),
                               "the session to fail to open", 30f);
            yield return null;
            StringAssert.DoesNotContain("permission", app.Status.Value(ScanStatusView.Room), "the room's permissions are granted");
        }

        [UnityTest]
        public IEnumerator WhileACancelledStartIsEnding_TheServerIsNotChanged()
        {
            CaptureProfile aura = CaptureProfile.ForDeviceId("aura");
            foreach (string permission in aura.ScenePermissions) _prompts.Granted.Add(permission);
            yield return ScanTestScene.Load(CompanionDevice.XrealAura, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Start");
            ScanApp app = ScanTestScene.App();
            string server = app.Capture.ServerAddress;

            yield return StartAndAllow(app);
            yield return Until(() => app.Capture.AwaitingPermission == CaptureProfile.AndroidCamera, "the wait for the camera's prompt");
            app.Capture.WithdrawConsent(); // cancels the start, which the prompt still holds
            Assert.IsTrue(app.Capture.CancelledStartEnding);

            app.ShowForTests("Settings");
            app.KeyboardStandInForTests = true;
            TypeServer(app, "https://other.example.org:5173");
            Assert.AreEqual(server, app.Capture.ServerAddress);
            Assert.AreEqual(ScanTestScene.TestServer,
                            ScanTestScene.Settings.GetString(ServiceEndpoints.PrefsKey(CompanionService.ScanServer)), "nothing changed");
            StringAssert.Contains("the cancelled start is still ending", app.Panel.Body.text);

            _prompts.All[0].Settle(PromptAnswer.Closed);
            yield return Until(() => !app.Capture.CancelledStartEnding, "the cancelled start to end");
            TypeServer(app, "https://other.example.org:5173");
            StringAssert.Contains("other.example.org", app.Capture.ServerAddress);
        }

        private static void TypeServer(ScanApp app, string url)
        {
            app.ButtonsByPage()["Settings"].Single(b => b.name == "EditServer").onClick.Invoke();
            app.TypeForTests(url);
        }

        /// Start, then Allow on the consent page it opens.
        private static IEnumerator StartAndAllow(ScanApp app)
        {
            ScanTestScene.FindButton("Start").onClick.Invoke();
            yield return null;
            Assert.AreEqual("Consent", app.Page);
            app.ButtonsByPage()["Consent"].Single(b => b.name == "Allow").onClick.Invoke();
        }

        private static string StartLabel() => ScanTestScene.FindButton("Start").GetComponent<IconButton>().Label.text;

        private static void AssertWristGuidance(string message)
        {
            var text = ScanTestScene.App().Panel.Content.Find("Walk summary/Next step").GetComponent<Text>();
            Assert.IsTrue(text.isActiveAndEnabled, "The permission hint must be visible on the wrist");
            StringAssert.Contains(message, text.text);
            ScanTestScene.AssertAllShown(text);
        }

        private static IEnumerator Until(Func<bool> condition, string what, float seconds = 10f)
        {
            float deadline = Time.realtimeSinceStartup + seconds;
            while (!condition())
            {
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("timed out waiting for " + what);
                yield return null;
            }
        }

        /// Permissions whose prompts the test answers, on a clock the test moves.
        private sealed class Prompts : IPermissionSystem
        {
            public readonly HashSet<string> Granted = new HashSet<string>();
            public readonly List<PermissionPrompt> All = new List<PermissionPrompt>();
            public double Now;

            public bool IsGranted(string permission) => Granted.Contains(permission);

            public IPermissionPrompt Ask(string permission)
            {
                var prompt = new PermissionPrompt();
                All.Add(prompt);
                return prompt;
            }

            public void Allow(int prompt, string permission)
            {
                Granted.Add(permission);
                All[prompt].Settle(PromptAnswer.Allowed);
            }
        }
    }
}

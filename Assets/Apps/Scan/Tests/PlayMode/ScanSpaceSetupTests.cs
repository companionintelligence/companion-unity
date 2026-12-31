using System.Collections;
using Companion.Capture;
using Companion.Core.Devices;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;

namespace Companion.Apps.Scan.Tests.PlayMode
{
    /// <summary>
    /// The Space Setup button on a Quest 3, with a stand-in for Meta's runtime: the headset's own screen takes over, and the
    /// app is paused until the person comes back. That a release build has the button at all is for the builder to check
    /// (<c>Companion.Build.StartUpCode</c>): the Editor strips no code.
    /// </summary>
    public class ScanSpaceSetupTests : InputTestFixture
    {
        private sealed class Headset : IXrPlatformExtras
        {
            public bool Asked;
            public string Name => "stand-in";
            public bool CanRequestSceneCapture => true;
            public bool RequestSceneCapture() => Asked = true;
            public float[] SupportedRefreshRates() => new float[0];
        }

        /// The person refused the app the room's layout, which Space Setup itself does not need.
        private sealed class RoomRefused : IPermissionSystem
        {
            public bool IsGranted(string permission) => false;

            public IPermissionPrompt Ask(string permission)
            {
                var prompt = new PermissionPrompt();
                prompt.Settle(PromptAnswer.Refused);
                return prompt;
            }
        }

        private IXrPlatformExtras _before;

        public override void Setup()
        {
            base.Setup();
            _before = XrPlatform.Extras;
        }

        public override void TearDown()
        {
            XrPlatform.Extras = _before;
            ScanTestScene.Unload();
            RuntimePermissions.AskerForTests = null;
            base.TearDown();
        }

        [UnityTest]
        public IEnumerator BackFromSpaceSetup_TheRoomLoadsAgain_AndTheMessageIsGone()
        {
            yield return SpaceSetupAndBack("");
            StringAssert.DoesNotContain(ScanApp.SpaceSetupNotice, ScanTestScene.App().Status.Notice, "Space Setup is not starting any more");
        }

        [UnityTest]
        public IEnumerator BackFromSpaceSetup_WithTheRoomRefused_ThePanelSaysWhyItStaysEmpty()
        {
            RuntimePermissions.AskerForTests = new PermissionAsker(new RoomRefused(), () => Time.realtimeSinceStartupAsDouble);
            yield return SpaceSetupAndBack(ScanApp.RoomRefusedNotice);
            StringAssert.Contains(ScanApp.RoomRefusedNotice, ScanTestScene.App().Status.Notice);
        }

        /// The headset accepted the request but never paused the app; a scan then starts, and the headset is taken off briefly.
        [UnityTest]
        public IEnumerator AShortPauseInAScanAfterSpaceSetup_RestartsTheRoomOnlyOnceTheScanIsOver()
        {
            int restarts = 0;
            void Count(string text, string stack, LogType type)
            {
                if (text.StartsWith("[scan] restarted the scene managers")) restarts++;
            }
            Application.logMessageReceived += Count;
            try
            {
                yield return PressSpaceSetup("");
                ScanApp app = ScanTestScene.App();
                app.SetPhaseForTests("Recording");
                app.ResumeForTests();
                Assert.AreEqual(0, restarts, "the scan that is recording keeps its room");
                app.SetPhaseForTests(null);
                app.ResumeForTests();
                Assert.AreEqual(1, restarts, "the new layout still loads");
                app.ResumeForTests();
                Assert.AreEqual(1, restarts, "once");
            }
            finally
            {
                Application.logMessageReceived -= Count;
            }
        }

        /// Starts the app, waits for <paramref name="first"/> on its panel, presses Space Setup and comes back from it.
        private static IEnumerator SpaceSetupAndBack(string first)
        {
            yield return PressSpaceSetup(first);
            LogAssert.Expect(LogType.Log, "[scan] restarted the scene managers after Space Setup");
            ScanTestScene.App().ResumeForTests();
        }

        private static IEnumerator PressSpaceSetup(string first)
        {
            var headset = new Headset();
            XrPlatform.Extras = headset;
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("SpaceSetup");
            ScanApp app = ScanTestScene.App();
            float until = Time.realtimeSinceStartup + 10f;
            while (!app.Status.Notice.Contains(first) && Time.realtimeSinceStartup < until) yield return null;
            StringAssert.Contains(first, app.Status.Notice);

            ScanTestScene.FindButton("SpaceSetup").onClick.Invoke();
            Assert.IsTrue(headset.Asked);
            StringAssert.Contains(ScanApp.SpaceSetupNotice, app.Status.Notice);
        }
    }
}

using System.Collections;
using Companion.Core.Devices;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;

namespace Companion.Apps.Scan.Tests.PlayMode
{
    /// <summary>
    /// Settings while a withdrawal waits for its Scan server to confirm the deletes (review 2026-12-02, C-01): the capture
    /// asks again until the server answers 200 or 404, also after a restart, and until then Settings say so, and nothing
    /// says the scan is deleted. The deletes here are on another server than the one the settings name, so nothing is
    /// sent anywhere; ScanCaptureLifecycleTests sends them to a mock server.
    /// </summary>
    public class ScanWithdrawalTests : InputTestFixture
    {
        /// ScanCapture.PendingWithdrawalKey.
        private const string Key = "Companion.Capture.PendingWithdrawal";
        private const string Other = "https://other.example.org/";

        public override void TearDown()
        {
            ScanTestScene.Unload();
            base.TearDown();
        }

        [UnityTest]
        public IEnumerator Settings_SayAWithdrawalIsNotConfirmed_UntilItsServerConfirmsIt()
        {
            // As a run cut off right after Withdraw left it: the server took both deletes (202) and has not confirmed them.
            const string kept =
                "[{\"kind\":\"scan\",\"name\":\"1764324000_quest-scan.glb\",\"server\":\"" + Other + "\",\"sessionId\":\"sess-1\",\"owner\":\"public\"," +
                "\"savedAt\":\"2026-12-02T10:00:00.0000000Z\",\"lastStatus\":202}," +
                "{\"kind\":\"session\",\"name\":\"sess-1\",\"server\":\"" + Other + "\",\"sessionId\":\"sess-1\",\"owner\":\"public\"," +
                "\"savedAt\":\"2026-12-02T10:00:00.0000000Z\",\"lastStatus\":202}]";
            yield return ScanTestScene.Load(CompanionDevice.Quest3, ScanTestScene.TestServer, settings => settings.SetString(Key, kept));
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            app.ShowForTests("Settings");
            // ShowForTests opens the page without refreshing it: its text comes with the page's next refresh, twice a second.
            yield return new WaitForSecondsRealtime(1f);
            Assert.AreEqual("Settings", app.Page);
            StringAssert.Contains("Withdrawal not confirmed yet on " + Other + ": a scan's model and a session's frames (the server deletes " +
                                  "them once the jobs using them have ended). The app asks again once it is pointed at that server.",
                                  app.Panel.Body.text);
            Assert.AreEqual(kept, ScanTestScene.Settings.GetString(Key), "nothing is sent to a server the settings do not name");

            // A different account's pending deletes and old records with no owner stay private.
            foreach (string hidden in new[] { kept.Replace("\"public\"", "\"different-owner\""), kept.Replace("\"owner\":\"public\",", "") })
            {
                ScanTestScene.Settings.SetString(Key, hidden);
                yield return new WaitForSecondsRealtime(1f);
                StringAssert.DoesNotContain(Other, app.Panel.Body.text);
                Assert.AreEqual(hidden, ScanTestScene.Settings.GetString(Key));
            }
            ScanTestScene.Settings.SetString(Key, kept);
            yield return new WaitForSecondsRealtime(1f);
            StringAssert.Contains(Other, app.Panel.Body.text);

            // Once the server has confirmed both, nothing is left to confirm, and the line goes at the page's next refresh.
            ScanTestScene.Settings.DeleteKey(Key);
            yield return new WaitForSecondsRealtime(1f);
            StringAssert.DoesNotContain("Withdrawal not confirmed", app.Panel.Body.text);
        }
    }
}

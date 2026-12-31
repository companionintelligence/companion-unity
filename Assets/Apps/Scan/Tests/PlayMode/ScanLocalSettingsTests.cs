using System;
using System.Collections;
using System.IO;
using System.Linq;
using Companion.Capture;
using Companion.Core.Devices;
using Companion.Core.UI;
using Companion.Core.XR;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;
using UnityEngine.XR.ARFoundation;

namespace Companion.Apps.Scan.Tests.PlayMode
{
    /// <summary>
    /// The headsets that send nothing, as they are on the device (no generated frames, from the app's start): Settings counts
    /// the scans kept there, also those of earlier runs, and deletes them on a second press. And what else a person must not
    /// be told or lose by one tap: a scan a phone cannot make, a typed address, and where the licences are.
    /// </summary>
    public class ScanLocalSettingsTests : InputTestFixture
    {
        private string _root;

        public override void Setup()
        {
            base.Setup();
            _root = Path.Combine(Path.GetTempPath(), "companion-scan-local-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            ScanFolders.PhoneForTests(_root, null);
        }

        public override void TearDown()
        {
            ScanTestScene.Unload();
            ScanFolders.PhoneForTests(null, null);
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
            base.TearDown();
        }

        private string Keep(string name)
        {
            string folder = Path.Combine(ScanFolders.Sessions, name);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "poses.jsonl"), "{}\n");
            return folder;
        }

        private static IEnumerator LoadAsOnTheDevice(CompanionDevice device)
        {
            void NoFrames(Scene scene, LoadSceneMode mode)
            {
                ScanApp app = UnityEngine.Object.FindAnyObjectByType<ScanApp>();
                if (app != null) app.placeholderFramesInEditor = false;
            }
            SceneManager.sceneLoaded += NoFrames;
            try
            {
                yield return ScanTestScene.Load(device, ScanTestScene.TestServer);
            }
            finally
            {
                SceneManager.sceneLoaded -= NoFrames;
            }
            yield return ScanTestScene.WaitForButton("Settings");
        }

        private static void Press(string name)
        {
            Button button = ScanTestScene.FindButton(name);
            Assert.IsNotNull(button, "no " + name + " button on this page");
            Assert.IsTrue(button.interactable, name + " can be pressed");
            button.onClick.Invoke();
        }

        private static string LabelOf(string name) => ScanTestScene.FindButton(name).GetComponent<IconButton>().Label.text;

        [UnityTest]
        public IEnumerator Settings_CountsTheScansKeptFromEarlierRuns_AndDeletesThemOnASecondPress(
            [Values(CompanionDevice.Pico4Pro, CompanionDevice.SteamFrame)] CompanionDevice device)
        {
            string oldest = Keep("local-20261201-101500"), middle = Keep("local-20261202-101500"), latest = Keep("local-20261203-101500");
            string other = Keep("20261203-101500-abcd"); // not a scan of this kind
            yield return LoadAsOnTheDevice(device);
            ScanApp app = ScanTestScene.App();
            StringAssert.StartsWith("3 scans on this headset", app.Status.Value(ScanStatusView.Upload));
            ScanTestScene.AssertAllShown(app.Panel.Content.GetComponentsInChildren<Text>().First(t => t.text == app.Status.Value(ScanStatusView.Upload)));

            Press("Settings");
            StringAssert.Contains("Kept on this headset: 3 scans", app.Panel.Body.text);
            CollectionAssert.AreEquivalent(new[] { "Back", "DeleteLatest", "DeleteAllKept", "Account", "Place", LicencesPage.Title, "Help" },
                                           app.ButtonsByPage()["Settings"].Select(b => b.name), "no server or tagging settings where nothing is sent");
            foreach (string word in new[] { "Scan server", "Tagging", "/infer", _root }) StringAssert.DoesNotContain(word, app.Panel.Body.text);
            ScanTestScene.AssertSettingsShown(app);
            foreach (Button button in app.ButtonsByPage()["Settings"]) ScanTestScene.AssertAllShown(button.GetComponent<IconButton>().Label);

            Press("DeleteLatest");
            Assert.IsTrue(Directory.Exists(latest), "the first press only asks");
            Assert.AreEqual(ScanApp.ConfirmLabel, LabelOf("DeleteLatest"));
            StringAssert.Contains("There is no other copy", app.Panel.Body.text);
            ScanTestScene.AssertSettingsShown(app);
            Press("DeleteAllKept");
            Assert.AreEqual("Delete latest", LabelOf("DeleteLatest"), "another button puts it back");
            Assert.IsTrue(Directory.Exists(latest) && Directory.Exists(oldest), "and only asks itself");
            StringAssert.Contains("all 3 scans", app.Panel.Body.text);
            ScanTestScene.AssertSettingsShown(app);
            Press("Back");
            Press("Settings");
            Assert.AreEqual("Delete all", LabelOf("DeleteAllKept"), "another page puts it back");

            Press("DeleteLatest");
            Press("DeleteLatest");
            Assert.IsFalse(Directory.Exists(latest), "deleted");
            Assert.IsTrue(Directory.Exists(middle) && Directory.Exists(oldest), "the others stay");
            StringAssert.Contains("Kept on this headset: 2 scans", app.Panel.Body.text);

            Press("DeleteAllKept");
            string during = Keep("local-20261204-101500");
            Press("DeleteAllKept");
            Assert.IsTrue(Directory.Exists(middle) && Directory.Exists(during), "more are kept than it asked about: it asks again");
            Press("DeleteAllKept");
            Assert.IsFalse(Directory.Exists(oldest) || Directory.Exists(middle) || Directory.Exists(during));
            Assert.IsTrue(Directory.Exists(other), "nothing else is touched");
            StringAssert.Contains("Kept on this headset: no scans", app.Panel.Body.text);
            Assert.IsFalse(ScanTestScene.FindButton("DeleteLatest").interactable);
            Assert.IsFalse(ScanTestScene.FindButton("DeleteAllKept").interactable);
        }

        [UnityTest]
        public IEnumerator AScanOfThisRun_IsNotDeletedWhileItRecords_AndIsGoneForWithdrawTooAfterwards()
        {
            string earlier = Keep("local-20261201-101500");
            yield return LoadAsOnTheDevice(CompanionDevice.Pico4Pro);
            ScanApp app = ScanTestScene.App();
            app.Capture.StartScan();
            float until = Time.realtimeSinceStartup + 10f;
            while (app.Capture.CurrentPhase != ScanCapture.Phase.Recording && Time.realtimeSinceStartup < until) yield return null;
            Assert.AreEqual(ScanCapture.Phase.Recording, app.Capture.CurrentPhase, app.Capture.Status);
            string folder = ScanCapture.SessionFolder(app.Capture.SessionId);
            StringAssert.DoesNotContain(_root, app.Capture.Status, "no folder names on the panel");
            Press("Settings");
            StringAssert.Contains("Kept on this headset: 1 scan", app.Panel.Body.text, "the one recording is not among them");
            Assert.IsFalse(ScanTestScene.FindButton("DeleteAllKept").interactable);

            app.Capture.StopScan();
            until = Time.realtimeSinceStartup + 10f;
            while (app.Capture.CurrentPhase != ScanCapture.Phase.Idle && Time.realtimeSinceStartup < until) yield return null;
            StringAssert.DoesNotContain(_root, app.Capture.Status);
            Press("Back");
            Press("Settings");
            yield return new WaitForSecondsRealtime(0.6f);
            Assert.IsTrue(Directory.Exists(folder), "kept at Stop");
            Assert.IsTrue(app.Capture.CanWithdraw);
            Press("DeleteLatest");
            Press("DeleteLatest");
            yield return null;
            Assert.IsFalse(Directory.Exists(folder));
            Assert.IsTrue(Directory.Exists(earlier));
            Assert.IsFalse(app.Capture.CanWithdraw, "Withdraw does not offer a scan that is gone");
        }

        [UnityTest]
        public IEnumerator APhoneWithoutArTracking_DoesNotStart_AndSaysWhy()
        {
            yield return LoadAsOnTheDevice(CompanionDevice.AndroidPhone);
            ScanApp app = ScanTestScene.App();
            CompanionRig.Instance.Fallback.SetModeForTests(PhoneTrackingFallback.Mode.ThreeDof, "AR tracking unavailable (Unsupported)");
            app.NoticeForTests(null);
            Assert.AreEqual("NO AR", app.Status.Badge);
            Press("Start");
            yield return null;
            Assert.AreEqual(ScanCapture.Phase.Idle, app.Capture.CurrentPhase);
            Assert.AreEqual("Main", app.Page, "it does not ask for consent for a scan it cannot make");
            StringAssert.Contains(ScanApp.NoTrackingNotice, app.Dock.MessageText);
        }

        /// Android adds its keyboard with the first Back, and presses and releases it at once.
        [UnityTest]
        public IEnumerator TheFirstBackOfARun_ClosesThePage()
        {
            yield return LoadAsOnTheDevice(CompanionDevice.AndroidPhone);
            ScanApp app = ScanTestScene.App();
            Press("Settings");
            yield return null;
            Keyboard keyboard = InputSystem.AddDevice<Keyboard>();
            Press(keyboard.escapeKey, queueEventOnly: true);
            Release(keyboard.escapeKey, queueEventOnly: true);
            yield return null;
            yield return null;
            Assert.AreEqual("Main", app.Page);
        }

        [Test]
        public void WhetherAPhoneCanScan_FollowsItsArSession()
        {
            const PhoneTrackingFallback.Mode six = PhoneTrackingFallback.Mode.SixDof;
            Assert.IsNull(ScanApp.TrackingProblem(six, ARSessionState.Ready, true));
            Assert.IsNull(ScanApp.TrackingProblem(six, ARSessionState.SessionInitializing, true));
            Assert.IsNull(ScanApp.TrackingProblem(six, ARSessionState.SessionTracking, true));
            Assert.AreEqual(ScanApp.TrackingStartsNotice, ScanApp.TrackingProblem(PhoneTrackingFallback.Mode.Starting, ARSessionState.None, true));
            Assert.AreEqual(ScanApp.TrackingStartsNotice, ScanApp.TrackingProblem(six, ARSessionState.CheckingAvailability, true));
            Assert.AreEqual(ScanApp.TrackingInstallNotice, ScanApp.TrackingProblem(six, ARSessionState.NeedsInstall, true));
            Assert.AreEqual(ScanApp.NoTrackingAndroidNotice, ScanApp.TrackingProblem(six, ARSessionState.Unsupported, true));
            Assert.AreEqual(ScanApp.NoTrackingNotice, ScanApp.TrackingProblem(PhoneTrackingFallback.Mode.ThreeDof, ARSessionState.None, false));
        }

        [UnityTest]
        public IEnumerator Licences_OpenOnEveryDevice_AndBackReturns(
            [Values(CompanionDevice.AndroidPhone, CompanionDevice.Quest3, CompanionDevice.XrealAura, CompanionDevice.Pico4Pro)] CompanionDevice device)
        {
            if (device == CompanionDevice.Pico4Pro) yield return LoadAsOnTheDevice(device);
            else yield return ScanTestScene.Load(device, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            Press("Settings");
            if (device == CompanionDevice.AndroidPhone) Press("Help");
            else if (device != CompanionDevice.Pico4Pro) Press("SettingsInfo");
            string from = app.Page;
            Press(LicencesPage.Title);
            yield return null;
            Assert.AreEqual("Licences", app.Page);
            Assert.AreEqual(LicencesPage.Title, app.Panel.Title.text);
            Assert.IsTrue(app.LicencesForTests.Visible);
            Assert.IsFalse(app.Panel.Body.gameObject.activeInHierarchy, "no page text under it");
            float until = Time.realtimeSinceStartup + 5f;
            while (app.LicencesForTests.Scroll.content.childCount == 0 && Time.realtimeSinceStartup < until) yield return null;
            Assert.Greater(app.LicencesForTests.Scroll.content.childCount, 0, "the text is there (in the Editor, that the build has the licences)");
            if (device == CompanionDevice.AndroidPhone)
            {
                Keyboard keyboard = InputSystem.AddDevice<Keyboard>();
                Press(keyboard.escapeKey);
                yield return null;
            }
            else Press(LicencesPage.BackName);
            yield return null;
            Assert.AreEqual(from, app.Page);
            Assert.IsFalse(app.LicencesForTests.Visible);
        }
    }
}

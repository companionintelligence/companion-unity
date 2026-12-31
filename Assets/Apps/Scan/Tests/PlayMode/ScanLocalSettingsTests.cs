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

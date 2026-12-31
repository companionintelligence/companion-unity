// An Android phone's scans after the update that took them out of the external app folder, which another app with the
// storage permission can read on Android 9 and older, into the app's internal storage (ScanFolders). In the Editor, with a
// temporary folder for each of the phone's two places, the capture and the pinner as the Scan app wires them, and
// MockScanServer. The released version kept everything in the external folder: the photos, the model and the tags that
// waited there are sent after the update all the same, also when the app ended while they were moved.

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Companion.Capture;
using Companion.Capture.Tests.PlayMode;
using Companion.Core.Devices;
using Companion.Core.Settings;
using Companion.Core.UI;
using Companion.Perception.Export;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Companion.Perception.Tests.PlayMode
{
    public class ScanFoldersTests
    {
        private MockScanServer _server;
        private GameObject _host;
        private Transform _camera;
        private ScanCapture _capture;
        private DetectionPinner _pinner;
        private string _phone;
        private string _external;
        private string _inside;
        private string _queueBefore;

        [SetUp]
        public void SetUp()
        {
            ConfigOverrides.Store = new MemorySettingsStore();
            ConfigOverrides.EnvironmentReader = _ => null;
            _phone = Path.Combine(Path.GetTempPath(), "companion-scan-phone-" + Guid.NewGuid().ToString("N"));
            _external = Path.Combine(_phone, "Android", "data", "files");
            _inside = Path.Combine(_phone, "no_backup");
            Directory.CreateDirectory(_external);
            Directory.CreateDirectory(_inside);
            // The folders are ScanFolders' own here, not the ones the other tests put in their place.
            _queueBefore = ScanCapture.QueueFolderForTests;
            ScanCapture.QueueFolderForTests = null;
            ScanCapture.FailurePauseSecondsForTests = 0.3f;
            _server = new MockScanServer(canGoOffline: true);
            _camera = new GameObject("Test camera").transform;
        }

        [TearDown]
        public void TearDown()
        {
            Close();
            UnityEngine.Object.Destroy(_camera.gameObject);
            ScanFolders.PhoneForTests(null, null);
            ScanCapture.QueueFolderForTests = _queueBefore;
            ScanCapture.FailurePauseSecondsForTests = null;
            _server.Dispose();
            ConfigOverrides.ResetToDefaults();
            if (Directory.Exists(_phone)) Directory.Delete(_phone, true);
        }

        [UnityTest]
        public IEnumerator WhatWaitedInTheExternalFolder_IsSentAfterTheUpdate(
            [Values("in one go", "ended while it copied", "ended while it deleted")] string moved)
        {
            // The released version: a scan with a tag, whose last photos and model the server never got.
            ScanFolders.PhoneForTests(_external, null);
            Launch();
            _capture.StartScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the session to open");
            string session = _capture.SessionId;
            yield return WalkUntil(() => _server.Keyframes.Length >= 1, 20f, "a keyframe");
            Assert.IsNotNull(_pinner.AddManualTag("chair", new Vector3(0f, 0f, 1f), Vector3.up));
            _server.Offline = true;
            yield return WalkUntil(() => _capture.Gate.Waiting >= 2, 40f, "two keyframes kept on the device");
            _capture.StopScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Idle, 60f, "the stop to leave the scan for later");
            Close();
            PendingFinalize owed = ScanCapture.Pending.Find(session);
            int[] waiting = new KeyframeQueue(Path.Combine(_external, KeyframeQueue.FolderName))
                .Keyframes(_server.BaseUrl, session).Select(k => k.Index).ToArray();
            Assert.GreaterOrEqual(waiting.Length, 2, "the photos wait in the external folder");
            Assert.IsTrue(File.Exists(Path.Combine(_external, ScanFolders.SessionsFolderName, session, owed.ModelFile)), "and so does the model");
            Assert.IsEmpty(_server.Uploads);
            Assert.IsEmpty(_server.Finalized);

            // The update's first start, which the app may not have lived through.
            string[] files = Directory.GetFiles(_external, "*", SearchOption.AllDirectories)
                .Select(f => f.Substring(_external.Length + 1)).OrderBy(f => f, StringComparer.Ordinal).ToArray();
            if (moved == "ended while it copied")
            {
                string queue = KeyframeQueue.FolderName;
                foreach (string file in files.Where(f => f.StartsWith(queue, StringComparison.Ordinal)).Take(2))
                {
                    CopyTo(file, Path.Combine(_inside, queue + FolderMove.PartSuffix + file.Substring(queue.Length)));
                }
            }
            else if (moved == "ended while it deleted")
            {
                foreach (string file in files) CopyTo(file, Path.Combine(_inside, file));
                foreach (string moving in Directory.GetDirectories(_external)) Directory.Move(moving, moving + FolderMove.OldSuffix);
                string[] old = Directory.GetFiles(_external, "*", SearchOption.AllDirectories);
                foreach (string file in old.Where((f, i) => i % 2 == 0)) File.Delete(file);
            }
            ScanFolders.PhoneForTests(_external, _inside);
            _server.Offline = false;
            Launch();
            CollectionAssert.IsEmpty(Directory.GetFileSystemEntries(_external), "another app finds nothing once the app has started");

            yield return Until(() => ScanCapture.Pending.Find(session) == null, 30f, "the scan to go up; status: " + _capture.Status);
            CollectionAssert.IsSubsetOf(waiting, Held(session), "every photo that waited is on the server");
            MockScanServer.Upload model = _server.Uploads.Single();
            StringAssert.Contains("\"chair\"", model.Metadata, "with the tag");
            CollectionAssert.AreEqual(new[] { session }, _server.Finalized);
            Assert.IsTrue(JsonText.TryGetString(_server.FinalizeBodies.Single(), "glbFilename", out string named));
            Assert.AreEqual(model.StoredName, named);
            string folder = Path.Combine(_inside, ScanFolders.SessionsFolderName, session);
            Assert.IsTrue(File.Exists(Path.Combine(folder, owed.ModelFile)), "the phone keeps its copy inside");
            Assert.IsTrue(File.Exists(Path.Combine(folder, "extras.json")));
            Assert.IsFalse(SessionFolders.IsNotUploaded(folder), "the server has it");
            CollectionAssert.AreEquivalent(new[] { KeyframeQueue.FolderName, ScanFolders.SessionsFolderName },
                                           Directory.GetFileSystemEntries(_inside).Select(Path.GetFileName), "and no half copy is left");
        }

        [UnityTest]
        public IEnumerator ANewScansFiles_AreNeverInTheExternalFolder()
        {
            ScanFolders.PhoneForTests(_external, _inside);
            Launch();
            _capture.StartScan();
            yield return Until(() => _capture.CurrentPhase == ScanCapture.Phase.Recording, 10f, "the session to open");
            string session = _capture.SessionId;
            _server.Offline = true;
            yield return WalkUntil(() => _capture.Gate.Waiting >= 1, 40f, "a keyframe kept on the device");
            _pinner.KeepWalkForTests();

            Assert.GreaterOrEqual(new KeyframeQueue(Path.Combine(_inside, KeyframeQueue.FolderName)).Count(_server.BaseUrl, session), 1);
            Assert.IsNotEmpty(Directory.GetFiles(Path.Combine(_inside, ScanFolders.SessionsFolderName, session), "*.glb"));
            CollectionAssert.IsEmpty(Directory.GetFileSystemEntries(_external));
        }

        [Test]
        public void EveryOtherDevice_KeepsThemWhereTheyWere()
        {
            // An iPhone's are in Documents, which the README reads; a PICO's recordings are pulled with adb.
            ScanFolders.PhoneForTests(null, null);
            Assert.AreEqual(Path.Combine(Application.persistentDataPath, "scan-queue"), ScanFolders.Queue);
            Assert.AreEqual(Path.Combine(Application.persistentDataPath, "scan-sessions"), ScanFolders.Sessions);
        }

        /// The capture and the pinner, set up as the Scan app sets them up when it starts.
        private void Launch()
        {
            _host = new GameObject("Phone folders test");
            _capture = _host.AddComponent<ScanCapture>();
            _capture.placeholderFrames = true;
            _capture.minIntervalSeconds = 0.1f;
            _capture.minMoveMetres = 0.05f;
            _pinner = _host.AddComponent<DetectionPinner>();
            _capture.Models = _pinner;
            _capture.Configure(CaptureProfile.ForDeviceId("editor"), Client(), _camera, null);
            _pinner.Configure(_capture, null, null, null, null, null, null, UiTheme.For(DisplayKind.VideoPassthrough));
        }

        /// The app ends, wherever the scan is, and its pins with it. What it kept on the device and its settings stay.
        private void Close()
        {
            if (_host != null) UnityEngine.Object.DestroyImmediate(_host);
            for (GameObject pins = GameObject.Find("Pins"); pins != null; pins = GameObject.Find("Pins")) UnityEngine.Object.DestroyImmediate(pins);
        }

        private void CopyTo(string file, string place)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(place));
            File.Copy(Path.Combine(_external, file), place);
        }

        /// The indices of the keyframes the server holds for `session`.
        private int[] Held(string session)
        {
            return _server.Keyframes.Where(k => k.SessionId == session).Select(k =>
            {
                Assert.IsTrue(JsonText.TryParse(k.Meta, out object parsed, out string error), error);
                return (int)(double)((Dictionary<string, object>)parsed)["index"];
            }).Distinct().ToArray();
        }

        private ScanServerClient Client()
        {
            ServiceEndpoints endpoints = ServiceEndpoints.CreateEmpty();
            endpoints.SetAssetValue(CompanionService.ScanServer, _server.BaseUrl);
            endpoints.devCleartextHosts.Add("127.0.0.1");
            return new ScanServerClient(endpoints.Resolve(CompanionService.ScanServer), "");
        }

        private static IEnumerator Until(Func<bool> condition, float seconds, string what)
        {
            float deadline = Time.realtimeSinceStartup + seconds;
            while (!condition())
            {
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("timed out waiting for " + what);
                yield return null;
            }
        }

        /// Moves the camera 10 cm along +Z (Unity) every frame until `condition` holds.
        private IEnumerator WalkUntil(Func<bool> condition, float seconds, string what)
        {
            float deadline = Time.realtimeSinceStartup + seconds;
            while (!condition())
            {
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("timed out waiting for " + what + "; status: " + _capture.Status);
                _camera.position += new Vector3(0f, 0f, 0.1f);
                yield return null;
            }
        }
    }
}

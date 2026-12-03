// DetectionPinner's scan folders on the device, end to end in the Editor: Finish builds a scan, writes its folder under a
// temporary sessions' root (DetectionPinner.SessionsRootForTests) and uploads it to MockScanServer on a loopback port. The
// order of its steps is what keeps the only copy of a scan the server never got: the folder is marked not-uploaded before
// the copy is written and sent, the mark goes only when an upload succeeds, and the older scans are pruned around it.
// SessionFoldersTests has the rules themselves. Review 2026-12-02, U-09: an iPhone backs these folders up, and until then
// the app kept every one of them.

using System;
using System.Collections;
using System.IO;
using Companion.Capture;
using Companion.Capture.Tests.PlayMode;
using Companion.Core.Settings;
using Companion.Perception.Export;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Companion.Perception.Tests.PlayMode
{
    [Category("iPhone")]
    public class DetectionPinnerFolderTests
    {
        private static readonly DateTime TooOld = DateTime.UtcNow.AddDays(-SessionFolders.MaxAgeDays - 3);
        private MockScanServer _server;
        private GameObject _host;
        private DetectionPinner _pinner;
        private string _root;

        [SetUp]
        public void SetUp()
        {
            // The server's address comes from the test, never from the Editor's own PlayerPrefs or environment.
            ConfigOverrides.Store = new MemorySettingsStore();
            ConfigOverrides.EnvironmentReader = _ => null;
            _root = Path.Combine(Path.GetTempPath(), "companion-scan-sessions-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            DetectionPinner.SessionsRootForTests = _root;
            _server = new MockScanServer();
            _host = new GameObject("Pinner test");
            _pinner = _host.AddComponent<DetectionPinner>();
        }

        [TearDown]
        public void TearDown()
        {
            UnityEngine.Object.DestroyImmediate(_host);
            DetectionPinner.SessionsRootForTests = null;
            _server.Dispose();
            ConfigOverrides.ResetToDefaults();
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }

        [UnityTest]
        public IEnumerator AScanTheServerRefuses_StaysMarked_AndOnlyTheUploadedScansGo()
        {
            Assert.IsTrue(SessionFolders.MarkEarlierCopies(_root), "a device that marked its earlier copies at an earlier prune");
            string uploaded = Plant("sess-uploaded", marked: false);
            string unsent = Plant("sess-unsent", marked: true);
            _server.FailNextScanUploads(UploadPolicy.Attempts);

            ScanFinish finish = default;
            yield return _pinner.Finish("sess-now", Client(), f => finish = f);

            string folder = Path.Combine(_root, "sess-now");
            Assert.AreEqual(DetectionPinner.ExportStep.Failed, _pinner.Export, finish.Status);
            Assert.IsNull(finish.GlbFilename);
            CollectionAssert.IsEmpty(_server.Uploads, "the server stored nothing");
            Assert.IsTrue(SessionFolders.IsNotUploaded(folder), "the device holds the only copy, so the folder keeps its mark");
            Assert.AreEqual(1, Directory.GetFiles(folder, "*.glb").Length, "and the copy");
            Assert.IsTrue(File.Exists(Path.Combine(folder, "extras.json")));
            Assert.IsFalse(Directory.Exists(uploaded), "an uploaded scan past MaxAgeDays went when this scan's extras were written");
            Assert.IsTrue(Directory.Exists(unsent), "an older scan still to be sent stays");
            Assert.IsTrue(SessionFolders.IsNotUploaded(unsent));
        }

        [UnityTest]
        public IEnumerator AScanTheServerTakes_IsMarkedWhileItIsSent_AndLosesTheMarkOnceItIsThere()
        {
            Assert.IsTrue(SessionFolders.MarkEarlierCopies(_root));
            string folder = Path.Combine(_root, "sess-now");
            bool? markedAsItWentOut = null;
            _pinner.Changed += () =>
            {
                if (_pinner.Export != DetectionPinner.ExportStep.Uploading || markedAsItWentOut.HasValue) return;
                markedAsItWentOut = SessionFolders.IsNotUploaded(folder) && Directory.GetFiles(folder, "*.glb").Length == 1;
            };

            ScanFinish finish = default;
            yield return _pinner.Finish("sess-now", Client(), f => finish = f);

            Assert.AreEqual(true, markedAsItWentOut,
                            "the copy was written, and marked, before the upload went out: an app ended during it leaves the mark");
            Assert.AreEqual(DetectionPinner.ExportStep.Uploaded, _pinner.Export, finish.Status);
            Assert.AreEqual(1, _server.Uploads.Length);
            Assert.AreEqual(_server.Uploads[0].StoredName, finish.GlbFilename);
            Assert.IsFalse(SessionFolders.IsNotUploaded(folder), "the server has the scan");
            Assert.AreEqual(1, Directory.GetFiles(folder, "*.glb").Length, "the copy stays, to go in time");
        }

        [UnityTest]
        public IEnumerator AScanSentAgainAfterAFailedUpload_LosesTheMarkWhenTheServerTakesIt()
        {
            Assert.IsTrue(SessionFolders.MarkEarlierCopies(_root));
            string folder = Path.Combine(_root, "sess-now");
            _server.FailNextScanUploads(UploadPolicy.Attempts);
            ScanFinish first = default;
            yield return _pinner.Finish("sess-now", Client(), f => first = f);
            Assert.AreEqual(DetectionPinner.ExportStep.Failed, _pinner.Export, first.Status);
            Assert.IsTrue(SessionFolders.IsNotUploaded(folder));

            // The Scan app sends a scan again (ScanCapture.ResaveScan) through the same Finish.
            ScanFinish second = default;
            yield return _pinner.Finish("sess-now", Client(), f => second = f);

            Assert.AreEqual(DetectionPinner.ExportStep.Uploaded, _pinner.Export, second.Status);
            Assert.IsFalse(SessionFolders.IsNotUploaded(folder), "the server has it now");
            Assert.AreEqual(1, Directory.GetFiles(folder, "*.glb").Length, "one copy, the one sent");
        }

        [UnityTest]
        public IEnumerator TheFirstScanAfterTheUpdate_KeepsAnEarlierVersionsCopy()
        {
            // No stamp in the root: the app has not pruned since the update. The earlier version kept every folder and noted
            // no upload, so its copy of a model may be the only one.
            string earlier = Plant("sess-earlier", marked: false);
            string extrasOnly = Plant("sess-extras-only", marked: false, model: false);

            ScanFinish finish = default;
            yield return _pinner.Finish("sess-now", Client(), f => finish = f);

            Assert.AreEqual(DetectionPinner.ExportStep.Uploaded, _pinner.Export, finish.Status);
            Assert.IsTrue(Directory.Exists(earlier), "a model past MaxAgeDays from before the update stays");
            Assert.AreEqual(SessionFolders.EarlierCopyText, File.ReadAllText(Path.Combine(earlier, SessionFolders.NotUploadedMarker)),
                            "marked, saying why");
            Assert.IsFalse(Directory.Exists(extrasOnly), "a folder of then without a model goes in time, as an uploaded scan's does");
            Assert.IsTrue(File.Exists(Path.Combine(_root, SessionFolders.EarlierCopiesMarked)), "the earlier folders are marked once");
            Assert.IsFalse(SessionFolders.IsNotUploaded(Path.Combine(_root, "sess-now")));
        }

        /// <summary>An older scan's folder, last written past MaxAgeDays: its extras.json and, unless <paramref name="model"/> is
        /// false, its copy of the model; marked not-uploaded when <paramref name="marked"/>.</summary>
        private string Plant(string name, bool marked, bool model = true)
        {
            string folder = Path.Combine(_root, name);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "extras.json"), "{}");
            if (model) File.WriteAllText(Path.Combine(folder, "ios-scan-2026-10-01T10-00-00.glb"), "glTF");
            if (marked) SessionFolders.MarkNotUploaded(folder);
            foreach (string file in Directory.GetFiles(folder)) File.SetLastWriteTimeUtc(file, TooOld);
            Directory.SetLastWriteTimeUtc(folder, TooOld);
            return folder;
        }

        private ScanServerClient Client()
        {
            ServiceEndpoints endpoints = ServiceEndpoints.CreateEmpty();
            endpoints.SetAssetValue(CompanionService.ScanServer, _server.BaseUrl);
            endpoints.devCleartextHosts.Add("127.0.0.1");
            var client = new ScanServerClient(endpoints.Resolve(CompanionService.ScanServer), "");
            Assert.IsTrue(client.IsUsable, "the loopback server is allowed in the Editor: " + client.Problem);
            return client;
        }
    }
}

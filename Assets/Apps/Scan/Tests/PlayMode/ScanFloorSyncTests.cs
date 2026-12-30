#if UNITY_EDITOR
using System.Collections;
using System.IO;
using Companion.Capture.Tests.PlayMode;
using Companion.Capture;
using Companion.Core.Devices;
using Companion.Core.Tests.PlayMode;
using Companion.Core.UI;
using Companion.Core.XR;
using Companion.Perception;
using Companion.Perception.Scene;
using Companion.Perception.Export;
using Newtonsoft.Json.Linq;
using UnityEngine.SceneManagement;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;

namespace Companion.Apps.Scan.Tests.PlayMode
{
    public class ScanFloorSyncTests : InputTestFixture
    {
        private QuestInputDriver _driver;
        private QuestInputDriver.Hand _pointer;
        private ScanApp _app;
        private CompanionRig _rig;
        private Vector3 _floor, _a, _b;
        private MockScanServer _server;
        private string _root, _queueBefore;

        public override void Setup()
        {
            base.Setup();
            _driver = new QuestInputDriver(this);
            _driver.RegisterOpenXrLayouts();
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
                _server = null;
                _root = null;
            }
            base.TearDown();
        }

        private static void AllowLoopback(Scene _, LoadSceneMode mode)
        {
            var app = Object.FindAnyObjectByType<ScanApp>();
            if (app == null) return;
            app.endpoints = Object.Instantiate(app.endpoints);
            app.endpoints.devCleartextHosts.Add("127.0.0.1");
        }

        private IEnumerator Load(bool controller = false, bool onRight = false, CompanionDevice device = CompanionDevice.XrealAura)
        {
            if (_server != null) SceneManager.sceneLoaded += AllowLoopback;
            try
            {
                yield return ScanTestScene.Load(device, _server?.BaseUrl ?? ScanTestScene.TestServer,
                    settings => settings.SetString(ScanApp.MenuHandKey, onRight ? "right" : "left"));
            }
            finally { SceneManager.sceneLoaded -= AllowLoopback; }
            yield return ScanTestScene.WaitForButton("Settings");
            _app = ScanTestScene.App();
            _rig = CompanionRig.Instance;
            Assert.IsNull(ScanTestScene.FindButton("FloorSync"), "No marks outside a walk");
            if (_server == null) _app.SetPhaseForTests("Recording");
            else
            {
                Assert.AreEqual(_server.BaseUrl, _app.Capture.ServerAddress);
                _app.Pinner.detect = false;
                _app.Capture.placeholderFrames = true;
                ScanConsent.Grant(_app.Capture.ServerAddress);
                _app.Capture.StartScan();
                yield return ScanTestScene.WaitForButton("FloorSync");
                Assert.AreEqual(ScanCapture.Phase.Recording, _app.Capture.CurrentPhase, _app.Capture.Status);
            }
            _app.Pinner.SetFloorSyncTrackingForTests(true, true, 0);
            var wrist = _driver.AddHand(right: onRight);
            _pointer = controller ? _driver.AddTouchPlusController(right: !onRight) : _driver.AddHand(right: !onRight);
            int sign = onRight ? -1 : 1;
            _floor = _rig.Head.position + Vector3.down * 1.5f;
            _a = _floor + new Vector3(0.43f * sign, 0, 1.3f);
            _b = _a + new Vector3(1f * sign, 0, 0);
            yield return _driver.HoldGripAt(wrist, _rig.Head.position + new Vector3(-0.15f * sign, -0.44f, 0.45f));
            yield return Tap("FloorSync");
            Assert.AreEqual("FloorSync", _app.Page);
        }

        private void MeasureFloor()
        {
            _app.Pinner.Scene.Graph.SetPlane(ScenePlaneRecord.FromUnity("measured-floor", PlaneClasses.Floor, "horizontal-up",
                new PoseF(_floor.x, _floor.y, _floor.z, 0, 0, 0, 1),
                new[] { new Vec2(-4, -4), new Vec2(4, -4), new Vec2(4, 4), new Vec2(-4, 4) }));
        }

        private void AssertPair(JToken graph)
        {
            Assert.NotNull(graph);
            Assert.NotNull(graph["syncAnchor"]);
            Assert.NotNull(graph["syncTarget"]);
            Assert.AreEqual(_a.x, (double)graph["syncAnchor"]["position"]["x"], .02);
            Assert.AreEqual(_a.y, (double)graph["syncAnchor"]["position"]["y"], .02);
            Assert.AreEqual(-_a.z, (double)graph["syncAnchor"]["position"]["z"], .02);
            Assert.AreEqual(_b.x, (double)graph["syncTarget"]["x"], .02);
            Assert.AreEqual(_b.y, (double)graph["syncTarget"]["y"], .02);
            Assert.AreEqual(-_b.z, (double)graph["syncTarget"]["z"], .02);
        }

        private IEnumerator Tap(string name)
        {
            var button = ScanTestScene.FindButton(name);
            Assert.IsNotNull(button, name);
            var target = (RectTransform)button.transform;
            yield return Mark(target.TransformPoint(target.rect.center));
        }

        private IEnumerator Mark(Vector3 world)
        {
            yield return _driver.AimAt(_pointer, world);
            yield return _driver.Click(_pointer);
        }

        private void Picture(string name)
        {
            const string folder = "SCAN_SCREENSHOT_DIR";
            if (string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable(folder))) return;
            Canvas.ForceUpdateCanvases();
            PanelPictures.Keep(folder, "aura", name, PanelPictures.RenderPanel(_app.Panel.Canvas, _rig.Head.position));
        }

        [UnityTest]
        public IEnumerator QuestControllerSetsTwoMeasuredMarksAndKeepsMainActionsSeparate()
        {
            yield return Load(controller: true, device: CompanionDevice.Quest3);
            MeasureFloor();
            yield return Mark(_a);
            yield return Mark(_b);
            Assert.AreEqual(2, _app.Pinner.FloorSyncCount);
            yield return Tap("Back");
            foreach (string name in new[] { "Stop", "FloorSync", "AddTag", "Settings", "Withdraw", "SwitchHand" })
                Assert.NotNull(ScanTestScene.FindButton(name), name);
        }

        [UnityTest]
        public IEnumerator TwoPinches_NeedAMeasuredFloorAndSeparation_UndoRetakeAndEndClearTheOverlay()
        {
            yield return Load();
            yield return Mark(_a);
            Assert.AreEqual(0, _app.Pinner.FloorSyncCount, "Unmeasured floor must not be guessed");
            MeasureFloor();
            yield return _driver.AimAt(_pointer, _a);
            Assert.IsTrue(GameObject.Find("Floor target").GetComponent<LineRenderer>().enabled);
            Picture("floor-1");
            yield return _driver.Click(_pointer);
            Assert.AreEqual(1, _app.Pinner.FloorSyncCount, QuestInputDriver.Describe(_rig, _pointer));
            Assert.IsTrue(_app.Pinner.TryGetFloorSyncPoint(0, out var origin));
            Assert.Less(Vector3.Distance(_a, origin), 0.02f);
            yield return Mark(_a + Vector3.right * 0.3f);
            Assert.AreEqual(1, _app.Pinner.FloorSyncCount);
            Picture("floor-2-too-close");
            yield return Mark(_b);
            Assert.AreEqual(2, _app.Pinner.FloorSyncCount);
            Assert.IsTrue(GameObject.Find("Sync axis").GetComponent<LineRenderer>().enabled);
            AssertPair(ScanExport.Build(new ScanExportInput
            {
                Scene = _app.Pinner.Scene.Graph, ScanName = "fixture", SessionId = "session"
            }).Sidecar["sceneGraph"]);
            Picture("floor-3-ready");
            yield return Tap("UndoPoint");
            Assert.AreEqual(1, _app.Pinner.FloorSyncCount);
            yield return Mark(_b);
            yield return Tap("Back");
            Assert.AreEqual("Main", _app.Page);
            Assert.AreEqual(UiIcon.Check, ScanTestScene.FindButton("FloorSync").GetComponent<IconButton>().IconId);
            Picture("floor-4-recording");
            foreach (string name in new[] { "AddTag", "FloorSync", "Detect" })
            {
                var label = ScanTestScene.FindButton(name).GetComponent<IconButton>().Label;
                ScanTestScene.AssertAllShown(label);
                Assert.AreEqual(1, label.cachedTextGenerator.lineCount, name + " must fit on one line");
            }
            yield return Tap("FloorSync");
            yield return Tap("RetakePoints");
            Assert.AreEqual(0, _app.Pinner.FloorSyncCount);
            yield return Mark(_a);
            _app.SetPhaseForTests(null);
            yield return null;
            Assert.AreEqual("Main", _app.Page);
            Assert.IsFalse(GameObject.Find("Sync origin").GetComponent<LineRenderer>().enabled);
            Assert.IsNull(ScanTestScene.FindButton("FloorSync"));
        }

        [UnityTest]
        public IEnumerator LeftTrigger_CannotPlaceThroughPanelOrCarryAHeldPressOntoTheFloor()
        {
            yield return Load(controller: true, onRight: true);
            MeasureFloor();
            var panel = (RectTransform)_app.Panel.transform;
            yield return _driver.AimAt(_pointer, panel.TransformPoint(panel.rect.center));
            Set(_pointer.SelectValue, 1f);
            Press(_pointer.Select);
            yield return null;
            yield return _driver.AimAt(_pointer, _a);
            Set(_pointer.SelectValue, 0f);
            Release(_pointer.Select);
            yield return null;
            Assert.AreEqual(0, _app.Pinner.FloorSyncCount);
            yield return Mark(_a);
            yield return Mark(_b);
            Assert.AreEqual(2, _app.Pinner.FloorSyncCount, QuestInputDriver.Describe(_rig, _pointer));
        }

        [UnityTest]
        public IEnumerator StopFromFloorSync_UploadsBothMarkedPointsAndTheModel()
        {
            _server = new MockScanServer();
            _root = Path.Combine(Path.GetTempPath(), "scan-floor-" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            _queueBefore = ScanCapture.QueueFolderForTests;
            ScanCapture.QueueFolderForTests = Path.Combine(_root, KeyframeQueue.FolderName);
            DetectionPinner.SessionsRootForTests = _root;
            ScanCapture.SleepTimeoutForTests = _ => { };
            yield return Load();
            MeasureFloor();
            yield return Mark(_a);
            yield return Mark(_b);
            Assert.AreEqual(2, _app.Pinner.FloorSyncCount);
            yield return Tap("SyncStop");
            float end = Time.realtimeSinceStartup + 20f;
            while (_app.Capture.CurrentPhase != ScanCapture.Phase.Idle && Time.realtimeSinceStartup < end) yield return null;
            Assert.AreEqual(ScanCapture.Phase.Idle, _app.Capture.CurrentPhase, _app.Capture.Status);
            Assert.AreEqual(1, _server.Uploads.Length, _app.Capture.Status);
            var scan = _server.Uploads[0];
            Assert.AreEqual("glTF", System.Text.Encoding.ASCII.GetString(scan.Bytes, 0, 4));
            AssertPair(JObject.Parse(scan.Metadata)["sceneGraph"]);
        }

        [UnityTest]
        public IEnumerator TrackingReset_RemovesTheArrowAndRejectsThePreviousFloor()
        {
            yield return Load();
            MeasureFloor();
            yield return Mark(_a);
            yield return Mark(_b);
            Assert.AreEqual(2, _app.Pinner.FloorSyncCount);
            _app.Pinner.SetFloorSyncTrackingForTests(true, false, 1);
            yield return null;
            Assert.AreEqual(0, _app.Pinner.FloorSyncCount);
            Assert.IsFalse(GameObject.Find("Sync axis").GetComponent<LineRenderer>().enabled);
            yield return Tap("Back");
            Assert.AreEqual("Re-sync", ScanTestScene.FindButton("FloorSync").GetComponent<IconButton>().Label.text);
            yield return Tap("FloorSync");
            _app.Pinner.SetFloorSyncTrackingForTests(true, true, 1);
            yield return Mark(_a);
            Assert.AreEqual(0, _app.Pinner.FloorSyncCount);
            MeasureFloor();
            yield return Mark(_a);
            Assert.AreEqual(1, _app.Pinner.FloorSyncCount);
        }
    }
}
#endif

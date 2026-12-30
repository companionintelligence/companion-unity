using System.Collections;
using System.Linq;
using Companion.Core.Devices;
using Companion.Core.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace Companion.Apps.Scan.Tests.PlayMode
{
    public sealed class ScanWristColumnTests : InputTestFixture
    {
        public override void TearDown()
        {
            ScanTestScene.Unload();
            base.TearDown();
        }

        [UnityTest]
        public IEnumerator SettingsKeepOnePaletteAcrossRefreshAndPageChanges(
            [Values(CompanionDevice.Quest3, CompanionDevice.XrealAura)] CompanionDevice device)
        {
            yield return ScanTestScene.Load(device, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Settings");
            var app = ScanTestScene.App();
            for (var visit = 0; visit < 2; visit++)
            {
                ScanTestScene.FindButton("Settings").onClick.Invoke();
                yield return null;
                yield return null;
                Canvas.ForceUpdateCanvases();
                var palette = AuraWrist.Palette;
                Assert.AreEqual(UiTheme.Hex(0x041620), app.Panel.Fill.color);
                Assert.AreEqual(palette.Button, app.Panel.Theme.Button);
                Assert.AreEqual(palette.Frame, app.Panel.Theme.Frame);
                Assert.AreEqual(1, app.Panel.Title.cachedTextGenerator.lineCount, "Settings fits beside Help and the hand selector");
                foreach (var key in new[] { "Back", "Place", "SettingsInfo", "AskCompanion", "Account", "SettingsModel", "EditServer", "ResetServer", "Help" })
                {
                    Button b = ScanTestScene.FindButton(key);
                    Assert.NotNull(b, key);
                    if (key == "Help") Assert.AreEqual(1, b.GetComponent<IconButton>().Label.cachedTextGenerator.lineCount,
                        "Help must fit alongside the icon without wrapping");
                    Assert.AreEqual(key == "Back" ? palette.Accent : palette.Button, b.colors.normalColor, key);
                }
                ScanTestScene.FindButton("Back").onClick.Invoke();
                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator HeadsetHandSwitchAndFeaturesRespectCaptureSupport(
            [Values(CompanionDevice.Pico4Pro, CompanionDevice.SteamFrame, CompanionDevice.Quest3)] CompanionDevice device)
        {
            yield return ScanTestScene.Load(device, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Settings");
            var app = ScanTestScene.App();
            if (device == CompanionDevice.Pico4Pro || device == CompanionDevice.SteamFrame)
            {
                // Unity's default placeholder frames are unavailable on this headset.
                app.Capture.placeholderFrames = false;
                app.SetPhaseForTests("Idle");
                Assert.IsNull(ScanTestScene.FindButton("Detect"));
                StringAssert.DoesNotContain("palm up", app.Status.Notice);
                if (device == CompanionDevice.SteamFrame) StringAssert.DoesNotContain("pinch", app.Status.Notice);
                else StringAssert.Contains("pinch", app.Status.Notice);
                StringAssert.DoesNotContain("Space Setup", app.Status.Value(ScanStatusView.Room));
            }
            Assert.IsTrue(app.AccountPage.HideQr, "never ask a headset user to scan a QR on the headset");
            var previous = app.Anchor.Hand;
            var swap = ScanTestScene.FindButton("SwitchHand");
            Assert.NotNull(swap);
            swap.onClick.Invoke();
            yield return null;
            yield return null;
            Assert.AreNotEqual(previous, app.Anchor.Hand);
            Assert.AreEqual(ScanApp.HandPanelSize, ((RectTransform)app.Panel.transform).rect.size);
            yield return ScanAskAccountTests.Picture(app, "hand-switch");
            var main = app.ButtonsByPage()["Main"];
            foreach (var name in new[] { "AskQuick", "QuickModel", "FloorSync" })
            {
                Assert.AreEqual(device == CompanionDevice.Quest3, main.Any(b => b.name == name), name);
                Assert.IsNull(ScanTestScene.FindButton(name), name + " must not show on a signed-out, idle headset");
            }
        }

        [UnityTest]
        public IEnumerator SameColumnsAndPokeGaps_WithAndWithoutDetector(
            [Values(CompanionDevice.Quest3, CompanionDevice.XrealAura)] CompanionDevice device)
        {
            yield return ScanTestScene.Load(device, "https://www.long-room-scanner-host.example.org:18443");
            yield return ScanTestScene.WaitForButton("Settings");
            var app = ScanTestScene.App();
            ScanTestScene.FindButton("Settings").onClick.Invoke();
            yield return null;
            Assert.AreEqual(new Vector2(300, 312), ((RectTransform)app.Panel.transform).rect.size);
            Assert.AreEqual(.312f, app.Anchor.PanelHeight, .0001f);
            var content = app.Panel.Content;
            var rows = content.Find("Settings rows");
            Assert.IsNotNull(rows);
            var labels = new[] { "Account", "AI model", "Scan server", "Object tags", "Detector" };
            var actions = new[] { "Account", "SettingsModel", "EditServer", "Backend", "EditDetection" };

            // Compare the panel's millimetres even on a tilted hand.
            Rect Box(Transform t)
            {
                var r = (RectTransform)t;
                Vector2 a = content.InverseTransformPoint(r.TransformPoint(r.rect.min));
                Vector2 b = content.InverseTransformPoint(r.TransformPoint(r.rect.max));
                return Rect.MinMaxRect(a.x, a.y, b.x, b.y);
            }

            void Check(bool expanded)
            {
                Canvas.ForceUpdateCanvases();
                Assert.AreEqual(expanded, rows.Find("Detector").gameObject.activeInHierarchy);
                Assert.AreEqual(expanded, ScanTestScene.FindButton("ClearDetection") != null);
                var column = Box(rows.Find("Columns/Action"));
                var setting = Box(rows.Find("Columns/Setting"));
                var current = Box(rows.Find("Columns/Current"));
                for (int i = 0; i < (expanded ? 5 : 4); ++i)
                {
                    var line = rows.Find(labels[i]);
                    var name = Box(line.Find("Name"));
                    var value = Box(line.Find("Value"));
                    var action = Box(ScanTestScene.FindButton(actions[i]).transform);
                    var right = i == 2 ? "ResetServer" : i == 4 ? "ClearDetection" : actions[i];
                    Assert.IsNotNull(line.Find("Icon").GetComponent<Image>().sprite, labels[i]);
                    Assert.AreEqual(setting.xMin, name.xMin, .1f);
                    Assert.AreEqual(current.xMin, value.xMin, .1f);
                    Assert.AreEqual(column.xMin, action.xMin, .1f);
                    Assert.AreEqual(column.xMax, Box(ScanTestScene.FindButton(right).transform).xMax, .1f);
                    Assert.AreEqual(name.center.y, value.center.y, .1f);
                    Assert.AreEqual(name.center.y, action.center.y, .1f);
                    Assert.Less(name.xMax, value.xMin);
                    Assert.Less(value.xMax, action.xMin);
                }
                var keys = content.GetComponentsInChildren<Button>().Where(b => b.isActiveAndEnabled).ToArray();
                for (int i = 0; i < keys.Length; i++)
                {
                    Rect a = Box(keys[i].transform);
                    Assert.GreaterOrEqual(Mathf.Min(a.width, a.height), 21.99f, keys[i].name);
                    for (int j = 0; j < i; j++)
                    {
                        Rect b = Box(keys[j].transform);
                        float gap = Mathf.Max(a.xMin - b.xMax, b.xMin - a.xMax, a.yMin - b.yMax, b.yMin - a.yMax);
                        Assert.GreaterOrEqual(gap, 11.99f, keys[i].name + " / " + keys[j].name);
                    }
                }
                foreach (Text t in content.GetComponentsInChildren<Text>())
                    if (t.isActiveAndEnabled && !string.IsNullOrWhiteSpace(t.text)) ScanTestScene.AssertAllShown(t);
            }

            Check(false);
            ScanTestScene.FindButton("Backend").onClick.Invoke();
            yield return null;
            Check(true);
            var address = rows.Find("Detector/Value").GetComponent<Text>();
            Assert.AreEqual("Set address", address.text);
            app.KeyboardStandInForTests = true;
            ScanTestScene.FindButton("EditDetection").onClick.Invoke();
            app.TypeForTests("https://detector.long-room-scanner-host.example.org:18443");
            yield return null;
            Check(true);
            StringAssert.Contains("18443", address.text);
            ScanTestScene.FindButton("Backend").onClick.Invoke();
            yield return null;
            Check(false);
        }
    }
}

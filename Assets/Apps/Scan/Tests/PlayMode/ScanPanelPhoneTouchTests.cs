using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Companion.Core.Auth;
using Companion.Core.Devices;
using Companion.Core.Tests.PlayMode;
using Companion.Core.UI;
using Companion.Core.XR;
using Companion.Perception;
using Companion.Perception.Tagging;
using Companion.Perception.Vocabulary;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using UnityEngine.UI;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

namespace Companion.Apps.Scan.Tests.PlayMode
{
    /// <summary>
    /// The scan app's own scene, started as on an Android phone or tablet (ARCore rig) and as on an iPhone (ARKit rig), the
    /// camera feed behind the scene, driven by a simulated touchscreen: a tap reaches the screen panel through the XR UI
    /// input module's touch input and the canvas's graphic raycaster. On the Editor's own screen the panel is an overlay,
    /// as on a device. For portrait and landscape the rig's camera draws the phone's screen into a texture, held either way
    /// (<see cref="PhoneScreen"/>): a 6.4 inch Android phone's (1080 by 2400 pixels at 420 dpi, 411 by 914 dp) or an iPhone
    /// 15's (1179 by 2556 pixels at 460 ppi, 410 by 889 dp). No scan starts (a test shows the recording state without one),
    /// and the tapped buttons that would do more than change the page count their taps instead, so nothing is sent
    /// anywhere. Until 2026-12-02 only the Android phone ran (review of the iOS clients, U-17); the iPhone's run is in the
    /// iPhone category, which tools/gate.sh runs. Its iPhone has no LiDAR, as an iPhone 15 has none (ScanApp.LidarForTests),
    /// but in the one test of an iPhone with LiDAR's depth.
    /// </summary>
    [TestFixture(CompanionDevice.AndroidPhone)]
    [TestFixture(CompanionDevice.IPhone, Category = "iPhone")]
    public class ScanPanelPhoneTouchTests : InputTestFixture
    {
        /// <summary>
        /// A phone's screen as the tests draw it: its sides in pixels, its density, and its safe area held upright and held
        /// sideways (pixels from the lower left; turned to the left, so the top of the phone is on the left).
        /// </summary>
        private sealed class PhoneScreen
        {
            public int ShortSide, LongSide;
            public float PixelsPerDp;
            public Rect SafeUpright, SafeSideways;

            public ScreenTestSurface Surface(bool portrait, Rect safeArea = default) =>
                portrait ? new ScreenTestSurface(ShortSide, LongSide, PixelsPerDp, safeArea)
                         : new ScreenTestSurface(LongSide, ShortSide, PixelsPerDp, safeArea);
        }

        private const int AndroidShort = ScreenTestSurface.PhoneShortSide, AndroidLong = ScreenTestSurface.PhoneLongSide;
        private const float AndroidDp = ScreenTestSurface.PhonePixelsPerDp;

        /// <summary>ScreenTestSurface's phone. Its safe area leaves out a 32 dp camera cutout and a 24 dp gesture bar: at the top
        /// and the bottom upright, the cutout on the left sideways.</summary>
        private static readonly PhoneScreen AndroidScreen = new PhoneScreen
        {
            ShortSide = AndroidShort,
            LongSide = AndroidLong,
            PixelsPerDp = AndroidDp,
            SafeUpright = new Rect(0f, 24f * AndroidDp, AndroidShort, AndroidLong - 56f * AndroidDp),
            SafeSideways = new Rect(32f * AndroidDp, 24f * AndroidDp, AndroidLong - 32f * AndroidDp, AndroidShort - 24f * AndroidDp),
        };

        /// <summary>An iPhone 15, its safe area as iOS gives it (UIKit's insets at 3 pixels a point): upright, 59 points for the
        /// Dynamic Island at the top and 34 for the home indicator at the bottom; sideways, 59 points on either side and 21 at
        /// the bottom.</summary>
        private static readonly PhoneScreen IPhoneScreen = new PhoneScreen
        {
            ShortSide = 1179,
            LongSide = 2556,
            PixelsPerDp = 460f / ScreenArea.DpPerInch,
            SafeUpright = new Rect(0f, 102f, 1179f, 2556f - 177f - 102f),
            SafeSideways = new Rect(177f, 63f, 2556f - 2f * 177f, 1179f - 63f),
        };

        private readonly CompanionDevice _device;
        private readonly PhoneScreen _phone;
        private Touchscreen _touch;
        private ScreenTestSurface _surface;
        private readonly List<Object> _made = new List<Object>();

        public ScanPanelPhoneTouchTests(CompanionDevice device)
        {
            _device = device;
            _phone = device == CompanionDevice.IPhone ? IPhoneScreen : AndroidScreen;
        }

        public override void TearDown()
        {
            ScanTestScene.Unload();
            WorldUi.ScreenForTests = null;
            ScanApp.LidarForTests = null;
            _surface?.Release();
            _surface = null;
            foreach (Object made in _made)
            {
                if (made != null) Object.Destroy(made);
            }
            _made.Clear();
            base.TearDown();
        }

        /// Loads the scene as on the fixture's phone: on the Editor's own screen (no <paramref name="portrait"/>), or on the
        /// phone's screen held upright or sideways, with an optional safe area (pixels from the lower left), and the Scan
        /// server <paramref name="scanServer"/> typed in Settings (none: the build's).
        private IEnumerator LoadPhone(bool? portrait, Rect safeArea = default, string scanServer = null)
        {
            _touch = InputSystem.AddDevice<Touchscreen>();
            if (portrait.HasValue)
            {
                _surface = _phone.Surface(portrait.Value, safeArea);
                WorldUi.ScreenForTests = _surface;
            }
            yield return ScanTestScene.Load(_device, scanServer);
            Assert.IsNull(CompanionRig.Instance.RightRay, "phones have no rays; touch drives the panel");
            yield return ScanTestScene.WaitForButton("Settings");
            // The canvases lay out at the end of a frame.
            yield return null;
        }

        private IEnumerator Tap(Button button, string what)
        {
            Assert.IsNotNull(button, what + " is not on the screen");
            var rect = (RectTransform)button.transform;
            Rect screen = ScanTestScene.ScreenOf(rect.GetComponentInParent<Canvas>());
            Vector2 point = ScanTestScene.ScreenPoint(rect);
            Assert.IsTrue(screen.Contains(point), what + " is off the screen at " + point + " in " + screen);
            BeginTouch(1, point, screen: _touch);
            for (int i = 0; i < 2; i++) yield return null;
            EndTouch(1, point, screen: _touch);
            for (int i = 0; i < 2; i++) yield return null;
        }

        /// The UI a tap at <paramref name="point"/> reaches, topmost first, with each one's parent: what took a tap that
        /// missed its button.
        private static string HitsAt(Vector2 point)
        {
            var hits = new List<RaycastResult>();
            EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current) { position = point }, hits);
            return hits.Count == 0 ? "nothing" : string.Join(", ", hits.Take(5).Select(h =>
                (h.gameObject.transform.parent != null ? h.gameObject.transform.parent.name + "/" : "") + h.gameObject.name));
        }

        private IEnumerator Tap(string name)
        {
            yield return Tap(ScanTestScene.FindButton(name), name);
        }

        /// A tag in the book, so the tag page has an object to show (a person's tags are added while a scan records).
        private static string AddTag(ScanApp app)
        {
            app.Pinner.Book.Recording = true;
            string key = app.Pinner.AddManualTag("chair", CompanionRig.Instance.Head.position + new Vector3(0.3f, -0.2f, 1.2f), Vector3.up);
            Assert.IsNotNull(key, "the tag book took the tag");
            return key;
        }

        /// The card of a tag's pin, once the pinner has drawn it and the card has turned to face the camera.
        private static IEnumerator WaitForCard(string tag, System.Action<Button> found)
        {
            Button card = null;
            float until = Time.realtimeSinceStartup + 5f;
            while (card == null && Time.realtimeSinceStartup < until)
            {
                GameObject pin = GameObject.Find("Pin " + tag);
                card = pin != null ? pin.GetComponentInChildren<Button>() : null;
                yield return null;
            }
            Assert.IsNotNull(card, "the tag has a pin with a card");
            yield return null; // the card faces the viewer from its first LateUpdate
            found(card);
        }

        private static Vector3 At(TaggedObject item) => new Vector3((float)item.Position.X, (float)item.Position.Y, (float)item.Position.Z);

        /// A wall through <paramref name="point"/>, facing the camera: the Editor has no AR raycasts, so the scene probe
        /// meets colliders, as it meets a phone's planes. It is not drawn.
        private GameObject WallThrough(Vector3 point)
        {
            Transform camera = CompanionRig.Instance.Camera.transform;
            GameObject wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.name = "Wall for tests";
            wall.transform.SetPositionAndRotation(point, Quaternion.LookRotation(camera.forward));
            wall.transform.localScale = new Vector3(6f, 6f, 0.001f);
            wall.GetComponent<Renderer>().enabled = false;
            _made.Add(wall);
            return wall;
        }

        /// A finger held still on <paramref name="point"/> for the hold and a little more.
        private IEnumerator Hold(Vector2 point)
        {
            BeginTouch(1, point, screen: _touch);
            float until = Time.realtimeSinceStartup + Companion.Perception.PinDrag.HoldSeconds + 0.25f;
            while (Time.realtimeSinceStartup < until) yield return null;
        }

        /// The held finger slides to <paramref name="to"/> in a few steps, as a finger does, and lifts there.
        private IEnumerator DragAndLift(Vector2 from, Vector2 to)
        {
            const int steps = 8;
            for (int i = 1; i <= steps; i++)
            {
                MoveTouch(1, Vector2.Lerp(from, to, i / (float)steps), screen: _touch);
                yield return null;
            }
            EndTouch(1, to, screen: _touch);
            for (int i = 0; i < 3; i++) yield return null;
        }

        [UnityTest]
        public IEnumerator WhileAScanRecords_ATagHeldForASecond_FollowsTheFinger_AndStaysWhereItIsDropped()
        {
            yield return LoadPhone(null);
            ScanApp app = ScanTestScene.App();
            Camera camera = CompanionRig.Instance.Camera;
            Assert.IsTrue(app.Pinner.holdToMove, "phones and tablets move pins by holding them");
            string tag = AddTag(app);
            Assert.IsTrue(app.Pinner.Book.TryGet(tag, out TaggedObject item));
            Vector3 before = At(item);
            WallThrough(before);
            Button card = null;
            yield return WaitForCard(tag, c => card = c);
            string opened = null;
            app.Pinner.PinSelected += key => opened = key;
            int moved = 0;
            app.Pinner.MoveEnded += (key, outcome) => { if (outcome == Companion.Perception.DetectionPinner.PinMove.Moved) moved++; };

            Vector2 press = ScanTestScene.ScreenPoint((RectTransform)card.transform);
            Vector2 to = press + new Vector2(-90f, 40f);
            yield return Hold(press);
            Assert.AreEqual(tag, app.Pinner.MovingKey, "a second's hold picks the pin up");
            StringAssert.StartsWith("moving chair", app.Dock.MessageText, "and the dock says what to do");
            Transform pin = card.GetComponentInParent<Companion.Perception.PinView>().transform;
            Assert.Greater(pin.localScale.x, 1f, "the held pin is drawn larger, so it shows past the finger");

            yield return DragAndLift(press, to);
            Assert.IsNull(app.Pinner.MovingKey, "dropped");
            Assert.AreEqual(1, moved);
            Assert.IsNull(opened, "the drop is not also a tap: the tag's page stays shut");
            Assert.AreEqual("Main", app.Page);
            StringAssert.StartsWith("moved chair", app.Dock.MessageText);

            Vector3 after = At(item);
            Assert.IsTrue(item.Moved, "the place is the person's now");
            Assert.AreEqual("manual", item.Placement);
            TagEdit edit = app.Pinner.Book.Edits.Last();
            Assert.AreEqual("move", edit.Action);
            Assert.AreEqual(before.x, (float)edit.From.Value.X, 1e-4f, "the edit keeps where it was");
            Assert.AreEqual(after.x, (float)edit.To.Value.X, 1e-4f);
            // The point moved with the finger, at its offset from the card, onto the wall.
            Vector2 shift = (Vector2)camera.WorldToScreenPoint(after) - (Vector2)camera.WorldToScreenPoint(before);
            Assert.AreEqual(to.x - press.x, shift.x, 2f, "the point moved as far as the finger: " + shift);
            Assert.AreEqual(to.y - press.y, shift.y, 2f, "the point moved as far as the finger: " + shift);
            Assert.AreEqual(Vector3.Dot(before - camera.transform.position, camera.transform.forward),
                            Vector3.Dot(after - camera.transform.position, camera.transform.forward), 0.01f, "onto the wall");
            yield return null;
            Assert.Less(Vector3.Distance(after, pin.position), 1e-3f, "the pin shows where the tag is");
            Assert.AreEqual(1f, pin.localScale.x, 1e-6f, "at its size again");

            // A tap still opens the tag.
            yield return Tap(card, "the moved tag's card");
            Assert.AreEqual(tag, opened, "a tap on a pin opens its tag");
            Assert.AreEqual("Tag", app.Page);
        }

        [UnityTest]
        public IEnumerator AfterStop_AHeldTag_StaysPut_AndTheDockSaysWhy()
        {
            yield return LoadPhone(null);
            ScanApp app = ScanTestScene.App();
            string tag = AddTag(app);
            Assert.IsTrue(app.Pinner.Book.TryGet(tag, out TaggedObject item));
            Vector3 before = At(item);
            WallThrough(before);
            Button card = null;
            yield return WaitForCard(tag, c => card = c);
            string opened = null;
            app.Pinner.PinSelected += key => opened = key;

            // Stop: the scan's tags can still be renamed and the scan sent again, but they are moved with the camera.
            app.Pinner.Book.Recording = false;
            app.Pinner.Book.Resavable = true;
            Vector2 press = ScanTestScene.ScreenPoint((RectTransform)card.transform);
            yield return Hold(press);
            Assert.IsNull(app.Pinner.MovingKey, "after Stop a held pin is not picked up");
            StringAssert.StartsWith("tags move while a scan records", app.Dock.MessageText);
            yield return DragAndLift(press, press + new Vector2(-90f, 40f));
            Assert.AreEqual(before, At(item), "it stays put");
            Assert.IsFalse(item.Moved);
            Assert.IsNull(opened, "and the hold is not taken for a tap either");
            Assert.AreEqual("Main", app.Page);
            CollectionAssert.DoesNotContain(app.Pinner.Book.Edits.Select(e => e.Action), "move");
        }

        /// Every root canvas in the scene: what could lie over the camera view.
        private static Canvas[] RootCanvases() =>
            Object.FindObjectsByType<Canvas>().Where(c => c.isRootCanvas && c.isActiveAndEnabled).ToArray();

        [UnityTest]
        public IEnumerator ThePhone_ReadsDepthOnlyWhileScanning_AndHidesNothingBehindIt()
        {
            // The iPhone as one without LiDAR, whatever the AR runtime the tests run on measures (ArSensing).
            if (_device == CompanionDevice.IPhone) ScanApp.LidarForTests = false;
            yield return LoadPhone(null);
            yield return null;
            var depth = CompanionRig.Instance.Camera.GetComponent<AROcclusionManager>();
            if (_device == CompanionDevice.IPhone)
            {
                // An iPhone without LiDAR: its scan sends no depth (the capture's "ios" profile and the consent's words say
                // so), so nothing reads it, and nothing can hide a pin behind it.
                Assert.IsNull(depth, "an iPhone without LiDAR reads no depth");
                yield break;
            }
            AssertDepthIsReadOnlyWhileScanning(depth);
        }

        [UnityTest]
        public IEnumerator AnIPhoneWithLidar_ReadsItsSceneDepthOnlyWhileScanning_AndHidesNothingBehindIt()
        {
            if (_device != CompanionDevice.IPhone) Assert.Ignore("an iPhone's LiDAR; the Android phone's depth is the test above");
            // As the AR runtime of an iPhone with LiDAR says (ArSensing): its keyframes carry ARKit's scene depth (the
            // capture's "ios" profile, SendsArDepth), and its tags are placed from it as an Android phone's are.
            ScanApp.LidarForTests = true;
            yield return LoadPhone(null);
            yield return null;
            AssertDepthIsReadOnlyWhileScanning(CompanionRig.Instance.Camera.GetComponent<AROcclusionManager>());
        }

        /// The camera's occlusion manager as ArDepthReader leaves it while no scan records.
        private static void AssertDepthIsReadOnlyWhileScanning(AROcclusionManager depth)
        {
            Assert.IsNotNull(depth, "without depth a tag lands on the plane behind or under its object");
            Assert.IsFalse(depth.enabled, "depth is read while a scan records, and costs nothing otherwise");
            Assert.AreNotEqual(EnvironmentDepthMode.Disabled, depth.requestedEnvironmentDepthMode);
            Assert.AreEqual(OcclusionPreferenceMode.NoOcclusion, depth.requestedOcclusionPreferenceMode,
                            "the depth is read, never drawn, so no pin or label is hidden behind it");
        }

        /// The panel redraws from the scan's state twice a second, and a test that opens a page without a refresh waits for it.
        private static IEnumerator WaitForARefresh()
        {
            yield return new WaitForSecondsRealtime(0.8f);
        }

        [UnityTest]
        public IEnumerator AfterAScanStops_ATagsTypeCanStillBeChanged_ByTouch_UntilTheNextScan()
        {
            // On the phone's screen held upright. In batch mode the Editor's own screen is 640 by 480 pixels, where the
            // tag's sheet has room only for its type row and More, and the name row is on the sheet's second page.
            yield return LoadPhone(true);
            ScanApp app = ScanTestScene.App();
            string tag = AddTag(app);
            Assert.IsTrue(app.Pinner.Book.TryGet(tag, out TaggedObject item));

            // Stop: the scan was uploaded, and a changed scan can be sent again. The tag page used to grey out every button.
            app.Pinner.Book.Recording = false;
            app.Pinner.Book.Resavable = true;
            app.ShowTagForTests(tag);
            yield return WaitForARefresh();
            Button type = ScanTestScene.FindButton("Row type");
            Assert.IsNotNull(type, "the tag's sheet has its type");
            Assert.IsTrue(type.interactable, "after Stop the tag's rows work: the changed scan is sent again");
            Assert.IsTrue(ScanTestScene.FindButton("Row name").interactable);
            yield return Tap(type, "the type row");
            Assert.AreEqual("TagType", app.Page, "the type row opens the types");
            Assert.AreEqual("Furniture", app.Panel.Title.text, "on the chair's own group");
            yield return Tap("Back");
            Assert.AreEqual("What is it?", app.Panel.Title.text, "Back shows all the groups");
            yield return Tap("Group Architecture");
            Assert.AreEqual("Architecture", app.Panel.Title.text, "a group's chip opens its types");
            Button window = null;
            yield return FindTypeChip("window", b => window = b);
            Assert.IsTrue(window.interactable);
            yield return Tap(window, "the window type");
            Assert.AreEqual("window", item.Label, "the type changed");
            Assert.AreEqual(LabelSource.User, item.LabelSource);
            Assert.AreEqual("Tag", app.Page, "and the sheet is back");

            yield return Tap("Done");
            Assert.IsNotNull(ScanTestScene.FindButton("Start"), "Done goes back to the main page");

            // The next scan, or a withdrawal, fixes the tags again: nothing could send a change to the server.
            app.Pinner.Book.Resavable = false;
            app.ShowTagForTests(tag);
            yield return WaitForARefresh();
            Assert.IsFalse(ScanTestScene.FindButton("Row type").interactable);
            Assert.IsFalse(ScanTestScene.FindButton("Row name").interactable);
            Assert.IsTrue(ScanTestScene.FindButton("Done").interactable, "Done always works");
        }

        /// A type's chip on the open type page, turning its pages (›) until it shows.
        private IEnumerator FindTypeChip(string label, System.Action<Button> found)
        {
            for (int page = 0; page < 12; page++)
            {
                Button chip = ScanTestScene.FindButton("Label " + label);
                if (chip != null)
                {
                    found(chip);
                    yield break;
                }
                Button next = ScanTestScene.FindButton("Next");
                Assert.IsTrue(next != null && next.interactable, "no " + label + " among the types");
                yield return Tap(next, "the next types");
            }
            Assert.Fail("no " + label + " among the types");
        }

        [UnityTest]
        public IEnumerator EveryGroupsTypes_KeepTheirWordsWhole_InPortrait() => GroupTypesKeepTheirWordsWhole(true);

        [UnityTest]
        public IEnumerator EveryGroupsTypes_KeepTheirWordsWhole_InLandscape() => GroupTypesKeepTheirWordsWhole(false);

        /// Each group's types on a phone's screen: four across, or three where four would break a word in two (on a phone
        /// held upright, "nightstand" was); no word broken over two lines; every type on a page, in order; ‹ › only for a
        /// group that needs two pages.
        private IEnumerator GroupTypesKeepTheirWordsWhole(bool portrait)
        {
            yield return LoadPhone(portrait);
            ScanApp app = ScanTestScene.App();
            string tag = AddTag(app);
            app.enabled = false;
            app.FrozenForTests = true;
            foreach (TagGroup group in TagGroups.All.Where(g => g != TagGroup.Other))
            {
                app.ShowTagPageForTests(tag, "TagType", group.ToString());
                yield return null;
                IReadOnlyList<string> types = TagGroups.Choices(group);
                string where = group + " (" + (portrait ? "upright" : "sideways") + ")";
                // Back is a quarter of the row wide: three across only where a word would not fit four across.
                var back = app.ButtonsByPage()["TagType"].Single(b => b.name == "Back").GetComponent<IconButton>();
                bool wordsFitFour = types.SelectMany(t => t.Split(' ')).All(back.FitsOnOneLine);
                int across = wordsFitFour ? 4 : 3;
                if (!portrait) Assert.AreEqual(4, across, where + ": a phone on its side has room for four across");
                if (portrait && group == TagGroup.Furniture) Assert.AreEqual(3, across, where + ": four across broke \"nightstand\" in two");
                var seen = new List<string>();
                for (int page = 1; ; page++)
                {
                    IReadOnlyList<Button> buttons = app.ButtonsByPage()["TagType"];
                    foreach (Button chip in buttons.Where(b => b.name.StartsWith("Label ")))
                    {
                        var rect = (RectTransform)chip.transform;
                        var button = chip.GetComponent<IconButton>();
                        string text = button.Label.text;
                        string what = where + ": \"" + text + "\"";
                        Assert.AreEqual(1f / across, rect.anchorMax.x - rect.anchorMin.x, 1e-4f, what + " is not one of " + across + " across");
                        foreach (string word in text.Split(' ')) Assert.IsTrue(button.FitsOnOneLine(word), what + ": \"" + word + "\" is broken in two");
                        if (!text.Contains(" ")) Assert.AreEqual(HorizontalWrapMode.Overflow, button.Label.horizontalOverflow, what + " is not on one line");
                        seen.Add(text);
                    }
                    Button next = buttons.FirstOrDefault(b => b.name == "Next");
                    if (seen.Count >= types.Count)
                    {
                        Assert.AreEqual(page > 1, next != null, group + ": ‹ › are there only for a group of more than one page");
                        break;
                    }
                    Assert.IsTrue(next != null && next.interactable, group + ": › shows the rest of its types");
                    Assert.Less(page, 5, group + " has too many pages");
                    next.onClick.Invoke();
                    yield return null;
                }
                CollectionAssert.AreEqual(types, seen, group + ": every type, once and in order");
            }
        }

        [UnityTest]
        public IEnumerator SystemBack_FollowsTheAndroidPageAndNeverGrantsConsent()
        {
            yield return LoadPhone(null, scanServer: ScanTestScene.TestServer);
            var app = ScanTestScene.App();
            var keyboard = InputSystem.AddDevice<Keyboard>();
            bool android = _device == CompanionDevice.AndroidPhone;

            yield return Tap("Settings");
            yield return Tap("Help");
            yield return SystemBack();
            Assert.AreEqual(android ? "Settings" : "Help", app.Page);
            if (!android) yield return Tap("Back");
            yield return Tap("Account");
            yield return Until(() => app.Account.SignIn.State == DeviceSignInState.ShowingCode, 5f, "the code");
            yield return SystemBack();
            Assert.AreEqual(android ? "Settings" : "Account", app.Page);
            Assert.AreEqual(android ? DeviceSignInState.Idle : DeviceSignInState.ShowingCode, app.Account.SignIn.State);
            if (!android) yield return Tap(AccountPage.CancelName);
            yield return SystemBack();
            Assert.AreEqual(android ? "Main" : "Settings", app.Page);
            if (!android) yield return Tap("Back");

            yield return Tap("Start");
            Assert.AreEqual("Consent", app.Page);
            yield return SystemBack();
            Assert.AreEqual(android ? "Main" : "Consent", app.Page);
            Assert.IsNull(ScanTestScene.Settings.GetString("Companion.Scan.Consent"));
            if (android)
            {
                yield return SystemBack();
                Assert.IsTrue(app.Dock.Visible);
                yield return Tap("Start");
                Assert.AreEqual("Consent", app.Page, "Back left the question unanswered");
            }

            IEnumerator SystemBack()
            {
                Press(keyboard.escapeKey, queueEventOnly: true);
                yield return null;
                Release(keyboard.escapeKey, queueEventOnly: true);
                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator Tap_OpensSettings_AndComesBack()
        {
            yield return LoadPhone(null);
            ScanApp app = ScanTestScene.App();
            Assert.AreEqual(RenderMode.ScreenSpaceOverlay, app.Panel.Canvas.renderMode, "on a device's own screen the panel is an overlay");
            Assert.IsTrue(app.Dock.Visible);
            Assert.IsFalse(app.Panel.CardVisible, "the main page is the dock alone");

            yield return Tap("Settings");
            Assert.IsNotNull(ScanTestScene.FindButton("Back"), "a tap on Settings did not open it");
            Assert.IsTrue(app.Panel.CardVisible, "an open page fills the screen");
            Assert.IsFalse(app.Dock.Visible);
            yield return Tap("Back");
            Assert.IsNotNull(ScanTestScene.FindButton("Start"), "a tap on Back did not return to the main page");
            Assert.IsFalse(app.Panel.CardVisible, "and the page is gone again");
            Assert.IsTrue(app.Dock.Visible);
        }

        [UnityTest]
        public IEnumerator ThePhone_ShowsTheScansStateSmall_OnTheScreen_AndTapsClick()
        {
            yield return LoadPhone(null);
            ScanApp app = ScanTestScene.App();
            Assert.IsNull(app.Anchor, "a phone has no hands to hold a panel");
            Assert.IsTrue(app.Panel.OnScreen, "a phone's panel is on its screen, not in the room");
            Assert.IsNotNull(app.Dock);
            Assert.IsNotNull(app.Status);
            Assert.AreEqual("READY", app.Status.Badge);
            Assert.AreEqual("none yet", app.Status.Value(ScanStatusView.Frames));
            Assert.AreEqual("READY", app.Dock.ChipBadge, "the chip shows the badge");
            StringAssert.StartsWith("Server ", app.Dock.ChipLine, "and before a scan the server's state");
            Assert.IsFalse(app.Dock.MessageShown, "the capture's start-up summary is not shown as a message");
            Assert.IsNull(CompanionRig.Instance.Haptics, "no motors to pulse on a phone");

            int played = CompanionRig.Instance.Sounds.Played;
            yield return Tap("Settings");
            Assert.IsNotNull(ScanTestScene.FindButton("Back"));
            Assert.Greater(CompanionRig.Instance.Sounds.Played, played, "a tap plays the click");
            Assert.IsNotNull(ScanTestScene.FindButton("Withdraw"), "the phone's Withdraw is on the Settings page");
            yield return Tap("Back");

            yield return Tap(app.Dock.Chip, "the state chip");
            Assert.AreEqual("Status", app.Page, "a tap on the chip opens the status page");
            Assert.AreEqual("Scan status", app.Panel.Title.text);
            Assert.IsTrue(app.Panel.CardVisible);
            yield return Tap("Back");
            Assert.AreEqual("Main", app.Page);
        }

        [UnityTest]
        public IEnumerator EveryButton_HasAnIcon_AndALabel_OnThePhoneToo()
        {
            yield return LoadPhone(true);
            ScanApp app = ScanTestScene.App();
            foreach (KeyValuePair<string, IReadOnlyList<Button>> page in app.ButtonsByPage())
            {
                foreach (Button button in page.Value)
                {
                    if (button == app.Dock.Chip) continue;
                    var icon = button.GetComponent<IconButton>();
                    Assert.IsNotNull(icon, page.Key + "/" + button.name + " is not an icon button");
                    Assert.AreNotEqual(UiIcon.None, icon.IconId, page.Key + "/" + button.name + " has no icon");
                    Assert.IsNotEmpty(icon.Label.text, page.Key + "/" + button.name + " has no label");
                    Assert.AreEqual(page.Key == "Main", icon.Stacked, page.Key + "/" + button.name + ": the bar's buttons have their icons above their labels");
                }
            }
            Assert.AreEqual(ButtonTone.Primary, ScanTestScene.FindButton("Start").GetComponent<IconButton>().Tone);
        }

        [UnityTest]
        public IEnumerator SettingsOnDetect_ShowsAllItsText_InPortrait() => SettingsOnDetectShowsAllItsText(true);

        [UnityTest]
        public IEnumerator SettingsOnDetect_ShowsAllItsText_InLandscape() => SettingsOnDetectShowsAllItsText(false);

        /// Tagging on /detect adds two buttons to Settings. With them, the page's text is whole in the states that make it
        /// longest: no address, and a typed address that was refused.
        private IEnumerator SettingsOnDetectShowsAllItsText(bool portrait)
        {
            yield return LoadPhone(portrait);
            ScanApp app = ScanTestScene.App();
            app.KeyboardStandInForTests = true;
            yield return Tap("Settings");
            yield return Tap("Backend");
            yield return null;
            Assert.IsNotNull(ScanTestScene.FindButton("EditDetection"), "Tagging on /detect offers its address");
            Assert.IsNotNull(ScanTestScene.FindButton("ClearDetection"));
            StringAssert.Contains("/detect has no address", app.Panel.Body.text);
            ScanTestScene.AssertAllShown(app.Panel.Body);
            // Best fit may shrink a long page's text on a phone, never under Material's smallest body size (G5).
            Assert.IsTrue(app.Panel.Body.resizeTextForBestFit);
            Assert.AreEqual(ScanApp.MinBodySizeOnScreen, app.Panel.Body.resizeTextMinSize, "12 sp at the least");
            Assert.AreEqual(app.Panel.Style.BodySize, app.Panel.Body.resizeTextMaxSize, "and 15 sp wherever the page holds the text");

            yield return Tap("EditDetection");
            app.TypeForTests("detect.example.org");
            yield return null;
            StringAssert.Contains("not a server address", app.Panel.Body.text);
            ScanTestScene.AssertAllShown(app.Panel.Body);
        }

        [UnityTest]
        public IEnumerator Help_IsOnTheStatusPage_AndOnSettings_InPortrait() => HelpOnThePhone(true);

        [UnityTest]
        public IEnumerator Help_IsOnTheStatusPage_AndOnSettings_InLandscape() => HelpOnThePhone(false);

        /// Help (W4 gap G2) on a phone: from the Status page the chip opens and from Settings' title band, while the dock's
        /// bar keeps its four buttons. Each topic is whole on the screen, in a phone's words (taps, the chip, holding a pin),
        /// and Back returns to the page Help was opened from.
        private IEnumerator HelpOnThePhone(bool portrait)
        {
            yield return LoadPhone(portrait);
            ScanApp app = ScanTestScene.App();
            Assert.AreEqual(new[] { "Start", "AddTag", "Detect", "Settings" },
                            app.ButtonsByPage()["Main"].Where(b => b != app.Dock.Chip && b.name != "Stop").Select(b => b.name).ToArray(),
                            "the bar keeps its four buttons");

            yield return Tap(app.Dock.Chip, "the state chip");
            Assert.AreEqual("Status", app.Page);
            yield return Tap("Help");
            Assert.AreEqual("Help", app.Page, "a tap on Help opens it");
            for (int topic = 0; topic < ScanApp.HelpTopics.Length; topic++)
            {
                StringAssert.StartsWith("Help: " + ScanApp.HelpTopics[topic] + " (", app.Panel.Title.text);
                Assert.AreEqual(app.HelpTextForTests(topic), app.Panel.Body.text);
                ScanTestScene.AssertAllShown(app.Panel.Body);
                yield return Tap("NextTopic");
            }
            Assert.AreEqual(0, app.HelpTopicForTests, "Next comes round to the first topic");
            StringAssert.Contains(AccountPageOpenLabel, app.HelpTextForTests(0), "a phone opens the sign-in page itself");
            StringAssert.Contains("It is in Settings.", app.HelpTextForTests(1), "a phone's Withdraw is in Settings");
            StringAssert.Contains("where the camera looks", app.HelpTextForTests(1), "a phone has no ray to aim");
            StringAssert.Contains("hold a pin for a second, then drag it", app.HelpTextForTests(2));
            StringAssert.DoesNotContain("grip", app.HelpTextForTests(2), "no controllers on a phone");
            yield return Tap("Back");
            Assert.AreEqual("Status", app.Page, "Back returns to the status page");
            yield return Tap("Back");

            yield return Tap("Settings");
            Button help = ScanTestScene.FindButton("Help");
            Assert.IsNotNull(help, "Settings has Help");
            Canvas.ForceUpdateCanvases();
            Rect helpRect = ScanTestScene.ScreenRect((RectTransform)help.transform);
            Rect badge = ScanTestScene.ScreenRect((RectTransform)app.Panel.Fill.transform.Find("Badge"));
            Rect title = ScanTestScene.ScreenRect(app.Panel.Title.rectTransform);
            Assert.IsFalse(helpRect.Overlaps(badge), "Help is beside the badge: " + helpRect + ", " + badge);
            Assert.IsFalse(helpRect.Overlaps(title), "and the title stops short of it: " + helpRect + ", " + title);
            ScanTestScene.AssertAllShown(app.Panel.Title);
            yield return Tap("Help");
            Assert.AreEqual("Help", app.Page);
            yield return Tap("Back");
            Assert.AreEqual("Settings", app.Page, "Back returns to Settings");
        }

        /// The sign-in page's open button on a phone, as the Help names it.
        private const string AccountPageOpenLabel = ScanApp.OpenInBrowserLabel;

        [UnityTest]
        public IEnumerator Place_IsOnTheStatusPage_AndItsTextIsWhole_InPortrait() => PlaceOnThePhone(true);

        [UnityTest]
        public IEnumerator Place_IsOnTheStatusPage_AndItsTextIsWhole_InLandscape() => PlaceOnThePhone(false);

        /// Where the scans go and where the last one is on Earth (G20 and G30) on a phone: Place is on the Status page the
        /// chip opens, as Settings has no room left for it on /detect. Its text is whole in its longest state (the scan still
        /// being saved keeps another Place than the one chosen, with its pose and the map editor's address), and Back
        /// returns to the Status page. The test answers for the server; the Places and coordinates are made up. A phone's
        /// tag sheet has no Move: a finger holds a pin to move it (G21 is the headsets').
        private IEnumerator PlaceOnThePhone(bool portrait)
        {
            yield return LoadPhone(portrait, scanServer: ScanTestScene.TestServer);
            ScanApp app = ScanTestScene.App();
            yield return Tap(app.Dock.Chip, "the state chip");
            Assert.AreEqual("Status", app.Page);
            yield return Tap("Place");
            Assert.AreEqual("Place", app.Page, "a tap on Place opens it");
            Assert.IsTrue(app.Panel.CardVisible, "the page fills the screen");
            app.PlacesForTests("[{\"projectId\":\"proj-1\",\"name\":\"Kitchen\"},{\"projectId\":\"proj-2\",\"name\":\"Hall\"}," +
                               "{\"projectId\":\"proj-3\",\"name\":\"Office\"}]");
            yield return null;
            yield return Tap("Place 2");
            Assert.AreEqual("proj-2", ScanPlaceMemory.For(ScanTestScene.TestServer).ProjectId, "a tap on a Place keeps it");

            app.TakePlaceForScanForTests();
            app.Pinner.ExportForTests(DetectionPinner.ExportStep.Uploaded, "uploaded", "scan-test.glb");
            app.SetPhaseForTests("Finalizing");
            yield return Tap("Place 1");
            app.GeoPoseForTests("{\"pose\":{\"lat\":10.25,\"lng\":-20.5,\"headingDeg\":87.5,\"accuracyM\":3,\"source\":\"georeference\"," +
                                "\"registered\":true},\"poseProblem\":null}");
            yield return null;
            StringAssert.StartsWith("Your scans go to Kitchen.", app.Panel.Body.text);
            StringAssert.Contains("The scan under way keeps Hall.", app.Panel.Body.text);
            StringAssert.Contains("facing 88° from true north", app.Panel.Body.text);
            StringAssert.Contains("Map editor: " + ScanTestScene.TestServer + "/editor?world=project-proj-2", app.Panel.Body.text);
            ScanTestScene.AssertAllShown(app.Panel.Body);
            yield return Tap("Back");
            Assert.AreEqual("Status", app.Page, "Back returns to the status page");

            Assert.IsTrue(app.Pinner.holdToMove, "a finger moves a pin");
            CollectionAssert.DoesNotContain(app.ButtonsByPage()["Tag"].Select(b => b.name).ToArray(), "Move", "no ray to move a tag with");
            Assert.IsFalse(app.ButtonsByPage().ContainsKey("Moving"));
        }

        [UnityTest]
        public IEnumerator EveryButtonOnEveryPage_IsTapped_InPortrait() => TapEveryButtonOnEveryPage(true);

        [UnityTest]
        public IEnumerator EveryButtonOnEveryPage_IsTapped_InLandscape() => TapEveryButtonOnEveryPage(false);

        /// Buttons drawn in one place, one at a time: Start and Stop, and the sign-in page's Sign out and open button.
        private static bool SharesAPlace(string name) =>
            name == "Start" || name == "Stop" || name == AccountPage.SignOutName || name == AccountPage.OpenInBrowserName;

        private IEnumerator TapEveryButtonOnEveryPage(bool portrait)
        {
            yield return LoadPhone(portrait);
            ScanApp app = ScanTestScene.App();
            Camera camera = CompanionRig.Instance.Camera;
            Assert.AreEqual(RenderMode.ScreenSpaceCamera, app.Panel.Canvas.renderMode, "the test draws a phone's screen into a texture");
            Assert.AreEqual(portrait, camera.pixelHeight > camera.pixelWidth, "the phone is held " + (portrait ? "upright" : "sideways"));
            string tag = AddTag(app);
            // On /detect, Settings also has the buttons for its address.
            app.Pinner.backend = DetectionPinner.Backend.Detect;
            // The app stops refreshing (its own updates and the capture's events), so each page stays as shown while its
            // buttons are tapped one by one.
            app.enabled = false;
            app.FrozenForTests = true;

            float dp = app.Panel.ScreenArea.PixelsPerDp;
            Rect screen = ScanTestScene.ScreenOf(app.Panel.Canvas);
            var pressed = new List<string>();
            var report = new StringBuilder();
            foreach (KeyValuePair<string, IReadOnlyList<Button>> page in app.ButtonsByPage())
            {
                ScanTestScene.ShowPage(app, page.Key, tag);
                yield return null;
                Assert.AreEqual(page.Key, app.Page, "the " + page.Key + " page opened");
                Assert.AreEqual(page.Key != "Main", app.Panel.CardVisible, page.Key + ": only the main page leaves the camera view open");
                foreach (Button button in page.Value)
                {
                    // Start and Stop share a place, and so do the sign-in page's Sign out and open button: show only the
                    // one under test. A button that cannot be pressed now is made pressable.
                    foreach (Button other in page.Value) other.gameObject.SetActive(other == button || !SharesAPlace(other.name));
                    button.gameObject.SetActive(true);
                    button.interactable = true;
                    int clicks = 0;
                    button.onClick.RemoveAllListeners();
                    button.onClick.AddListener(() => clicks++);
                    yield return null;

                    string what = page.Key + "/" + button.name;
                    Rect r = ScanTestScene.ScreenRect((RectTransform)button.transform);
                    // The hit area in dp: the rect, grown by a negative raycast padding (the chip's; canvas units, so dp).
                    Vector4 pad = button.targetGraphic != null ? button.targetGraphic.raycastPadding : Vector4.zero;
                    float width = r.width / dp - pad.x - pad.z, height = r.height / dp - pad.y - pad.w;
                    Assert.IsTrue(screen.Contains(r.min) && screen.Contains(r.max - Vector2.one * 0.01f), what + " is not wholly on the screen: " + r + " in " + screen);
                    // Android's and Material's 48 dp touch target (the tag pages' rows were 44 dp until G5, 2026-12-04).
                    Assert.GreaterOrEqual(Mathf.Min(width, height), 48f - 0.01f, what + " is smaller than Android's 48 dp touch target: " + width + " by " + height + " dp");
                    yield return Tap(button, what);
                    Vector2 at = ScanTestScene.ScreenPoint((RectTransform)button.transform);
                    Assert.AreEqual(1, clicks, what + " was not pressed by a tap at " + at + " (" + r + "): the UI there is " + HitsAt(at));
                    pressed.Add(what);
                    var icon = button.GetComponent<IconButton>();
                    report.AppendLine(what + " | " + (icon != null ? "\"" + icon.Label.text + "\"" : "state chip") + " | " +
                                      width.ToString("0") + " x " + height.ToString("0") + " dp");
                }
            }
            TestContext.WriteLine(_device + ", " + (portrait ? "portrait" : "landscape") + " (" + screen.width + "x" + screen.height + " px, " + dp + " px/dp): page/button | label | hit area\n" + report);
            Assert.AreEqual(app.ButtonsByPage().Values.Sum(b => b.Count), pressed.Count, "every button was tapped");
            CollectionAssert.IsSubsetOf(new[] { "Main/Start", "Main/Stop", "Main/AddTag", "Main/Detect", "Main/Settings", "Main/StatusChip",
                                                "Status/Back", "Consent/Allow", "Consent/Decline", "Settings/Back", "Settings/EditServer",
                                                "Settings/ResetServer", "Settings/Backend", "Settings/EditDetection",
                                                "Settings/ClearDetection", "Settings/Withdraw", "Tag/Done", "Tag/Confirm",
                                                "Tag/Delete", "Tag/Row type", "Tag/Row name", "TagType/Back", "TagType/Other", "TagType/Group Furniture",
                                                "TagField/Back", "TagField/StepUp", "TagField/Done", "TagAdd/Back", "TagAdd/OwnField",
                                                "TagNewType/Back", "TagNewType/Type float", "Placing/Cancel" }, pressed);
        }

        [UnityTest]
        public IEnumerator WhileAScanRecords_TheCameraViewStaysMostlyClear_InPortrait() => RecordingLeavesTheViewClear(true);

        [UnityTest]
        public IEnumerator WhileAScanRecords_TheCameraViewStaysMostlyClear_InLandscape() => RecordingLeavesTheViewClear(false);

        private IEnumerator RecordingLeavesTheViewClear(bool portrait)
        {
            yield return LoadPhone(portrait);
            ScanApp app = ScanTestScene.App();
            Camera camera = CompanionRig.Instance.Camera;
            Rect screen = ScanTestScene.ScreenOf(app.Panel.Canvas);

            // The panel as while a scan records (none is opened: nothing is sent).
            app.SetPhaseForTests("Recording");
            yield return null;
            Assert.IsNotNull(ScanTestScene.FindButton("Stop"), "Stop shows while a scan records");
            Assert.IsNull(ScanTestScene.FindButton("Start"));
            StringAssert.StartsWith("● REC", app.Dock.ChipBadge, "the chip says the scan records");
            Assert.IsFalse(app.Panel.CardVisible, "no page lies over the view while recording");
            ScanTestScene.Coverage recording = ScanTestScene.Measure(screen, RootCanvases());

            // At its fullest: a message under the chip as well (Add tag found no surface, say).
            app.NoticeForTests("nothing there to tag: point at a surface within 4 m");
            yield return null;
            Assert.IsTrue(app.Dock.MessageShown, "a new message shows under the chip");
            ScanTestScene.Coverage withMessage = ScanTestScene.Measure(screen, RootCanvases());

            // What phones showed before: the wide world card, 900 by 780 mm, placed 80 cm in front as it was.
            WorldPanel wide = WorldPanel.Create("Wide panel, as before", ScanApp.WidePanelSize, DisplayKind.Screen, camera, PanelStyle.Wide);
            _made.Add(wide.gameObject);
            wide.distance = 0.8f;
            wide.PlaceInFront();
            yield return null;
            ScanTestScene.Coverage before = ScanTestScene.Measure(screen, wide.Canvas);
            wide.gameObject.SetActive(false);

            // An open page fills the screen, and only while it is open.
            app.ShowForTests("Settings");
            yield return null;
            ScanTestScene.Coverage page = ScanTestScene.Measure(screen, app.Panel.Canvas);

            TestContext.WriteLine("{0} ({1}x{2} px): while recording the UI covers {3:P1} of the camera view ({4:P1} with a message), " +
                                  "the middle {5:P0}; the wide card covered {6:P1}; an open page covers {7:P1}.\nRecording: {8}\nWith a message: {9}",
                                  _device + ", " + (portrait ? "portrait" : "landscape"), screen.width, screen.height, recording.Screen, withMessage.Screen,
                                  withMessage.Middle, before.Screen, page.Screen, recording.Parts, withMessage.Parts);
            Assert.Less(recording.Screen, 0.15f, "while a scan records the dock covers little of the camera view: " + recording.Parts);
            Assert.Less(withMessage.Screen, 0.20f, "even with a message: " + withMessage.Parts);
            Assert.AreEqual(0f, recording.Middle, "the middle of the view is clear");
            Assert.AreEqual(0f, withMessage.Middle, "the middle of the view is clear with a message too: " + withMessage.Parts);
            Assert.Greater(before.Screen, 2f * recording.Screen, "the wide card covered far more of the view (the measure's own check)");
            Assert.Greater(page.Screen, 0.8f, "an open page fills the screen");
        }

        [UnityTest]
        public IEnumerator TheDock_KeepsToTheSafeArea() => DockKeepsToTheSafeArea(true);

        [UnityTest]
        public IEnumerator TheDock_KeepsToTheSafeArea_Sideways() => DockKeepsToTheSafeArea(false);

        /// The phone's safe area (<see cref="PhoneScreen"/>): upright, the cutout or the Dynamic Island at the top and the
        /// gesture bar or the home indicator at the bottom; sideways, the cutout or the island at the side.
        private IEnumerator DockKeepsToTheSafeArea(bool portrait)
        {
            Rect safe = portrait ? _phone.SafeUpright : _phone.SafeSideways;
            float dp = _phone.PixelsPerDp;
            yield return LoadPhone(portrait, safe);
            ScanApp app = ScanTestScene.App();
            Assert.AreEqual(dp, app.Panel.ScreenArea.PixelsPerDp, 1e-4f, "the screen's density");
            Rect bar = ScanTestScene.ScreenRect(app.Dock.Bar);
            Rect chip = ScanTestScene.ScreenRect((RectTransform)app.Dock.Chip.transform);
            Assert.AreEqual(safe.yMin + ScanPhoneDock.Margin * dp, bar.yMin, 1f, "the bar sits just above the safe area's lower edge");
            Assert.AreEqual(safe.center.x, bar.center.x, 1f, "centred in the safe area");
            Assert.AreEqual(safe.yMax - ScanPhoneDock.Margin * dp, chip.yMax, 1f, "the chip sits just below its upper edge");
            Assert.AreEqual(safe.center.x, chip.center.x, 1f, "centred too");
            Assert.IsTrue(Within(bar, safe) && Within(chip, safe), "the bar " + bar + " and the chip " + chip + " are in the safe area " + safe);
            yield return Tap("Settings");
            Rect card = ScanTestScene.ScreenRect(app.Panel.Card);
            Assert.IsTrue(Within(card, safe), "an open page keeps to the safe area: " + card + " in " + safe);
        }

        /// True when <paramref name="inner"/> lies inside <paramref name="outer"/>, to within a pixel.
        private static bool Within(Rect inner, Rect outer) =>
            inner.xMin >= outer.xMin - 1f && inner.xMax <= outer.xMax + 1f && inner.yMin >= outer.yMin - 1f && inner.yMax <= outer.yMax + 1f;

        private static IEnumerator Until(System.Func<bool> condition, float seconds, string what)
        {
            float deadline = Time.realtimeSinceStartup + seconds;
            while (!condition())
            {
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("timed out waiting for " + what);
                yield return null;
            }
            yield return null; // the panel refreshes in its Update
        }

        [UnityTest]
        public IEnumerator A401WhileRecording_AsksInTheChip_AndOpensTheSignInPageAtStop()
        {
            // A 401 while recording opened the sign-in page over the camera view being scanned (review of the iOS clients,
            // 2026-12-02, U-11). On a phone the chip asks for the sign-in while the scan goes on (the capture keeps its
            // keyframes on the phone: ScanCaptureQueueTests), and the page opens once the scan has stopped.
            yield return LoadPhone(true, default, ScanTestScene.TestServer);
            ScanApp app = ScanTestScene.App();
            app.SetPhaseForTests("Recording");
            app.UnauthorizedForTests();
            yield return Until(() => app.SignInAtStopForTests, 2f, "the sign-in asked for at Stop");
            Assert.AreEqual("Main", app.Page, "no page over the camera view");
            Assert.IsFalse(app.Panel.CardVisible);
            Assert.IsTrue(app.Dock.Visible);
            StringAssert.StartsWith("● REC", app.Dock.ChipBadge, "the scan goes on");
            Assert.AreEqual(ScanApp.SignInAtStopLine(0), app.Dock.ChipLine, "the chip asks for the sign-in");
            Assert.IsTrue(app.Dock.MessageShown);
            Assert.AreEqual(ScanApp.SignInAtStopNotice, app.Dock.MessageText, "and the message under it says what happens");
            Rect screen = ScanTestScene.ScreenOf(app.Panel.Canvas);
            Assert.IsTrue(Within(ScanTestScene.ScreenRect((RectTransform)app.Dock.Chip.transform), screen), "the chip is wholly on the screen");

            // Another 401 meanwhile: still no page.
            app.UnauthorizedForTests();
            yield return new WaitForSecondsRealtime(0.3f);
            Assert.AreEqual("Main", app.Page);

            // Stop: the sign-in page opens, with a code to approve.
            app.SetPhaseForTests("Finalizing");
            Assert.AreEqual("Account", app.Page, "the sign-in page opens once the scan has stopped");
            Assert.IsTrue(app.Panel.CardVisible, "and fills the screen now");
            Assert.IsFalse(app.Dock.Visible);
            Assert.IsFalse(app.SignInAtStopForTests, "it is asked for once");
            yield return Until(() => app.Account.SignIn.State == DeviceSignInState.ShowingCode, 5f, "the code");
            Assert.AreEqual("WDJB-MJHT", app.AccountPage.CodeText.text);
        }

        /// U-06 of the 2026-12-02 iOS review: the sign-in page opens the address with the code in it in the phone's browser,
        /// and keeps polling while the browser has the screen. The address is the CI Portal's verification_uri_complete
        /// since the sign-in moved to the Portal (LOGIN-01).
        [UnityTest]
        public IEnumerator TheSignInPage_OpensTheAddressInThePhonesBrowser_AndIsSignedInOnReturn()
        {
            var opened = new List<string>();
            AccountPage.OpenUrlForTests = opened.Add;
            try
            {
                yield return LoadPhone(true, default, ScanTestScene.TestServer);
                ScanApp app = ScanTestScene.App();
                FakePortal portal = ScanTestScene.Portal;
                yield return Tap("Settings");
                yield return Tap("Account");
                yield return Until(() => app.Account.SignIn.State == DeviceSignInState.ShowingCode, 5f, "the code");
                // The sign-in contract's name for it on every phone (LOGIN-01); "Open in Safari" or "Open link" until 2026-12-05.
                const string label = "Open sign-in page";
                Button open = ScanTestScene.FindButton(AccountPage.OpenInBrowserName);
                Assert.IsNotNull(open, "the open button shows with the code");
                IconButton openButton = open.GetComponent<IconButton>();
                Assert.AreEqual(label, openButton.Label.text);
                // In the page's third column a phone held upright gives it two lines, until core's page gives it a row of its
                // own (proposals patch, part 1): no word broken in two, and nothing cut off.
                foreach (string word in label.Split(' ')) Assert.IsTrue(openButton.FitsOnOneLine(word), "\"" + word + "\" broken in two");
                ScanTestScene.AssertAllShown(openButton.Label);
                StringAssert.StartsWith("Tap " + label + " to approve on this device", app.AccountPage.AddressText.text);
                Rect screen = ScanTestScene.ScreenOf(app.Panel.Canvas);
                Graphic[] parts = { app.AccountPage.CodeText, app.AccountPage.QrImage, app.AccountPage.AddressText, app.AccountPage.UriText, app.AccountPage.StatusText };
                foreach (Graphic part in parts)
                    Assert.IsTrue(Within(ScanTestScene.ScreenRect(part.rectTransform), screen), part.name + " is not wholly on the screen");

                yield return Tap(AccountPage.OpenInBrowserName);
                CollectionAssert.AreEqual(new[] { ScanTestScene.TestPortal + "/device?user_code=WDJBMJHT" }, opened, "the Portal's address with the code");
                Assert.AreEqual("Account", app.Page, "the page stays, and polls, while the browser has the screen");
                portal.Approve();
                yield return Until(() => app.Account.SignIn.State == DeviceSignInState.SignedIn, 5f, "the sign-in, once approved");
                Assert.IsNull(ScanTestScene.FindButton(AccountPage.OpenInBrowserName), "signed in: nothing to open");
                Assert.IsNotNull(ScanTestScene.FindButton(AccountPage.SignOutName), "Sign out in its place");
            }
            finally
            {
                AccountPage.OpenUrlForTests = null;
            }
        }

        [UnityTest]
        public IEnumerator ASignInMadeWhileRecording_EndsTheAsk_AndStopOpensNoPage()
        {
            // The chip asks for the sign-in at Stop, and the person signs in now all the same (Settings > Companion Account):
            // the chip stops asking, and Stop opens no page.
            yield return LoadPhone(true, default, ScanTestScene.TestServer);
            ScanApp app = ScanTestScene.App();
            FakePortal portal = ScanTestScene.Portal;
            app.SetPhaseForTests("Recording");
            app.UnauthorizedForTests();
            yield return Until(() => app.SignInAtStopForTests, 2f, "the sign-in asked for at Stop");

            yield return Tap("Settings");
            yield return Tap("Account");
            Assert.AreEqual("Account", app.Page, "the person's own choice opens the page while the scan records");
            yield return Until(() => app.Account.SignIn.State == DeviceSignInState.ShowingCode, 5f, "the code");
            portal.Approve();
            yield return Until(() => app.Account.SignIn.State == DeviceSignInState.SignedIn, 5f, "the approved sign-in");
            Assert.IsFalse(app.SignInAtStopForTests, "nothing is left to ask at Stop");
            yield return Tap(AccountPage.CancelName);
            yield return Tap("Back");
            Assert.AreEqual("Main", app.Page);
            Assert.AreNotEqual(ScanApp.SignInAtStopLine(0), app.Dock.ChipLine, "the chip no longer asks");

            app.SetPhaseForTests("Finalizing");
            yield return null;
            Assert.AreEqual("Main", app.Page, "Stop opens no page");
        }

        [UnityTest]
        public IEnumerator TheDock_FollowsTheScreen_WhenThePhoneTurns()
        {
            yield return LoadPhone(true);
            ScanApp app = ScanTestScene.App();
            float dp = app.Panel.ScreenArea.PixelsPerDp;
            float upright = ScanTestScene.ScreenRect(app.Dock.Bar).width / dp;

            // The phone turns sideways: its camera's screen is landscape now.
            Camera camera = CompanionRig.Instance.Camera;
            var sideways = new RenderTexture(_phone.LongSide, _phone.ShortSide, 24) { name = "Screen for tests, turned" };
            _made.Add(sideways);
            camera.targetTexture = sideways;
            yield return null;
            yield return null;
            Assert.IsFalse(app.Panel.ScreenArea.Portrait);
            Rect screen = ScanTestScene.ScreenOf(app.Panel.Canvas);
            Rect bar = ScanTestScene.ScreenRect(app.Dock.Bar);
            Assert.AreEqual(ScanPhoneDock.Margin * dp, bar.yMin - screen.yMin, 1f, "the bar stays on the lower edge");
            Assert.AreEqual(screen.center.x, bar.center.x, 1f, "centred");
            Assert.Greater(bar.width / dp, upright, "and grows to its full width (" + upright.ToString("0") + " dp upright)");
            yield return Tap("Settings");
            Assert.IsNotNull(ScanTestScene.FindButton("Back"), "taps still land after the turn");
            Rect card = ScanTestScene.ScreenRect(app.Panel.Card);
            Assert.AreEqual(PanelStyle.Screen.MaxWidth, card.width / dp, 1f, "the page is as wide as it reads well");
        }
    }
}

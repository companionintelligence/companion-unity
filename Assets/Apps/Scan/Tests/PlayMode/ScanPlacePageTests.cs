using System.Collections;
using Companion.Capture;
using Companion.Core.Devices;
using Companion.Core.Settings;
using Companion.Core.UI;
using Companion.Perception;
using NUnit.Framework;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace Companion.Apps.Scan.Tests.PlayMode
{
    /// <summary>
    /// The Place page on a Quest 3's hand panel (G20 and G30 of the Unity Scan review): the Scan server's Places to choose
    /// from, the choice kept for that server and taken by a scan at its Start, and where the last scan uploaded from here
    /// is on Earth, with the map editor's address. The tests answer for the server (ScanApp.PlacesForTests and
    /// GeoPoseForTests), so no request leaves the Editor; the Places and the coordinates are made up. A PICO 4 Pro, which
    /// sends no scans, shows the page with no Place to pick. Like the other scene tests it runs on the input test
    /// fixture's own devices.
    /// </summary>
    public class ScanPlacePageTests : InputTestFixture
    {
        /// Three Places as `GET /projects` lists them, the last changed first: one more than the page shows at once.
        private const string ThreePlaces =
            "[{\"projectId\":\"proj-1\",\"name\":\"Kitchen\",\"updatedAt\":3}," +
            "{\"projectId\":\"proj-2\",\"name\":\"Hall\",\"updatedAt\":2}," +
            "{\"projectId\":\"proj-3\",\"name\":\"Office\",\"updatedAt\":1}]";

        /// The geo-pose route's answer for a scan on the map, read from its Place's georeference.
        private const string PlacedPose =
            "{\"scanId\":\"scan-test\",\"filename\":\"scan-test.glb\",\"name\":\"scan-test\",\"revision\":0," +
            "\"pose\":{\"lat\":10.25,\"lng\":-20.5,\"height\":null,\"headingDeg\":87.5,\"accuracyM\":3,\"headingAccuracyDeg\":null," +
            "\"source\":\"georeference\",\"registered\":true,\"distanceM\":4},\"poseProblem\":null}";

        /// Its answer for a scan nothing has placed yet.
        private const string OnTheGrid =
            "{\"scanId\":\"scan-test\",\"filename\":\"scan-test.glb\",\"pose\":null," +
            "\"poseProblem\":{\"reason\":\"on-grid\",\"message\":\"This scan stands on the grid: nothing has said where it is yet.\"}}";

        private const string OtherServer = "https://other.example.org";

        public override void TearDown()
        {
            ScanTestScene.Unload();
            base.TearDown();
        }

        private static IEnumerator LoadQuest(string scanServer = ScanTestScene.TestServer)
        {
            // The test's own settings alone: no address from this machine's environment.
            ConfigOverrides.EnvironmentReader = _ => null;
            yield return ScanTestScene.Load(CompanionDevice.Quest3, scanServer);
            yield return ScanTestScene.WaitForButton("Settings");
        }

        private static void Press(string name)
        {
            Button button = ScanTestScene.FindButton(name);
            Assert.IsNotNull(button, "no " + name + " button on this page");
            Assert.IsTrue(button.IsInteractable(), name + " cannot be pressed");
            button.onClick.Invoke();
        }

        /// A Place's row on the page, by its button's name ("Place 1" at the top), or null while it is not shown.
        private static IconButton Row(string name)
        {
            Button button = ScanTestScene.FindButton(name);
            return button != null ? button.GetComponent<IconButton>() : null;
        }

        private static string Body(ScanApp app) => app.Panel.Body.text;

        [UnityTest]
        public IEnumerator SettingsPlace_ListsTheServersPlaces_AndKeepsTheChoice_ForThatServerOnly()
        {
            yield return LoadQuest();
            ScanApp app = ScanTestScene.App();
            Assert.AreEqual(ScanTestScene.TestServer, app.ScanServerForTests);
            Press("Settings");
            Press("Place");
            Assert.AreEqual("Place", app.Page, "Settings' Place opens the page");
            Assert.AreEqual("Place", app.Panel.Title.text);
            StringAssert.StartsWith("Your scans go to no Place.", Body(app), "none chosen yet");
            Assert.IsNull(ScanTestScene.FindButton("Place 1"), "no rows until the server has listed its Places");

            app.PlacesForTests(ThreePlaces);
            Assert.AreEqual("Kitchen", Row("Place 1").Label.text, "the server's first, at the top");
            Assert.AreEqual("Hall", Row("Place 2").Label.text);
            StringAssert.Contains("Pick a Place below, or More for the others (1–2 of 3).", Body(app));
            ScanTestScene.AssertAllShown(app.Panel.Body);

            Press("MorePlaces");
            Assert.AreEqual("Office", Row("Place 1").Label.text);
            Assert.IsNull(ScanTestScene.FindButton("Place 2"), "the last page has one Place");
            StringAssert.Contains("(3 of 3)", Body(app));
            Press("Place 1");
            Assert.AreEqual("proj-3", ScanPlaceMemory.For(ScanTestScene.TestServer).ProjectId, "kept for this Scan server");
            Assert.IsNull(ScanPlaceMemory.For(OtherServer), "and no other");
            StringAssert.StartsWith("Your scans go to Office.", Body(app));
            Assert.AreEqual(UiIcon.Check, Row("Place 1").IconId, "the chosen Place is ticked");

            Press("MorePlaces");
            Assert.AreEqual("Kitchen", Row("Place 1").Label.text, "More comes round to the first Places");
            Assert.AreEqual(UiIcon.Room, Row("Place 1").IconId);
            Assert.AreEqual(UiIcon.Room, Row("Place 2").IconId);

            Press("Back");
            Assert.AreEqual("Settings", app.Page, "Back returns to Settings");
            Press("Place");
            StringAssert.StartsWith("Your scans go to Office.", Body(app), "kept while the page was closed");
            Press("NoPlace");
            Assert.IsNull(ScanPlaceMemory.For(ScanTestScene.TestServer), "No Place forgets the server's choice");
            StringAssert.StartsWith("Your scans go to no Place.", Body(app));
        }

        [UnityTest]
        public IEnumerator WithNoScanServer_ThePageSaysSo_AndOffersNoPlaces()
        {
            yield return LoadQuest(null);
            ScanApp app = ScanTestScene.App();
            Assert.IsNull(app.ScanServerForTests, "the test has no Scan server");
            Press("Settings");
            Press("Place");
            Assert.AreEqual("No Scan server is set: type its address in Settings, or sign in to your Companion Account.", Body(app));
            Assert.IsFalse(ScanTestScene.FindButton("NoPlace").interactable, "nothing to choose for");
            Assert.IsFalse(ScanTestScene.FindButton("MorePlaces").interactable);
            Assert.IsNull(ScanTestScene.FindButton("Place 1"));
            ScanTestScene.AssertAllShown(app.Panel.Body);
        }

        [UnityTest]
        public IEnumerator OnAHeadsetThatSendsNothing_ThePageSaysSo_AndOffersNoPlaces()
        {
            // The PICO 4 Pro gives apps no camera frames, so its scans stay on the headset (ScanApp.PosesOnly). In the Editor
            // every device gets placeholder frames to send: without them the app is as it is on the headset.
            ConfigOverrides.EnvironmentReader = _ => null;
            yield return ScanTestScene.Load(CompanionDevice.Pico4Pro, ScanTestScene.TestServer);
            yield return ScanTestScene.WaitForButton("Settings");
            ScanApp app = ScanTestScene.App();
            app.Capture.placeholderFrames = false;
            // A Place kept for the address from before: this headset sends nothing there.
            ScanPlaceMemory.Set(ScanTestScene.TestServer, new ScanPlace("proj-2", "Hall"));
            Press("Settings");
            Press("Place");
            Assert.AreEqual("Place", app.Page, "Settings' Place opens the page");
            Assert.AreEqual(ScanApp.NoScansSentPlaceLine, Body(app));
            app.PlacesForTests(ThreePlaces);
            Assert.AreEqual(ScanApp.NoScansSentPlaceLine, Body(app), "the server's Places change nothing");
            Assert.IsNull(ScanTestScene.FindButton("Place 1"), "no Place to pick");
            Assert.IsFalse(ScanTestScene.FindButton("NoPlace").interactable);
            Assert.IsFalse(ScanTestScene.FindButton("MorePlaces").interactable);
            ScanTestScene.AssertAllShown(app.Panel.Body);
            app.TakePlaceForScanForTests();
            Assert.IsNull(app.Pinner.ProjectId, "a scan kept on the headset names no Place");
            Press("Back");
            Assert.AreEqual("Settings", app.Page);
        }

        [UnityTest]
        public IEnumerator AScan_TakesItsServersPlace_AtStart_AndKeepsIt_WhileAnotherIsChosen()
        {
            yield return LoadQuest();
            ScanApp app = ScanTestScene.App();
            app.TakePlaceForScanForTests();
            Assert.IsNull(app.Pinner.ProjectId, "no Place chosen: the sidecar's projectId is null, as the Scan contract has it");

            Press("Settings");
            Press("Place");
            app.PlacesForTests(ThreePlaces);
            Press("Place 2");
            app.TakePlaceForScanForTests();
            Assert.AreEqual("proj-2", app.Pinner.ProjectId, "the scan's sidecar names the Place chosen for its server");

            app.SetPhaseForTests("Recording");
            Press("Place 1");
            Assert.AreEqual("proj-2", app.Pinner.ProjectId, "a scan under way keeps the Place it started with");
            Assert.AreEqual("proj-1", ScanPlaceMemory.For(ScanTestScene.TestServer).ProjectId, "the next one goes to the new choice");
            StringAssert.StartsWith("Your scans go to Kitchen.", Body(app));
            StringAssert.Contains("The scan under way keeps Hall.", Body(app));
            ScanTestScene.AssertAllShown(app.Panel.Body);

            Press("Place 2");
            StringAssert.DoesNotContain("under way", Body(app), "said only while the two differ");
            app.SetPhaseForTests(null);
            Press("NoPlace");
            app.TakePlaceForScanForTests();
            Assert.IsNull(app.Pinner.ProjectId, "No Place: the next scan names none");
        }

        [UnityTest]
        public IEnumerator TheLastScan_IsShownOnEarth_FromTrueNorth_WithTheMapEditorsAddress()
        {
            yield return LoadQuest();
            ScanApp app = ScanTestScene.App();
            Press("Settings");
            Press("Place");
            app.PlacesForTests(ThreePlaces);
            Press("Place 2");
            StringAssert.Contains("Once a scan is uploaded, where it is on the map shows here.", Body(app));
            StringAssert.Contains("Map editor: " + ScanTestScene.TestServer + "/editor?world=project-proj-2", Body(app),
                                  "until a scan is uploaded, the chosen Place's map");

            // A scan of Hall, uploaded; while it is still being saved, Kitchen is chosen for the next one. The page's text is
            // then at its longest (G30 adds its two lines to G20's), and must still be whole on the hand panel.
            app.TakePlaceForScanForTests();
            app.Pinner.ExportForTests(DetectionPinner.ExportStep.Uploaded, "uploaded", "scan-test.glb");
            app.SetPhaseForTests("Finalizing");
            Press("Place 1");
            Assert.AreEqual("project-proj-2", app.LastScanWorldForTests, "the pose is asked of the world the server filed the scan in");
            StringAssert.Contains("Finding your last scan on the map…", Body(app));
            app.GeoPoseForTests(PlacedPose);
            StringAssert.Contains("Your last scan is at 10.25000° N, 20.50000° W, facing 88° from true north, ± 3 m.", Body(app));
            StringAssert.Contains("Map editor: " + ScanTestScene.TestServer + "/editor?world=project-proj-2", Body(app),
                                  "the last scan's map, not the new choice's");
            StringAssert.Contains("The scan under way keeps Hall.", Body(app));
            ScanTestScene.AssertAllShown(app.Panel.Body);

            app.GeoPoseForTests(OnTheGrid);
            StringAssert.Contains("Your last scan is not placed on the map yet.", Body(app));
            StringAssert.Contains("Map editor: ", Body(app), "where to place it");

            app.PlacesForTests("{\"error\":\"Unauthorized\"}", 401);
            app.GeoPoseForTests("{\"error\":\"Unauthorized\"}", 401);
            StringAssert.Contains("Sign in to your Companion Account to list this Scan server's Places.", Body(app));
            StringAssert.Contains("Sign in to your Companion Account to see where your last scan is on the map.", Body(app));
            ScanTestScene.AssertAllShown(app.Panel.Body);

            app.GeoPoseForTests("{\"error\":\"Scan not found in this Place.\"}", 404);
            StringAssert.Contains("This Scan server's map does not have your last scan.", Body(app));
        }
    }
}

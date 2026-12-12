using System.Collections.Generic;
using System.Linq;
using Companion.Capture;
using Companion.Core.Devices;
using Companion.Core.Settings;
using NUnit.Framework;

namespace Companion.Apps.Scan.Tests
{
    /// The consent's words on each device, held to what that device's scan sends (its CaptureProfile), and the yes kept for
    /// one version of them. Version 2 asked every device, iPhones included, about "the headset", Space Setup and the
    /// headset's depth sensing, and said depth images were not sent, which the Quest 3 and the Aura send (review of the iOS
    /// clients, 2026-12-02). Version 4 tells an iPhone of its temperature, and one with LiDAR of its depth images and room
    /// mesh, which it sends from then on. Each test keeps its settings in memory, never in the Editor's PlayerPrefs.
    public class ScanConsentTests
    {
        private const string Server = "https://scan.example.org:5173";
        /// Where the answer is kept on a device: renaming it would forget every answer, withdrawals included.
        private const string Key = "Companion.Scan.Consent";

        private MemorySettingsStore _settings;

        [SetUp]
        public void SetUp()
        {
            _settings = new MemorySettingsStore();
            ConfigOverrides.Store = _settings;
        }

        [TearDown]
        public void TearDown()
        {
            ConfigOverrides.ResetToDefaults();
        }

        private static string Text(ScanConsent.Words words) =>
            string.Join("\n", new[] { words.Title, words.Line }.Concat(words.Details));

        [Test]
        public void OnAnIPhone_ThePhoneIsNamed_WithItsFlatSurfaces_AndNoDepth()
        {
            // These are version 4's words for an iPhone without LiDAR: changing them asks everyone again, so CopyVersion
            // goes up with them.
            Assert.AreEqual(4, ScanConsent.CopyVersion);
            ScanConsent.Words words = ScanConsent.For("ios", sendsFrames: true);
            Assert.AreSame(words, ScanConsent.For(CaptureProfile.ForDeviceId("ios", DeviceSensing.None), sendsFrames: true),
                           "an iPhone whose AR runtime measures nothing besides the camera");
            Assert.AreEqual("Send camera frames and the room?", words.Title);
            Assert.AreEqual("While you scan, sends camera photos, where the phone was and the room's layout to your Scan server, " +
                            "to build a 3D model and a map of the room. Turn it off any time.", words.Line);
            CollectionAssert.AreEqual(new[]
            {
                "Photos can show people, screens and papers in the room.",
                "The room's layout is the flat surfaces the phone finds: floor, walls and tables.",
                "No depth images are sent.",
                // DeviceStatus reads iOS's thermal state since version 4 (the profile's ThermalState), so an iPhone sends its
                // temperature too.
                "Device details go with each scan: the model, software versions, battery and temperature. Nothing names you.",
                // The withdrawal's promise is version 2's, word for word.
                "It all goes only to your Scan server. Withdrawing stops sending at once and deletes this scan's frames and model there.",
                "Earlier scans stay on your server until deleted.",
            }, words.Details);
        }

        [Test]
        public void OnAnIPhoneWithLidar_TheWordsSayItsDepthImagesAndRoomMeshGo()
        {
            CaptureProfile lidar = CaptureProfile.ForDeviceId("ios", new DeviceSensing(sceneDepth: true, meshing: true));
            ScanConsent.Words words = ScanConsent.For(lidar, sendsFrames: true);
            StringAssert.Contains("where the phone was", words.Line);
            CollectionAssert.AreEqual(new[]
            {
                "Photos can show people, screens and papers in the room.",
                "The room's layout is the flat surfaces the phone finds (floor, walls and tables) and the room mesh its LiDAR scanner builds.",
                "Depth images from the phone's LiDAR scanner go with the photos.",
                "Device details go with each scan: the model, software versions, battery and temperature. Nothing names you.",
                "It all goes only to your Scan server. Withdrawing stops sending at once and deletes this scan's frames and model there.",
                "Earlier scans stay on your server until deleted.",
            }, words.Details);

            // Each is said only where the runtime gives it.
            ScanConsent.Words depthOnly = ScanConsent.For(CaptureProfile.ForDeviceId("ios", new DeviceSensing(true, false)), true);
            CollectionAssert.Contains(depthOnly.Details, "Depth images from the phone's LiDAR scanner go with the photos.");
            StringAssert.DoesNotContain("room mesh", Text(depthOnly));
            ScanConsent.Words meshOnly = ScanConsent.For(CaptureProfile.ForDeviceId("ios", new DeviceSensing(false, true)), true);
            CollectionAssert.Contains(meshOnly.Details, "No depth images are sent.");
            StringAssert.Contains("the room mesh its LiDAR scanner builds", Text(meshOnly));
        }

        /// Every device that sends camera frames is asked about what its own capture sends: the phone or the headset that
        /// was moved, Space Setup only where the profile asks for USE_SCENE, a room mesh exactly where the app records one
        /// (CaptureProfile.RoomMesh: Space Setup's on Quest 3, ARKit's on an iPhone with LiDAR), depth images exactly where
        /// the keyframes carry them (EnvironmentDepth, SendsArDepth), and the temperature exactly where DeviceStatus reads
        /// it (ThermalState). A device with no camera frames is told that nothing is sent, though DeviceStatus may read its
        /// temperature (the PICO 4 Pro's stays on the headset). An iPhone is asked as it is without LiDAR and with it.
        [Test]
        public void EachDevice_IsAskedAboutWhatItsCaptureSends()
        {
            ScanConsent.Words anyDevice = ScanConsent.For("editor", sendsFrames: true);
            var profiles = new List<KeyValuePair<DeviceTraits, CaptureProfile>>();
            foreach (CompanionDevice device in DeviceCatalog.BuildDevices)
            {
                // The macOS build is the session viewer: it scans nothing, so it asks nothing.
                if (device == CompanionDevice.MacOS) continue;
                DeviceTraits traits = DeviceCatalog.Traits(device);
                profiles.Add(new KeyValuePair<DeviceTraits, CaptureProfile>(traits, CaptureProfile.ForDeviceId(traits.Id)));
                if (device == CompanionDevice.IPhone)
                {
                    profiles.Add(new KeyValuePair<DeviceTraits, CaptureProfile>(traits, CaptureProfile.ForDeviceId(traits.Id, new DeviceSensing(true, true))));
                }
            }
            foreach (KeyValuePair<DeviceTraits, CaptureProfile> pair in profiles)
            {
                DeviceTraits traits = pair.Key;
                CaptureProfile profile = pair.Value;
                ScanConsent.Words words = ScanConsent.For(profile, profile.UploadsKeyframes);
                string text = Text(words);
                string what = traits.DisplayName + " (" + profile.Sensing + "):\n" + text;

                if (!profile.UploadsKeyframes)
                {
                    StringAssert.EndsWith("Nothing is sent.", words.Line, what);
                    CollectionAssert.IsEmpty(words.Details, what);
                    continue;
                }
                Assert.AreNotSame(anyDevice, words, what + "\nhas no words of its own");
                StringAssert.StartsWith("While you scan, sends camera photos, ", words.Line, what);

                bool phone = profile.Pose == PoseSourceKind.ArCamera;
                Assert.AreEqual(phone, text.Contains("where the phone was"), what);
                Assert.AreEqual(phone, !text.Contains("headset") && !text.Contains("glasses"), what);

                Assert.AreEqual(profile.ScenePermissions.Contains(CaptureProfile.MetaUseScene), text.Contains("Space Setup"), what);
                Assert.AreEqual(profile.RoomMesh, text.Contains("room mesh"), what);

                bool depth = profile.EnvironmentDepth || profile.SendsArDepth;
                Assert.AreEqual(depth, text.Contains("depth images go with the photos") || text.Contains("Depth images from the"), what);
                Assert.AreEqual(!depth, words.Details.Contains("No depth images are sent."), what);
                StringAssert.DoesNotContain("depth images are not sent", text, what + "\nversion 2's words, false where depth is sent");
                // LiDAR is named where the AR runtime said the phone has it: Quest 3's room mesh is Space Setup's.
                Assert.AreEqual(profile.Sensing.SceneDepth || profile.Sensing.Meshing, text.Contains("LiDAR"), what);

                Assert.AreEqual(profile.ThermalState, text.Contains("temperature"), what);
            }
        }

        /// On /detect the keyframe photos the detector looks at go to the detection service, which the yes kept for the Scan
        /// server never named (review of #44, 2026-12-02). The words say so in place of "It all goes only to your Scan
        /// server", and the rest of them are /infer's. The /infer words stay as they are, so no yes to them is asked for
        /// again.
        [Test]
        public void OnDetect_TheWordsSayThePhotosGoToTheDetectionService_AndTheRestAsOnInfer()
        {
            const string onlyToYourServer = "It all goes only to your Scan server. Withdrawing stops sending at once and deletes this scan's frames and model there.";
            const string alsoToDetection = "Photos also go to the detection service below, to find things in them; the rest goes only to your Scan server. " +
                                           "Withdrawing stops sending at once and deletes this scan's frames and model on your Scan server, but nothing at " +
                                           "the detection service.";
            foreach (string device in new[] { "quest3", "aura", "android", "ios", "editor" })
            {
                ScanConsent.Words infer = ScanConsent.For(device, sendsFrames: true);
                ScanConsent.Words detect = ScanConsent.For(device, sendsFrames: true, detect: true);
                Assert.AreEqual(infer.Title, detect.Title, device);
                Assert.AreEqual(infer.Line, detect.Line, device);
                CollectionAssert.Contains(infer.Details, onlyToYourServer, device + " on /infer");
                CollectionAssert.AreEqual(infer.Details.Select(d => d == onlyToYourServer ? alsoToDetection : d).ToList(), detect.Details, device);
                StringAssert.DoesNotContain("It all goes only to your Scan server", Text(detect), device + " on /detect");
                Assert.AreSame(infer, ScanConsent.For(device, sendsFrames: true, detect: false), device + ": /infer's words are the same words");
                Assert.AreSame(infer, ScanConsent.For(CaptureProfile.ForDeviceId(device), sendsFrames: true), device + ": by its id or its profile");
            }
            // An iPhone with LiDAR: its own words, with the same sentence in place of the other.
            CaptureProfile lidar = CaptureProfile.ForDeviceId("ios", new DeviceSensing(sceneDepth: true, meshing: true));
            ScanConsent.Words lidarInfer = ScanConsent.For(lidar, sendsFrames: true);
            ScanConsent.Words lidarDetect = ScanConsent.For(lidar, sendsFrames: true, detect: true);
            CollectionAssert.AreEqual(lidarInfer.Details.Select(d => d == onlyToYourServer ? alsoToDetection : d).ToList(), lidarDetect.Details);
            StringAssert.Contains("the room mesh its LiDAR scanner builds", Text(lidarDetect));
            CollectionAssert.Contains(lidarDetect.Details, "Depth images from the phone's LiDAR scanner go with the photos.");
            // A device that gives no camera frames sends nothing anywhere, whichever service tags.
            Assert.AreSame(ScanConsent.For("pico4pro", sendsFrames: false), ScanConsent.For("pico4pro", sendsFrames: false, detect: true));
        }

        /// The version a scan's extras record says which words the yes was to: a scan on /detect records its own.
        [Test]
        public void TheRecordedVersion_IsCopyVersion_AndSaysDetectOnDetect()
        {
            Assert.AreEqual("4", ScanConsent.RecordVersion(detect: false));
            Assert.AreEqual("4+detect", ScanConsent.RecordVersion(detect: true));
        }

        [Test]
        public void TheQuest3AndTheAura_SayTheirDepthImagesGoWithThePhotos()
        {
            CollectionAssert.Contains(ScanConsent.For("quest3", sendsFrames: true).Details, "Depth images from the headset's depth sensing go with the photos.");
            CollectionAssert.Contains(ScanConsent.For("aura", sendsFrames: true).Details, "Depth images from the glasses' depth sensing go with the photos.");
            StringAssert.Contains("where the glasses were", ScanConsent.For("aura", sendsFrames: true).Line, "the Aura is glasses, not a headset");
        }

        [Test]
        public void AYesToVersion3_IsAskedAgain_AndAYesNow_IsForVersion4()
        {
            // As a device that agreed to version 3's words for this server keeps it: an iPhone told it sent no temperature.
            _settings.SetString(Key, "granted|2026-12-02T18:00:00.0000000Z|3|" + Server);
            Assert.IsFalse(ScanConsent.IsGranted(Server), "a yes to version 3's words is not a yes to these");
            Assert.IsFalse(ScanConsent.TryGetGrant(Server, out string none));
            Assert.IsNull(none);

            ScanConsent.Grant(Server);
            string[] stored = _settings.GetString(Key).Split('|');
            Assert.AreEqual(4, stored.Length, string.Join("|", stored));
            Assert.AreEqual("granted", stored[0]);
            Assert.AreEqual("4", stored[2], "the yes is for version 4's words");
            Assert.AreEqual(Server, stored[3]);
            Assert.Greater(_settings.Saves, 0, "saved at once");
            Assert.IsTrue(ScanConsent.TryGetGrant(Server, out string agreedAt));
            Assert.AreEqual(stored[1], agreedAt);
            Assert.IsFalse(ScanConsent.IsGranted("https://other.example.org:5173"), "a yes for one server is not a yes for another");
        }

        private const string Other = "https://other.example.org:5173";

        [Test]
        public void AWithdraw_HoldsTheServerItNames_UntilScanningIsAllowedForItAgain()
        {
            ScanConsent.Grant(Server);
            ScanConsent.Withdraw(Server);
            Assert.IsTrue(ScanConsent.IsHeld(Server));
            Assert.IsFalse(ScanConsent.IsGranted(Server), "and the next Start asks again");

            ScanConsent.Grant(Other);
            Assert.IsTrue(ScanConsent.IsHeld(Server), "allowing another server releases nothing");
            Assert.IsFalse(ScanConsent.IsHeld(Other));

            ScanConsent.Grant(Server);
            Assert.IsFalse(ScanConsent.IsHeld(Server));
        }

        [Test]
        public void ChangingTheServer_HoldsNothing()
        {
            ScanConsent.Grant(Server);
            ScanConsent.Grant(Other);

            Assert.IsFalse(ScanConsent.IsHeld(Server), "nobody withdrew from it, whatever server the one answer names now");
            Assert.IsFalse(ScanConsent.IsHeld(Other));
        }

        [Test]
        public void CallingOffAScanStillStarting_AsksAgain_AndHoldsNothing()
        {
            ScanConsent.Grant(Server);
            ScanConsent.WithdrawNewScan(Server);

            Assert.IsFalse(ScanConsent.IsGranted(Server), "the next Start asks again");
            Assert.IsFalse(ScanConsent.IsHeld(Server), "what an earlier scan has waiting is still sent");
        }

        [Test]
        public void CallingOffAScan_HoldsAgainTheServerItsAllowReleased()
        {
            ScanConsent.Withdraw(Server);
            ScanConsent.Grant(Server);
            Assert.IsFalse(ScanConsent.IsHeld(Server), "allowed again");

            // Kept in the settings, so the app may have restarted since the Allow.
            ScanConsent.WithdrawNewScan(Other);
            Assert.IsFalse(ScanConsent.IsHeld(Server), "a start on another server");
            Assert.IsFalse(ScanConsent.IsHeld(Other));
            ScanConsent.WithdrawNewScan(Server);

            Assert.IsTrue(ScanConsent.IsHeld(Server), "no scan recorded under that Allow");
        }

        [Test]
        public void AnAllowAScanHasRecordedUnder_IsNotUndone()
        {
            ScanConsent.Withdraw(Server);
            ScanConsent.Grant(Server);
            ScanConsent.Recorded(Server);
            ScanConsent.WithdrawNewScan(Server);

            Assert.IsFalse(ScanConsent.IsHeld(Server));
        }

        [Test]
        public void AWithdrawalAnEarlierVersionKept_HoldsItsServer_AlsoAfterLaterAnswers()
        {
            // An earlier version kept the one answer alone.
            _settings.SetString(Key, "withdrawn|2026-12-01T10:00:00.0000000Z|3|" + Server);
            Assert.IsTrue(ScanConsent.IsHeld(Server));

            // Each of these writes the one answer over.
            ScanConsent.WithdrawNewScan(Other);
            Assert.IsTrue(ScanConsent.IsHeld(Server));
            ScanConsent.Grant(Other);
            Assert.IsTrue(ScanConsent.IsHeld(Server));
            ScanConsent.Withdraw(Other);
            Assert.IsTrue(ScanConsent.IsHeld(Server));
            Assert.IsTrue(ScanConsent.IsHeld(Other));
        }

        /// The first answer after the update writes the one record over, whichever answer it is: the hold has to be kept by
        /// then.
        [TestCase("Grant")]
        [TestCase("Withdraw")]
        [TestCase("WithdrawNewScan")]
        public void AWithdrawalAnEarlierVersionKept_HoldsItsServer_WhicheverAnswerComesFirst(string answer)
        {
            _settings.SetString(Key, "withdrawn|2026-12-01T10:00:00.0000000Z|3|" + Server);

            if (answer == "Grant") ScanConsent.Grant(Other);
            else if (answer == "Withdraw") ScanConsent.Withdraw(Other);
            else ScanConsent.WithdrawNewScan(Other);

            Assert.IsTrue(ScanConsent.IsHeld(Server));
        }

        [Test]
        public void HoldingNoServer_DoesNothing()
        {
            ScanConsent.Hold(null);
            ScanConsent.Hold("");
            Assert.IsFalse(ScanConsent.IsHeld(null));
            Assert.IsFalse(ScanConsent.IsHeld(""));
            Assert.AreEqual(0, _settings.Count, "nothing is written");

            ScanConsent.Hold(Other);
            Assert.IsTrue(ScanConsent.IsHeld(Other));
            Assert.IsFalse(ScanConsent.IsHeld(Server));
        }
    }
}

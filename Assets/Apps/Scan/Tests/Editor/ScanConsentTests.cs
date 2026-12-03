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
    /// clients, 2026-12-02). Each test keeps its settings in memory, never in the Editor's PlayerPrefs.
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
            // These are version 3's words for an iPhone: changing them asks everyone again, so CopyVersion goes up with them.
            Assert.AreEqual(3, ScanConsent.CopyVersion);
            ScanConsent.Words words = ScanConsent.For("ios", sendsFrames: true);
            Assert.AreEqual("Send camera frames and the room?", words.Title);
            Assert.AreEqual("While you scan, sends camera photos, where the phone was and the room's layout to your Scan server, " +
                            "to build a 3D model and a map of the room. Turn it off any time.", words.Line);
            CollectionAssert.AreEqual(new[]
            {
                "Photos can show people, screens and papers in the room.",
                "The room's layout is the flat surfaces the phone finds: floor, walls and tables.",
                "No depth images are sent.",
                // DeviceStatus reads the thermal state on Android only: an iPhone sends its battery and no temperature.
                "Device details go with each scan: the model, software versions and battery. Nothing names you.",
                // The withdrawal's promise is version 2's, word for word.
                "It all goes only to your Scan server. Withdrawing stops sending at once and deletes this scan's frames and model there.",
                "Earlier scans stay on your server until deleted.",
            }, words.Details);
        }

        /// Every device that scans is asked about what its own capture sends: the phone or the headset that was moved,
        /// Space Setup and its room mesh only where the profile asks for USE_SCENE (the app adds the mesh manager on Quest
        /// only), depth images exactly where the keyframes carry them (EnvironmentDepth), and nothing sent where there are
        /// no camera frames.
        [Test]
        public void EachDevice_IsAskedAboutWhatItsCaptureSends()
        {
            ScanConsent.Words anyDevice = ScanConsent.For("editor", sendsFrames: true);
            foreach (CompanionDevice device in DeviceCatalog.BuildDevices)
            {
                // The macOS build is the session viewer: it scans nothing, so it asks nothing.
                if (device == CompanionDevice.MacOS) continue;
                DeviceTraits traits = DeviceCatalog.Traits(device);
                CaptureProfile profile = CaptureProfile.ForDeviceId(traits.Id);
                ScanConsent.Words words = ScanConsent.For(profile.DeviceId, profile.UploadsKeyframes);
                string text = Text(words);
                string what = traits.DisplayName + ":\n" + text;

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

                bool spaceSetup = profile.ScenePermissions.Contains(CaptureProfile.MetaUseScene);
                Assert.AreEqual(spaceSetup, text.Contains("Space Setup"), what);
                Assert.AreEqual(spaceSetup, text.Contains("room mesh"), what);

                Assert.AreEqual(profile.EnvironmentDepth, text.Contains("depth images go with the photos") ||
                                                          text.Contains("Depth images from the"), what);
                Assert.AreEqual(!profile.EnvironmentDepth, words.Details.Contains("No depth images are sent."), what);
                StringAssert.DoesNotContain("depth images are not sent", text, what + "\nversion 2's words, false where depth is sent");

                // The thermal state is read through Android's PowerManager (DeviceStatus), so every device but the iPhone
                // sends it.
                Assert.AreEqual(device != CompanionDevice.IPhone, text.Contains("temperature"), what);
            }
        }

        [Test]
        public void TheQuest3AndTheAura_SayTheirDepthImagesGoWithThePhotos()
        {
            CollectionAssert.Contains(ScanConsent.For("quest3", sendsFrames: true).Details, "Depth images from the headset's depth sensing go with the photos.");
            CollectionAssert.Contains(ScanConsent.For("aura", sendsFrames: true).Details, "Depth images from the glasses' depth sensing go with the photos.");
            StringAssert.Contains("where the glasses were", ScanConsent.For("aura", sendsFrames: true).Line, "the Aura is glasses, not a headset");
        }

        [Test]
        public void AYesToVersion2_IsAskedAgain_AndAYesNow_IsForVersion3()
        {
            // As a device that agreed to version 2's words for this server keeps it.
            _settings.SetString(Key, "granted|2026-12-02T18:00:00.0000000Z|2|" + Server);
            Assert.IsFalse(ScanConsent.IsGranted(Server), "a yes to version 2's words is not a yes to these");
            Assert.IsFalse(ScanConsent.TryGetGrant(Server, out string none));
            Assert.IsNull(none);

            ScanConsent.Grant(Server);
            string[] stored = _settings.GetString(Key).Split('|');
            Assert.AreEqual(4, stored.Length, string.Join("|", stored));
            Assert.AreEqual("granted", stored[0]);
            Assert.AreEqual("3", stored[2], "the yes is for version 3's words");
            Assert.AreEqual(Server, stored[3]);
            Assert.Greater(_settings.Saves, 0, "saved at once");
            Assert.IsTrue(ScanConsent.TryGetGrant(Server, out string agreedAt));
            Assert.AreEqual(stored[1], agreedAt);
            Assert.IsFalse(ScanConsent.IsGranted("https://other.example.org:5173"), "a yes for one server is not a yes for another");
        }
    }
}

// The Scan server's session contract, the frame sizes the web client uses, the device table, and the small JSON reader
// the core parses replies with.

using System.Collections.Generic;
using NUnit.Framework;

namespace Companion.Capture.Tests
{
    public class ScanServerTests
    {
        [Test]
        public void TheRoutes_AreTheServers()
        {
            Assert.AreEqual("/sessions", ScanServer.SessionsPath);
            Assert.AreEqual("/sessions/sess-1", ScanServer.SessionPath("sess-1"));
            Assert.AreEqual("/sessions/sess-1/keyframes", ScanServer.KeyframesPath("sess-1"));
            Assert.AreEqual("/sessions/sess-1/finalize", ScanServer.FinalizePath("sess-1"));
            Assert.AreEqual("/sessions/sess-1/keyframes/kf-00042.jpg", ScanServer.KeyframeImagePath("sess-1", 42));
        }

        [Test]
        public void ASessionId_IsEscapedInThePath()
        {
            Assert.AreEqual("/sessions/a%2Fb%20c", ScanServer.SessionPath("a/b c"));
            Assert.Throws<System.ArgumentException>(() => ScanServer.SessionPath(""));
        }

        [Test]
        public void FileNames_AreTheServersAndTheWebClients()
        {
            Assert.AreEqual("kf-00000.jpg", ScanServer.KeyframeFileName(0));
            Assert.AreEqual("kf-01999.jpg", ScanServer.KeyframeFileName(1999));
            Assert.AreEqual("kf-7.jpg", ScanServer.UploadFileName(7));
        }

        [TestCase("{\"sessionId\":\"sess-abc\",\"startedAt\":\"2026-11-25T00:00:00Z\",\"keyframeCount\":0}", "sess-abc")]
        [TestCase(" { \"keyframeCount\" : 0 , \"sessionId\" : \"s\\u002d1\" } ", "s-1")]
        public void ASessionReply_GivesItsId(string reply, string id)
        {
            Assert.IsTrue(ScanServer.TryParseSessionId(reply, out string sessionId));
            Assert.AreEqual(id, sessionId);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("<!doctype html><html>")]
        [TestCase("{\"sessionId\":\"\"}")]
        [TestCase("{\"sessionId\":42}")]
        [TestCase("[\"sessionId\"]")]
        [TestCase("{\"id\":\"sess-1\"}")]
        public void AReplyWithoutAnId_GivesNone(string reply)
        {
            Assert.IsFalse(ScanServer.TryParseSessionId(reply, out string sessionId));
            Assert.IsNull(sessionId);
        }
    }

    public class FrameSizeTests
    {
        [TestCase(1920, 1080, 1280, 720)]
        [TestCase(1080, 1920, 720, 1280)]
        [TestCase(1280, 960, 1280, 960)]
        [TestCase(640, 480, 640, 480)]
        [TestCase(1281, 721, 1280, 720)]
        [TestCase(4032, 3024, 1280, 960)]
        public void FitLongEdge_ScalesDownLikeTheWebClient(int width, int height, int expectedWidth, int expectedHeight)
        {
            FrameDimensions fitted = FrameSize.FitLongEdge(width, height);
            Assert.AreEqual(expectedWidth, fitted.Width);
            Assert.AreEqual(expectedHeight, fitted.Height);
        }

        [Test]
        public void TheWebClientsJpegSettings()
        {
            Assert.AreEqual(1280, FrameSize.MaxLongEdgePx);
            Assert.AreEqual(80, FrameSize.JpegQuality);
        }

        [Test]
        public void TheSmallestConfigurationThatReachesTheTarget_IsPicked()
        {
            var sizes = new List<FrameDimensions>
            {
                new FrameDimensions(640, 480), new FrameDimensions(1920, 1080), new FrameDimensions(1280, 720), new FrameDimensions(3840, 2160),
            };
            Assert.AreEqual(2, FrameSize.PickConfiguration(sizes));
            Assert.AreEqual(1, FrameSize.PickConfiguration(sizes, 1900));
        }

        [Test]
        public void WithNothingLargeEnough_TheLargestIsPicked()
        {
            var sizes = new List<FrameDimensions> { new FrameDimensions(640, 480), new FrameDimensions(800, 600), new FrameDimensions(0, 0) };
            Assert.AreEqual(1, FrameSize.PickConfiguration(sizes));
            Assert.AreEqual(-1, FrameSize.PickConfiguration(new List<FrameDimensions>()));
            Assert.AreEqual(-1, FrameSize.PickConfiguration(null));
        }

        // ARKit's video formats on a recent iPhone, each at 60 fps then 30 fps. Its default, the first, is the whole 4:3
        // sensor; 1920 x 1080 and 1280 x 720 are 16:9 crops of it.
        private static readonly List<FrameDimensions> ArKitFormats = new List<FrameDimensions>
        {
            new FrameDimensions(1920, 1440), new FrameDimensions(1920, 1440),
            new FrameDimensions(1920, 1080), new FrameDimensions(1920, 1080),
            new FrameDimensions(1280, 720), new FrameDimensions(1280, 720),
            new FrameDimensions(3840, 2880), new FrameDimensions(3840, 2880),
        };

        /// ARKit keeps the format it runs: the smallest 4:3 image that reaches 1280 is the 1920 x 1440 it starts with, so
        /// nothing switches and the keyframes see the whole sensor. The smallest of any aspect would be the 16:9 1280 x 720,
        /// which cuts off the top and bottom of the room (review 2026-12-02, U-07).
        [Test]
        public void OnArKit_TheWholeSensorIsKept()
        {
            Assert.AreEqual(0, FrameSize.PickConfiguration(ArKitFormats, 1280, 0), "1920 x 1440 at 60 fps runs");
            Assert.AreEqual(1, FrameSize.PickConfiguration(ArKitFormats, 1280, 1), "1920 x 1440 at 30 fps runs: its frame rate stays");
            Assert.AreEqual(0, FrameSize.PickConfiguration(ArKitFormats), "not known which runs: the sensor's 4:3");
            Assert.AreEqual(0, FrameSize.PickConfiguration(ArKitFormats, 1280, 42), "an index that is not listed is not known");
            Assert.AreEqual(6, FrameSize.PickConfiguration(ArKitFormats, 2000, 0), "a larger target: the 4:3 4K");
        }

        /// A 16:9 format that runs is kept to its aspect: the smallest 16:9 that reaches the target.
        [Test]
        public void TheRunningAspect_IsKept()
        {
            Assert.AreEqual(4, FrameSize.PickConfiguration(ArKitFormats, 1280, 2), "1920 x 1080 runs: 1280 x 720 reaches 1280");
            Assert.AreEqual(4, FrameSize.PickConfiguration(ArKitFormats, 1280, 4));
        }

        /// ARCore lists a 640 x 480 CPU image, which it starts with, and larger ones. A 4:3 one that reaches 1280 is
        /// picked; where there is none, the smallest of any aspect that does, as before.
        [Test]
        public void OnArCore_AFourThreeImageIsPickedWhereOneReachesTheTarget()
        {
            var withFourThree = new List<FrameDimensions>
            {
                new FrameDimensions(640, 480), new FrameDimensions(1280, 720), new FrameDimensions(1920, 1080), new FrameDimensions(1440, 1080),
            };
            Assert.AreEqual(3, FrameSize.PickConfiguration(withFourThree, 1280, 0));
            var withoutFourThree = new List<FrameDimensions>
            {
                new FrameDimensions(640, 480), new FrameDimensions(1280, 720), new FrameDimensions(1920, 1080),
            };
            Assert.AreEqual(1, FrameSize.PickConfiguration(withoutFourThree, 1280, 0));
            Assert.AreEqual(1, FrameSize.PickConfiguration(withoutFourThree, 1280, 1), "the next scan keeps what the first chose");
        }

        [Test]
        public void SameAspect_AllowsForRounding()
        {
            Assert.IsTrue(FrameSize.SameAspect(new FrameDimensions(1920, 1440), new FrameDimensions(640, 480)));
            Assert.IsTrue(FrameSize.SameAspect(new FrameDimensions(1281, 721), new FrameDimensions(1920, 1080)));
            Assert.IsFalse(FrameSize.SameAspect(new FrameDimensions(1920, 1440), new FrameDimensions(1920, 1080)));
            Assert.IsFalse(FrameSize.SameAspect(new FrameDimensions(0, 0), new FrameDimensions(0, 0)));
        }

        /// The whole camera image is converted unless it is more than twice the JPEG on a side (review 2026-12-02, U-19).
        [TestCase(1920, 1440, 1280, 960, 1920, 1440)]
        [TestCase(3840, 2880, 1280, 960, 2560, 1920)]
        [TestCase(4032, 3024, 1280, 960, 2560, 1920)]
        [TestCase(2560, 1920, 1280, 960, 2560, 1920)]
        [TestCase(640, 480, 640, 480, 640, 480)]
        public void TheConversionSize_IsTheWholeImageUpToTwiceTheJpeg(int width, int height, int scaledWidth, int scaledHeight,
                                                                     int expectedWidth, int expectedHeight)
        {
            FrameDimensions converted = FrameSize.ConversionSize(width, height, new FrameDimensions(scaledWidth, scaledHeight));
            Assert.AreEqual(expectedWidth, converted.Width);
            Assert.AreEqual(expectedHeight, converted.Height);
        }

        [Test]
        public void TheConversionSize_NeverScalesUp()
        {
            Assert.Throws<System.ArgumentOutOfRangeException>(() => FrameSize.ConversionSize(640, 480, new FrameDimensions(1280, 960)));
            Assert.Throws<System.ArgumentOutOfRangeException>(() => FrameSize.ConversionSize(0, 480, new FrameDimensions(1, 1)));
        }
    }

    public class CaptureProfileTests
    {
        [TestCase("quest3", FrameSourceKind.ArCpuImage, PoseSourceKind.XrHead, true)]
        [TestCase("pico4pro", FrameSourceKind.None, PoseSourceKind.XrHead, false)]
        [TestCase("aura", FrameSourceKind.WebCam, PoseSourceKind.XrHead, true)]
        [TestCase("steamframe", FrameSourceKind.None, PoseSourceKind.XrHead, false)]
        [TestCase("android", FrameSourceKind.ArCpuImage, PoseSourceKind.ArCamera, true)]
        [TestCase("ios", FrameSourceKind.ArCpuImage, PoseSourceKind.ArCamera, true)]
        [TestCase("macos", FrameSourceKind.None, PoseSourceKind.None, false)]
        [TestCase("editor", FrameSourceKind.Placeholder, PoseSourceKind.ArCamera, true)]
        public void EachDevice_HasItsCapturePath(string device, FrameSourceKind frames, PoseSourceKind pose, bool uploads)
        {
            CaptureProfile profile = CaptureProfile.ForDeviceId(device);
            Assert.AreEqual(device, profile.DeviceId);
            Assert.AreEqual(frames, profile.Frames);
            Assert.AreEqual(pose, profile.Pose);
            Assert.AreEqual(uploads, profile.UploadsKeyframes);
            Assert.IsNotEmpty(profile.Summary);
        }

        [Test]
        public void ADeviceWithoutFrames_NeverUploadsKeyframes()
        {
            foreach (string id in new[] { "quest3", "pico4pro", "aura", "steamframe", "android", "ios", "macos", "editor" })
            {
                CaptureProfile profile = CaptureProfile.ForDeviceId(id);
                if (profile.Frames == FrameSourceKind.None) Assert.IsFalse(profile.UploadsKeyframes, id + ": the keyframe route needs an image");
            }
        }

        [Test]
        public void AnUnknownDevice_UploadsNoKeyframes_AndIsRefusedNamingTheId()
        {
            // No profile is made, so nothing is captured or uploaded. Placeholder frames are the Editor's alone, so an
            // unknown device never gets them.
            foreach (string id in new[] { "toaster", "unknown", "steam frame", "" })
            {
                var refused = Assert.Throws<System.ArgumentException>(() => CaptureProfile.ForDeviceId(id));
                StringAssert.Contains("refuses to run", refused.Message, id);
                StringAssert.Contains(id.Length == 0 ? "(none)" : "'" + id + "'", refused.Message, id);
            }
            Assert.Throws<System.ArgumentException>(() => CaptureProfile.ForDeviceId(null));
            Assert.AreEqual("quest3", CaptureProfile.ForDeviceId(" Quest3 ").DeviceId, "ids are trimmed and case-blind");
        }

        [Test]
        public void SteamFrame_ReadsNoCameraFrames_AndUploadsNoKeyframes()
        {
            // [VERIFY] Until a device run shows a camera feed for apps, Steam Frame is pose-only, as the PICO 4 Pro is.
            CaptureProfile frame = CaptureProfile.ForDeviceId("steamframe");
            Assert.AreEqual("steamframe", frame.DeviceId);
            Assert.AreEqual(FrameSourceKind.None, frame.Frames);
            Assert.IsFalse(frame.UploadsKeyframes, "no keyframe goes to the server");
            Assert.IsNull(frame.CameraPermission, "no camera permission is asked for");
            CollectionAssert.IsEmpty(frame.Permissions);
            CollectionAssert.IsEmpty(frame.ScenePermissions);
            Assert.IsFalse(frame.EnvironmentDepth);
            Assert.IsFalse(frame.ArDepthImage);
            Assert.IsFalse(frame.SendsArDepth);
            Assert.IsFalse(frame.RoomMesh);
            Assert.AreEqual(PoseSource.Head, frame.PoseSourceFor(false));
            StringAssert.Contains("unverified", frame.Summary);
        }

        [TestCase("quest3", FrameSourceKind.ArCpuImage, PoseSourceKind.XrHead, true, "horizonos.permission.HEADSET_CAMERA")]
        [TestCase("pico4pro", FrameSourceKind.None, PoseSourceKind.XrHead, false, null)]
        [TestCase("aura", FrameSourceKind.WebCam, PoseSourceKind.XrHead, true, "android.permission.CAMERA")]
        [TestCase("android", FrameSourceKind.ArCpuImage, PoseSourceKind.ArCamera, true, "android.permission.CAMERA")]
        [TestCase("ios", FrameSourceKind.ArCpuImage, PoseSourceKind.ArCamera, true, "ios.camera")]
        [TestCase("macos", FrameSourceKind.None, PoseSourceKind.None, false, null)]
        [TestCase("editor", FrameSourceKind.Placeholder, PoseSourceKind.ArCamera, true, null)]
        public void TheExistingDevices_KeepTheirCaptureProfiles(string device, FrameSourceKind frames, PoseSourceKind pose, bool uploads,
                                                                string camera)
        {
            CaptureProfile profile = CaptureProfile.ForDeviceId(device);
            Assert.AreEqual(frames, profile.Frames, device);
            Assert.AreEqual(pose, profile.Pose, device);
            Assert.AreEqual(uploads, profile.UploadsKeyframes, device);
            Assert.AreEqual(camera, profile.CameraPermission, device);
        }

        [Test]
        public void TheQuest_AsksForItsHeadsetCameraPermission()
        {
            CollectionAssert.Contains(CaptureProfile.ForDeviceId("quest3").Permissions, "horizonos.permission.HEADSET_CAMERA");
            CollectionAssert.AreEqual(new[] { "android.permission.CAMERA" }, CaptureProfile.ForDeviceId("aura").Permissions,
                                      "the Aura asks for the camera at Start scan; scene understanding is asked for at start");
            CollectionAssert.AreEqual(new[] { "android.permission.CAMERA" }, CaptureProfile.ForDeviceId("android").Permissions);
        }

        [Test]
        public void TheIphone_AsksForItsCamera_BeforeASessionOpens()
        {
            // iOS asked on the camera's first use, after the session was open, so a refusal recorded a session that sent
            // nothing (review 2026-12-02, U-03).
            CaptureProfile ios = CaptureProfile.ForDeviceId("ios");
            CollectionAssert.AreEqual(new[] { CaptureProfile.IosCamera }, ios.Permissions);
            Assert.AreEqual(CaptureProfile.IosCamera, ios.CameraPermission);
            Assert.AreEqual("ios.camera", CaptureProfile.IosCamera);
        }

        [Test]
        public void TheAura_AsksForSceneUnderstandingAndHands_BeforeItsSceneManagersStart()
        {
            // Unity's Android XR docs: start the plane, raycast and occlusion managers only after the grant; XR Hands'
            // subsystem starts with OpenXR, and the runtime logs an error every frame until HAND_TRACKING is granted.
            CollectionAssert.AreEqual(new[]
            {
                "android.permission.SCENE_UNDERSTANDING_COARSE",
                "android.permission.SCENE_UNDERSTANDING_FINE",
                "android.permission.HAND_TRACKING",
            }, CaptureProfile.ForDeviceId("aura").ScenePermissions);
            CollectionAssert.DoesNotContain(CaptureProfile.ForDeviceId("aura").ScenePermissions, "android.permission.HEAD_TRACKING",
                                            "OpenXR's head pose needs no permission; HEAD_TRACKING is Jetpack XR's");
        }

        [TestCase("quest3", true, true)]
        [TestCase("pico4pro", false, true)]
        [TestCase("aura", false, true)]
        [TestCase("android", false, true)]
        [TestCase("ios", false, true)]
        [TestCase("macos", false, false)]
        [TestCase("editor", false, false)]
        public void TheRoomMesh_IsRecordedOnQuest3_AndTheThermalState_ReadOnAndroidAndTheIPhone(string device, bool roomMesh, bool thermalState)
        {
            // The Scan app adds the mesh manager, and DeviceStatus reads the thermal state, only where these are set. On
            // each device that sends frames, the app's consent words name the room mesh and the temperature exactly
            // there (ScanConsentTests); the PICO 4 Pro sends none, and its words say that nothing is sent. Setting either
            // for the iPhone changed its words, so it took a new CopyVersion (review of #44, 2026-12-02; CopyVersion 4).
            CaptureProfile profile = CaptureProfile.ForDeviceId(device);
            Assert.AreEqual(roomMesh, profile.RoomMesh, "room mesh");
            Assert.AreEqual(thermalState, profile.ThermalState, "thermal state");
        }

        [TestCase(true, true)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        public void ALidarIPhone_RecordsTheRoomMeshWhereItMeshes_AndReadsItsThermalState(bool sceneDepth, bool meshing)
        {
            // ARKit's scene reconstruction where the runtime says the device meshes (DeviceSensing); the thermal state
            // whatever it measures.
            CaptureProfile profile = CaptureProfile.ForDeviceId("ios", new DeviceSensing(sceneDepth, meshing));
            Assert.AreEqual(meshing, profile.RoomMesh, "room mesh");
            Assert.IsTrue(profile.ThermalState, "thermal state");
        }

        [Test]
        public void ThePoseSource_FollowsWhatIsKnown()
        {
            Assert.AreEqual(PoseSource.Camera, CaptureProfile.ForDeviceId("android").PoseSourceFor(false));
            Assert.AreEqual(PoseSource.HeadAndLens, CaptureProfile.ForDeviceId("quest3").PoseSourceFor(true));
            Assert.AreEqual(PoseSource.Head, CaptureProfile.ForDeviceId("quest3").PoseSourceFor(false), "no lens pose read");
            Assert.AreEqual(PoseSource.Head, CaptureProfile.ForDeviceId("pico4pro").PoseSourceFor(true));
        }
    }

    public class JsonTextTests
    {
        private static object Parse(string json)
        {
            Assert.IsTrue(JsonText.TryParse(json, out object value, out string error), error);
            return value;
        }

        [Test]
        public void Values_AreReadAsPlainTypes()
        {
            var obj = (Dictionary<string, object>)Parse("{\"a\":1,\"b\":-2.5e1,\"c\":\"x\",\"d\":true,\"e\":false,\"f\":null,\"g\":[1,{\"h\":[]}],\"i\":{}}");
            Assert.AreEqual(1.0, obj["a"]);
            Assert.AreEqual(-25.0, obj["b"]);
            Assert.AreEqual("x", obj["c"]);
            Assert.AreEqual(true, obj["d"]);
            Assert.AreEqual(false, obj["e"]);
            Assert.IsNull(obj["f"]);
            Assert.AreEqual(2, ((List<object>)obj["g"]).Count);
            Assert.AreEqual(0, ((Dictionary<string, object>)obj["i"]).Count);
        }

        [Test]
        public void Escapes_AreDecoded()
        {
            Assert.AreEqual("a\"b\\c/d\b\f\n\r\t\u00e9", Parse("\"a\\\"b\\\\c\\/d\\b\\f\\n\\r\\t\\u00e9\""));
        }

        [TestCase("")]
        [TestCase("{")]
        [TestCase("{\"a\":}")]
        [TestCase("{\"a\" 1}")]
        [TestCase("{a:1}")]
        [TestCase("[1,]")]
        [TestCase("01")]
        [TestCase("1.")]
        [TestCase("-")]
        [TestCase("tru")]
        [TestCase("\"unterminated")]
        [TestCase("\"bad \\x escape\"")]
        [TestCase("\"tab\tinside\"")]
        [TestCase("{} {}")]
        [TestCase("NaN")]
        public void Malformed_IsRefused(string json)
        {
            Assert.IsFalse(JsonText.TryParse(json, out object value, out string error));
            Assert.IsNull(value);
            Assert.IsNotEmpty(error);
        }

        [Test]
        public void DeepNesting_IsRefused()
        {
            Assert.IsFalse(JsonText.TryParse(new string('[', 100) + new string(']', 100), out _, out _));
            Assert.IsTrue(JsonText.TryParse(new string('[', 30) + new string(']', 30), out _, out _));
        }

        [Test]
        public void Strings_AreQuotedSoTheyReadBack()
        {
            string tricky = "quote \" backslash \\ newline \n control \u0001 separator \u2028";
            Assert.AreEqual(tricky, Parse(JsonText.Quote(tricky)));
            Assert.AreEqual("\"\"", JsonText.Quote(null));
        }

        [TestCase(0.5, "0.5")]
        [TestCase(-2.0, "-2")]
        [TestCase(1700000000123.0, "1700000000123")]
        [TestCase(double.NaN, "0")]
        [TestCase(double.PositiveInfinity, "0")]
        public void Numbers_AreInvariant(double value, string text)
        {
            Assert.AreEqual(text, JsonText.Number(value));
        }
    }
}

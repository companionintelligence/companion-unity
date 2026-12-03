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
    }

    public class CaptureProfileTests
    {
        [TestCase("quest3", FrameSourceKind.ArCpuImage, PoseSourceKind.XrHead, true)]
        [TestCase("pico4pro", FrameSourceKind.None, PoseSourceKind.XrHead, false)]
        [TestCase("aura", FrameSourceKind.WebCam, PoseSourceKind.XrHead, true)]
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
            foreach (string id in new[] { "quest3", "pico4pro", "aura", "android", "ios", "macos", "editor" })
            {
                CaptureProfile profile = CaptureProfile.ForDeviceId(id);
                if (profile.Frames == FrameSourceKind.None) Assert.IsFalse(profile.UploadsKeyframes, id + ": the keyframe route needs an image");
            }
        }

        [Test]
        public void AnUnknownDevice_GetsTheEditorsProfile()
        {
            Assert.AreEqual("editor", CaptureProfile.ForDeviceId("toaster").DeviceId);
            Assert.AreEqual("editor", CaptureProfile.ForDeviceId(null).DeviceId);
            Assert.AreEqual("quest3", CaptureProfile.ForDeviceId(" Quest3 ").DeviceId, "ids are trimmed and case-blind");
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
        [TestCase("ios", false, false)]
        [TestCase("macos", false, false)]
        [TestCase("editor", false, false)]
        public void TheRoomMesh_IsRecordedOnQuest3_AndTheThermalState_ReadOnAndroid(string device, bool roomMesh, bool thermalState)
        {
            // The Scan app adds the mesh manager, and DeviceStatus reads the thermal state, only where these are set. On
            // each device that sends frames, the app's consent words name the room mesh and the temperature exactly
            // there (ScanConsentTests); the PICO 4 Pro sends none, and its words say that nothing is sent. Setting either
            // for the iPhone changes its words, so it needs a new CopyVersion (review of #44, 2026-12-02).
            CaptureProfile profile = CaptureProfile.ForDeviceId(device);
            Assert.AreEqual(roomMesh, profile.RoomMesh, "room mesh");
            Assert.AreEqual(thermalState, profile.ThermalState, "thermal state");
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

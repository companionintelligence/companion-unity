// The Aura scaffold's keyframe-record checks, and the fields this package adds (the pinhole, scaleMode, device,
// poseSource). The record is read back with JsonText; under `dotnet run` it is also read with System.Text.Json, a parser
// this package did not write.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using NUnit.Framework;

namespace Companion.Capture.Tests
{
    public class KeyframeRecordTests
    {
        private static readonly PoseF Pose = new PoseF(1.5f, 0.25f, -2f, 0f, 0.5f, 0f, 0.8660254f);

        private static readonly FrameIntrinsics Intrinsics = new FrameIntrinsics
        {
            FovYDeg = 60f,
            Aspect = 16f / 9f,
            Width = 1280,
            Height = 720,
            SourceWidth = 1280,
            SourceHeight = 720,
        };

        private static Dictionary<string, object> Parse(string json)
        {
            Assert.IsTrue(JsonText.TryParse(json, out object value, out string error), "the record is JSON: " + error + "\n" + json);
#if !UNITY_5_3_OR_NEWER
            using (System.Text.Json.JsonDocument.Parse(json)) { }
#endif
            Assert.IsInstanceOf<Dictionary<string, object>>(value);
            return (Dictionary<string, object>)value;
        }

        private static Dictionary<string, object> Obj(Dictionary<string, object> parent, string name)
        {
            Assert.IsTrue(parent.ContainsKey(name), "has " + name);
            return (Dictionary<string, object>)parent[name];
        }

        private static double Num(Dictionary<string, object> parent, string name)
        {
            Assert.IsTrue(parent.ContainsKey(name), "has " + name);
            return (double)parent[name];
        }

        [Test]
        public void TheWebClientsFields_AreWrittenWithTheirTypes()
        {
            var root = Parse(KeyframeRecord.ToJson(7, 12345.5, 1700000000123, 3, Pose, Intrinsics));
            Assert.AreEqual(7.0, Num(root, "index"), "index is written as an integer");
            Assert.AreEqual(3.0, Num(root, "epoch"), "epoch is written as an integer");
            Assert.AreEqual(12345.5, Num(root, "timestamp"), 1e-4, "timestamp is in milliseconds");
            Assert.AreEqual(1700000000123.0, Num(root, "capturedAt"), "capturedAt is in epoch milliseconds");

            var pose = Obj(root, "pose");
            Assert.AreEqual(-2.0, Num(Obj(pose, "position"), "z"), 1e-4, "position z is written as given");
            Assert.AreEqual(0.5, Num(Obj(pose, "rotation"), "y"), 1e-4, "rotation y is written");
            Assert.AreEqual(0.8660254, Num(Obj(pose, "rotation"), "w"), 1e-4, "rotation w is written");

            var intrinsics = Obj(root, "intrinsics");
            Assert.AreEqual(1280.0, Num(intrinsics, "width"), "intrinsics carry the frame size");
            Assert.AreEqual(720.0, Num(intrinsics, "sourceHeight"));
            Assert.AreEqual(60.0, Num(intrinsics, "fovYDeg"), 1e-4, "fovYDeg is written");
        }

        [Test]
        public void TheIntegers_HaveNoDecimalPoint()
        {
            string json = KeyframeRecord.ToJson(7, 12345.5, 1700000000123, 3, Pose, Intrinsics);
            StringAssert.Contains("\"index\":7,", json);
            StringAssert.Contains("\"epoch\":3,", json);
            StringAssert.Contains("\"capturedAt\":1700000000123,", json);
            StringAssert.Contains("\"width\":1280,", json);
        }

        [Test]
        public void Numbers_StayInvariantUnderACommaDecimalCulture()
        {
            CultureInfo previous = Thread.CurrentThread.CurrentCulture;
            Thread.CurrentThread.CurrentCulture = new CultureInfo("de-DE");
            try
            {
                var root = Parse(KeyframeRecord.ToJson(0, 0.5, 0.5, 0, Pose, Intrinsics));
                Assert.AreEqual(0.5, Num(root, "timestamp"), 1e-9);
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = previous;
            }
        }

        [Test]
        public void InvalidSamples_CannotBecomePlausibleZeros()
        {
            Assert.Throws<ArgumentException>(() => KeyframeRecord.ToJson(0, double.NaN, 1, 0, Pose, Intrinsics));
            Assert.Throws<ArgumentException>(() => KeyframeRecord.ToJson(0, 1, double.PositiveInfinity, 0, Pose, Intrinsics));
            Assert.Throws<ArgumentException>(() => KeyframeRecord.ToJson(-1, 1, 1, 0, Pose, Intrinsics));
            Assert.Throws<ArgumentException>(() => KeyframeRecord.ToJson(1, 1, 1, -1, Pose, Intrinsics));
            var broken = Pose;
            broken.X = float.NaN;
            Assert.Throws<ArgumentException>(() => KeyframeRecord.ToJson(0, 1, 1, 0, broken, Intrinsics));
            broken = Pose;
            broken.Qw = 0.8f;
            Assert.Throws<ArgumentException>(() => KeyframeRecord.ToPoseJson(0, 1, 1, 0, broken, default));
        }

        [Test]
        public void RigidDepthView_IsRequiredToSendDepth()
        {
            var depth = new KeyframeDepthRecord { Intrinsics = PinholeIntrinsics.FromFovY(60, 32, 24) };
            var context = new KeyframeContext { Depth = depth };
            Assert.IsFalse(depth.IsValid);
            Assert.Throws<ArgumentException>(() => KeyframeRecord.ToJson(0, 1, 1, 0, Pose, Intrinsics, context));
            depth.Pose = Pose;
            depth.NearM = 0.1;
            depth.FarM = 0.05;
            Assert.IsFalse(depth.IsValid);
            depth.FarM = double.PositiveInfinity;
            Assert.IsTrue(depth.IsValid, "an unbounded far plane is supported");
        }

        [Test]
        public void Intrinsics_MustDescribeTheSameUprightImageAsTheRays()
        {
            var lens = new PinholeIntrinsics(501, 502, 319.2, 242.5, 640, 480).Rotated(90);
            var frame = FrameIntrinsics.FromPinhole(lens, 960, 1280, IntrinsicsSource.Runtime);
            Assert.IsTrue(frame.Matches(lens));
            Assert.IsFalse(frame.Matches(lens.Rotated(90)));
            Assert.IsFalse(frame.Matches(lens.ScaledTo(240, 320)));
            Assert.IsFalse(frame.Matches(null));
            frame.Cx = frame.Width + 1;
            Assert.IsFalse(frame.IsValid);
            Assert.Throws<ArgumentException>(() => KeyframeRecord.ToJson(1, 2, 3, 0, Pose, frame));
            frame.Cx = lens.Cx;
            frame.Fx = double.PositiveInfinity;
            Assert.IsFalse(frame.IsValid);
            Assert.IsTrue(Intrinsics.Matches(null), "a field of view is allowed on its own");
            Assert.IsFalse(FrameIntrinsics.FromFieldOfView(float.NaN, 640, 480, 640, 480).IsValid);
            Assert.IsFalse(FrameIntrinsics.FromFieldOfView(60, 480, 640, 640, 480).IsValid);
        }

        [Test]
        public void WithoutAContext_TheRecordHasOnlyTheWebClientsKeys()
        {
            var root = Parse(KeyframeRecord.ToJson(1, 2, 3, 0, Pose, Intrinsics));
            CollectionAssert.AreEquivalent(new[] { "index", "timestamp", "capturedAt", "epoch", "pose", "intrinsics" }, root.Keys);
            CollectionAssert.AreEquivalent(new[] { "fovYDeg", "aspect", "width", "height", "sourceWidth", "sourceHeight" },
                                           Obj(root, "intrinsics").Keys);
        }

        [Test]
        public void APinhole_IsWrittenAsTheServerReadsIt()
        {
            var pinhole = new PinholeIntrinsics(1000, 1001, 640.5, 359.5, 1280, 720);
            FrameIntrinsics intrinsics = FrameIntrinsics.FromPinhole(pinhole, 1920, 1080, IntrinsicsSource.Runtime);
            var root = Parse(KeyframeRecord.ToJson(1, 2, 3, 0, Pose, intrinsics));
            var k = Obj(root, "intrinsics");
            Assert.AreEqual(1000.0, Num(k, "fx"), 1e-9);
            Assert.AreEqual(1001.0, Num(k, "fy"), 1e-9);
            Assert.AreEqual(640.5, Num(k, "cx"), 1e-9);
            Assert.AreEqual(359.5, Num(k, "cy"), 1e-9);
            Assert.AreEqual(1920.0, Num(k, "sourceWidth"));
            Assert.AreEqual(pinhole.FovYDegrees, Num(k, "fovYDeg"), 1e-4, "fovYDeg is the pinhole's");
            Assert.AreEqual(1280.0 / 720.0, Num(k, "aspect"), 1e-6);
            Assert.IsFalse(k.ContainsKey("source"), "intrinsics.source only when the context asks for it");
        }

        [Test]
        public void TheContext_AddsScaleModeDeviceAndPoseSource()
        {
            var context = new KeyframeContext
            {
                ScaleMode = KeyframeContext.NativeMetric,
                Device = "quest3",
                PoseSource = PoseSource.HeadAndLens,
                HasPoseSource = true,
                WriteIntrinsicsSource = true,
            };
            FrameIntrinsics intrinsics = FrameIntrinsics.FromPinhole(new PinholeIntrinsics(500, 500, 320, 240, 640, 480), 640, 480,
                                                                     IntrinsicsSource.FocalLengthEstimate);
            var root = Parse(KeyframeRecord.ToJson(1, 2, 3, 0, Pose, intrinsics, context));
            Assert.AreEqual("native-metric", root["scaleMode"]);
            Assert.AreEqual("quest3", root["device"]);
            Assert.AreEqual("head+lens", root["poseSource"]);
            Assert.AreEqual("camera2-focal-length-estimate", Obj(root, "intrinsics")["source"]);
        }

        [Test]
        public void TheRuntimesPinhole_IsMarkedPerFrame_AndNoOtherIs()
        {
            var context = new KeyframeContext { WriteIntrinsicsSource = true };
            var pinhole = new PinholeIntrinsics(1280.5, 1280.5, 480.25, 640.125, 960, 1280);
            var runtime = Obj(Parse(KeyframeRecord.ToJson(1, 2, 3, 0, Pose, FrameIntrinsics.FromPinhole(pinhole, 1440, 1920, IntrinsicsSource.Runtime), context)), "intrinsics");
            Assert.AreEqual(true, runtime["perFrame"], "ARKit and ARCore give each frame its own pinhole");

            var estimate = Obj(Parse(KeyframeRecord.ToJson(1, 2, 3, 0, Pose, FrameIntrinsics.FromPinhole(pinhole, 1440, 1920, IntrinsicsSource.FocalLengthEstimate), context)), "intrinsics");
            Assert.IsFalse(estimate.ContainsKey("perFrame"), "an estimate is the lens's, not the frame's");
            var fov = Obj(Parse(KeyframeRecord.ToJson(1, 2, 3, 0, Pose, FrameIntrinsics.FromFieldOfView(60f, 1280, 720, 1920, 1080), context)), "intrinsics");
            Assert.IsFalse(fov.ContainsKey("perFrame"), "no pinhole, nothing to mark");
            var webShape = Obj(Parse(KeyframeRecord.ToJson(1, 2, 3, 0, Pose, FrameIntrinsics.FromPinhole(pinhole, 1440, 1920, IntrinsicsSource.Runtime))), "intrinsics");
            Assert.IsFalse(webShape.ContainsKey("perFrame"), "the web client's shape stays as it was");
        }

        [Test]
        public void AStrangeDeviceName_IsEscaped()
        {
            var root = Parse(KeyframeRecord.ToJson(1, 2, 3, 0, Pose, Intrinsics, new KeyframeContext { Device = "a \"quoted\"\\\n name" }));
            Assert.AreEqual("a \"quoted\"\\\n name", root["device"]);
        }

        [Test]
        public void APoseOnlyRecord_HasNoIntrinsicsAndSaysThereIsNoImage()
        {
            var context = new KeyframeContext { ScaleMode = KeyframeContext.NativeMetric, Device = "pico4pro", PoseSource = PoseSource.Head, HasPoseSource = true };
            var root = Parse(KeyframeRecord.ToPoseJson(4, 10.5, 1700000000000, 1, Pose, context));
            CollectionAssert.AreEquivalent(new[] { "index", "timestamp", "capturedAt", "epoch", "pose", "image", "scaleMode", "device", "poseSource" }, root.Keys);
            Assert.IsNull(root["image"]);
            Assert.AreEqual(4.0, Num(root, "index"));
            Assert.AreEqual(-2.0, Num(Obj(Obj(root, "pose"), "position"), "z"), 1e-6);
            Assert.AreEqual("head", root["poseSource"]);
        }

        [TestCase(PoseSource.Camera, "camera")]
        [TestCase(PoseSource.HeadAndLens, "head+lens")]
        [TestCase(PoseSource.Head, "head")]
        public void PoseSources_HaveStableNames(PoseSource source, string name)
        {
            Assert.AreEqual(name, KeyframeRecord.PoseSourceName(source));
        }

        [Test]
        public void FromFieldOfView_IsTheWebClientsForm()
        {
            FrameIntrinsics intrinsics = FrameIntrinsics.FromFieldOfView(60f, 1280, 720, 1920, 1080);
            Assert.IsFalse(intrinsics.HasPinhole);
            Assert.AreEqual(IntrinsicsSource.AssumedFieldOfView, intrinsics.Source);
            Assert.AreEqual(1280f / 720f, intrinsics.Aspect, 1e-6);
        }

        [Test]
        public void AnInvalidPinhole_IsRefused()
        {
            Assert.Throws<ArgumentException>(() => FrameIntrinsics.FromPinhole(new PinholeIntrinsics(0, 0, 0, 0, 0, 0), 1, 1, IntrinsicsSource.Runtime));
        }
    }
}

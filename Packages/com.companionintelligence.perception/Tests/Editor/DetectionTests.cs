// The detection service's contract (POST /detect on :8010, Companion-Scan scripts/grounding_dino_server.py) and the ray
// from a detection's box into the room.

using System;
using System.Linq;
using Companion.Capture;
using Companion.Perception.Detection;
using Companion.Perception.Tracking;
using Companion.Perception.Vocabulary;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Companion.Perception.Tests
{
    public class DetectServiceTests
    {
        private static readonly byte[] Jpeg = { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0xFF, 0xD9 };

        [Test]
        public void TheRoutes_AreTheServicesNotV1()
        {
            Assert.AreEqual("/detect", DetectService.DetectPath);
            Assert.AreEqual("/health", DetectService.HealthPath);
        }

        [Test]
        public void TheRequest_IsTheServicesShape()
        {
            JObject body = JObject.Parse(DetectService.RequestJson(Jpeg, "a cup, a laptop", 0.35, 0.2, 20));
            Assert.AreEqual("a cup, a laptop", (string)body["prompt"]);
            Assert.AreEqual(0.35, (double)body["threshold"], 1e-12);
            Assert.AreEqual(0.2, (double)body["text_threshold"], 1e-12);
            Assert.AreEqual(20, (int)body["max_detections"]);
            CollectionAssert.AreEqual(Jpeg, Convert.FromBase64String((string)body["image_base64"]));
            CollectionAssert.AreEquivalent(new[] { "prompt", "threshold", "text_threshold", "max_detections", "image_base64" },
                                           body.Properties().Select(p => p.Name));
        }

        [Test]
        public void TheRequest_UsesTheServicesDefaults()
        {
            JObject body = JObject.Parse(DetectService.RequestJson(Jpeg, DetectService.DefaultPrompt));
            Assert.AreEqual(0.3, (double)body["threshold"], 1e-12);
            Assert.AreEqual(0.25, (double)body["text_threshold"], 1e-12);
            Assert.AreEqual(50, (int)body["max_detections"]);
        }

        [TestCase("a cup, a laptop", new[] { "a cup", "a laptop" })]
        [TestCase("chair . table .", new[] { "chair", "table" })]
        [TestCase("  Lamp ;lamp\nTV  screen", new[] { "lamp", "tv screen" })]
        [TestCase(" , . ; ", new string[0])]
        public void Labels_AreSplitLikeTheService(string prompt, string[] labels)
        {
            CollectionAssert.AreEqual(labels, DetectService.ParseLabels(prompt));
        }

        [Test]
        public void TheDefaultPrompt_IsTheScannersTwentySixClasses_AndEveryOneIsATag()
        {
            var labels = DetectService.ParseLabels(DetectService.DefaultPrompt);
            Assert.AreEqual(26, labels.Count);
            foreach (string label in labels)
            {
                Assert.IsTrue(TagVocabulary.Default.IsKnownTag(TagVocabulary.Default.Normalize(label)), label);
            }
            Assert.IsTrue(DetectService.TryValidate(DetectService.DefaultPrompt, 0.3, 0.25, 50, out _));
        }

        [Test]
        public void SettingsTheServiceWouldRefuse_AreRefusedFirst()
        {
            Assert.IsFalse(DetectService.TryValidate("", 0.3, 0.25, 50, out string error));
            StringAssert.Contains("nothing", error);
            Assert.IsFalse(DetectService.TryValidate(new string('a', 1001), 0.3, 0.25, 50, out _), "too long");
            Assert.IsFalse(DetectService.TryValidate(string.Join(",", Enumerable.Range(0, 41).Select(i => "thing" + i)), 0.3, 0.25, 50, out _), "41 labels");
            Assert.IsFalse(DetectService.TryValidate("cup", 1.5, 0.25, 50, out _), "threshold");
            Assert.IsFalse(DetectService.TryValidate("cup", double.NaN, 0.25, 50, out _), "NaN threshold");
            Assert.IsFalse(DetectService.TryValidate("cup", 0.3, -0.1, 50, out _), "text threshold");
            Assert.IsFalse(DetectService.TryValidate("cup", 0.3, 0.25, 0, out _), "no detections");
            Assert.IsFalse(DetectService.TryValidate("cup", 0.3, 0.25, 201, out _), "too many detections");
            Assert.Throws<ArgumentException>(() => DetectService.RequestJson(Jpeg, ""));
            Assert.Throws<ArgumentException>(() => DetectService.RequestJson(new byte[0], "cup"));
        }

        private const string Reply =
            "{\"frame_width\": 1280, \"frame_height\": 960, \"detections\": [" +
            "{\"label\": \"cup\", \"confidence\": 0.61, \"bbox\": [100.5, 200, 50, 40]}," +
            "{\"label\": \"laptop\", \"confidence\": 0.4, \"bbox\": [600, 300, 300, 200]}]," +
            " \"model\": \"IDEA-Research/grounding-dino-base\", \"device\": \"cuda (NVIDIA CUDA, fp16 autocast)\", \"inference_ms\": 92}";

        [Test]
        public void AReply_IsRead()
        {
            Assert.IsTrue(DetectService.TryParseReply(Reply, out DetectReply reply, out string error), error);
            Assert.AreEqual(1280, reply.FrameWidth);
            Assert.AreEqual(960, reply.FrameHeight);
            Assert.AreEqual(2, reply.Detections.Count);
            Assert.AreEqual("cup", reply.Detections[0].Label);
            Assert.AreEqual(0.61, reply.Detections[0].Confidence, 1e-12);
            Assert.AreEqual(125.5, reply.Detections[0].CenterX, 1e-12);
            Assert.AreEqual(220.0, reply.Detections[0].CenterY, 1e-12);
            Assert.AreEqual("IDEA-Research/grounding-dino-base", reply.Model);
            Assert.AreEqual(92.0, reply.InferenceMs);
            Assert.AreEqual(0, reply.Skipped);
        }

        [Test]
        public void ABox_IsNormalizedToTheFrame()
        {
            DetectService.TryParseReply(Reply, out DetectReply reply, out _);
            Assert.IsTrue(reply.Detections[1].TryNormalize(reply.FrameWidth, reply.FrameHeight, out NormalizedBox box));
            Assert.AreEqual(600.0 / 1280, box.X1, 1e-12);
            Assert.AreEqual(300.0 / 960, box.Y1, 1e-12);
            Assert.AreEqual(900.0 / 1280, box.X2, 1e-12);
            Assert.AreEqual(500.0 / 960, box.Y2, 1e-12);
        }

        [Test]
        public void UnusableEntries_AreSkippedAndCounted()
        {
            const string json = "{\"frame_width\":10,\"frame_height\":10,\"detections\":[" +
                                "{\"label\":\"\",\"confidence\":0.5,\"bbox\":[0,0,1,1]}," +
                                "{\"label\":\"cup\",\"bbox\":[0,0,1,1]}," +
                                "{\"label\":\"cup\",\"confidence\":0.5,\"bbox\":[0,0,0,1]}," +
                                "{\"label\":\"cup\",\"confidence\":0.5,\"bbox\":[0,0,1]}," +
                                "{\"label\":\"cup\",\"confidence\":\"high\",\"bbox\":[0,0,1,1]}," +
                                "7," +
                                "{\"label\":\"cup\",\"confidence\":0.5,\"bbox\":[1,1,2,2]}]}";
            Assert.IsTrue(DetectService.TryParseReply(json, out DetectReply reply, out _));
            Assert.AreEqual(1, reply.Detections.Count);
            Assert.AreEqual(6, reply.Skipped);
            Assert.IsNull(reply.Model);
            Assert.IsNaN(reply.InferenceMs);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("<html>")]
        [TestCase("[]")]
        [TestCase("{\"frame_width\":0,\"frame_height\":10,\"detections\":[]}")]
        [TestCase("{\"frame_width\":10.5,\"frame_height\":10,\"detections\":[]}")]
        [TestCase("{\"frame_width\":10,\"frame_height\":10}")]
        [TestCase("{\"error\": \"the model is still loading\"}")]
        public void ANonReply_IsRefused(string json)
        {
            Assert.IsFalse(DetectService.TryParseReply(json, out DetectReply reply, out string error));
            Assert.IsNull(reply);
            Assert.IsNotEmpty(error);
        }

        [Test]
        public void AnError_IsDescribedWithTheServicesText()
        {
            Assert.AreEqual("HTTP 503: the model is still loading", DetectService.DescribeError(503, "{\"error\": \"the model is still loading\"}"));
            Assert.AreEqual("HTTP 404", DetectService.DescribeError(404, "<!doctype html>"));
            Assert.AreEqual("no response", DetectService.DescribeError(0, null));
        }

        [TestCase(0, true)]
        [TestCase(503, true)]
        [TestCase(500, true)]
        [TestCase(429, true)]
        [TestCase(400, false)]
        [TestCase(401, false)]
        [TestCase(404, false)]
        [TestCase(413, false)]
        public void Retry(long status, bool retryable)
        {
            Assert.AreEqual(retryable, DetectService.IsRetryable(status));
        }
    }

    public class DetectionRayTests
    {
        private static readonly PinholeIntrinsics K = new PinholeIntrinsics(1000, 990, 640, 360, 1280, 720);

        private static PoseF RandomCamera(Random random)
        {
            double x = random.NextDouble() * 2 - 1, y = random.NextDouble() * 2 - 1, z = random.NextDouble() * 2 - 1, w = random.NextDouble() * 2 - 1;
            double n = Math.Sqrt(x * x + y * y + z * z + w * w);
            return new PoseF((float)(random.NextDouble() * 4 - 2), (float)(random.NextDouble() * 2), (float)(random.NextDouble() * 4 - 2),
                             (float)(x / n), (float)(y / n), (float)(z / n), (float)(w / n));
        }

        /// A point in front of the camera, projected with Unity's convention (+Z forward, +Y up, v down), lies on the ray
        /// through its pixel.
        [Test]
        public void ThePixelRay_PassesThroughThePointThatProjectsThere()
        {
            var random = new Random(31);
            for (int i = 0; i < 200; i++)
            {
                PoseF camera = RandomCamera(random);
                double cx = random.NextDouble() * 2 - 1, cy = random.NextDouble() - 0.5, cz = 0.3 + random.NextDouble() * 5;
                double u = K.Cx + K.Fx * cx / cz;
                double v = K.Cy - K.Fy * cy / cz;
                PoseMath.TransformPoint(camera, cx, cy, cz, out double wx, out double wy, out double wz);

                Assert.IsTrue(DetectionRay.TryPixelRay(K, camera, u, v, out Ray3 ray));
                Assert.AreEqual(1.0, ray.Direction.Length, 1e-9);
                Assert.Less(ray.DistanceTo(new Vec3(wx, wy, wz)), 1e-5, "the point is on the ray");
                Assert.Greater(Vec3.Dot(new Vec3(wx, wy, wz) - ray.Origin, ray.Direction), 0, "and in front");
            }
        }

        [Test]
        public void ThePrincipalPoint_LooksStraightAhead()
        {
            Assert.IsTrue(DetectionRay.TryPixelRay(K, new PoseF(1, 2, 3, 0, 0, 0, 1), K.Cx, K.Cy, out Ray3 ray));
            Assert.AreEqual(new Vec3(1, 2, 3), ray.Origin);
            Assert.AreEqual(0.0, ray.Direction.X, 1e-12);
            Assert.AreEqual(0.0, ray.Direction.Y, 1e-12);
            Assert.AreEqual(1.0, ray.Direction.Z, 1e-12);
        }

        [Test]
        public void TheTopOfTheImage_LooksUp()
        {
            Assert.IsTrue(DetectionRay.TryPixelRay(K, PoseF.Identity, K.Cx, 0, out Ray3 ray));
            Assert.Greater(ray.Direction.Y, 0);
        }

        [Test]
        public void ABoxInAResizedFrame_UsesTheRescaledPinhole()
        {
            var detection = new Detection2D("cup", 0.5, 310, 170, 20, 20); // centre (320, 180) in a 640 x 360 frame
            Assert.IsTrue(DetectionRay.TryDetectionRay(detection, 640, 360, K, PoseF.Identity, out Ray3 ray));
            Assert.AreEqual(0.0, ray.Direction.X, 1e-12, "the centre of the half-size frame is the principal point");
            Assert.AreEqual(0.0, ray.Direction.Y, 1e-12);
        }

        [Test]
        public void BadInput_GivesNoRay()
        {
            Assert.IsFalse(DetectionRay.TryPixelRay(new PinholeIntrinsics(), PoseF.Identity, 1, 1, out _), "no pinhole");
            Assert.IsFalse(DetectionRay.TryPixelRay(K, new PoseF(0, 0, 0, 0, 0, 0, 0), 1, 1, out _), "no rotation");
            Assert.IsFalse(DetectionRay.TryPixelRay(K, PoseF.Identity, double.NaN, 1, out _), "NaN pixel");
            Assert.IsFalse(DetectionRay.TryDetectionRay(new Detection2D("cup", 1, 0, 0, 1, 1), 0, 10, K, PoseF.Identity, out _), "no frame");
        }

        [Test]
        public void ARayMeetsAFloorBelowIt()
        {
            var ray = new Ray3(new Vec3(0, 1.5, 0), new Vec3(0, -1, 1).Normalized());
            Assert.IsTrue(DetectionRay.TryIntersectPlane(ray, Vec3.Zero, new Vec3(0, 1, 0), out double distance));
            Vec3 hit = ray.PointAt(distance);
            Assert.AreEqual(0.0, hit.Y, 1e-9);
            Assert.AreEqual(1.5, hit.Z, 1e-9);
            Assert.IsFalse(DetectionRay.TryIntersectPlane(new Ray3(Vec3.Zero, new Vec3(1, 0, 0)), new Vec3(0, -1, 0), new Vec3(0, 1, 0), out _), "parallel");
            Assert.IsFalse(DetectionRay.TryIntersectPlane(new Ray3(Vec3.Zero, new Vec3(0, 1, 0)), new Vec3(0, -1, 0), new Vec3(0, 1, 0), out _), "behind");
        }

        [Test]
        public void AHit_BecomesADetectionTheTrackTableTakes()
        {
            var detection = new Detection2D("Coffee Cup", 0.7, 100, 50, 40, 30);
            Detection3D d3 = DetectionRay.ToDetection3D(detection, 640, 480, new Vec3(1, 0.8, 2), new Vec3(0, 1, 0), "sess-1/kf-00003");
            Assert.AreEqual("Coffee Cup", d3.Label);
            Assert.AreEqual(0.7, d3.Score);
            Assert.AreEqual(new Vec3(1, 0.8, 2), d3.Position);
            Assert.AreEqual("sess-1/kf-00003", d3.FrameId);
            Assert.IsTrue(d3.Box.HasValue);
            Assert.AreEqual(100.0 / 640, d3.Box.Value.X1, 1e-12);

            var table = new TrackTable();
            var events = table.Update(1.0, new[] { d3 });
            Assert.AreEqual(1, events.Count);
            Assert.AreEqual(TrackEventKind.Found, events[0].Kind);
            Assert.IsTrue(table.TryGetTrack(events[0].TrackId, out Track track));
            Assert.AreEqual("cup", track.Tag, "the vocabulary folded the detector's text");
        }
    }
}

// The Scan server's vision model (POST /infer): its reply read into detections with facts, its errors and which ones a
// later frame may get past. And the scene labels: the runtimes' words folded onto the Spatial Editor's tags, as
// Companion-Scan's src/shared/scene-labels.ts folds them.

using System.Linq;
using Companion.Perception.Detection;
using Companion.Perception.Scene;
using NUnit.Framework;

namespace Companion.Perception.Tests
{
    public class InferServiceTests
    {
        private const string Reply = @"[
            {""label"": ""sofa"", ""bbox"": [0.1, 0.2, 0.6, 0.9], ""confidence"": 0.92, ""description"": "" grey fabric "",
             ""attributes"": {""name"": ""grey sofa"", ""colors"": [""grey""], ""dimensions"": ""200 x 90 x 85 cm"", ""mass"": ""40 kg""}},
            {""label"": ""tv"", ""bbox"": [0.7, 0.1, 0.95, 0.4], ""confidence"": 0.81, ""description"": ""wall-mounted""},
            {""label"": """", ""bbox"": [0, 0, 1, 1], ""confidence"": 0.5},
            {""label"": ""lamp"", ""bbox"": [0.5, 0.5, 0.5, 0.9], ""confidence"": 0.4},
            {""label"": ""cup"", ""bbox"": [0.2, 0.2], ""confidence"": 0.4}
        ]";

        [Test]
        public void TheReply_GivesDetectionsWithFacts_AndCountsWhatItSkips()
        {
            Assert.IsTrue(InferService.TryParseReply(Reply, out InferReply reply, out string error), error);
            Assert.AreEqual(2, reply.Detections.Count);
            Assert.AreEqual(3, reply.Skipped, "an empty label, a box with no width and a short box are skipped");

            InferDetection sofa = reply.Detections[0];
            Assert.AreEqual("sofa", sofa.Label, "Companion-Scan's word, not the tracker's couch");
            Assert.AreEqual(0.92, sofa.Confidence);
            Assert.AreEqual("grey fabric", sofa.Description);
            Assert.AreEqual(0.1, sofa.Box.X1, 1e-12);
            Assert.AreEqual(0.9, sofa.Box.Y2, 1e-12);
            Assert.AreEqual("grey sofa", sofa.Facts.Name);
            Assert.AreEqual(2000.0, sofa.Facts.LengthMm);
            Assert.AreEqual(40000.0, sofa.Facts.MassG);

            InferDetection tv = reply.Detections[1];
            Assert.IsTrue(tv.Facts.IsEmpty, "an engine that gives no attributes gives no facts");
            Assert.IsNull(tv.Attributes);
        }

        [Test]
        public void AnObjectWithDetections_IsReadToo_AndBoxesAreClampedAndOrdered()
        {
            Assert.IsTrue(InferService.TryParseReply(@"{""detections"": [{""label"": ""chair"", ""bbox"": [0.9, 1.2, 0.5, -0.1]}]}",
                                                     out InferReply reply, out _));
            InferDetection chair = reply.Detections.Single();
            Assert.AreEqual(0.5, chair.Box.X1, 1e-12);
            Assert.AreEqual(0.0, chair.Box.Y1, 1e-12);
            Assert.AreEqual(1.0, chair.Box.Y2, 1e-12);
            Assert.AreEqual(0.5, chair.Confidence, "a missing confidence is taken as 0.5");
        }

        [TestCase("")]
        [TestCase("<html>index</html>")]
        [TestCase("{\"error\": \"x\"}")]
        [TestCase("42")]
        public void WhatIsNotAListOfDetections_IsRefused(string body)
        {
            Assert.IsFalse(InferService.TryParseReply(body, out _, out string error));
            Assert.IsNotEmpty(error);
        }

        [Test]
        public void ToPixels_MapsTheBoxIntoTheFrameSent()
        {
            Assert.IsTrue(InferService.TryParseReply(Reply, out InferReply reply, out _));
            Detection2D box = reply.Detections[0].ToPixels(1280, 960);
            Assert.AreEqual(128.0, box.X, 1e-9);
            Assert.AreEqual(192.0, box.Y, 1e-9);
            Assert.AreEqual(640.0, box.Width, 1e-9);
            Assert.AreEqual(672.0, box.Height, 1e-9);
            Assert.AreEqual(448.0, box.CenterX, 1e-9);
        }

        [TestCase(503, "{\"error\": \"Model still loading\", \"code\": \"model-loading\"}", true)]
        [TestCase(503, "{\"error\": \"Model failed\", \"code\": \"model-failed\"}", false)]
        [TestCase(504, "{\"code\": \"timeout\"}", true)]
        [TestCase(502, "", true)]
        [TestCase(0, null, true)]
        [TestCase(429, "", true)]
        [TestCase(413, "{\"code\": \"too-large\"}", false)]
        [TestCase(400, "{\"code\": \"bad-image\"}", false)]
        [TestCase(500, "{\"error\": \"Internal server error\"}", true)]
        public void Retry_IsForWhatALaterFrameCanGetPast(long status, string body, bool retryable)
        {
            Assert.AreEqual(retryable, InferService.IsRetryable(status, body));
        }

        [Test]
        public void Errors_SayWhatTheServerSaid()
        {
            Assert.AreEqual("HTTP 503: Model still loading", InferService.DescribeError(503, "{\"error\": \"Model still loading\", \"code\": \"model-loading\"}"));
            Assert.AreEqual("HTTP 504 (timeout)", InferService.DescribeError(504, "{\"code\": \"timeout\"}"));
            Assert.AreEqual("no response", InferService.DescribeError(0, null));
            Assert.AreEqual("model-loading", InferService.ErrorCode("{\"code\": \"model-loading\"}"));
        }

        // Stop builds the scan after this wait (DetectionPinner.Finish): a keyframe goes to /infer every 2 s and the model
        // takes about 3 s (7 s cold), so a request is usually out when Stop is pressed, and what it finds must be uploaded.
        [Test]
        public void Stop_WaitsForTheReplyInFlight_ThenTheScanIsBuilt()
        {
            bool inFlight = true;
            double now = 100;
            System.Collections.IEnumerator wait = InferService.WaitForReply(() => inFlight, () => now, InferService.TimeoutSeconds);
            Assert.IsTrue(wait.MoveNext(), "a request is out: the scan is not built yet");
            now += 3;
            Assert.IsTrue(wait.MoveNext(), "still out after 3 s (a warm model's time)");
            now += 4;
            Assert.IsTrue(wait.MoveNext(), "and after 7 s (a cold one's)");
            inFlight = false;
            Assert.IsFalse(wait.MoveNext(), "the reply landed (and was placed): now the scan is built");
        }

        [Test]
        public void TheWait_EndsByTheRequestsTimeout_AndTakesNoFrameWithoutARequest()
        {
            double now = 0;
            System.Collections.IEnumerator stuck = InferService.WaitForReply(() => true, () => now, InferService.TimeoutSeconds);
            Assert.IsTrue(stuck.MoveNext());
            now = InferService.TimeoutSeconds - 0.01;
            Assert.IsTrue(stuck.MoveNext(), "up to the request's own timeout");
            now = InferService.TimeoutSeconds;
            Assert.IsFalse(stuck.MoveNext(), "never longer: by then the request has ended one way or the other");
            Assert.AreEqual(90, InferService.TimeoutSeconds, "the /infer timeout bounds the wait");

            Assert.IsFalse(InferService.WaitForReply(() => false, () => now, InferService.TimeoutSeconds).MoveNext(),
                           "nothing in flight: the scan is built at once, as before");
        }
    }

    public class SceneLabelsTests
    {
        [TestCase("COUCH", "sofa")]
        [TestCase("SCREEN", "tv")]
        [TestCase("STORAGE", "cabinet")]
        [TestCase("WALL_ART", "picture")]
        [TestCase("WALL_FACE", "wall")]
        [TestCase("INVISIBLE_WALL_FACE", "wall")]
        [TestCase("INNER_WALL_FACE", "wall")]
        [TestCase("DOOR_FRAME", "door")]
        [TestCase("window-frame", "window")]
        [TestCase("SEAT", "chair")]
        [TestCase("BATHTUB", "tub")]
        [TestCase("REFRIGERATOR", "appliance")]
        [TestCase("STAIRS", "stair")]
        [TestCase("OTHER", "unknown")]
        [TestCase("keyboard", "keyboard")]
        [TestCase("Floor", "floor")]
        public void ARuntimesLabel_FoldsOntoTheEditorsTag(string raw, string tag)
        {
            Assert.AreEqual(tag, SceneLabels.Normalize(raw));
        }

        [TestCase("GLOBAL_MESH")]
        [TestCase("WASHER_DRYER")]
        [TestCase("")]
        [TestCase("   ")]
        [TestCase(null)]
        public void StructureWithoutAClass_OrAnUnknownPhrase_HasNoTag(string raw)
        {
            Assert.IsNull(SceneLabels.Normalize(raw), "an unknown phrase of more than one word gives no tag, as on the web");
        }

        [Test]
        public void MetaLabels_ComeFromTheClassificationBits_MostSpecificFirst()
        {
            Assert.AreEqual("WALL_ART", SceneLabels.MetaPlaneLabel(PlaneClasses.WallFace | PlaneClasses.WallArt));
            Assert.AreEqual("FLOOR", SceneLabels.MetaPlaneLabel(PlaneClasses.Floor));
            Assert.AreEqual("INVISIBLE_WALL_FACE", SceneLabels.MetaPlaneLabel(PlaneClasses.InvisibleWallFace));
            Assert.IsNull(SceneLabels.MetaPlaneLabel(PlaneClasses.None));
            Assert.AreEqual("COUCH", SceneLabels.MetaBoxLabel(BoxClasses.Couch));
            Assert.AreEqual("WASHER_DRYER", SceneLabels.MetaBoxLabel(BoxClasses.WasherDryer));
            Assert.AreEqual("OTHER", SceneLabels.MetaBoxLabel(BoxClasses.Other));
            Assert.AreEqual(1u << 20, BoxClasses.Laptop, "AR Foundation 6.7.1's BoundingBoxClassifications.Laptop");
        }

        [Test]
        public void ObjectsFromTheScene_AlwaysHaveALabel()
        {
            Assert.AreEqual("sofa", SceneLabels.ObjectLabel("sofa", "COUCH"));
            Assert.AreEqual("washer dryer", SceneLabels.ObjectLabel(null, "WASHER_DRYER"));
            Assert.AreEqual("object", SceneLabels.ObjectLabel("unknown", "OTHER"));
            Assert.AreEqual("object", SceneLabels.ObjectLabel(null, null));
        }

        [TestCase("sofa", "COUCH", true)]
        [TestCase("couch", "sofa", true)]
        [TestCase("tv", "monitor", true)]
        [TestCase("monitor", "SCREEN", true)]
        [TestCase("shelf", "STORAGE", true)]
        [TestCase("desk", "TABLE", true)]
        [TestCase("chair", "TABLE", false)]
        [TestCase("lamp", "OTHER", false)]
        [TestCase("bed", "BED", true)]
        public void Adoption_PairsTheFamiliesTheWebPairs(string label, string scene, bool same)
        {
            Assert.AreEqual(same, SceneLabels.SameThing(label, scene));
        }

        [Test]
        public void Categories_AreMemorysBroadOnes()
        {
            Assert.AreEqual("furniture", SceneLabels.DefaultCategory("sofa"));
            Assert.AreEqual("electronics", SceneLabels.DefaultCategory("tv"));
            Assert.AreEqual("plant", SceneLabels.DefaultCategory("plant"));
            Assert.IsNull(SceneLabels.DefaultCategory("wall"));
            Assert.IsTrue(SceneLabels.IsStructural("door"));
            Assert.IsFalse(SceneLabels.IsStructural("sofa"));
            CollectionAssert.AreEqual(new[] { "chair", "table", "sofa", "bed", "lamp", "tv", "shelf", "desk", "plant", "door", "window", "other" },
                                      SceneLabels.QuickLabels, "the Spatial Editor's headset list, in its order");
        }
    }
}

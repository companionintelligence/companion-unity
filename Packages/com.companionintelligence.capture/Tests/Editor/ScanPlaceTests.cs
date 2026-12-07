// A scan's Place and its pose on Earth, the app's side (G20 and G30 of the Unity Scan review): the Places of
// `GET /projects`, the world a Place's scans go to, and `GET /worlds/:slug/scans/:scanId/geo-pose`, read as Companion-Scan's
// server/main.ts and server/world/scan_geo_routes.ts answer them. Neither route is in the Scan contract's fixtures yet, so
// the replies here are written from the server's code (ScanServer's table says so). The coordinates are made up.

using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace Companion.Capture.Tests
{
    public class ScanPlaceTests
    {
        [Test]
        public void ThePlaces_AreReadInTheServersOrder_WithoutRepeats_OrEntriesWithoutAnId()
        {
            const string reply = "[" +
                "{\"projectId\":\"proj-2\",\"name\":\"Kitchen\",\"updatedAt\":20,\"placeType\":\"room\"}," +
                "{\"projectId\":\"proj-default\",\"name\":\"Unassigned\",\"updatedAt\":10}," +
                "{\"name\":\"no id\"}," +
                "{\"projectId\":\"proj-2\",\"name\":\"Kitchen again\"}," +
                "\"not a Place\"," +
                "{\"projectId\":\"proj-3\"}," +
                "{\"projectId\":\"proj-4\",\"name\":\"  Hall  \"}]";
            Assert.IsTrue(ScanServer.TryParsePlaces(reply, out List<ScanPlace> places));
            CollectionAssert.AreEqual(new[] { "proj-2", "proj-default", "proj-3", "proj-4" }, places.Select(p => p.ProjectId).ToArray());
            CollectionAssert.AreEqual(new[] { "Kitchen", "Unassigned", "proj-3", "Hall" }, places.Select(p => p.Name).ToArray(),
                                      "a Place without a name goes by its id; a name is trimmed");
        }

        [TestCase("{\"error\":\"Not signed in\"}")]
        [TestCase("")]
        [TestCase(null)]
        [TestCase("not json")]
        public void AReplyThatIsNotAList_IsNoPlaces(string reply)
        {
            Assert.IsFalse(ScanServer.TryParsePlaces(reply, out List<ScanPlace> places));
            Assert.IsNull(places);
        }

        [Test]
        public void AnEmptyList_IsNoPlacesYet()
        {
            Assert.IsTrue(ScanServer.TryParsePlaces("[]", out List<ScanPlace> places));
            Assert.AreEqual(0, places.Count);
        }

        /// server/main.ts's projectWorldSlug: safeSlug(`project-${projectId}`), whose rules server/scan_id.ts has.
        [TestCase("proj-default", "project-proj-default")]
        [TestCase("proj-1a2B", "project-proj-1a2b")]
        [TestCase("Kitchen & Hall", "project-kitchen-hall")]
        [TestCase("a--b__c", "project-a-b__c")]
        [TestCase("x/", "project-x")]
        [TestCase("é", "project")]
        [TestCase(null, "default")]
        [TestCase("", "default")]
        public void APlacesScans_GoToItsWorld_AsTheServerNamesIt(string projectId, string slug)
        {
            Assert.AreEqual(slug, ScanServer.WorldSlug(projectId));
        }

        [Test]
        public void TheGeoPoseRoute_AndTheEditor_AreNamedByTheWorld()
        {
            Assert.AreEqual("/projects", ScanServer.ProjectsPath);
            Assert.AreEqual("/worlds/project-proj-2/scans/scan%201.glb/geo-pose", ScanServer.ScanGeoPosePath("project-proj-2", "scan 1.glb"));
            Assert.AreEqual("/editor?world=project-proj-2", ScanServer.EditorPath("project-proj-2"));
            Assert.AreEqual("/editor?world=default", ScanServer.EditorPath(null));
            Assert.Throws<System.ArgumentException>(() => ScanServer.ScanGeoPosePath("default", ""));
            Assert.Throws<System.ArgumentException>(() => ScanServer.ScanGeoPosePath("", "scan.glb"));
        }

        /// The route's reply (ScanGeoPoseReply, src/world/scan-geo.ts) with a pose: the heading is a TRUE bearing.
        private static string Placed(string heading, string accuracy = "3", string registered = "true") =>
            "{\"scanId\":\"scan-1\",\"filename\":\"scan-1.glb\",\"name\":\"Scan\",\"revision\":2," +
            "\"frame\":{\"origin\":{\"lat\":10.25,\"lng\":-20.5},\"originHeight\":null,\"registered\":" + registered + ",\"georefVersion\":1}," +
            "\"frameProblem\":null," +
            "\"pose\":{\"lat\":10.25,\"lng\":-20.5,\"height\":null,\"headingDeg\":" + heading + ",\"accuracyM\":" + accuracy +
            ",\"headingAccuracyDeg\":null,\"source\":\"georeference\",\"registered\":" + registered + ",\"distanceM\":1.5}," +
            "\"poseProblem\":null,\"anchor\":null,\"anchorHeld\":null,\"placement\":[1,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1]," +
            "\"calibratedPlacement\":null,\"maxRadiusM\":5000}";

        [Test]
        public void APose_IsTheScansPositionAndTrueHeading()
        {
            Assert.IsTrue(ScanServer.TryParseScanGeoPose(Placed("87.5"), out ScanGeoPose pose));
            Assert.IsTrue(pose.Placed);
            Assert.AreEqual(10.25, pose.Lat, 1e-9);
            Assert.AreEqual(-20.5, pose.Lng, 1e-9);
            Assert.AreEqual(87.5, pose.HeadingDeg.Value, 1e-9);
            Assert.AreEqual(3.0, pose.AccuracyM.Value, 1e-9);
            Assert.AreEqual("georeference", pose.Source);
            Assert.IsTrue(pose.Registered);
            Assert.AreEqual("", pose.Problem);
        }

        [TestCase("null", null)]
        [TestCase("-90", 270.0)]
        [TestCase("360", 0.0)]
        public void AHeading_IsFrom0ToUnder360_OrNone(string heading, double? expected)
        {
            Assert.IsTrue(ScanServer.TryParseScanGeoPose(Placed(heading, "null", "false"), out ScanGeoPose pose));
            Assert.AreEqual(expected.HasValue, pose.HeadingDeg.HasValue, "a scan pointing up or down has no heading");
            if (expected.HasValue) Assert.AreEqual(expected.Value, pose.HeadingDeg.Value, 1e-9);
            Assert.IsNull(pose.AccuracyM, "nothing says how accurate");
            Assert.IsFalse(pose.Registered, "a phone's fix: approximate");
        }

        [Test]
        public void NoPose_SaysWhy()
        {
            const string reply = "{\"scanId\":\"scan-1\",\"filename\":\"scan-1.glb\",\"name\":\"Scan\",\"revision\":0,\"frame\":null," +
                                 "\"frameProblem\":{\"reason\":\"no-origin\",\"message\":\"The Place is not on the map yet.\"},\"pose\":null," +
                                 "\"poseProblem\":{\"reason\":\"on-grid\",\"message\":\"This scan stands on the grid: nothing has said where it is yet.\"}," +
                                 "\"anchor\":null,\"anchorHeld\":null,\"placement\":[],\"calibratedPlacement\":null,\"maxRadiusM\":5000}";
            Assert.IsTrue(ScanServer.TryParseScanGeoPose(reply, out ScanGeoPose pose));
            Assert.IsFalse(pose.Placed);
            Assert.AreEqual("This scan stands on the grid: nothing has said where it is yet.", pose.Problem);
        }

        [TestCase("{}")]
        [TestCase("{\"error\":\"World not found\"}")]
        [TestCase("{\"pose\":\"here\"}")]
        [TestCase("{\"pose\":{\"lat\":200,\"lng\":0}}")]
        [TestCase("{\"pose\":{\"lat\":10.25}}")]
        [TestCase("[]")]
        [TestCase(null)]
        public void AReplyThatIsNotTheRoutes_IsNoPose(string reply)
        {
            Assert.IsFalse(ScanServer.TryParseScanGeoPose(reply, out ScanGeoPose pose));
            Assert.IsNull(pose);
        }
    }
}

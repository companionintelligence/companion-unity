using System;
using Companion.Geo;
using Companion.Geo.Places;
using NUnit.Framework;

namespace Companion.Apps.Compass.Tests
{
    public class CompassWalkingTests
    {
        private static readonly GeoPoint Start = new GeoPoint(37.8029, -122.4484);
        private static readonly GeoPoint End = new GeoPoint(37.803828, -122.448898);
        private const string Fixture = @"{""trip"":{""legs"":[{""shape"":""gxhbgA~_tphFoU??b^ob@?"",""summary"":{""time"":116},""maneuvers"":[
            {""type"":1,""instruction"":""Walk north."",""travel_mode"":""pedestrian"",""begin_shape_index"":0,""end_shape_index"":1},
            {""type"":15,""instruction"":""Turn left."",""travel_mode"":""pedestrian"",""begin_shape_index"":1,""end_shape_index"":2},
            {""type"":10,""instruction"":""Turn right."",""travel_mode"":""pedestrian"",""begin_shape_index"":2,""end_shape_index"":3},
            {""type"":4,""instruction"":""Arrive."",""travel_mode"":""pedestrian"",""begin_shape_index"":3,""end_shape_index"":3}]}]}}";

        [Test]
        public void WalkFollowsGeometryAndPausesWithoutAnAccurateFix()
        {
            var walk = WalkingRoute.Parse(Fixture, Start, End);
            walk.Locate(Start, 5);
            StringAssert.Contains("left", walk.Cue);
            Assert.AreEqual(147, walk.Total, 2);
            walk.Locate(new GeoPoint(37.80326, -122.4484), 5);
            Assert.AreEqual(270, walk.Bearing, 1);
            StringAssert.Contains("right", walk.Cue);
            walk.Locate(new GeoPoint(37.80326, -122.448898), 5);
            StringAssert.DoesNotContain("Arrive", walk.Cue);
            double before = walk.Progress;
            walk.Locate(new GeoPoint(37.80326, -122.44926), 5);
            Assert.AreEqual(WalkingRoute.Status.OffPath, walk.State);
            Assert.AreEqual(before, walk.Progress);
            walk.Locate(End, 90);
            Assert.AreEqual(WalkingRoute.Status.Weak, walk.State);
            Assert.AreEqual(before, walk.Progress);
            walk.Locate(End, 4);
            Assert.AreEqual(WalkingRoute.Status.Arrived, walk.State);
        }

        [Test]
        public void RejectsBadSnapsIncompleteTripsAndDriving()
        {
            Assert.Throws<FormatException>(() => WalkingRoute.Parse(Fixture, Start, Start));
            Assert.Throws<FormatException>(() => WalkingRoute.Parse(Fixture.Replace("pedestrian", "drive"), Start, End));
            Assert.Throws<FormatException>(() => WalkingRoute.Parse(Fixture.Replace("ob@?", "ob@"), Start, End));
            Assert.Throws<FormatException>(() => WalkingRoute.Parse("{}", Start, End));
        }

        [Test]
        public void NoWalkingRequestForMemory()
        {
            Assert.IsFalse(WalkingPages.Public(new Place("ciserver_1", "Office", PlaceSource.Memory, "office", 0, 0)));
        }
    }
}

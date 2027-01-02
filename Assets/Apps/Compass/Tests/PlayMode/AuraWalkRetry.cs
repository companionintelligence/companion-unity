#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using Companion.Core.Devices;
using Companion.Core.UI;
using Companion.Core.XR;
using Companion.Geo;
using Companion.Geo.Places;
using Companion.Geo.Unity;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.XR;
using Process = System.Diagnostics.Process;
using Object = UnityEngine.Object;

namespace Companion.Apps.Compass.Tests.PlayMode
{
    // Optional Editor captures. The ordinary tests need neither local photos nor an encoder.
    public partial class CompassScreenshotTests
    {

        [UnityTest]
        public IEnumerator AuraWalkRetryToFinish()
        {
            yield return StartCompassSignedOut(CompanionDevice.XrealAura);
            Assert.IsTrue(_app.Ui.Headset);
            yield return Press("I face north");
            Assert.IsTrue(_app.Session.Estimate.HasYaw);
            _app.Filters.SetRadius(5);
            PutPlaces();
            yield return new WaitForSecondsRealtime(.65f);
            yield return Press("Show places");
            yield return new WaitForSecondsRealtime(.35f);
            yield return Press("Search");
            foreach(string key in new[]{"G","A","R","D","E","N"}) yield return Press(key);
            yield return Press("Find");
            yield return Until(() => ListButtons().Any(b => b.name.StartsWith("Garden Pavilion", StringComparison.Ordinal)), 8, "Garden results");
            yield return RetryWalkUI();
        }
        [UnityTest]
        public IEnumerator QuestWalkRetryToFinish()
        {
            yield return StartCompassSignedOut(CompanionDevice.Quest3);
            Assert.IsTrue(_app.Ui.Headset);
            yield return Press("I face north");
            Assert.IsTrue(_app.Session.Estimate.HasYaw);
            _app.Filters.SetRadius(5);
            PutPlaces();
            yield return new WaitForSecondsRealtime(.65f);
            yield return Press("Show places");
            yield return new WaitForSecondsRealtime(.35f);
            yield return Press("Search");
            foreach(string key in new[]{"G","A","R","D","E","N"}) yield return Press(key);
            yield return Press("Find");
            yield return Until(() => ListButtons().Any(b => b.name.StartsWith("Garden Pavilion", StringComparison.Ordinal)), 8, "Garden results");
            yield return RetryWalkUI();
        }
        private IEnumerator RetryWalkUI()
        {
            const string fixture = @"{""trip"":{""legs"":[{""shape"":""gxhbgA~_tphFoU??b^ob@?"",""summary"":{""time"":116},""maneuvers"":[{""type"":1,""instruction"":""Walk north on Garden Walk."",""travel_mode"":""pedestrian"",""begin_shape_index"":0,""end_shape_index"":1},{""type"":15,""instruction"":""Turn left on Rose Lane."",""travel_mode"":""pedestrian"",""begin_shape_index"":1,""end_shape_index"":2},{""type"":10,""instruction"":""Turn right on Pavilion Path."",""travel_mode"":""pedestrian"",""begin_shape_index"":2,""end_shape_index"":3},{""type"":4,""instruction"":""Arrive at Garden Pavilion."",""travel_mode"":""pedestrian"",""begin_shape_index"":3,""end_shape_index"":3}]}]}}";
            int requests = 0;
            _app.Walks.Fetch = (from, to, token) => System.Threading.Tasks.Task.FromResult(++requests == 1 ? "{}" : fixture);
            yield return Press(ListButtons().First(b => b.name.StartsWith("Garden Pavilion", StringComparison.Ordinal)));
            Assert.AreEqual("osm_node_403", _app.Selected.Id);
            Debug.Log("[AuraWalk] 05-pavilion"); yield return new WaitForSecondsRealtime(.40f);
            yield return Press("Walk");
            Assert.AreEqual(0, requests);
            Debug.Log("[AuraWalk] 06-consent"); yield return new WaitForSecondsRealtime(.40f);
            yield return Press("Get route");
            Debug.Log("[AuraWalk] 07-retry"); yield return new WaitForSecondsRealtime(.40f);
            yield return Press("Retry");
            Debug.Log("[AuraWalk] 08-route"); yield return new WaitForSecondsRealtime(.40f);
            yield return Press("Start walk");
            var route = _app.Arrow.Route;
            Assert.NotNull(route);
            var head = CompanionRig.Instance.Head;
            var initial = head.rotation;
            _app.Session.rememberManualPosition = false;
            IEnumerator Move(double lat, double lon)
            {
                _app.Session.SetManualPosition(new GeoPoint(lat, lon), 4);
                yield return new WaitForSecondsRealtime(.28f);
            }
            try
            {
                Debug.Log("[AuraWalk] 09-walk"); yield return new WaitForSecondsRealtime(.40f);
                yield return Move(37.80316, -122.4484);
                Assert.AreEqual(0, route.Step);
                Debug.Log("[AuraWalk] 10-approach"); yield return new WaitForSecondsRealtime(.40f);
                yield return Move(37.80326, -122.4484);
                Assert.AreEqual(1, route.Step);
                Debug.Log("[AuraWalk] 11-left"); yield return new WaitForSecondsRealtime(.40f);
                yield return Move(37.80326, -122.44873);
                Debug.Log("[AuraWalk] 12-west"); yield return new WaitForSecondsRealtime(.40f);
                yield return Move(37.80326, -122.448898);
                Assert.AreEqual(2, route.Step);
                Debug.Log("[AuraWalk] 13-right"); yield return new WaitForSecondsRealtime(.40f);
                yield return Move(37.80326, -122.44926);
                Assert.AreEqual(WalkingRoute.Status.OffPath, route.State);
                Debug.Log("[AuraWalk] 14-off"); yield return new WaitForSecondsRealtime(.40f);
                head.rotation = initial;
                yield return Press(_app.Ui.Chip.Button);
                Debug.Log("[AuraWalk] 15-resume"); yield return new WaitForSecondsRealtime(.40f);
                yield return Press("Resume");
                yield return Move(37.80348, -122.448898);
                Assert.AreEqual(WalkingRoute.Status.Walking, route.State);
                Debug.Log("[AuraWalk] 16-return"); yield return new WaitForSecondsRealtime(.40f);
                yield return Move(37.803828, -122.448898);
                Assert.AreEqual(WalkingRoute.Status.Arrived, route.State);
                Debug.Log("[AuraWalk] 17-arrival"); yield return new WaitForSecondsRealtime(.40f);
                head.rotation = initial;
                yield return Press(_app.Ui.Chip.Button);
                Debug.Log("[AuraWalk] 18-finish"); yield return new WaitForSecondsRealtime(.40f);
                yield return Press("Finish");
                Assert.IsNull(_app.Selected);
                Assert.IsNull(_app.Arrow.Route);
                Assert.AreEqual(2, requests);
                Debug.Log("[AuraWalk] 19-explore"); yield return new WaitForSecondsRealtime(.40f);
            }
            finally { head.rotation = initial; }
        }

    }
}
#endif

// The Places list and a scan's pose on Earth (G20 and G30 of the Unity Scan review): the real UnityWebRequest calls of
// ScanServerClient against MockScanServer on a loopback port. Both carry the Companion Account token, as every Scan-server
// call but /health does, and a 401 is reported as the other routes' are. The coordinates are made up.

using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Companion.Core.Settings;
using NUnit.Framework;
using UnityEngine.TestTools;

namespace Companion.Capture.Tests.PlayMode
{
    public class ScanPlaceRequestsTests
    {
        private MockScanServer _server;
        private ServiceEndpoints _endpoints;
        private string _token;
        private int _unauthorized;

        [SetUp]
        public void SetUp()
        {
            ConfigOverrides.Store = new MemorySettingsStore();
            _server = new MockScanServer();
            _endpoints = ServiceEndpoints.CreateEmpty();
            _endpoints.SetAssetValue(CompanionService.ScanServer, _server.BaseUrl);
            _endpoints.devCleartextHosts.Add("127.0.0.1");
            _token = null;
            _unauthorized = 0;
        }

        [TearDown]
        public void TearDown()
        {
            _server.Dispose();
            UnityEngine.Object.DestroyImmediate(_endpoints);
            ConfigOverrides.ResetToDefaults();
        }

        private ScanServerClient Client()
        {
            var client = new ScanServerClient(_endpoints.Resolve(CompanionService.ScanServer), () => _token, () => "same-test-account");
            Assert.IsTrue(client.IsUsable, client.Problem);
            client.Unauthorized += _ => _unauthorized++;
            return client;
        }

        [Test]
        public void ADelayedKeyframeNeverUsesTheNextAccountsToken()
        {
            _token = "first";
            ApiResult result = default;
            var pending = Client().UploadKeyframe("session-a", 1, new byte[] { 1 }, "{}", r => result = r);
            _token = "second";
            Assert.IsFalse(pending.MoveNext());
            Assert.IsTrue(result.Unsent);
            Assert.IsFalse(result.Ok);
            Assert.AreEqual(0, _unauthorized);
        }

        [Test]
        public void ASignedOutScanIsNeverSentWithANewLogin()
        {
            ApiResult result = default;
            var pending = Client().UploadScan(new byte[] { 1 }, "room.glb", "{}", (r, name) => result = r);
            _token = "new-account";
            Assert.IsFalse(pending.MoveNext());
            Assert.IsTrue(result.Unsent);
            Assert.IsFalse(result.Ok);
            Assert.AreEqual(0, _unauthorized);
        }

        [UnityTest]
        public IEnumerator ThePlaces_AreListed_WithTheToken()
        {
            _server.RequiredToken = _token = "session-token-for-tests";
            _server.PlacesJson = "[{\"projectId\":\"proj-2\",\"name\":\"Kitchen\",\"updatedAt\":20},{\"projectId\":\"proj-default\",\"name\":\"Unassigned\",\"updatedAt\":10}]";
            ApiResult listed = default;
            yield return Client().ListPlaces(r => listed = r);
            Assert.IsTrue(listed.Ok, listed.Describe());
            Assert.IsTrue(ScanServer.TryParsePlaces(listed.Body, out List<ScanPlace> places));
            CollectionAssert.AreEqual(new[] { "Kitchen", "Unassigned" }, places.Select(p => p.Name).ToArray());
            KeyValuePair<string, string> sent = _server.Authorizations.Single(p => p.Key == "GET " + ScanServer.ProjectsPath);
            Assert.AreEqual("Bearer session-token-for-tests", sent.Value);
        }

        [UnityTest]
        public IEnumerator WithoutASignIn_TheList_Is401_AndTheAppHearsOfIt()
        {
            _server.RequiredToken = "session-token-for-tests";
            ApiResult listed = default;
            yield return Client().ListPlaces(r => listed = r);
            Assert.AreEqual(401, listed.Status);
            Assert.AreEqual(1, _unauthorized, "as for the session routes: the app can offer the sign-in");
        }

        [UnityTest]
        public IEnumerator AScansPose_IsAskedOfItsWorld_ByItsFileName()
        {
            const string reply = "{\"scanId\":\"scan-1\",\"filename\":\"scan 1.glb\",\"name\":\"Scan\",\"revision\":1,\"frame\":null,\"frameProblem\":null," +
                                 "\"pose\":{\"lat\":10.25,\"lng\":-20.5,\"height\":null,\"headingDeg\":87.5,\"accuracyM\":3,\"headingAccuracyDeg\":null," +
                                 "\"source\":\"hand-placed\",\"registered\":true,\"distanceM\":0},\"poseProblem\":null,\"anchor\":null,\"anchorHeld\":null," +
                                 "\"placement\":[],\"calibratedPlacement\":null,\"maxRadiusM\":5000}";
            string world = ScanServer.WorldSlug("proj-2");
            _server.SetScanGeoPose(world, "scan 1.glb", reply);
            ScanServerClient client = Client();

            ApiResult got = default;
            yield return client.GetScanGeoPose(world, "scan 1.glb", r => got = r);
            Assert.IsTrue(got.Ok, got.Describe());
            Assert.IsTrue(ScanServer.TryParseScanGeoPose(got.Body, out ScanGeoPose pose));
            Assert.IsTrue(pose.Placed);
            Assert.AreEqual(87.5, pose.HeadingDeg.Value, 1e-9);

            ApiResult other = default;
            yield return client.GetScanGeoPose(ScanServer.DefaultWorld, "scan 1.glb", r => other = r);
            Assert.AreEqual(404, other.Status, "the scan is not in the default world");
            CollectionAssert.AreEqual(new[] { "project-proj-2/scan 1.glb", "default/scan 1.glb" }, _server.GeoPoseRequests);
            Assert.AreEqual(0, _unauthorized);
        }
    }
}

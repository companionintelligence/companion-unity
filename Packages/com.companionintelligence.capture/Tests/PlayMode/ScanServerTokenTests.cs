// The Companion Account token on every Scan-server request: the real UnityWebRequest calls against MockScanServer on a
// loopback port, which records each request's Authorization header and can answer 401 as a server with sign-in on does.

using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Companion.Core.Settings;
using NUnit.Framework;
using UnityEngine.TestTools;

namespace Companion.Capture.Tests.PlayMode
{
    public class ScanServerTokenTests
    {
        private MockScanServer _server;
        private ServiceEndpoints _endpoints;
        private string _token;
        private int _unauthorized;

        [SetUp]
        public void SetUp()
        {
            // A finalize that lands forgets its session's pending record in the settings store: memory here, never the
            // Editor's own PlayerPrefs.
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

        /// A client that reads the token at each request, as the Scan app's does (from the Companion Account).
        private ScanServerClient Client()
        {
            var client = new ScanServerClient(_endpoints.Resolve(CompanionService.ScanServer), () => _token);
            Assert.IsTrue(client.IsUsable, client.Problem);
            client.Unauthorized += _ => _unauthorized++;
            return client;
        }

        private static readonly byte[] Jpeg = { 0xFF, 0xD8, 0xFF, 0xE0, 0, 16, 0x4A, 0x46, 0x49, 0x46, 0, 1, 0xFF, 0xD9 };
        private static readonly byte[] Glb = { 0x67, 0x6C, 0x54, 0x46, 2, 0, 0, 0, 12, 0, 0, 0 };

        [UnityTest]
        public IEnumerator EveryScanServerCall_CarriesTheToken_AndHealthDoesNot()
        {
            _server.RequiredToken = _token = "session-token-for-tests";
            ScanServerClient client = Client();

            ApiResult created = default;
            string session = null;
            yield return client.CreateSession((r, id) => { created = r; session = id; });
            Assert.IsTrue(created.Ok, "sessions: " + created.Describe());
            ApiResult keyframe = default;
            yield return client.UploadKeyframe(session, 0, Jpeg, "{\"index\":0}", r => keyframe = r);
            Assert.IsTrue(keyframe.Ok, "keyframes: " + keyframe.Describe());
            ApiResult finalized = default;
            yield return client.FinalizeSession(session, "{\"keyframeCount\":1}", r => finalized = r);
            Assert.IsTrue(finalized.Ok, "finalize: " + finalized.Describe());
            ApiResult uploaded = default;
            string stored = null;
            yield return client.UploadScan(Glb, "token-test.glb", "{}", (r, f) => { uploaded = r; stored = f; });
            Assert.IsTrue(uploaded.Ok, "upload: " + uploaded.Describe());
            // The mock has no list, image or /infer routes: what counts here is the header each one sent.
            yield return client.ListSessions(_ => { });
            yield return client.GetKeyframeImage(session, 0, (_, __) => { });
            yield return client.PostImage("/infer", Jpeg, "kf-0.jpg", new List<KeyValuePair<string, string>>(), 10, _ => { });
            ApiResult deletedScan = default, deletedSession = default;
            yield return client.DeleteScan(stored, r => deletedScan = r);
            yield return client.DeleteSession(session, r => deletedSession = r);
            Assert.IsTrue(deletedScan.Ok, "delete scan: " + deletedScan.Describe());
            Assert.IsTrue(deletedSession.Ok, "delete session: " + deletedSession.Describe());
            yield return client.CheckHealth(_ => { });

            KeyValuePair<string, string>[] seen = _server.Authorizations;
            var report = new StringBuilder();
            foreach (KeyValuePair<string, string> pair in seen) report.AppendLine(pair.Key + " -> " + (pair.Value == null ? "none" : "Bearer …"));
            string[] routes = { "POST /sessions", "POST /sessions/" + session + "/keyframes", "POST /sessions/" + session + "/finalize",
                                "POST /upload-scan", "GET /sessions", "GET /sessions/" + session + "/keyframes/kf-00000.jpg", "POST /infer",
                                "DELETE /scans/" + stored, "DELETE /sessions/" + session };
            foreach (string route in routes)
            {
                Assert.IsTrue(seen.Any(p => p.Key == route), route + " was not sent:\n" + report);
                Assert.AreEqual("Bearer session-token-for-tests", seen.First(p => p.Key == route).Value, route + " without the token:\n" + report);
            }
            Assert.IsNull(seen.Single(p => p.Key == "GET /health").Value, "the open health route gets no token");
            Assert.AreEqual(0, _unauthorized);
        }

        [UnityTest]
        public IEnumerator A401_IsReported_AndASignInTakesEffectOnTheNextRequest()
        {
            _server.RequiredToken = "session-token-for-tests";
            ScanServerClient client = Client();
            ApiResult first = default;
            yield return client.CreateSession((r, _) => first = r);
            Assert.AreEqual(401, first.Status);
            Assert.AreEqual(1, _unauthorized, "the app hears of the 401");
            Assert.IsNull(_server.Authorizations[0].Value, "no token yet");

            _token = "session-token-for-tests"; // signed in: the same client sends it from now on
            ApiResult second = default;
            yield return client.CreateSession((r, _) => second = r);
            Assert.IsTrue(second.Ok, second.Describe());
            Assert.AreEqual(1, _unauthorized);
        }

        [UnityTest]
        public IEnumerator WithoutASignIn_NoAuthorizationIsSent_AsBefore()
        {
            ScanServerClient client = Client();
            ApiResult created = default;
            yield return client.CreateSession((r, _) => created = r);
            Assert.IsTrue(created.Ok, created.Describe());
            Assert.IsNull(_server.Authorizations.Single().Value, "no token, no header");

            // The fixed token of the old constructor still works the same.
            var fixedToken = new ScanServerClient(_endpoints.Resolve(CompanionService.ScanServer), "configured-token");
            yield return fixedToken.CreateSession((r, _) => created = r);
            Assert.AreEqual("Bearer configured-token", _server.Authorizations.Last().Value);
        }
    }
}

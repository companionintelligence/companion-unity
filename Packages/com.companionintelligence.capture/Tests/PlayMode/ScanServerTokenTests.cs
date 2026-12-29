// The Companion Account token on every Scan-server request: the real UnityWebRequest calls against MockScanServer on a
// loopback port, which records each request's Authorization header and can answer 401 as a server with sign-in on does,
// after reading the body, before it, or by dropping the connection. An upload cut off twice asks whoami, whose 401 or
// 403 ends it, and a cancel while that check is out ends it with nothing more reported. Every attempt of a scan upload
// carries the same Idempotency-Key.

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
            // Through the mock's relay, which can drop a request's connection for real (Refusal.Dropped, DropNextUploads).
            _server = new MockScanServer(canGoOffline: true);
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
            var client = new ScanServerClient(_endpoints.Resolve(CompanionService.ScanServer), () => _token, () => "same-test-account");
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
            bool? has = null;
            yield return client.HasScan(stored, h => has = h);
            Assert.AreEqual(true, has, "whether the server has the scan");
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
                                "POST /upload-scan", "HEAD /scans/" + stored, "GET /sessions", "GET /sessions/" + session + "/keyframes/kf-00000.jpg", "POST /infer",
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

        /// A 401 that comes back after the token was renewed (a keyframe or an /infer sent before the renewal) is no refusal
        /// of the renewed token: each result says which token its request carried, by its stamp, so the app can tell
        /// (ScanApp.OnScanServerUnauthorized). The stamp is not the token.
        [UnityTest]
        public IEnumerator ARefusal_SaysWhichTokenItsRequestCarried_SoOneOfAnEarlierTokenIsToldApart()
        {
            _server.RequiredToken = "session-token-for-tests-2";
            _token = "session-token-for-tests-1";
            ScanServerClient client = Client();
            ApiResult reported = default;
            client.Unauthorized += r => reported = r;
            ApiResult refused = default;
            yield return client.CreateSession((r, _) => refused = r);
            Assert.AreEqual(401, refused.Status, refused.Describe());
            Assert.AreEqual(ScanServerClient.StampOf("session-token-for-tests-1"), reported.TokenStamp, "the report names the token the request carried");
            Assert.AreEqual(reported.TokenStamp, refused.TokenStamp, "and so does the request's own result");
            Assert.IsFalse(client.RefusedAnEarlierToken(reported), "the token sent now was refused");

            _token = "session-token-for-tests-2"; // renewed while the refusal was on its way
            Assert.IsTrue(client.RefusedAnEarlierToken(reported), "a refusal of the token before: the next request carries the new one");
            ApiResult next = default;
            yield return client.CreateSession((r, _) => next = r);
            Assert.IsTrue(next.Ok, next.Describe());
            Assert.AreEqual(ScanServerClient.StampOf("session-token-for-tests-2"), next.TokenStamp);
            Assert.IsFalse(client.RefusedAnEarlierToken(ApiResult.Refused("no request")), "a result that names no token is no earlier token's");

            // Signed out: a request with no token carries the empty token's stamp.
            _token = null;
            ApiResult none = default;
            yield return client.CreateSession((r, _) => none = r);
            Assert.AreEqual(ScanServerClient.StampOf(""), none.TokenStamp);
            Assert.AreEqual(ScanServerClient.StampOf(null), none.TokenStamp, "null and empty are both no token");
        }

        // ── An upload that gets no answer (UploadPolicy.ShouldCheckSignIn) ───────────────────────────────────────────

        private int Count(string route)
        {
            return _server.Authorizations.Count(p => p.Key == route);
        }

        /// The routes of the requests after the first to <paramref name="route"/>, in order (none when it was not asked).
        private List<string> After(string route)
        {
            return _server.Authorizations.Select(p => p.Key).SkipWhile(key => key != route).Skip(1).ToList();
        }

        // The server counts at least the client's attempts: UnityWebRequest's transport may send a request again by
        // itself, once, when a connection it reused closes before any answer.

        [UnityTest]
        public IEnumerator AnUploadCutOffTwice_AsksWhoAmI_AndAnExpiredSignInEndsItWithThe401()
        {
            _server.RequiredToken = "session-token-for-tests";
            _server.RefuseWith = MockScanServer.Refusal.Dropped;
            _token = "an-expired-token";
            ScanServerClient client = Client();
            ApiResult uploaded = default;
            yield return client.UploadScan(Glb, "cut-off.glb", "{}", (r, _) => uploaded = r, "sess-test-1");

            Assert.AreEqual(401, uploaded.Status, uploaded.Describe());
            Assert.AreEqual(1, _unauthorized, "the app hears of the 401 once, and asks for the sign-in");
            Assert.GreaterOrEqual(Count("POST /upload-scan"), UploadPolicy.NoResponsesBeforeSignInCheck);
            CollectionAssert.DoesNotContain(After("GET " + ScanServer.WhoAmIPath), "POST /upload-scan", "no attempt after whoami refused the token");
            Assert.IsNull(_server.Authorizations.Single(p => p.Key == "GET " + ScanServer.SignInStatusPath).Value, "the open status route gets no token");
            Assert.AreEqual("Bearer an-expired-token", _server.Authorizations.Single(p => p.Key == "GET " + ScanServer.WhoAmIPath).Value);
            Assert.IsEmpty(_server.Uploads);
        }

        [UnityTest]
        public IEnumerator AServerThatRefusesBeforeReading_EndsALargeUploadWithA401_HoweverTheRefusalArrives()
        {
            // server/main.ts's guard answers 401 before it reads a body; a client still sending a large one may see the
            // 401 or the connection closed. Either way the upload ends with the 401, and the app hears of it once.
            _server.RequiredToken = "session-token-for-tests";
            _server.RefuseWith = MockScanServer.Refusal.BeforeReading;
            ScanServerClient client = Client();
            var large = new byte[8 * 1024 * 1024];
            System.Array.Copy(Glb, large, Glb.Length);
            ApiResult uploaded = default;
            yield return client.UploadScan(large, "large.glb", "{}", (r, _) => uploaded = r, "sess-test-1");

            Assert.AreEqual(401, uploaded.Status, uploaded.Describe());
            Assert.AreEqual(1, _unauthorized);
            CollectionAssert.DoesNotContain(After("GET " + ScanServer.WhoAmIPath), "POST /upload-scan", "no attempt after whoami refused the token");
            Assert.LessOrEqual(Count("GET " + ScanServer.WhoAmIPath), 1);
            Assert.IsEmpty(_server.Uploads);
        }

        [UnityTest]
        public IEnumerator AKeyframeCutOffTwice_AsksWhoAmI_AndStopsForTheSignIn()
        {
            _server.RequiredToken = _token = "session-token-for-tests";
            ScanServerClient client = Client();
            string session = null;
            yield return client.CreateSession((r, id) => session = id);
            Assert.IsNotNull(session);

            _server.RefuseWith = MockScanServer.Refusal.Dropped;
            _token = "an-expired-token";
            ApiResult keyframe = default;
            yield return client.UploadKeyframe(session, 0, Jpeg, "{\"index\":0}", r => keyframe = r);
            Assert.AreEqual(401, keyframe.Status, keyframe.Describe());
            Assert.AreEqual(1, _unauthorized);
            string route = "POST /sessions/" + session + "/keyframes";
            Assert.GreaterOrEqual(Count(route), UploadPolicy.NoResponsesBeforeSignInCheck);
            Assert.AreEqual(1, Count("GET " + ScanServer.WhoAmIPath));
            CollectionAssert.DoesNotContain(After("GET " + ScanServer.WhoAmIPath), route, "no attempt after whoami refused the token");
            Assert.IsEmpty(_server.Keyframes);
        }

        // An account taken off the server's allowlist: whoami answers its token 403 (server/portal_auth.ts), while the guard
        // answers that token's uploads 401, which a large one never sees. The app hears of the 403 as of a 401: its own
        // check (core's DeviceSignIn.HandleUnauthorized) drops the token and opens the sign-in.

        [UnityTest]
        public IEnumerator AnAccountTheServerNoLongerTakes_EndsAScanUploadCutOffTwice_AsA401Does()
        {
            _server.RequiredToken = "session-token-for-tests";
            _server.RefuseWith = MockScanServer.Refusal.Dropped;
            _server.NotAllowedToken = _token = "token-of-an-account-taken-off-the-list";
            ScanServerClient client = Client();
            ApiResult uploaded = default;
            yield return client.UploadScan(Glb, "not-allowed.glb", "{}", (r, _) => uploaded = r, "sess-test-1");

            Assert.AreEqual(403, uploaded.Status, uploaded.Describe());
            Assert.AreEqual(1, _unauthorized, "the app hears of the refusal once, and asks for the sign-in");
            Assert.AreEqual("Bearer token-of-an-account-taken-off-the-list",
                            _server.Authorizations.Single(p => p.Key == "GET " + ScanServer.WhoAmIPath).Value);
            CollectionAssert.DoesNotContain(After("GET " + ScanServer.WhoAmIPath), "POST /upload-scan", "no third attempt");
            Assert.IsEmpty(_server.Uploads);
        }

        [UnityTest]
        public IEnumerator AnAccountTheServerNoLongerTakes_EndsAKeyframeCutOffTwice_AsA401Does()
        {
            _server.RequiredToken = _token = "session-token-for-tests";
            ScanServerClient client = Client();
            string session = null;
            yield return client.CreateSession((r, id) => session = id);
            Assert.IsNotNull(session);

            _server.RefuseWith = MockScanServer.Refusal.Dropped;
            _server.NotAllowedToken = _token = "token-of-an-account-taken-off-the-list";
            ApiResult keyframe = default;
            yield return client.UploadKeyframe(session, 0, Jpeg, "{\"index\":0}", r => keyframe = r);
            Assert.AreEqual(403, keyframe.Status, keyframe.Describe());
            Assert.AreEqual(1, _unauthorized, "the app hears of the refusal once, and asks for the sign-in");
            Assert.AreEqual(1, Count("GET " + ScanServer.WhoAmIPath));
            CollectionAssert.DoesNotContain(After("GET " + ScanServer.WhoAmIPath), "POST /sessions/" + session + "/keyframes", "no third attempt");
            Assert.IsEmpty(_server.Keyframes);
        }

        // Consent withdrawn (or Stop's drain run out) while an upload's sign-in check is out: CancelUploads aborts the
        // check, and the upload ends with its last attempt's own result. Nothing more is asked or reported, though whoami
        // would have refused the token.

        [UnityTest]
        public IEnumerator AKeyframeCancelledWhileItsSignInCheckIsOut_AsksAndReportsNothingMore()
        {
            _server.RequiredToken = _token = "session-token-for-tests";
            ScanServerClient client = Client();
            string session = null;
            yield return client.CreateSession((r, id) => session = id);
            Assert.IsNotNull(session);

            _server.RefuseWith = MockScanServer.Refusal.Dropped;
            _token = "an-expired-token";
            var cancel = new CancelDuringTheCheck(_server, client);
            ApiResult keyframe = default;
            yield return Alongside(client.UploadKeyframe(session, 0, Jpeg, "{\"index\":0}", r => { keyframe = r; cancel.Ended(); }), cancel.Step);

            cancel.AssertEndedAtOnce();
            Assert.AreEqual(0, keyframe.Status, "the cut-off attempt's own result: " + keyframe.Describe());
            Assert.AreEqual(0, _unauthorized, "a cancelled upload reports nothing more");
            Assert.AreEqual(0, Count("GET " + ScanServer.WhoAmIPath), "and asks nothing more");
            CollectionAssert.DoesNotContain(After("GET " + ScanServer.SignInStatusPath), "POST /sessions/" + session + "/keyframes", "nor tries again");
        }

        [UnityTest]
        public IEnumerator AScanUploadCancelledWhileItsSignInCheckIsOut_AsksAndReportsNothingMore()
        {
            _server.RequiredToken = "session-token-for-tests";
            _server.RefuseWith = MockScanServer.Refusal.Dropped;
            _token = "an-expired-token";
            ScanServerClient client = Client();
            var cancel = new CancelDuringTheCheck(_server, client);
            ApiResult uploaded = default;
            string stored = "unset";
            yield return Alongside(client.UploadScan(Glb, "withdrawn.glb", "{}", (r, f) => { uploaded = r; stored = f; cancel.Ended(); }, "sess-test-1"),
                                   cancel.Step);

            cancel.AssertEndedAtOnce();
            Assert.AreEqual(0, uploaded.Status, "the cut-off attempt's own result: " + uploaded.Describe());
            Assert.IsNull(stored);
            Assert.AreEqual(0, _unauthorized, "a cancelled upload reports nothing more");
            Assert.AreEqual(0, Count("GET " + ScanServer.WhoAmIPath), "and asks nothing more");
            CollectionAssert.DoesNotContain(After("GET " + ScanServer.SignInStatusPath), "POST /upload-scan", "nor tries again");
            Assert.IsEmpty(_server.Uploads);
        }

        /// Holds the server's answer to an upload's sign-in check, and cancels the client's uploads once the check is held.
        /// The server lets the held check go when it is disposed.
        private sealed class CancelDuringTheCheck
        {
            private readonly MockScanServer _server;
            private readonly ScanServerClient _client;
            private float _cancelledAt = -1f;
            private float _endedAt = -1f;

            public CancelDuringTheCheck(MockScanServer server, ScanServerClient client)
            {
                _server = server;
                _client = client;
                server.HoldSignInChecks = true;
            }

            public void Step()
            {
                if (_cancelledAt >= 0f || _server.HeldSignInChecks == 0) return;
                _cancelledAt = UnityEngine.Time.realtimeSinceStartup;
                _client.CancelUploads();
            }

            public void Ended()
            {
                _endedAt = UnityEngine.Time.realtimeSinceStartup;
            }

            public void AssertEndedAtOnce()
            {
                Assert.GreaterOrEqual(_cancelledAt, 0f, "the upload was cancelled while its sign-in check was out");
                Assert.GreaterOrEqual(_endedAt, _cancelledAt, "and ended after that");
                Assert.Less(_endedAt - _cancelledAt, UploadPolicy.ControlTimeoutSeconds / 2f,
                            "the check was aborted, not waited out to its timeout");
            }
        }

        /// Runs <paramref name="routine"/> as a coroutine would, the routines it yields included, and calls
        /// <paramref name="eachStep"/> before each of its steps and every frame it waits on a request: what the app's other
        /// code does meanwhile, such as a withdrawal.
        private static IEnumerator Alongside(IEnumerator routine, System.Action eachStep)
        {
            var nested = new Stack<IEnumerator>();
            nested.Push(routine);
            while (nested.Count > 0)
            {
                eachStep();
                IEnumerator top = nested.Peek();
                if (!top.MoveNext())
                {
                    nested.Pop();
                    continue;
                }
                if (top.Current is IEnumerator inner)
                {
                    nested.Push(inner); // a nested routine, or a wait such as WaitForSecondsRealtime, stepped here
                }
                else if (top.Current is UnityEngine.AsyncOperation request)
                {
                    while (!request.isDone)
                    {
                        eachStep();
                        yield return null;
                    }
                }
                else
                {
                    yield return top.Current;
                }
            }
        }

        [UnityTest]
        public IEnumerator LostAnswers_WithAGoodSignIn_AreRetried_UnderOneKey()
        {
            _server.RequiredToken = _token = "session-token-for-tests";
            _server.DropNextUploads(2);
            ScanServerClient client = Client();
            ApiResult uploaded = default;
            string stored = null;
            yield return client.UploadScan(Glb, "retried.glb", "{}", (r, f) => { uploaded = r; stored = f; }, "sess-test-1");

            Assert.IsTrue(uploaded.Ok, uploaded.Describe());
            Assert.IsNotNull(stored);
            Assert.AreEqual(1, Count("GET " + ScanServer.WhoAmIPath), "asked once, after the second lost answer");
            Assert.AreEqual(0, _unauthorized, "whoami took the token: nothing to sign in to");
            string[] keys = _server.UploadKeys;
            Assert.GreaterOrEqual(keys.Length, UploadPolicy.Attempts);
            CollectionAssert.AreEqual(Enumerable.Repeat(ScanServer.UploadKey("sess-test-1", Glb), keys.Length), keys,
                                      "every attempt names the same upload, so the server stores it once");
            Assert.AreEqual(1, _server.Uploads.Length);
        }

        [UnityTest]
        public IEnumerator LostAnswers_WithSignInOff_AskOnlyTheStatus()
        {
            _server.DropNextUploads(2);
            ScanServerClient client = Client();
            ApiResult uploaded = default;
            yield return client.UploadScan(Glb, "retried.glb", "{}", (r, _) => uploaded = r);

            Assert.IsTrue(uploaded.Ok, uploaded.Describe());
            Assert.AreEqual(1, Count("GET " + ScanServer.SignInStatusPath));
            Assert.AreEqual(0, Count("GET " + ScanServer.WhoAmIPath), "sign-in is off: there is no token to check");
            string[] keys = _server.UploadKeys;
            CollectionAssert.AreEqual(Enumerable.Repeat(ScanServer.UploadKey(null, Glb), keys.Length), keys);
            StringAssert.StartsWith("no-session:", keys[0], "an upload without a session is named by its GLB alone");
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

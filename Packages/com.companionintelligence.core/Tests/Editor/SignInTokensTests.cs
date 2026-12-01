using System.Collections.Generic;
using System.Linq;
using System.Text;
using Companion.Core.Auth;
using Companion.Core.Net;
using Companion.Core.Settings;
using Companion.Core.Tests.PlayMode;
using NUnit.Framework;

namespace Companion.Core.Tests
{
    /// <summary>
    /// The pieces the CI Portal sign-in adds to the shared sign-in code: the endpoints profile, refresh tokens and expiry
    /// in the kept session (old sessions still load), what a token reply and a JWT carry, the form body of a renewal,
    /// and that a Scan server's sign-in is otherwise as it was.
    /// </summary>
    public class SignInTokensTests
    {
        private const string ScanAddress = "https://scan.example.org:5173";
        private const string ScanSessionKey = "Companion.Account.companion-unity-scan.https%3A%2F%2Fscan.example.org%3A5173.Session";

        private static EndpointUrl Url(string raw)
        {
            Assert.IsTrue(EndpointUrl.TryParse(raw, out EndpointUrl url, out string error), error);
            return url;
        }

        // ── The endpoints ────────────────────────────────────────────────────────────────────────────────────────────

        [Test]
        public void TheScanServerProfile_IsTheDefault_WithTodaysRoutes()
        {
            DeviceSignInEndpoints scan = DeviceSignInEndpoints.ScanServer;
            Assert.AreEqual("/authenticate/device/code", scan.CodePath);
            Assert.AreEqual("/authenticate/device/token", scan.TokenPath);
            Assert.AreEqual("/authenticate/status", scan.StatusPath);
            Assert.AreEqual("/authenticate/whoami", scan.WhoAmIPath);
            Assert.IsNull(scan.Scope);
            Assert.AreEqual("Scan server", scan.ServerLabel);
            var signIn = new DeviceSignIn(new FakeSignInServer(), null, DeviceClientIds.Scan, Url(ScanAddress), "Quest 3", "Android OS 14");
            Assert.AreSame(DeviceSignInEndpoints.ScanServer, signIn.Endpoints);
            Assert.IsNull(signIn.Enabled, "a Scan server is asked whether it signs in");
        }

        [Test]
        public void ThePortalProfile_HasNoStatusOrWhoAmI_AndAsksForTheOpenIdScopes()
        {
            DeviceSignInEndpoints portal = DeviceSignInEndpoints.Portal;
            Assert.AreEqual("/api/auth/device/code", portal.CodePath);
            Assert.AreEqual("/api/auth/device/token", portal.TokenPath);
            Assert.IsNull(portal.StatusPath);
            Assert.IsNull(portal.WhoAmIPath);
            Assert.AreEqual("openid profile email", portal.Scope);
            Assert.AreEqual("CI Portal", portal.ServerLabel);
            Assert.AreEqual("/api/auth/oauth2/token", PortalSignIn.RefreshPath);
            Assert.Throws<System.ArgumentException>(() => new DeviceSignInEndpoints(" ", "/t", null, null, null, "x"));
            Assert.Throws<System.ArgumentException>(() => new DeviceSignInEndpoints("/c", "/t", null, null, null, ""));
            var custom = new DeviceSignInEndpoints(" /c ", "/t", " ", "", " a b ", " Hub ");
            Assert.AreEqual("/c", custom.CodePath);
            Assert.IsNull(custom.StatusPath, "blank is none");
            Assert.IsNull(custom.WhoAmIPath);
            Assert.AreEqual("a b", custom.Scope);
            Assert.AreEqual("Hub", custom.ServerLabel);
        }

        // ── A Scan server's sign-in keeps what it kept ───────────────────────────────────────────────────────────────

        [Test]
        public void AScanServerSignIn_KeepsItsExpiry_AndNoRefreshToken()
        {
            long now = 1_767_225_600_000;
            var server = new FakeSignInServer { Clock = () => now };
            var settings = new MemorySettingsStore();
            var signIn = new DeviceSignIn(server, SettingsSignInStore.For(settings, DeviceClientIds.Scan, Url(ScanAddress)), DeviceClientIds.Scan,
                                          Url(ScanAddress), "Quest 3", "Android OS 14", () => now, unixTimeMs: () => now);
            signIn.Begin();
            Assert.AreEqual(new[] { DeviceSignIn.StatusPath, DeviceSignIn.CodePath }, server.Requests.Select(r => r.Path).ToArray());
            StringAssert.DoesNotContain("scope", server.Requests[1].Body, "a Scan server is asked for no scope");
            server.Approve();
            for (int i = 0; i < 50; i++)
            {
                now += 100;
                signIn.Tick();
            }
            Assert.AreEqual(DeviceSignInState.SignedIn, signIn.State, signIn.Message);

            ShellSession kept = SettingsSignInStore.For(settings, DeviceClientIds.Scan, Url(ScanAddress)).Session;
            Assert.AreEqual(server.LastToken, kept.token);
            Assert.AreEqual(now + 604_800_000L, kept.expiresAtUnixMs, "the reply's expires_in (7 days) from now");
            Assert.IsNull(kept.refreshToken);
            Assert.IsNull(kept.scope);
            Assert.AreEqual("someone@example.org", kept.email);
            string json = settings.GetString(ScanSessionKey);
            StringAssert.DoesNotContain("refresh_token", json);
            StringAssert.StartsWith("{\"token\":\"" + server.LastToken + "\",\"email\":\"someone@example.org\",\"name\":\"Someone Example\"", json);
        }

        [Test]
        public void TheReplysEmailAndName_WinOverTheTokensClaims_EvenANullName()
        {
            long now = 1_767_225_600_000;
            var server = new FakeSignInServer { Clock = () => now };
            string jwt = FakePortal.Jwt("{\"email\":\"from-the-jwt@example.org\",\"name\":\"From The JWT\"}");
            server.Enqueue(DeviceSignIn.TokenPath, FakeSignInServer.Json(200, "{\"access_token\":\"" + jwt + "\",\"token_type\":\"Bearer\",\"email\":\"from-the-reply@example.org\",\"name\":null}"));
            var signIn = new DeviceSignIn(server, null, DeviceClientIds.Scan, Url(ScanAddress), "Quest 3", "Android OS 14", () => now);
            signIn.Begin();
            now += 5000;
            signIn.Tick();
            Assert.AreEqual(DeviceSignInState.SignedIn, signIn.State, signIn.Message);
            Assert.AreEqual("from-the-reply@example.org", signIn.Email);
            Assert.IsNull(signIn.Name, "the reply said null: the token's claims are not asked");
        }

        [Test]
        public void WhoAmI_UpdatesTheAccount_AndKeepsTheRefreshTokenExpiryAndScope()
        {
            long now = 1_767_225_600_000;
            var server = new FakeSignInServer { Clock = () => now };
            var store = new MemorySignInStore();
            var signIn = new DeviceSignIn(server, store, DeviceClientIds.Scan, Url(ScanAddress), "Quest 3", "Android OS 14", () => now);
            signIn.Begin();
            server.Approve();
            now += 5000;
            signIn.Tick();
            Assert.AreEqual(DeviceSignInState.SignedIn, signIn.State);
            store.Session = new ShellSession
            {
                token = store.Session.token, server = store.Session.server, email = store.Session.email, name = store.Session.name,
                refreshToken = "kept-refresh-token", expiresAtUnixMs = 42, scope = "openid",
            };
            server.Name = "Renamed Person";
            signIn.ValidateStoredSession();
            Assert.AreEqual("Renamed Person", store.Session.name);
            Assert.AreEqual("kept-refresh-token", store.Session.refreshToken);
            Assert.AreEqual(42, store.Session.expiresAtUnixMs);
            Assert.AreEqual("openid", store.Session.scope);
        }

        // ── The kept session ─────────────────────────────────────────────────────────────────────────────────────────

        [Test]
        public void ASessionKeptBeforeRefreshTokens_StillLoads_AndIsWrittenBackAsItWas()
        {
            var settings = new MemorySettingsStore();
            const string old = "{\"token\":\"t-old\",\"email\":\"someone@example.org\",\"name\":null}";
            settings.SetString(ScanSessionKey, old);
            SettingsSignInStore store = SettingsSignInStore.For(settings, DeviceClientIds.Scan, Url(ScanAddress));
            ShellSession session = store.Session;
            Assert.AreEqual("t-old", session.token);
            Assert.AreEqual("someone@example.org", session.email);
            Assert.IsNull(session.name);
            Assert.IsNull(session.refreshToken);
            Assert.AreEqual(0, session.expiresAtUnixMs);
            Assert.IsNull(session.scope);
            store.Session = session;
            Assert.AreEqual(old, settings.GetString(ScanSessionKey), "no new fields for a session without them");
        }

        [Test]
        public void ARefreshTokenExpiryAndScope_RoundTrip_UnderTheSameKey()
        {
            var settings = new MemorySettingsStore();
            SettingsSignInStore store = SettingsSignInStore.For(settings, DeviceClientIds.Compass, Url("https://portal.example.org"));
            store.Session = new ShellSession { token = "a.b.c", email = "e@example.org", name = "N", refreshToken = "r-1", expiresAtUnixMs = 1_767_229_200_000, scope = "openid profile email" };
            Assert.AreEqual("Companion.Account.companion-unity-compass.https%3A%2F%2Fportal.example.org.Session", settings.Keys.Single());
            Assert.AreEqual("{\"token\":\"a.b.c\",\"email\":\"e@example.org\",\"name\":\"N\",\"refresh_token\":\"r-1\",\"expires_at_ms\":\"1767229200000\",\"scope\":\"openid profile email\"}",
                            settings.GetString(settings.Keys.Single()));
            ShellSession back = SettingsSignInStore.For(settings, DeviceClientIds.Compass, Url("https://portal.example.org")).Session;
            Assert.AreEqual("r-1", back.refreshToken);
            Assert.AreEqual(1_767_229_200_000, back.expiresAtUnixMs);
            Assert.AreEqual("openid profile email", back.scope);
            store.Session = null;
            Assert.AreEqual(0, settings.Count, "signing out drops both tokens");

            settings.SetString(ScanSessionKey, "{\"token\":\"t\",\"expires_at_ms\":\"soon\",\"refresh_token\":\"\"}");
            ShellSession odd = SettingsSignInStore.For(settings, DeviceClientIds.Scan, Url(ScanAddress)).Session;
            Assert.AreEqual(0, odd.expiresAtUnixMs, "an expiry that is not a number is unknown");
            Assert.IsNull(odd.refreshToken, "an empty refresh token is none");
        }

        // ── A token reply and a JWT ──────────────────────────────────────────────────────────────────────────────────

        [Test]
        public void ATokenReply_GivesItsTokensExpiryAndScope()
        {
            Assert.IsTrue(TokenReply.TryRead("{\"access_token\":\"a\",\"token_type\":\"bearer\",\"expires_in\":3600,\"refresh_token\":\"r\",\"scope\":\" openid email \"}",
                                             1000, out string access, out string refresh, out long expiresAt, out string scope));
            Assert.AreEqual("a", access);
            Assert.AreEqual("r", refresh);
            Assert.AreEqual(1000 + 3_600_000, expiresAt);
            Assert.AreEqual("openid email", scope);

            Assert.IsTrue(TokenReply.TryRead("{\"access_token\":\"a\"}", 1000, out _, out refresh, out expiresAt, out scope), "only the access token is needed");
            Assert.IsNull(refresh);
            Assert.AreEqual(0, expiresAt);
            Assert.IsNull(scope);
            Assert.IsTrue(TokenReply.TryRead("{\"access_token\":\"a\",\"expires_in\":-5}", 1000, out _, out _, out expiresAt, out _));
            Assert.AreEqual(0, expiresAt, "a non-positive expires_in is unknown");

            Assert.IsFalse(TokenReply.TryRead("{\"access_token\":\"a\",\"token_type\":\"mac\"}", 0, out access, out _, out _, out _));
            Assert.IsNull(access);
            Assert.IsFalse(TokenReply.TryRead("{\"access_token\":\"\"}", 0, out _, out _, out _, out _));
            Assert.IsFalse(TokenReply.TryRead("<html>", 0, out _, out _, out _, out _));
            Assert.IsFalse(TokenReply.TryRead(null, 0, out _, out _, out _, out _));
        }

        [Test]
        public void AJwtsPayload_IsReadAsJson_WithoutPadding()
        {
            // 22 bytes: plain base64 would pad it with "==", and "?>?" comes out as "Pz4/", which base64url writes "Pz4_".
            string payload = "{\"a\":\"?>?\",\"n\":\"Zoë\"}";
            string part = FakePortal.Base64Url(payload);
            StringAssert.DoesNotContain("=", part);
            StringAssert.Contains("_", part);
            Assert.AreEqual(payload, JwtClaims.PayloadJson("h." + part + ".s"));
            Assert.AreEqual(payload, JwtClaims.PayloadJson("h." + part + "."), "an unsigned JWT");
            Assert.AreEqual(payload, Encoding.UTF8.GetString(JwtClaims.Base64UrlDecode(part + "==")), "padding is taken too");
            Assert.IsNull(JwtClaims.Base64UrlDecode("abcde"), "a length no base64 has");
            Assert.IsNull(JwtClaims.PayloadJson(".x.y"));
            Assert.IsNull(JwtClaims.PayloadJson("h.." ));
            Assert.IsNull(JwtClaims.PayloadJson("h." + part + ".s." + part));
            Assert.IsNull(JwtClaims.PayloadJson("h." + new string('A', JwtClaims.MaxTokenLength) + ".s"), "too long to read");
            CollectionAssert.AreEqual(new[] { "x", "y" }, JwtClaims.Audiences("{\"aud\":[\"x\",\"y\"]}"));
            CollectionAssert.AreEqual(new[] { "x" }, JwtClaims.Audiences("{\"aud\":\"x\"}"));
            Assert.IsEmpty(JwtClaims.Audiences(null));
        }

        [Test]
        public void MiniJson_ReadsAStringOrAListOfStrings()
        {
            Assert.IsTrue(MiniJson.TryGetStrings("{\"aud\":\"one\"}", "aud", out List<string> values));
            CollectionAssert.AreEqual(new[] { "one" }, values);
            Assert.IsTrue(MiniJson.TryGetStrings("{\"x\":{\"aud\":\"no\"},\"aud\":[ \"a\" , 2, null, {\"b\":[\"c\"]}, [\"d\"], \"e\\\"f\" ],\"z\":1}", "aud", out values));
            CollectionAssert.AreEqual(new[] { "a", "e\"f" }, values, "only the top-level array's strings");
            Assert.IsTrue(MiniJson.TryGetStrings("{\"aud\":[]}", "aud", out values));
            Assert.IsEmpty(values);
            Assert.IsFalse(MiniJson.TryGetStrings("{\"aud\":5}", "aud", out values));
            Assert.IsNull(values);
            Assert.IsFalse(MiniJson.TryGetStrings("{\"aud\":[\"a\"", "aud", out _), "unterminated");
            Assert.IsFalse(MiniJson.TryGetStrings("{\"aud\":[\"a\" \"b\"]}", "aud", out _), "no comma");
            Assert.IsFalse(MiniJson.TryGetStrings("{}", "aud", out _));
            Assert.IsFalse(MiniJson.TryGetStrings(null, "aud", out _));
        }

        // ── The renewal's body ───────────────────────────────────────────────────────────────────────────────────────

        [Test]
        public void AFormPost_EncodesEachNameAndValue()
        {
            HttpCall call = HttpCall.PostForm("https://portal.example.org/api/auth/oauth2/token",
                                              ("grant_type", "refresh_token"), ("refresh_token", "abc DEF+/=&?"), ("client_id", "companion-unity-scan"), ("empty", null));
            Assert.AreEqual("POST", call.Method);
            Assert.AreEqual("https://portal.example.org/api/auth/oauth2/token", call.Url, "nothing secret in the URL");
            Assert.AreEqual("application/x-www-form-urlencoded", call.Headers["Content-Type"]);
            Assert.AreEqual("grant_type=refresh_token&refresh_token=abc%20DEF%2B%2F%3D%26%3F&client_id=companion-unity-scan&empty=",
                            Encoding.UTF8.GetString(call.Body));
            Assert.AreEqual(0, HttpCall.PostForm("https://x.example.org").Body.Length);
        }
    }
}

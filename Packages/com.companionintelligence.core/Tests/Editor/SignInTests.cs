using Companion.Core.Auth;
using Companion.Core.Net;
using NUnit.Framework;

namespace Companion.Core.Tests
{
    public class SignInTests
    {
        private const string Scheme = "com.companionintelligence.scan.unity";
        private const string Code = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

        [Test]
        public void Pkce_MatchesTheRfc7636Example()
        {
            var pkce = Pkce.FromVerifier("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk");
            Assert.AreEqual("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", pkce.Challenge);
        }

        [Test]
        public void Pkce_CreateMakesFreshPairsOfTheServersShape()
        {
            var seen = new System.Collections.Generic.HashSet<string>();
            for (int i = 0; i < 50; i++)
            {
                var pkce = Pkce.Create();
                Assert.IsTrue(Pkce.HasCodeShape(pkce.Verifier), pkce.Verifier);
                Assert.IsTrue(Pkce.HasCodeShape(pkce.Challenge), pkce.Challenge);
                Assert.AreEqual(Pkce.ChallengeOf(pkce.Verifier), pkce.Challenge);
                Assert.IsTrue(seen.Add(pkce.Verifier), "a verifier is never made twice");
            }
        }

        [TestCase(Scheme + "://auth?code=" + Code, Code)]
        [TestCase(Scheme + "://auth?state=x&code=" + Code + "#frag", Code)]
        [TestCase(Scheme + "://auth?code=short", null)]
        [TestCase(Scheme + "://other?code=" + Code, null)]
        [TestCase("https://evil.example/auth?code=" + Code, null)]
        [TestCase(Scheme + "://auth", null)]
        public void SignInReturn_AcceptsOnlyTheServersReturn(string url, string expected)
        {
            Assert.AreEqual(expected, SignInReturn.CodeOf(url, Scheme));
        }

        [Test]
        public void ShellSignIn_BeginTakeAndComplete()
        {
            long now = 1_000_000;
            var store = new MemorySignInStore();
            var signIn = new ShellSignIn(store, "unity-scan", Scheme, () => now);
            EndpointUrl.TryParse("https://scan.example.org:5173", out var server, out _);

            var pkce = Pkce.FromVerifier("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk");
            var url = signIn.Begin(server, pkce);
            Assert.AreEqual("https://scan.example.org:5173/authenticate/oidc?shell=unity-scan&challenge=" + pkce.Challenge, url);
            Assert.IsTrue(signIn.Waiting());

            Assert.IsFalse(signIn.TakeReturn("https://evil.example/auth?code=" + Code, out _), "another scheme changes nothing");
            Assert.IsTrue(signIn.Waiting());

            Assert.IsTrue(signIn.TakeReturn(Scheme + "://auth?code=" + Code, out var exchange));
            Assert.AreEqual(pkce.Verifier, exchange.Verifier);
            Assert.AreEqual("/authenticate/shell/exchange", exchange.Path);
            StringAssert.Contains("\"verifier\":\"" + pkce.Verifier + "\"", exchange.BodyJson());
            Assert.IsFalse(signIn.Waiting());

            Assert.AreEqual(ShellSignIn.Outcome.Failed, signIn.CompleteExchange(exchange, 401, "{\"error\":\"expired\"}", out var message));
            StringAssert.Contains("401", message);
            Assert.IsNull(store.Session);

            Assert.AreEqual(ShellSignIn.Outcome.SignedIn, signIn.CompleteExchange(exchange, 200, "{\"token\":\"t\",\"email\":\"a@b.c\"}", out _));
            Assert.AreEqual("t", store.Session.token);
            Assert.AreEqual("https://scan.example.org:5173", store.Session.server);
        }

        [Test]
        public void ShellSignIn_IgnoresARepeatedCode_AndAnExpiredSignIn()
        {
            long now = 0;
            var store = new MemorySignInStore();
            var signIn = new ShellSignIn(store, "unity-scan", Scheme, () => now);
            EndpointUrl.TryParse("https://scan.example.org", out var server, out _);

            signIn.Begin(server);
            Assert.IsTrue(signIn.TakeReturn(Scheme + "://auth?code=" + Code, out _));
            signIn.Begin(server);
            Assert.IsFalse(signIn.TakeReturn(Scheme + "://auth?code=" + Code, out _), "a code handed over before is ignored");

            signIn.Begin(server);
            now += ShellSignIn.PendingTtlMs + 1;
            Assert.IsFalse(signIn.Waiting());
            Assert.IsFalse(signIn.TakeReturn(Scheme + "://auth?code=" + Code.Replace('A', 'B'), out _));
        }
    }
}

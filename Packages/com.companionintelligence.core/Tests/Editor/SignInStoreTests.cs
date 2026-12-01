using System.Collections.Generic;
using System.Linq;
using Companion.Core.Auth;
using Companion.Core.Net;
using Companion.Core.Settings;
using NUnit.Framework;

namespace Companion.Core.Tests
{
    /// <summary>
    /// The sign-in store on the settings store (PlayerPrefs on a device): one per app and server origin, so a token is
    /// only ever read back for the server that issued it. Every test uses an in-memory store, never the real PlayerPrefs.
    /// </summary>
    public class SignInStoreTests
    {
        private static EndpointUrl Url(string raw)
        {
            Assert.IsTrue(EndpointUrl.TryParse(raw, out EndpointUrl url, out string error), error);
            return url;
        }

        [Test]
        public void TheSession_RoundTrips_UnderAKeyForTheAppAndOrigin()
        {
            var settings = new MemorySettingsStore();
            SettingsSignInStore store = SettingsSignInStore.For(settings, DeviceClientIds.Scan, Url("https://scan.example.org:5173"));
            Assert.IsNull(store.Session);
            store.Session = new ShellSession { token = "t-1", email = "someone@example.org", name = "Some \"One\"\nExample" };

            Assert.AreEqual("Companion.Account.companion-unity-scan.https%3A%2F%2Fscan.example.org%3A5173.Session", settings.Keys.Single());
            Assert.Greater(settings.Saves, 0, "saved at once: a token must survive the app being killed");
            ShellSession back = SettingsSignInStore.For(settings, DeviceClientIds.Scan, Url("https://scan.example.org:5173")).Session;
            Assert.AreEqual("t-1", back.token);
            Assert.AreEqual("someone@example.org", back.email);
            Assert.AreEqual("Some \"One\"\nExample", back.name, "quotes and line breaks survive");
            Assert.AreEqual("https://scan.example.org:5173", back.server);

            store.Session = null;
            Assert.IsNull(store.Session);
            Assert.AreEqual(0, settings.Count, "signing out leaves nothing behind");
        }

        [Test]
        public void AppsAndOrigins_AreKeptApart()
        {
            var settings = new MemorySettingsStore();
            EndpointUrl scan = Url("https://scan.example.org:5173");
            SettingsSignInStore.For(settings, DeviceClientIds.Scan, scan).Session = new ShellSession { token = "scan-token" };
            SettingsSignInStore.For(settings, DeviceClientIds.Compass, scan).Session = new ShellSession { token = "compass-token" };

            Assert.AreEqual("scan-token", SettingsSignInStore.TokenFor(settings, DeviceClientIds.Scan, scan));
            Assert.AreEqual("compass-token", SettingsSignInStore.TokenFor(settings, DeviceClientIds.Compass, scan));
            Assert.IsNull(SettingsSignInStore.TokenFor(settings, DeviceClientIds.Avatar, scan));
            Assert.IsNull(SettingsSignInStore.TokenFor(settings, DeviceClientIds.Scan, Url("https://scan.example.org:5174")), "another port is another server");
            Assert.IsNull(SettingsSignInStore.TokenFor(settings, DeviceClientIds.Scan, Url("http://scan.example.org:5173")), "and plain http another origin");
            Assert.IsNull(SettingsSignInStore.TokenFor(settings, DeviceClientIds.Scan, default), "no server, no token");
        }

        [TestCase("https://scan.example.org:5173", "https://scan.example.org:5173")]
        [TestCase("https://SCAN.Example.org:5173/", "https://scan.example.org:5173")]
        [TestCase("https://scan.example.org:5173/base/path", "https://scan.example.org:5173")]
        [TestCase("https://scan.example.org", "https://scan.example.org")]
        [TestCase("https://scan.example.org:443", "https://scan.example.org")]
        [TestCase("scan.example.org:5173", "https://scan.example.org:5173")]
        [TestCase("http://192.168.1.20:8000", "http://192.168.1.20:8000")]
        [TestCase("https://[fd7a:115c::1]:5173", "https://[fd7a:115c::1]:5173")]
        public void TheOrigin_IsSchemeHostAndPort_WithoutThePath(string server, string origin)
        {
            Assert.AreEqual(origin, SettingsSignInStore.OriginOf(Url(server)));
        }

        [Test]
        public void ThePathOfTheAddress_DoesNotSplitTheSignIn()
        {
            var settings = new MemorySettingsStore();
            SettingsSignInStore.For(settings, DeviceClientIds.Scan, Url("https://scan.example.org:5173")).Session = new ShellSession { token = "t" };
            Assert.AreEqual("t", SettingsSignInStore.TokenFor(settings, DeviceClientIds.Scan, Url("https://scan.example.org:5173/scan")));
        }

        [Test]
        public void WithoutASettingsStore_ItUsesConfigOverridesStore_AsItIsThen()
        {
            using (var sandbox = new OverrideSandbox())
            {
                var store = new SettingsSignInStore(null, DeviceClientIds.Avatar, "https://scan.example.org:5173");
                store.Session = new ShellSession { token = "t" };
                Assert.AreEqual(1, sandbox.Store.Count);
                var other = new MemorySettingsStore();
                ConfigOverrides.Store = other;
                Assert.IsNull(store.Session, "read from the store in place now");
                ConfigOverrides.Store = sandbox.Store;
                Assert.AreEqual("t", store.Session.token);
            }
        }

        [Test]
        public void PendingAndSeenCodes_RoundTrip_SoShellSignInCanUseItToo()
        {
            var settings = new MemorySettingsStore();
            var store = new SettingsSignInStore(settings, "unity-scan", "https://scan.example.org:5173");
            store.Pending = new PendingSignIn { verifier = "v", server = "https://scan.example.org:5173", startedAtMs = 1234567890123 };
            store.SeenCodes = new List<string> { "a", "b" };
            var back = new SettingsSignInStore(settings, "unity-scan", "https://scan.example.org:5173");
            Assert.AreEqual("v", back.Pending.verifier);
            Assert.AreEqual(1234567890123, back.Pending.startedAtMs);
            CollectionAssert.AreEqual(new[] { "a", "b" }, back.SeenCodes);
            back.Pending = null;
            back.SeenCodes = new List<string>();
            Assert.IsNull(store.Pending);
            Assert.IsEmpty(store.SeenCodes);

            // The PKCE sign-in keeps its pending sign-in and its token in the same store.
            long now = 1_000_000;
            var shell = new ShellSignIn(store, "unity-scan", "com.companionintelligence.scan.unity", () => now);
            shell.Begin(Url("https://scan.example.org:5173"));
            Assert.IsTrue(shell.Waiting());
            Assert.IsTrue(shell.TakeReturn("com.companionintelligence.scan.unity://auth?code=" + new string('A', 43), out ShellSignIn.Exchange exchange));
            Assert.AreEqual(ShellSignIn.Outcome.SignedIn, shell.CompleteExchange(exchange, 200, "{\"token\":\"t\",\"email\":\"someone@example.org\"}", out _));
            Assert.AreEqual("t", store.Session.token);
        }

        [Test]
        public void AStoreNeedsAClientIdAndAnOrigin()
        {
            Assert.Throws<System.ArgumentException>(() => new SettingsSignInStore(new MemorySettingsStore(), "", "https://scan.example.org"));
            Assert.Throws<System.ArgumentException>(() => new SettingsSignInStore(new MemorySettingsStore(), DeviceClientIds.Scan, " "));
            Assert.IsNull(SettingsSignInStore.For(new MemorySettingsStore(), DeviceClientIds.Scan, default), "no store for no server");
        }
    }
}

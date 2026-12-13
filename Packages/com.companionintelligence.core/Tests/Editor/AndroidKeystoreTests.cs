using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Companion.Core.Auth;
using Companion.Core.Net;
using Companion.Core.Tests.PlayMode;
using NUnit.Framework;
using UnityEngine;

namespace Companion.Core.Tests
{
    /// <summary>
    /// Where each player keeps its sign-in, and the Android Keystore that Quest, PICO, the Aura and Android phones keep it in:
    /// the session sealed with a key in the Keystore, not in PlayerPrefs, which Android keeps in SharedPreferences, plain
    /// text that its backup carries off the device. The plug-in (Plugins/Android/CompanionKeystore.java) is a stand-in here
    /// that answers as it does, and the settings an in-memory store: no test touches the Editor's PlayerPrefs. The Java side
    /// is compiled by every Android build, and the builder fails an APK that lacks it.
    /// </summary>
    public class AndroidKeystoreTests
    {
        private const string AppId = "com.companionintelligence.compass.unity";
        private const string PortalServer = "https://portal.example.org";
        private const string CompassAccount = "Companion.Account.companion-unity-compass.https%3A%2F%2Fportal.example.org.Session";
        private const string ScanServer = "https://scan.example.org:5173";
        private const string ScanAccount = "Companion.Account.companion-unity-scan.https%3A%2F%2Fscan.example.org%3A5173.Session";
        private const string OldServer = "https://old.example.org";
        private const string OldAccount = "Companion.Account.companion-unity-scan.https%3A%2F%2Fold.example.org.Session";
        private const string Refused = "InvalidKeyException: Keystore operation failed (KeyStoreException: System error)";
        private const string PluginSource = "Packages/com.companionintelligence.core/Plugins/Android/CompanionKeystore.java";

        private FakeKeystorePlugin _plugin;
        private OverrideSandbox _sandbox;
        private List<string> _info;
        private List<string> _warnings;
        private Action<string> _infoBefore;
        private Action<string> _warningBefore;

        [SetUp]
        public void SetUp()
        {
            _plugin = new FakeKeystorePlugin();
            _sandbox = new OverrideSandbox();
            _info = new List<string>();
            _warnings = new List<string>();
            _infoBefore = CoreLog.InfoWriter;
            _warningBefore = CoreLog.WarningWriter;
            CoreLog.InfoWriter = _info.Add;
            CoreLog.WarningWriter = _warnings.Add;
            SignInStores.Keychain = null;
        }

        [TearDown]
        public void TearDown()
        {
            SignInStores.Keychain = null;
            CoreLog.InfoWriter = _infoBefore;
            CoreLog.WarningWriter = _warningBefore;
            _sandbox.Dispose();
        }

        /// <summary>
        /// A stand-in for core's Android plug-in: it answers each call as CompanionKeystore.java does ("+" done, "=" and the
        /// value, "-" nothing kept, "!" and the problem), keeps entries in memory, lists the session keys it is given as the
        /// ones in Unity's PlayerPrefs file, and refuses what a test asks it to.
        /// </summary>
        private sealed class FakeKeystorePlugin
        {
            public readonly Dictionary<string, string> Entries = new Dictionary<string, string>(StringComparer.Ordinal);
            public readonly List<string> Calls = new List<string>();
            public string[] PlayerPrefsKeys = new string[0];
            public string RefuseReads;
            public string RefuseWrites;
            public string RefuseDeletes;
            public string RefuseListing;

            public string Call(string method, params string[] arguments)
            {
                Calls.Add(method);
                switch (method)
                {
                    case "read":
                        if (RefuseReads != null) return "!" + RefuseReads;
                        return Entries.TryGetValue(arguments[0], out string value) ? "=" + value : "-";
                    case "write":
                        if (RefuseWrites != null) return "!" + RefuseWrites;
                        Entries[arguments[0]] = arguments[1];
                        return "+";
                    case "delete":
                        if (RefuseDeletes != null) return "!" + RefuseDeletes;
                        Entries.Remove(arguments[0]);
                        return "+";
                    case "deleteAll":
                        if (RefuseDeletes != null) return "!" + RefuseDeletes;
                        foreach (string account in Entries.Keys.Where(a => a.StartsWith(arguments[0], StringComparison.Ordinal)).ToList())
                            Entries.Remove(account);
                        return "+";
                    case "sessionKeysInPlayerPrefs":
                        return RefuseListing != null ? "!" + RefuseListing : "=" + string.Join("\n", PlayerPrefsKeys);
                    default:
                        return "!no method " + method;
                }
            }
        }

        private static EndpointUrl Url(string raw)
        {
            Assert.IsTrue(EndpointUrl.TryParse(raw, out EndpointUrl url, out string error), error);
            return url;
        }

        /// <summary>An Android player's start, as CoreRuntime runs it before the first scene, over the stand-in plug-in.</summary>
        private int StartOnAndroid() => CoreRuntime.StartKeychain(new CachedKeychain(new AndroidKeystore(_plugin.Call)));

        /// <summary>A new run of the app: the keychain set at the last start is gone with the process.</summary>
        private int RestartOnAndroid()
        {
            SignInStores.Keychain = null;
            return StartOnAndroid();
        }

        private static ISignInStore Compass() => SignInStores.For(null, DeviceClientIds.Compass, Url(PortalServer));

        /// <summary>A session as a build without the Keystore kept it: in PlayerPrefs, under the same key.</summary>
        private void KeptByAnOlderBuild(string clientId, string server, ShellSession session) =>
            SettingsSignInStore.For(_sandbox.Store, clientId, Url(server)).Session = session;

        private static ShellSession PortalSession(string token) => new ShellSession
        {
            token = token,
            email = "someone@example.org",
            name = "Some One",
            refreshToken = "refresh-" + token,
            expiresAtUnixMs = 1_767_229_200_000,
            scope = "openid profile email",
        };

        private void AssertNothingSecretLogged(params string[] secrets)
        {
            foreach (string line in _info.Concat(_warnings))
            {
                foreach (string secret in secrets) StringAssert.DoesNotContain(secret, line);
                StringAssert.DoesNotContain("{", line, "no session JSON in the log");
            }
        }

        // ── Which store, per platform ────────────────────────────────────────────────────────────────────────────────

        [Test]
        public void AnIPhonePlayer_KeepsSessionsInTheKeychain_UnderItsBundleId_ReadOnceAndRemembered()
        {
            IKeychain keychain = CoreRuntime.KeychainFor(RuntimePlatform.IPhonePlayer, AppId);
            Assert.IsInstanceOf<CachedKeychain>(keychain);
            var keychainOfThePhone = (IosKeychain)((CachedKeychain)keychain).Inner;
            Assert.AreEqual(AppId, keychainOfThePhone.Service);
            Assert.AreEqual("the Keychain", keychain.Name);
        }

        [Test]
        public void AnAndroidPlayer_KeepsSessionsInTheAndroidKeystore_ReadOnceAndRemembered()
        {
            // Quest, PICO, the Aura and Android phones are all RuntimePlatform.Android.
            IKeychain keychain = CoreRuntime.KeychainFor(RuntimePlatform.Android, AppId);
            Assert.IsInstanceOf<CachedKeychain>(keychain);
            Assert.IsInstanceOf<AndroidKeystore>(((CachedKeychain)keychain).Inner);
            Assert.AreEqual("the Android Keystore", keychain.Name);
        }

        [TestCase(RuntimePlatform.OSXPlayer)]
        [TestCase(RuntimePlatform.OSXEditor)]
        [TestCase(RuntimePlatform.WindowsEditor)]
        [TestCase(RuntimePlatform.LinuxEditor)]
        [TestCase(RuntimePlatform.WindowsPlayer)]
        [TestCase(RuntimePlatform.LinuxPlayer)]
        public void MacsAndTheEditor_KeepSessionsInPlayerPrefs(RuntimePlatform platform)
        {
            IKeychain keychain = CoreRuntime.KeychainFor(platform, AppId);
            Assert.IsNull(keychain);
            Assert.AreEqual(0, CoreRuntime.StartKeychain(keychain));
            Assert.IsNull(SignInStores.Keychain);
            Assert.IsInstanceOf<SettingsSignInStore>(Compass());
            CollectionAssert.IsEmpty(CoreRuntime.SessionKeysInPlayerPrefs(null));
        }

        // ── On Android ───────────────────────────────────────────────────────────────────────────────────────────────

        [Test]
        public void OnAndroid_TheSessionIsKeptInTheKeystore_AcrossARestart_AndNoTokenInPlayerPrefs()
        {
            Assert.AreEqual(0, StartOnAndroid());
            ISignInStore store = Compass();
            Assert.IsInstanceOf<KeychainSignInStore>(store);
            store.Session = PortalSession("access-1");

            Assert.AreEqual(CompassAccount, _plugin.Entries.Keys.Single(), "named as the PlayerPrefs key was");
            StringAssert.Contains("\"refresh_token\":\"refresh-access-1\"", _plugin.Entries[CompassAccount]);
            CollectionAssert.AreEqual(new[] { SignInStores.InstalledKey }, _sandbox.Store.Keys, "no token, no email in PlayerPrefs");

            Assert.AreEqual(0, RestartOnAndroid());
            ShellSession back = Compass().Session;
            Assert.AreEqual("access-1", back.token);
            Assert.AreEqual("refresh-access-1", back.refreshToken);
            Assert.AreEqual(1_767_229_200_000, back.expiresAtUnixMs);
            Assert.AreEqual("openid profile email", back.scope);
            Assert.AreEqual("someone@example.org", back.email);
            Assert.AreEqual(PortalServer, back.server);
            Assert.AreEqual("access-1", SignInStores.TokenFor(null, DeviceClientIds.Compass, Url(PortalServer)));

            Compass().Session = null;
            Assert.AreEqual(0, _plugin.Entries.Count, "signing out deletes the entry");
            Assert.IsNull(Compass().Session);
            AssertNothingSecretLogged("access-1", "refresh-access-1");
        }

        [Test]
        public void AtTheFirstStartOnAndroid_EverySessionInPlayerPrefsMovesToTheKeystore_Once()
        {
            // An older build kept Compass's Portal session, Scan's, and one for a server Scan no longer points at.
            KeptByAnOlderBuild(DeviceClientIds.Compass, PortalServer, PortalSession("compass-token"));
            KeptByAnOlderBuild(DeviceClientIds.Scan, ScanServer, new ShellSession { token = "scan-token" });
            KeptByAnOlderBuild(DeviceClientIds.Scan, OldServer, new ShellSession { token = "old-token" });
            _sandbox.Store.SetString("Companion.Url.Portal", PortalServer);
            // The plug-in lists each key as Unity's SharedPreferences file has it and URL-decoded: Unity may keep keys encoded.
            _plugin.PlayerPrefsKeys = new[] { CompassAccount, ScanAccount, OldAccount }
                .SelectMany(key => new[] { key.Replace("%", "%25"), key }).ToArray();

            Assert.AreEqual(3, StartOnAndroid());
            CollectionAssert.AreEquivalent(new[] { CompassAccount, ScanAccount, OldAccount }, _plugin.Entries.Keys);
            CollectionAssert.AreEquivalent(new[] { SignInStores.InstalledKey, "Companion.Url.Portal" }, _sandbox.Store.Keys,
                                           "only the sessions move, and none is left in PlayerPrefs");
            Assert.AreEqual("compass-token", Compass().Session.token);
            Assert.AreEqual("refresh-compass-token", Compass().Session.refreshToken, "every field moves");
            Assert.AreEqual("scan-token", SignInStores.TokenFor(null, DeviceClientIds.Scan, Url(ScanServer)));
            Assert.AreEqual("old-token", SignInStores.TokenFor(null, DeviceClientIds.Scan, Url(OldServer)));
            Assert.AreEqual(3, _info.Count(line => line.Contains("from PlayerPrefs to the Android Keystore")), "each move is said");

            Assert.AreEqual(0, RestartOnAndroid(), "once: nothing is left to move");
            Assert.AreEqual(1, _plugin.Calls.Count(call => call == "deleteAll"), "only the first start of the install deletes");
            CollectionAssert.IsEmpty(_warnings);
            AssertNothingSecretLogged("compass-token", "refresh-compass-token", "scan-token", "old-token");
        }

        [Test]
        public void AMoveTheKeystoreRefuses_KeepsTheSessionInPlayerPrefs_SaysWhy_AndTheNextStartMovesIt()
        {
            KeptByAnOlderBuild(DeviceClientIds.Compass, PortalServer, PortalSession("compass-token"));
            _plugin.PlayerPrefsKeys = new[] { CompassAccount };
            _plugin.RefuseWrites = Refused;

            Assert.AreEqual(0, StartOnAndroid());
            Assert.IsNotNull(_sandbox.Store.GetString(CompassAccount), "the old store keeps it");
            Assert.AreEqual("compass-token", Compass().Session.token, "and it is read from there: nobody is signed out");
            string warning = _warnings.Single();
            StringAssert.Contains("couldn't move the sign-in for " + PortalServer + " from PlayerPrefs to the Android Keystore", warning);
            StringAssert.Contains(Refused, warning, "and why");

            _plugin.RefuseWrites = null;
            Assert.AreEqual(1, RestartOnAndroid());
            Assert.IsNull(_sandbox.Store.GetString(CompassAccount));
            Assert.AreEqual("compass-token", Compass().Session.token);
            AssertNothingSecretLogged("compass-token", "refresh-compass-token");
        }

        [Test]
        public void ARenewalTheKeystoreRefuses_IsKeptInPlayerPrefs_SoTheSignInGoesOn()
        {
            // A Portal renewal spends the refresh token presented: the new pair must be kept somewhere, or the sign-in ends.
            StartOnAndroid();
            ISignInStore store = Compass();
            store.Session = PortalSession("access-first");
            _plugin.RefuseWrites = Refused;

            store.Session = PortalSession("access-renewed");
            Assert.AreEqual("refresh-access-renewed", store.Session.refreshToken, "read from PlayerPrefs, before the Keystore's older one");
            Assert.AreEqual("access-renewed", SignInStores.TokenFor(null, DeviceClientIds.Compass, Url(PortalServer)));
            string warning = _warnings.Single();
            StringAssert.Contains("the Android Keystore refused the sign-in for " + PortalServer, warning);
            StringAssert.Contains("the next start moves it to the Android Keystore", warning);
            StringAssert.Contains(Refused, warning);

            // The next start lists it in PlayerPrefs and moves it.
            _plugin.RefuseWrites = null;
            _plugin.PlayerPrefsKeys = new[] { CompassAccount };
            Assert.AreEqual(1, RestartOnAndroid());
            Assert.IsNull(_sandbox.Store.GetString(CompassAccount));
            Assert.AreEqual("refresh-access-renewed", Compass().Session.refreshToken);
            AssertNothingSecretLogged("access-first", "access-renewed");
        }

        [Test]
        public void AKeystoreThatRefusesTheFirstStartsDelete_KeepsTheRunOnPlayerPrefs_AndSaysWhy()
        {
            KeptByAnOlderBuild(DeviceClientIds.Compass, PortalServer, PortalSession("compass-token"));
            _plugin.PlayerPrefsKeys = new[] { CompassAccount };
            _plugin.RefuseDeletes = Refused;

            Assert.AreEqual(0, StartOnAndroid());
            Assert.IsNull(SignInStores.Keychain, "no keychain this run");
            Assert.IsInstanceOf<SettingsSignInStore>(Compass());
            Assert.AreEqual("compass-token", Compass().Session.token, "the update stays signed in");
            string warning = _warnings.Single();
            StringAssert.Contains("couldn't delete the sign-ins an earlier install of this app left in the Android Keystore", warning);
            StringAssert.Contains(Refused, warning);
            AssertNothingSecretLogged("compass-token", "refresh-compass-token");
        }

        [Test]
        public void ARefusedRead_ReadsAsSignedOut_AndIsSaidOnce()
        {
            StartOnAndroid();
            Compass().Session = PortalSession("access-kept");
            _plugin.RefuseReads = "AEADBadTagException";

            RestartOnAndroid();
            Assert.IsNull(Compass().Session);
            Assert.IsNull(SignInStores.TokenFor(null, DeviceClientIds.Compass, Url(PortalServer)));
            string warning = _warnings.Single();
            StringAssert.Contains("couldn't read the sign-in for " + PortalServer + " from the Android Keystore (AEADBadTagException)", warning);
            Assert.AreEqual(1, _plugin.Entries.Count, "the entry is still there for the next read");
            AssertNothingSecretLogged("access-kept");
        }

        [Test]
        public void WhenPlayerPrefsCannotBeListed_TheStartSaysSo_AndTheStoreStillMovesItsOwnServersSession()
        {
            KeptByAnOlderBuild(DeviceClientIds.Compass, PortalServer, PortalSession("compass-token"));
            _plugin.RefuseListing = "SecurityException";

            Assert.AreEqual(0, StartOnAndroid());
            StringAssert.Contains("couldn't list the sign-ins in PlayerPrefs (SecurityException)", _warnings.Single());

            // Compass makes its Portal store at start: the session moves then.
            Assert.AreEqual("compass-token", Compass().Session.token);
            Assert.IsTrue(_plugin.Entries.ContainsKey(CompassAccount));
            Assert.IsNull(_sandbox.Store.GetString(CompassAccount));
            AssertNothingSecretLogged("compass-token", "refresh-compass-token");
        }

        [Test]
        public void APortalSignInOnAndroid_KeepsBothTokensInTheKeystore_AndItsRenewalsToo()
        {
            long now = 1_767_225_600_000;
            var portal = new FakePortal { Clock = () => now };
            StartOnAndroid();
            EndpointUrl url = Url(PortalServer);
            var signIn = new PortalSignIn(portal, null, DeviceClientIds.Compass, url, "Quest 3", "Android 14", () => now, () => now);
            signIn.SignIn.Begin();
            portal.Approve();
            for (int i = 0; i < 60 && signIn.SignIn.State != DeviceSignInState.SignedIn; i++)
            {
                now += 100;
                signIn.Tick();
            }
            Assert.AreEqual(DeviceSignInState.SignedIn, signIn.SignIn.State, signIn.SignIn.Message);
            StringAssert.Contains(portal.LastRefreshToken, _plugin.Entries[CompassAccount]);
            CollectionAssert.AreEqual(new[] { SignInStores.InstalledKey }, _sandbox.Store.Keys, "neither token in PlayerPrefs");

            string firstRefresh = portal.LastRefreshToken;
            now += 3_600_000;
            string renewed = signIn.GetAccessTokenAsync().Result;
            Assert.AreEqual(portal.LastAccessToken, renewed);
            StringAssert.Contains(portal.LastRefreshToken, _plugin.Entries[CompassAccount], "the new pair is kept in the Keystore");
            StringAssert.DoesNotContain(firstRefresh, _plugin.Entries[CompassAccount]);
            CollectionAssert.AreEqual(new[] { SignInStores.InstalledKey }, _sandbox.Store.Keys);

            signIn.SignOut();
            Assert.AreEqual(0, _plugin.Entries.Count);
            AssertNothingSecretLogged(renewed, portal.LastRefreshToken, firstRefresh);
        }

        // ── The plug-in's answers ────────────────────────────────────────────────────────────────────────────────────

        [TestCase("={\"token\":\"t\"}", true, "{\"token\":\"t\"}", null)]
        [TestCase("=", true, "", null)]
        [TestCase("-", true, null, null)]
        [TestCase("!KeyStoreException: System error", false, null, "KeyStoreException: System error")]
        [TestCase("!", false, null, "refused, without a reason")]
        [TestCase("+", false, null, "a reply the plug-in should not give to that call")]
        [TestCase("", false, null, "no reply from the plug-in")]
        [TestCase(null, false, null, "no reply from the plug-in")]
        public void AReadsReply_IsTheValue_NothingKept_OrWhyItWasRefused(string reply, bool answered, string value, string problem)
        {
            var keystore = new AndroidKeystore((method, arguments) => reply);
            Assert.AreEqual(answered, keystore.TryRead(CompassAccount, out string read, out string why));
            Assert.AreEqual(value, read);
            Assert.AreEqual(problem, why);
        }

        [TestCase("+", true, null)]
        [TestCase("!IOException: No space left on device", false, "IOException: No space left on device")]
        [TestCase("={\"token\":\"t\"}", false, "a reply the plug-in should not give to that call")]
        [TestCase("-", false, "a reply the plug-in should not give to that call")]
        [TestCase(null, false, "no reply from the plug-in")]
        public void AWriteOrDeletesReply_IsDoneOrWhy_AndNeverRepeatsAValue(string reply, bool done, string problem)
        {
            var keystore = new AndroidKeystore((method, arguments) => reply);
            Assert.AreEqual(done, keystore.TryWrite(CompassAccount, "{\"token\":\"t\"}", out string why));
            Assert.AreEqual(problem, why);
            Assert.AreEqual(done, keystore.TryDelete(CompassAccount, out why));
            Assert.AreEqual(problem, why);
            Assert.AreEqual(done, keystore.TryDeleteAll(SettingsSignInStore.KeyPrefix, out why));
            Assert.AreEqual(problem, why);
        }

        [Test]
        public void EachCall_ReachesThePluginsMethod_WithItsArguments_AndNoneWithoutAnAccount()
        {
            var calls = new List<string>();
            var keystore = new AndroidKeystore((method, arguments) =>
            {
                calls.Add(method + "(" + string.Join(", ", arguments) + ")");
                return method == "read" ? "-" : method == "sessionKeysInPlayerPrefs" ? "=a\nb" : "+";
            });
            Assert.IsTrue(keystore.TryRead("a", out _, out _));
            Assert.IsTrue(keystore.TryWrite("a", "v", out _));
            Assert.IsTrue(keystore.TryDelete("a", out _));
            Assert.IsTrue(keystore.TryDeleteAll("p", out _));
            CollectionAssert.AreEqual(new[] { "a", "b" }, keystore.SessionKeysInPlayerPrefs(out string problem));
            Assert.IsNull(problem);
            CollectionAssert.AreEqual(new[] { "read(a)", "write(a, v)", "delete(a)", "deleteAll(p)", "sessionKeysInPlayerPrefs()" }, calls);

            Assert.IsFalse(keystore.TryRead("", out _, out problem));
            Assert.AreEqual("no account", problem);
            Assert.IsFalse(keystore.TryWrite("a", null, out problem));
            Assert.IsFalse(keystore.TryDelete(null, out _));
            Assert.IsFalse(keystore.TryDeleteAll("", out problem));
            Assert.AreEqual("no account prefix", problem);
            Assert.AreEqual(5, calls.Count, "the plug-in is not asked");
        }

        [Test]
        public void APluginCallThatThrows_IsARefusalThatNamesTheException_NotItsMessage()
        {
            var keystore = new AndroidKeystore((method, arguments) => throw new InvalidOperationException("{\"token\":\"t\"}"));
            Assert.IsFalse(keystore.TryWrite(CompassAccount, "{\"token\":\"t\"}", out string problem));
            Assert.AreEqual("InvalidOperationException", problem);
            Assert.IsFalse(keystore.TryRead(CompassAccount, out string value, out problem));
            Assert.IsNull(value);
            CollectionAssert.IsEmpty(keystore.SessionKeysInPlayerPrefs(out problem));
            Assert.AreEqual("InvalidOperationException", problem);
        }

        [Test]
        public void InTheEditor_TheAndroidKeystoreRefusesEverything_AndAStartKeepsPlayerPrefs()
        {
            foreach (var keystore in new[] { new AndroidKeystore(AndroidKeystorePlugin.Call), new AndroidKeystore(null) })
            {
                Assert.IsFalse(keystore.TryRead(CompassAccount, out string value, out string problem));
                Assert.IsNull(value);
                Assert.AreEqual(AndroidKeystore.Unavailable, problem);
                Assert.IsFalse(keystore.TryWrite(CompassAccount, "{}", out problem));
                Assert.AreEqual(AndroidKeystore.Unavailable, problem);
                Assert.IsFalse(keystore.TryDelete(CompassAccount, out problem));
                Assert.IsFalse(keystore.TryDeleteAll(SettingsSignInStore.KeyPrefix, out problem));
                CollectionAssert.IsEmpty(keystore.SessionKeysInPlayerPrefs(out problem));
                Assert.AreEqual(AndroidKeystore.Unavailable, problem);
            }

            // Started anyway, the run keeps PlayerPrefs, as the first start's delete is refused, and the log says why.
            KeptByAnOlderBuild(DeviceClientIds.Compass, PortalServer, PortalSession("compass-token"));
            Assert.AreEqual(0, CoreRuntime.StartKeychain(new CachedKeychain(new AndroidKeystore(AndroidKeystorePlugin.Call))));
            Assert.IsNull(SignInStores.Keychain);
            Assert.AreEqual("compass-token", Compass().Session.token);
            Assert.AreEqual(2, _warnings.Count, "the list and the delete");
            Assert.IsTrue(_warnings.All(w => w.Contains(AndroidKeystore.Unavailable)));
            AssertNothingSecretLogged("compass-token", "refresh-compass-token");
        }

        [Test]
        public void ThePluginsJavaSource_DeclaresWhatTheCallsAndRepliesNeed()
        {
            // The Java side is compiled only by an Android build: keep its names and replies in step with the calls here.
            string java = File.ReadAllText(PluginSource);
            StringAssert.Contains("package com.companionintelligence.core;", java);
            StringAssert.Contains("public final class CompanionKeystore", java);
            Assert.AreEqual("com.companionintelligence.core.CompanionKeystore", AndroidKeystore.PluginClass);
            foreach (string method in new[]
                     {
                         "read(Context context, String account)",
                         "write(Context context, String account, String value)",
                         "delete(Context context, String account)",
                         "deleteAll(Context context, String accountPrefix)",
                         "sessionKeysInPlayerPrefs(Context context)",
                     })
                StringAssert.Contains("public static synchronized String " + method, java);
            StringAssert.Contains("DONE = \"+\"", java);
            StringAssert.Contains("VALUE = \"=\"", java);
            StringAssert.Contains("NOTHING = \"-\"", java);
            StringAssert.Contains("REFUSED = \"!\"", java);
            // Sealed with AES-GCM under a key in the Android Keystore; kept where no backup goes.
            StringAssert.Contains("\"AndroidKeyStore\"", java);
            StringAssert.Contains("\"AES/GCM/NoPadding\"", java);
            StringAssert.Contains("getNoBackupFilesDir()", java);
            StringAssert.Contains("SESSION_START = \"" + SettingsSignInStore.KeyPrefix + "\"", java, "it lists the keys the store writes");
        }
    }
}

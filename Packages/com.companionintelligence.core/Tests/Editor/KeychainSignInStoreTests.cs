using System;
using System.Collections.Generic;
using System.Linq;
using Companion.Core.Auth;
using Companion.Core.Net;
using Companion.Core.Settings;
using Companion.Core.Tests.PlayMode;
using NUnit.Framework;

namespace Companion.Core.Tests
{
    /// <summary>
    /// The sign-in store an iPhone uses (review 2026-12-02, U-05): the session in the iOS Keychain, not in PlayerPrefs,
    /// which iOS keeps in NSUserDefaults, plain text that backups carry to other phones. The Keychain here is a
    /// <see cref="MemoryKeychain"/> and the settings an in-memory store: no test touches the Editor's PlayerPrefs or a real
    /// keychain. The native side (Plugins/iOS/CompanionKeychain.mm) is checked on a phone.
    /// </summary>
    public class KeychainSignInStoreTests
    {
        private const string ScanServer = "https://scan.example.org:5173";
        private const string Account = "Companion.Account.companion-unity-scan.https%3A%2F%2Fscan.example.org%3A5173.Session";
        private const string PortalServer = "https://portal.example.org";
        private const string PortalAccount = "Companion.Account.companion-unity-compass.https%3A%2F%2Fportal.example.org.Session";
        private const string Refused = "OSStatus -34018 (errSecMissingEntitlement: the app is not signed with Keychain access)";

        private MemoryKeychain _keychain;
        private OverrideSandbox _sandbox;
        private List<string> _info;
        private List<string> _warnings;
        private Action<string> _infoBefore;
        private Action<string> _warningBefore;

        [SetUp]
        public void SetUp()
        {
            _keychain = new MemoryKeychain();
            _sandbox = new OverrideSandbox();
            _info = new List<string>();
            _warnings = new List<string>();
            _infoBefore = CoreLog.InfoWriter;
            _warningBefore = CoreLog.WarningWriter;
            CoreLog.InfoWriter = _info.Add;
            CoreLog.WarningWriter = _warnings.Add;
            KeychainSignInStore.ForgetLoggedProblems();
        }

        [TearDown]
        public void TearDown()
        {
            SignInStores.Keychain = null;
            CoreLog.InfoWriter = _infoBefore;
            CoreLog.WarningWriter = _warningBefore;
            _sandbox.Dispose();
        }

        private static EndpointUrl Url(string raw)
        {
            Assert.IsTrue(EndpointUrl.TryParse(raw, out EndpointUrl url, out string error), error);
            return url;
        }

        /// <summary>
        /// The store an iPhone player makes for Scan on the test server, as at a start: the Keychain set, the device's own
        /// settings. Setting the Keychain again is what a new start does; within a test the run goes on.
        /// </summary>
        private ISignInStore OnAnIPhone(string clientId = DeviceClientIds.Scan, string server = ScanServer)
        {
            if (!ReferenceEquals(SignInStores.Keychain, _keychain)) SignInStores.Keychain = _keychain;
            return SignInStores.For(null, clientId, Url(server));
        }

        /// <summary>A session as a build without the Keychain kept it: in PlayerPrefs, under the same key.</summary>
        private void KeptByAnOlderBuild(ShellSession session) =>
            SettingsSignInStore.For(_sandbox.Store, DeviceClientIds.Scan, Url(ScanServer)).Session = session;

        private static ShellSession PortalSession(string token) => new ShellSession
        {
            token = token,
            email = "someone@example.org",
            name = "Some \"One\"",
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

        /// <summary>Whether this install is marked as having deleted what an earlier install left in the Keychain.</summary>
        private bool Marked => _sandbox.Store.GetString(SignInStores.InstalledKey) != null;

        /// <summary>A keychain that writes down each call, and whether the install was marked when it came, before passing it on.</summary>
        private sealed class WatchedKeychain : IKeychain
        {
            private readonly IKeychain _inner;
            private readonly Func<bool> _marked;
            public readonly List<string> Calls = new List<string>();

            public WatchedKeychain(IKeychain inner, Func<bool> marked)
            {
                _inner = inner;
                _marked = marked;
            }

            public string Name => _inner.Name;

            private void Note(string call) => Calls.Add(call + (_marked() ? " (marked)" : ""));

            public bool TryRead(string account, out string value, out string problem)
            {
                Note("read " + account);
                return _inner.TryRead(account, out value, out problem);
            }

            public bool TryWrite(string account, string value, out string problem)
            {
                Note("write " + account);
                return _inner.TryWrite(account, value, out problem);
            }

            public bool TryDelete(string account, out string problem)
            {
                Note("delete " + account);
                return _inner.TryDelete(account, out problem);
            }

            public bool TryDeleteAll(string accountPrefix, out string problem)
            {
                Note("delete all " + accountPrefix);
                return _inner.TryDeleteAll(accountPrefix, out problem);
            }
        }

        // ── Where the session goes ───────────────────────────────────────────────────────────────────────────────────

        [Test]
        public void OnAnIPhone_TheSessionGoesToTheKeychain_AndNoTokenToPlayerPrefs()
        {
            ISignInStore store = OnAnIPhone();
            Assert.IsInstanceOf<KeychainSignInStore>(store);
            Assert.AreEqual(Account, ((KeychainSignInStore)store).Account, "named as the PlayerPrefs key was");
            Assert.IsNull(store.Session);

            store.Session = PortalSession("t-1");
            Assert.AreEqual(Account, _keychain.Items.Keys.Single());
            StringAssert.Contains("\"token\":\"t-1\"", _keychain.Items[Account]);
            Assert.AreEqual(0, _sandbox.Store.Count, "nothing in PlayerPrefs: no token, no email");

            ShellSession back = OnAnIPhone().Session;
            Assert.AreEqual("t-1", back.token);
            Assert.AreEqual("refresh-t-1", back.refreshToken);
            Assert.AreEqual(1_767_229_200_000, back.expiresAtUnixMs);
            Assert.AreEqual("openid profile email", back.scope);
            Assert.AreEqual("someone@example.org", back.email);
            Assert.AreEqual("Some \"One\"", back.name);
            Assert.AreEqual(ScanServer, back.server);
        }

        [Test]
        public void APendingBrowserSignIn_AndTheCodesSeen_StayInPlayerPrefs()
        {
            ISignInStore store = OnAnIPhone();
            store.Pending = new PendingSignIn { verifier = "v", server = ScanServer, startedAtMs = 42 };
            store.SeenCodes = new List<string> { "a", "b" };
            Assert.AreEqual(0, _keychain.Count);
            CollectionAssert.AreEquivalent(new[] { "Companion.Account.companion-unity-scan.https%3A%2F%2Fscan.example.org%3A5173.Pending",
                                                   "Companion.Account.companion-unity-scan.https%3A%2F%2Fscan.example.org%3A5173.SeenCodes" },
                                           _sandbox.Store.Keys);
            Assert.AreEqual("v", OnAnIPhone().Pending.verifier);
            CollectionAssert.AreEqual(new[] { "a", "b" }, OnAnIPhone().SeenCodes);
        }

        [Test]
        public void SigningOut_DeletesTheKeychainItem()
        {
            ISignInStore store = OnAnIPhone();
            store.Session = PortalSession("t-1");
            store.Session = null;
            Assert.AreEqual(0, _keychain.Count);
            Assert.IsNull(OnAnIPhone().Session);

            store.Session = PortalSession("t-2");
            store.Session = new ShellSession { token = "" };
            Assert.AreEqual(0, _keychain.Count, "a session without a token signs out too");
        }

        [Test]
        public void AppsAndOrigins_HaveTheirOwnItems()
        {
            OnAnIPhone(DeviceClientIds.Scan).Session = new ShellSession { token = "scan-token" };
            OnAnIPhone(DeviceClientIds.Compass).Session = new ShellSession { token = "compass-token" };
            OnAnIPhone(DeviceClientIds.Scan, "https://scan.example.org:5174").Session = new ShellSession { token = "other-port" };

            Assert.AreEqual(3, _keychain.Count);
            Assert.AreEqual("scan-token", SignInStores.TokenFor(null, DeviceClientIds.Scan, Url(ScanServer)));
            Assert.AreEqual("compass-token", SignInStores.TokenFor(null, DeviceClientIds.Compass, Url(ScanServer)));
            Assert.AreEqual("other-port", SignInStores.TokenFor(null, DeviceClientIds.Scan, Url("https://scan.example.org:5174/scan")));
            Assert.IsNull(SignInStores.TokenFor(null, DeviceClientIds.Avatar, Url(ScanServer)));
            Assert.IsNull(SignInStores.TokenFor(null, DeviceClientIds.Scan, Url("http://scan.example.org:5173")), "plain http is another origin");
            Assert.IsNull(SignInStores.TokenFor(null, DeviceClientIds.Scan, default), "no server, no token");
        }

        // ── Which store ──────────────────────────────────────────────────────────────────────────────────────────────

        [Test]
        public void TheKeychain_IsUsedOnlyWhenOneIsSet_AndNoSettingsStoreIsGiven()
        {
            Assert.IsNull(SignInStores.Keychain, "none until a start sets one (an iPhone or Android player's)");
            Assert.IsInstanceOf<SettingsSignInStore>(SignInStores.For(null, DeviceClientIds.Scan, Url(ScanServer)),
                                                     "macOS and the Editor keep PlayerPrefs");

            SignInStores.Keychain = _keychain;
            Assert.IsInstanceOf<KeychainSignInStore>(SignInStores.For(null, DeviceClientIds.Scan, Url(ScanServer)));
            var given = new MemorySettingsStore();
            Assert.IsInstanceOf<SettingsSignInStore>(SignInStores.For(given, DeviceClientIds.Scan, Url(ScanServer)), "a test's own store is kept to");
            Assert.IsNull(SignInStores.For(null, DeviceClientIds.Scan, default), "no store for no server");

            SignInStores.For(given, DeviceClientIds.Scan, Url(ScanServer)).Session = new ShellSession { token = "t" };
            Assert.AreEqual(0, _keychain.Count);
            Assert.AreEqual("t", SignInStores.TokenFor(given, DeviceClientIds.Scan, Url(ScanServer)));
        }

        // ── Moving over from PlayerPrefs ─────────────────────────────────────────────────────────────────────────────

        [Test]
        public void ASessionAnOlderBuildKeptInPlayerPrefs_MovesToTheKeychainOnce()
        {
            KeptByAnOlderBuild(PortalSession("old-token"));
            int saves = _sandbox.Store.Saves;

            ISignInStore store = OnAnIPhone();
            Assert.AreEqual(0, _sandbox.Store.Count, "the PlayerPrefs key is deleted");
            Assert.Greater(_sandbox.Store.Saves, saves, "and saved at once");
            StringAssert.Contains("\"token\":\"old-token\"", _keychain.Items[Account]);
            ShellSession moved = store.Session;
            Assert.AreEqual("old-token", moved.token);
            Assert.AreEqual("refresh-old-token", moved.refreshToken, "every field moves");
            Assert.AreEqual(1_767_229_200_000, moved.expiresAtUnixMs);
            Assert.AreEqual("someone@example.org", moved.email);
            StringAssert.Contains("moved the sign-in for " + ScanServer + " from PlayerPrefs to the Keychain", _info.Single());

            int writes = _keychain.Writes;
            OnAnIPhone();
            Assert.AreEqual(writes, _keychain.Writes, "nothing left to move");
            Assert.AreEqual(1, _info.Count);
            AssertNothingSecretLogged("old-token", "refresh-old-token");
        }

        [Test]
        public void AMoveTheKeychainRefuses_KeepsTheSessionInPlayerPrefs_SaysWhy_AndIsTriedAgainAtTheNextStart()
        {
            KeptByAnOlderBuild(PortalSession("old-token"));
            _keychain.RefuseWrites = Refused;

            ISignInStore store = OnAnIPhone();
            Assert.AreEqual(1, _sandbox.Store.Count, "the old store keeps it");
            Assert.AreEqual(0, _keychain.Count);
            Assert.AreEqual("old-token", store.Session.token, "and it is read from there: nobody is signed out");
            Assert.AreEqual("old-token", SignInStores.TokenFor(null, DeviceClientIds.Scan, Url(ScanServer)));
            string warning = _warnings.Single();
            StringAssert.Contains("couldn't move the sign-in for " + ScanServer + " from PlayerPrefs to the Keychain", warning);
            StringAssert.Contains(Refused, warning, "and why");

            OnAnIPhone();
            Assert.AreEqual(1, _warnings.Count, "said once a run, not at every start of a store");

            // The next start: the Keychain takes it.
            _keychain.RefuseWrites = null;
            SignInStores.Keychain = _keychain;
            OnAnIPhone();
            Assert.AreEqual(0, _sandbox.Store.Count);
            StringAssert.Contains("\"token\":\"old-token\"", _keychain.Items[Account]);
            AssertNothingSecretLogged("old-token", "refresh-old-token");
        }

        [Test]
        public void AValueWithoutAToken_IsDeleted_NotMoved()
        {
            string key = SettingsSignInStore.For(_sandbox.Store, DeviceClientIds.Scan, Url(ScanServer)).Key + ".Session";
            _sandbox.Store.SetString(key, "{\"email\":\"someone@example.org\"}");
            ISignInStore store = OnAnIPhone();
            Assert.AreEqual(0, _sandbox.Store.Count);
            Assert.AreEqual(0, _keychain.Count);
            Assert.IsNull(store.Session);
        }

        [Test]
        public void AtStart_EverySessionInPlayerPrefsMoves_ThoseOfServersNoLongerUsedToo()
        {
            // An older build kept a session per app and server: the one Scan points at now, one it pointed at before, Compass's.
            KeptByAnOlderBuild(PortalSession("scan-token"));
            SettingsSignInStore.For(_sandbox.Store, DeviceClientIds.Scan, Url("https://old.example.org")).Session =
                new ShellSession { token = "old-server-token" };
            SettingsSignInStore.For(_sandbox.Store, DeviceClientIds.Compass, Url(PortalServer)).Session =
                PortalSession("portal-token");
            var scan = SettingsSignInStore.For(_sandbox.Store, DeviceClientIds.Scan, Url(ScanServer));
            scan.Pending = new PendingSignIn { verifier = "v", server = ScanServer, startedAtMs = 1 };
            _sandbox.Store.SetString("Companion.Url.ScanServer", ScanServer);
            string[] keys = _sandbox.Store.Keys.ToArray();

            Assert.AreEqual(0, SignInStores.MoveAllFromSettings(keys), "no keychain, nothing moves");
            Assert.AreEqual(5, _sandbox.Store.Count);

            SignInStores.Keychain = _keychain;
            Assert.AreEqual(3, SignInStores.MoveAllFromSettings(keys));
            Assert.AreEqual(3, _keychain.Count);
            CollectionAssert.AreEquivalent(new[] { scan.Key + ".Pending", "Companion.Url.ScanServer" }, _sandbox.Store.Keys,
                                           "only the sessions move");
            Assert.AreEqual("old-server-token", SignInStores.TokenFor(null, DeviceClientIds.Scan, Url("https://old.example.org")));
            Assert.AreEqual("portal-token", SignInStores.TokenFor(null, DeviceClientIds.Compass, Url(PortalServer)));
            Assert.AreEqual("scan-token", OnAnIPhone().Session.token);
            Assert.AreEqual(3, _info.Count, "each move is said");

            Assert.AreEqual(0, SignInStores.MoveAllFromSettings(keys), "once");
            Assert.AreEqual(0, SignInStores.MoveAllFromSettings(null));
            AssertNothingSecretLogged("scan-token", "old-server-token", "portal-token", "refresh-portal-token");
        }

        [TestCase("Companion.Account.companion-unity-scan.https%3A%2F%2Fscan.example.org%3A5173.Session", "companion-unity-scan", "https://scan.example.org:5173")]
        [TestCase("Companion.Account.companion-unity-compass.https%3A%2F%2Fportal.example.org.Session", "companion-unity-compass", "https://portal.example.org")]
        [TestCase("Companion.Account.companion-unity-scan.https%3A%2F%2Fscan.example.org%3A5173.Pending", null, null)]
        [TestCase("Companion.Account.companion-unity-scan.HTTPS%3A%2F%2FSCAN.example.org.Session", null, null)]
        [TestCase("Companion.Account.companion-unity-scan.Session", null, null)]
        [TestCase("Companion.Account.x.y.Session", null, null)]
        [TestCase("Companion.Account.Session", null, null)]
        [TestCase("Companion.Url.ScanServer", null, null)]
        [TestCase("", null, null)]
        [TestCase(null, null, null)]
        public void ASessionKey_IsReadBackOnlyWhenTheStoreWouldWriteIt(string key, string clientId, string origin)
        {
            Assert.AreEqual(clientId != null, SettingsSignInStore.TryReadSessionKey(key, out string readId, out string readOrigin));
            Assert.AreEqual(clientId, readId);
            Assert.AreEqual(origin, readOrigin);
        }

        [Test]
        public void TokenFor_OnlyReads_AndMovesNothing()
        {
            KeptByAnOlderBuild(new ShellSession { token = "old-token" });
            SignInStores.Keychain = _keychain;
            Assert.AreEqual("old-token", SignInStores.TokenFor(null, DeviceClientIds.Scan, Url(ScanServer)));
            Assert.AreEqual(1, _sandbox.Store.Count);
            Assert.AreEqual(0, _keychain.Writes, "read at each request: the move is the store's, at start");
        }

        // ── The start of an install ──────────────────────────────────────────────────────────────────────────────────

        [Test]
        public void TheFirstStartOfAnInstall_DeletesWhatAnEarlierInstallLeft_ThenMarksIt_ThenMovesPlayerPrefs()
        {
            // Keychain items outlive the app: an earlier install left two sign-ins and a speech server's token, and another
            // library keeps an item of its own under the same bundle id. This install's PlayerPrefs hold an older build's
            // session: an update.
            _keychain.TryWrite(Account, "{\"token\":\"earlier-install\"}", out _);
            _keychain.TryWrite(PortalAccount, "{\"token\":\"earlier-portal\"}", out _);
            _keychain.TryWrite("Companion.AI.SpeechToken", "earlier-speech", out _);
            _keychain.TryWrite("another library's item", "kept", out _);
            KeptByAnOlderBuild(PortalSession("old-build"));
            var watched = new WatchedKeychain(_keychain, () => Marked);

            Assert.AreEqual(1, SignInStores.StartKeychain(watched, _sandbox.Store.Keys.ToArray()));
            CollectionAssert.AreEqual(new[] { "delete all Companion.", "write " + Account + " (marked)" }, watched.Calls,
                                      "delete, then mark, then move: a start cut short after the mark never deletes a session it moved");
            Assert.AreSame(watched, SignInStores.Keychain);
            CollectionAssert.AreEquivalent(new[] { Account, "another library's item" }, _keychain.Items.Keys);
            StringAssert.Contains("\"token\":\"old-build\"", _keychain.Items[Account], "the update keeps its sign-in");
            Assert.IsNull(SignInStores.TokenFor(null, DeviceClientIds.Compass, Url(PortalServer)), "the earlier install's is gone");
            CollectionAssert.AreEqual(new[] { SignInStores.InstalledKey }, _sandbox.Store.Keys, "no session left in PlayerPrefs");
            AssertNothingSecretLogged("old-build", "earlier-install", "earlier-portal");
        }

        [Test]
        public void DeletingAndReinstallingTheApp_SignsOut()
        {
            // Deleting the app took its PlayerPrefs, and the mark, with it; the Keychain kept its items.
            _keychain.TryWrite(Account, "{\"token\":\"before-the-reinstall\",\"email\":\"someone@example.org\"}", out _);

            Assert.AreEqual(0, SignInStores.StartKeychain(_keychain, new string[0]));
            Assert.AreEqual(0, _keychain.Count);
            Assert.IsNull(OnAnIPhone().Session, "signed out, as when the token was in PlayerPrefs");
            Assert.AreEqual("1", _sandbox.Store.GetString(SignInStores.InstalledKey));
        }

        [Test]
        public void LaterStarts_DeleteNothing()
        {
            _sandbox.Store.SetString(SignInStores.InstalledKey, "1");
            _keychain.TryWrite(Account, "{\"token\":\"t\"}", out _);

            Assert.AreEqual(0, SignInStores.StartKeychain(_keychain, _sandbox.Store.Keys.ToArray()));
            Assert.AreEqual(0, _keychain.DeleteAlls);
            Assert.AreEqual("t", OnAnIPhone().Session.token);
        }

        [Test]
        public void ADeleteTheKeychainRefusesAtTheFirstStart_KeepsThisRunOnPlayerPrefs_AndTheNextStartTriesAgain()
        {
            _keychain.TryWrite(PortalAccount, "{\"token\":\"earlier-portal\"}", out _);
            KeptByAnOlderBuild(PortalSession("old-build"));
            string[] keys = _sandbox.Store.Keys.ToArray();
            int writes = _keychain.Writes;
            _keychain.RefuseDeletes = Refused;

            Assert.AreEqual(0, SignInStores.StartKeychain(_keychain, keys));
            Assert.IsNull(SignInStores.Keychain, "no keychain this run: what it would keep, the next start's delete would take");
            Assert.IsFalse(Marked);
            Assert.AreEqual(writes, _keychain.Writes, "nothing moved");
            Assert.IsInstanceOf<SettingsSignInStore>(SignInStores.For(null, DeviceClientIds.Scan, Url(ScanServer)));
            Assert.AreEqual("old-build", SignInStores.TokenFor(null, DeviceClientIds.Scan, Url(ScanServer)), "the update stays signed in");
            Assert.IsNull(SignInStores.TokenFor(null, DeviceClientIds.Compass, Url(PortalServer)), "and the earlier install's is not read");
            string warning = _warnings.Single();
            StringAssert.Contains("couldn't delete the sign-ins an earlier install of this app left in the Keychain", warning);
            StringAssert.Contains(Refused, warning, "and why");

            // The next start: the Keychain takes the delete.
            _keychain.RefuseDeletes = null;
            Assert.AreEqual(1, SignInStores.StartKeychain(_keychain, keys));
            Assert.AreSame(_keychain, SignInStores.Keychain);
            Assert.IsTrue(Marked);
            CollectionAssert.AreEqual(new[] { Account }, _keychain.Items.Keys);
            Assert.AreEqual("old-build", OnAnIPhone().Session.token);
            AssertNothingSecretLogged("old-build", "earlier-portal");
        }

        [Test]
        public void AMoveTheKeychainRefusesAtTheFirstStart_StillMarksTheInstall_SoTheNextStartMovesItWithoutDeletingAgain()
        {
            KeptByAnOlderBuild(PortalSession("old-build"));
            string[] keys = _sandbox.Store.Keys.ToArray();
            _keychain.RefuseWrites = Refused;

            Assert.AreEqual(0, SignInStores.StartKeychain(_keychain, keys));
            Assert.IsTrue(Marked, "the delete was done");
            Assert.AreEqual("old-build", OnAnIPhone().Session.token, "read from PlayerPrefs meanwhile");

            // The next start, a new run.
            _keychain.RefuseWrites = null;
            SignInStores.Keychain = null;
            Assert.AreEqual(1, SignInStores.StartKeychain(_keychain, keys));
            Assert.AreEqual(1, _keychain.DeleteAlls, "the first start's only");
            Assert.AreEqual("old-build", OnAnIPhone().Session.token);
            CollectionAssert.AreEqual(new[] { SignInStores.InstalledKey }, _sandbox.Store.Keys);
        }

        [Test]
        public void StartingAgainInARun_KeepsTheFirstKeychain_AndTheProblemsAlreadyLogged()
        {
            // The start-up runs once a run. A second keychain would leave the stores made before it reading through another
            // cache, and setting it would log every problem again.
            var first = new CachedKeychain(_keychain);
            SignInStores.StartKeychain(first, new string[0]);
            ISignInStore store = SignInStores.For(null, DeviceClientIds.Scan, Url(ScanServer));
            store.Session = new ShellSession { token = "t-1" };
            _keychain.RefuseWrites = Refused;
            store.Session = new ShellSession { token = "t-2" };
            Assert.AreEqual(1, _warnings.Count);

            var other = new MemoryKeychain();
            Assert.AreEqual(0, SignInStores.StartKeychain(new CachedKeychain(other), _sandbox.Store.Keys.ToArray()));
            Assert.AreSame(first, SignInStores.Keychain);
            Assert.AreEqual(0, other.DeleteAlls + other.Writes + other.Reads, "the second keychain is never used");
            store.Session = new ShellSession { token = "t-3" };
            Assert.AreEqual(1, _warnings.Count, "said once a run");

            _keychain.RefuseWrites = null;
            store.Session = null;
            Assert.IsNull(SignInStores.TokenFor(null, DeviceClientIds.Scan, Url(ScanServer)), "the store and TokenFor read through one cache");
            Assert.AreEqual(0, _keychain.Count);
        }

        // ── When the Keychain refuses ────────────────────────────────────────────────────────────────────────────────

        [Test]
        public void AWriteTheKeychainRefuses_GoesToPlayerPrefs_IsReadFromThere_AndTheNextStartMovesIt()
        {
            ISignInStore store = OnAnIPhone();
            store.Session = PortalSession("first");
            _keychain.RefuseWrites = Refused;

            // A renewal's new pair: the refresh token presented is spent, so the new one must be kept somewhere.
            store.Session = PortalSession("renewed");
            Assert.AreEqual(1, _sandbox.Store.Count, "kept in the old store");
            Assert.AreEqual("renewed", store.Session.token, "and read from there, before the Keychain's older one");
            Assert.AreEqual("renewed", SignInStores.TokenFor(null, DeviceClientIds.Scan, Url(ScanServer)));
            StringAssert.Contains("the Keychain refused the sign-in for " + ScanServer, _warnings.Single());
            StringAssert.Contains(Refused, _warnings.Single());

            _keychain.RefuseWrites = null;
            SignInStores.Keychain = _keychain;
            ShellSession moved = OnAnIPhone().Session;
            Assert.AreEqual("renewed", moved.token);
            Assert.AreEqual("refresh-renewed", moved.refreshToken);
            Assert.AreEqual(0, _sandbox.Store.Count, "moved at the next start");
            AssertNothingSecretLogged("first", "renewed");
        }

        [Test]
        public void AWriteTheKeychainTakes_DropsACopyLeftInPlayerPrefs()
        {
            ISignInStore store = OnAnIPhone();
            _keychain.RefuseWrites = Refused;
            store.Session = new ShellSession { token = "in-prefs" };
            Assert.AreEqual(1, _sandbox.Store.Count);

            _keychain.RefuseWrites = null;
            store.Session = new ShellSession { token = "in-keychain" };
            Assert.AreEqual(0, _sandbox.Store.Count);
            Assert.AreEqual("in-keychain", store.Session.token);
        }

        [Test]
        public void SigningOut_AlsoDeletesACopyInPlayerPrefs()
        {
            ISignInStore store = OnAnIPhone();
            store.Session = new ShellSession { token = "in-keychain" };
            _keychain.RefuseWrites = Refused;
            store.Session = new ShellSession { token = "in-prefs" };
            _keychain.RefuseWrites = null;

            store.Session = null;
            Assert.AreEqual(0, _sandbox.Store.Count, "the PlayerPrefs copy goes");
            Assert.AreEqual(0, _keychain.Count);
            Assert.IsNull(store.Session);
        }

        [Test]
        public void ADeleteTheKeychainRefuses_LeavesASignedOutItem_SoTheTokenNeverReadsBack()
        {
            ISignInStore store = OnAnIPhone();
            store.Session = new ShellSession { token = "kept", email = "someone@example.org" };
            _keychain.RefuseDeletes = Refused;

            store.Session = null;
            Assert.IsNull(store.Session, "signed out");
            Assert.IsNull(SignInStores.TokenFor(null, DeviceClientIds.Scan, Url(ScanServer)), "so no request carries it");
            StringAssert.DoesNotContain("kept", _keychain.Items[Account], "a value without a token took the item's place");
            Assert.AreEqual(0, _sandbox.Store.Count);
            string warning = _warnings.Single();
            StringAssert.Contains("the Keychain refused to delete the sign-in for " + ScanServer, warning);
            StringAssert.Contains(Refused, warning, "and why");

            SignInStores.Keychain = _keychain;
            Assert.IsNull(OnAnIPhone().Session, "nor after a restart");
            AssertNothingSecretLogged("kept");
        }

        [Test]
        public void ASignOutTheKeychainRefusesAltogether_StaysInPlayerPrefs_AndTheNextStartDeletesTheItem()
        {
            ISignInStore store = OnAnIPhone();
            store.Session = new ShellSession { token = "kept" };
            _keychain.RefuseDeletes = Refused;
            _keychain.RefuseWrites = Refused;

            store.Session = null;
            Assert.IsNull(store.Session, "signed out, though the item still holds the token");
            Assert.IsNull(SignInStores.TokenFor(null, DeviceClientIds.Scan, Url(ScanServer)));
            StringAssert.Contains("kept", _keychain.Items[Account]);
            StringAssert.DoesNotContain("kept", _sandbox.Store.GetString(Account), "PlayerPrefs keeps the sign-out, not the token");
            StringAssert.Contains("it stays signed out in PlayerPrefs, and the next start deletes it", _warnings.Single());

            // A restart the Keychain still refuses: still signed out.
            SignInStores.Keychain = _keychain;
            Assert.IsNull(OnAnIPhone().Session);
            Assert.AreEqual(1, _keychain.Count);

            // A restart it does not: the item is deleted, and the sign-out left in PlayerPrefs with it.
            _keychain.RefuseDeletes = null;
            _keychain.RefuseWrites = null;
            SignInStores.Keychain = _keychain;
            Assert.IsNull(OnAnIPhone().Session);
            Assert.AreEqual(0, _keychain.Count);
            Assert.AreEqual(0, _sandbox.Store.Count);
            AssertNothingSecretLogged("kept");
        }

        [Test]
        public void ASignInAfterASignOutLeftInPlayerPrefs_TakesItsPlace()
        {
            ISignInStore store = OnAnIPhone();
            store.Session = new ShellSession { token = "first" };
            _keychain.RefuseDeletes = Refused;
            _keychain.RefuseWrites = Refused;
            store.Session = null;
            Assert.AreEqual(1, _sandbox.Store.Count);

            _keychain.RefuseWrites = null;
            store.Session = new ShellSession { token = "again" };
            Assert.AreEqual("again", store.Session.token);
            Assert.AreEqual(0, _sandbox.Store.Count, "the sign-out left in PlayerPrefs goes");
            Assert.AreEqual("again", SignInStores.TokenFor(null, DeviceClientIds.Scan, Url(ScanServer)));
        }

        [Test]
        public void ARefusedRead_ReadsAsSignedOut_AndIsSaidOnce()
        {
            ISignInStore store = OnAnIPhone();
            store.Session = new ShellSession { token = "t" };
            _keychain.RefuseReads = "OSStatus -25308 (errSecInteractionNotAllowed: the phone has not been unlocked since it started)";
            Assert.IsNull(store.Session);
            Assert.IsNull(SignInStores.TokenFor(null, DeviceClientIds.Scan, Url(ScanServer)));
            Assert.IsNull(store.Session);
            StringAssert.Contains("couldn't read the sign-in for " + ScanServer + " from the Keychain", _warnings.Single());
            StringAssert.Contains("errSecInteractionNotAllowed", _warnings.Single());
            Assert.AreEqual(1, _keychain.Count, "the item is still there for the next read");
        }

        // ── The clients on it ────────────────────────────────────────────────────────────────────────────────────────

        [Test]
        public void ASignInWithACode_KeepsItsTokenInTheKeychain_AcrossARestart_UntilSignOut()
        {
            long now = 1_000_000;
            var server = new FakeSignInServer { Clock = () => now };
            SignInStores.Keychain = _keychain;
            EndpointUrl url = Url(ScanServer);
            var signIn = new DeviceSignIn(server, SignInStores.For(null, DeviceClientIds.Scan, url), DeviceClientIds.Scan, url, "iPhone17,2", "iOS 27.1", () => now);
            signIn.Begin();
            server.Approve();
            now += 5000;
            signIn.Tick();
            Assert.AreEqual(DeviceSignInState.SignedIn, signIn.State, signIn.Message);

            string token = server.LastToken;
            StringAssert.Contains(token, _keychain.Items[Account]);
            Assert.IsFalse(_sandbox.Store.Keys.Any(k => (_sandbox.Store.GetString(k) ?? "").Contains(token)), "no token in PlayerPrefs");
            Assert.AreEqual(token, SignInStores.TokenFor(null, DeviceClientIds.Scan, url));

            var restarted = new DeviceSignIn(server, SignInStores.For(null, DeviceClientIds.Scan, url), DeviceClientIds.Scan, url, "iPhone17,2", "iOS 27.1", () => now);
            Assert.AreEqual(DeviceSignInState.SignedIn, restarted.State, "kept across a restart");
            Assert.AreEqual(token, restarted.AccessToken);

            restarted.SignOut();
            Assert.AreEqual(0, _keychain.Count, "signing out deletes the Keychain item");
            Assert.IsNull(SignInStores.TokenFor(null, DeviceClientIds.Scan, url));
            AssertNothingSecretLogged(token);
        }

        [Test]
        public void APortalSignIn_KeepsBothTokensInTheKeychain_AndItsRenewalsToo()
        {
            long now = 1_767_225_600_000;
            var portal = new FakePortal { Clock = () => now };
            SignInStores.Keychain = _keychain;
            EndpointUrl url = Url(PortalServer);
            var signIn = new PortalSignIn(portal, null, DeviceClientIds.Compass, url, "iPhone17,2", "iOS 27.1", () => now, () => now);
            signIn.SignIn.Begin();
            portal.Approve();
            for (int i = 0; i < 60 && signIn.SignIn.State != DeviceSignInState.SignedIn; i++)
            {
                now += 100;
                signIn.Tick();
            }
            Assert.AreEqual(DeviceSignInState.SignedIn, signIn.SignIn.State, signIn.SignIn.Message);
            StringAssert.Contains(portal.LastRefreshToken, _keychain.Items[PortalAccount]);
            Assert.AreEqual(0, _sandbox.Store.Count, "neither token in PlayerPrefs");

            string firstRefresh = portal.LastRefreshToken;
            now += 3_600_000;
            string renewed = signIn.GetAccessTokenAsync().Result;
            Assert.AreEqual(portal.LastAccessToken, renewed);
            StringAssert.Contains(portal.LastRefreshToken, _keychain.Items[PortalAccount], "the new pair is kept in the Keychain");
            StringAssert.DoesNotContain(firstRefresh, _keychain.Items[PortalAccount]);
            Assert.AreEqual(0, _sandbox.Store.Count);

            signIn.SignOut();
            Assert.AreEqual(0, _keychain.Count);
            AssertNothingSecretLogged(renewed, portal.LastRefreshToken, firstRefresh);
        }

        // ── The keychain pieces ──────────────────────────────────────────────────────────────────────────────────────

        [Test]
        public void TheCachedKeychain_ReadsEachAccountOnce_AndFollowsWritesAndDeletes()
        {
            var cached = new CachedKeychain(_keychain);
            Assert.IsTrue(cached.TryRead("a", out string value, out _));
            Assert.IsNull(value);
            Assert.IsTrue(cached.TryRead("a", out value, out _));
            Assert.AreEqual(1, _keychain.Reads, "nothing kept is remembered too");

            Assert.IsTrue(cached.TryWrite("a", "one", out _));
            Assert.IsTrue(cached.TryRead("a", out value, out _));
            Assert.AreEqual("one", value);
            Assert.AreEqual(1, _keychain.Reads, "a write is remembered");
            Assert.IsTrue(cached.TryDelete("a", out _));
            Assert.IsTrue(cached.TryRead("a", out value, out _));
            Assert.IsNull(value);
            Assert.AreEqual(1, _keychain.Reads);
            Assert.AreSame(_keychain, cached.Inner);
        }

        [Test]
        public void TheCachedKeychain_AsksAgainAfterARefusal()
        {
            var cached = new CachedKeychain(_keychain);
            Assert.IsTrue(cached.TryWrite("a", "one", out _));
            _keychain.RefuseWrites = Refused;
            Assert.IsFalse(cached.TryWrite("a", "two", out string problem));
            Assert.AreEqual(Refused, problem);
            Assert.IsTrue(cached.TryRead("a", out string value, out _));
            Assert.AreEqual("one", value, "read from the keychain again");
            Assert.AreEqual(1, _keychain.Reads);

            _keychain.RefuseReads = Refused;
            var fresh = new CachedKeychain(_keychain);
            Assert.IsFalse(fresh.TryRead("a", out _, out problem));
            Assert.AreEqual(Refused, problem);
            _keychain.RefuseReads = null;
            Assert.IsTrue(fresh.TryRead("a", out value, out _));
            Assert.AreEqual("one", value, "a refused read is not remembered");
        }

        [Test]
        public void ADeleteAll_TakesOnlyTheAccountsWithItsPrefix_AndTheCacheForgetsThem()
        {
            var cached = new CachedKeychain(_keychain);
            Assert.IsTrue(cached.TryWrite(Account, "one", out _));
            Assert.IsTrue(cached.TryWrite(PortalAccount, "two", out _));
            Assert.IsTrue(cached.TryWrite("another library's item", "three", out _));

            Assert.IsTrue(cached.TryDeleteAll(SettingsSignInStore.KeyPrefix, out _));
            CollectionAssert.AreEqual(new[] { "another library's item" }, _keychain.Items.Keys);
            Assert.IsTrue(cached.TryRead(Account, out string value, out _));
            Assert.IsNull(value);
            Assert.AreEqual(1, _keychain.Reads, "what it took is asked for again");
            Assert.IsTrue(cached.TryRead("another library's item", out value, out _));
            Assert.AreEqual("three", value);
            Assert.AreEqual(1, _keychain.Reads, "what it left is still remembered");

            Assert.IsFalse(_keychain.TryDeleteAll("", out string problem), "no prefix: nothing would be left");
            Assert.AreEqual("no account prefix", problem);
            _keychain.RefuseDeletes = Refused;
            Assert.IsFalse(cached.TryDeleteAll(SettingsSignInStore.KeyPrefix, out problem));
            Assert.AreEqual(Refused, problem);
            Assert.AreEqual(1, _keychain.Count);
        }

        [Test]
        public void TheIosKeychain_OutsideAnIPhonePlayer_RefusesEverything_AndSaysSo()
        {
            var keychain = new IosKeychain("com.companionintelligence.scan.unity");
            Assert.AreEqual("com.companionintelligence.scan.unity", keychain.Service);
            Assert.AreEqual(IosKeychain.DefaultService, new IosKeychain(" ").Service);
            Assert.IsFalse(keychain.TryRead(Account, out string value, out string problem));
            Assert.IsNull(value);
            StringAssert.Contains("errSecUnimplemented", problem);
            Assert.IsFalse(keychain.TryWrite(Account, "{}", out problem));
            StringAssert.Contains("no Keychain here", problem);
            Assert.IsFalse(keychain.TryDelete(Account, out _));
            Assert.IsFalse(keychain.TryDeleteAll(SettingsSignInStore.KeyPrefix, out problem));
            StringAssert.Contains("errSecUnimplemented", problem);
            Assert.IsFalse(keychain.TryDeleteAll("", out problem));
            Assert.AreEqual("no account prefix", problem);
            CollectionAssert.IsEmpty(IosKeychain.SessionKeysInPlayerPrefs(), "Unity's PlayerPrefs cannot list its keys");

            // Started anyway, it keeps the run on PlayerPrefs, as the delete of an earlier install's items is refused.
            Assert.AreEqual(0, SignInStores.StartKeychain(keychain, new string[0]));
            Assert.IsNull(SignInStores.Keychain);
            StringAssert.Contains("errSecUnimplemented", _warnings.Single());

            // And an Editor with it set keeps signing in, through PlayerPrefs, and says why.
            SignInStores.Keychain = keychain;
            ISignInStore store = SignInStores.For(null, DeviceClientIds.Scan, Url(ScanServer));
            store.Session = new ShellSession { token = "t" };
            Assert.AreEqual("t", store.Session.token);
            Assert.AreEqual(1, _sandbox.Store.Count);
        }

        [TestCase(0, "errSecSuccess")]
        [TestCase(-25300, "errSecItemNotFound")]
        [TestCase(-25308, "the phone has not been unlocked since it started")]
        [TestCase(-34018, "errSecMissingEntitlement")]
        [TestCase(-25291, "errSecNotAvailable")]
        [TestCase(-26275, "errSecDecode")]
        [TestCase(-12345, "OSStatus -12345")]
        public void AnOSStatus_IsSaidInWords_WithItsNumber(int status, string words)
        {
            StringAssert.Contains(words, IosKeychain.Describe(status));
            StringAssert.StartsWith("OSStatus " + status, IosKeychain.Describe(status));
        }
    }
}

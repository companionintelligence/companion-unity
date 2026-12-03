using System;
using System.Collections.Generic;
using System.Linq;
using Companion.Core.Auth;
using Companion.Core.Net;
using Companion.Core.Settings;
using Companion.Core.Tests.PlayMode;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Companion.Core.Tests
{
    /// <summary>
    /// An app's Companion Account on an iPhone (review 2026-12-02, U-05). Core's start-up sets the iOS Keychain in an
    /// iPhone player; here a <see cref="MemoryKeychain"/> stands in for it, with in-memory settings and an in-memory Scan
    /// server (<see cref="FakeSignInServer"/>): the token goes to the keychain, never to PlayerPrefs; a token an older build
    /// kept in PlayerPrefs moves when the account starts; signing out deletes the item; installing core again (the avatar
    /// does, in its Awake) keeps the keychain the account reads through.
    /// </summary>
    public class CompanionAccountKeychainTests
    {
        private const string Server = "https://scan.example.org:5173";

        private GameObject _root;
        private FakeSignInServer _server;
        private OverrideSandbox _sandbox;
        private MemoryKeychain _keychain;
        private Action<string> _infoBefore;
        private Action<string> _warningBefore;

        [SetUp]
        public void SetUp()
        {
            _sandbox = new OverrideSandbox();
            _server = new FakeSignInServer();
            _keychain = new MemoryKeychain();
            _infoBefore = CoreLog.InfoWriter;
            _warningBefore = CoreLog.WarningWriter;
            CompanionAccount.TransportForTests = _server;
            _root = new GameObject("Account under test");
            SignInStores.Keychain = _keychain;
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_root);
            CompanionAccount.TransportForTests = null;
            CompanionAccount.ClockForTests = null;
            SignInStores.Keychain = null;
            CoreLog.InfoWriter = _infoBefore;
            CoreLog.WarningWriter = _warningBefore;
            _sandbox.Dispose();
        }

        private static EndpointUrl Url()
        {
            Assert.IsTrue(EndpointUrl.TryParse(Server, out EndpointUrl url, out string error), error);
            return url;
        }

        private CompanionAccount Account(bool validate = true)
        {
            CompanionAccount account = CompanionAccount.Attach(_root, DeviceClientIds.Scan, "Signing in lets this app send scans to your account.");
            account.SetServer(EndpointCheck.Ok(Url(), "test"), validate);
            return account;
        }

        [Test]
        public void OnAnIPhone_TheTokenIsKeptInTheKeychain_NotInPlayerPrefs_AndSignOutDeletesIt()
        {
            long now = 0;
            CompanionAccount.ClockForTests = () => now;
            CompanionAccount account = Account();
            account.SignIn.Begin();
            _server.Approve();
            // No frames in edit mode: the clock passes the interval and the poll goes by hand, as the account's Update would.
            now += 5000;
            account.SignIn.Tick();
            Assert.AreEqual(DeviceSignInState.SignedIn, account.SignIn.State, account.SignIn.Message);

            string token = _server.LastToken;
            Assert.AreEqual(token, account.TokenFor(account.Server), "what each Scan server request carries");
            StringAssert.Contains(token, _keychain.Items.Values.Single());
            Assert.IsFalse(_sandbox.Store.Keys.Any(k => (_sandbox.Store.GetString(k) ?? "").Contains(token)), "no token in PlayerPrefs");

            account.SignIn.SignOut();
            Assert.AreEqual(0, _keychain.Count, "signing out deletes the Keychain item");
            Assert.IsNull(account.TokenFor(account.Server));
        }

        [Test]
        public void ATokenAnOlderBuildKeptInPlayerPrefs_MovesWhenTheAccountStarts()
        {
            SettingsSignInStore.For(_sandbox.Store, DeviceClientIds.Scan, Url()).Session =
                new ShellSession { token = "kept-before", email = "someone@example.org", name = "Someone Example" };
            Assert.AreEqual(1, _sandbox.Store.Count);

            CompanionAccount account = Account(validate: false);
            Assert.AreEqual(DeviceSignInState.SignedIn, account.SignIn.State, "still signed in after the move");
            Assert.AreEqual("kept-before", account.TokenFor(account.Server));
            Assert.AreEqual("someone@example.org", account.SignIn.Email);
            Assert.AreEqual(0, _sandbox.Store.Count, "gone from PlayerPrefs");
            StringAssert.Contains("\"token\":\"kept-before\"", _keychain.Items.Values.Single());
        }

        [Test]
        public void InstallingCoreAgain_KeepsTheKeychain_AndTheProblemsAlreadyLogged()
        {
            // The avatar's Awake installs core again (AiRuntime.Install calls CoreRuntime.Install) after the iPhone player's
            // start-up set the keychain: the account made before must keep reading through the same one.
            var warnings = new List<string>();
            CoreLog.WarningWriter = warnings.Add;
            SettingsSignInStore.For(_sandbox.Store, DeviceClientIds.Scan, Url()).Session = new ShellSession { token = "kept-before" };
            _keychain.RefuseWrites = "OSStatus -34018 (errSecMissingEntitlement: the app is not signed with Keychain access)";
            CompanionAccount account = Account(validate: false);
            Assert.AreEqual(1, warnings.Count, "the refused move is said");

            CoreRuntime.Install();
            ConfigOverrides.Store = _sandbox.Store; // Install makes the Editor's PlayerPrefs the store again
            CoreLog.WarningWriter = warnings.Add;  // and the console the log
            Assert.AreSame(_keychain, SignInStores.Keychain);
            Assert.IsInstanceOf<KeychainSignInStore>(SignInStores.For(null, DeviceClientIds.Scan, Url()), "a store made now tries the move again");
            Assert.AreEqual("kept-before", account.TokenFor(account.Server), "still signed in, from PlayerPrefs");
            Assert.AreEqual(1, warnings.Count, "said once a run: installing again starts no new run");
        }
    }
}

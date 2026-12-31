using System;
using System.Collections.Generic;
using System.Linq;
using Companion.Core.Auth;
using Companion.Core.Settings;
using NUnit.Framework;

namespace Companion.Core.Tests
{
    /// <summary>
    /// Settings that are secrets (the avatar's speech key and token), which were plain text in PlayerPrefs until 2026-12-30:
    /// an older build's value moves into the keychain and is never lost on the way, whatever the keychain refuses, and a
    /// cleared one never comes back. The keychain is a <see cref="MemoryKeychain"/> and the settings an in-memory store.
    /// </summary>
    public class SecretSettingsTests
    {
        private const string Secret = "placeholder-secret";
        private static readonly SettingKey Token = new SettingKey("Companion.Test.Token", "COMPANION_TEST_TOKEN", "Old.Token");
        private static readonly SettingKey[] Keys = { Token };

        private MemoryKeychain _keychain;
        private OverrideSandbox _sandbox;
        private List<string> _log;
        private Action<string> _infoBefore;
        private Action<string> _warningBefore;

        [SetUp]
        public void SetUp()
        {
            _keychain = new MemoryKeychain { Name = "the Android Keystore" };
            _sandbox = new OverrideSandbox();
            _log = new List<string>();
            _infoBefore = CoreLog.InfoWriter;
            _warningBefore = CoreLog.WarningWriter;
            CoreLog.InfoWriter = _log.Add;
            CoreLog.WarningWriter = _log.Add;
        }

        [TearDown]
        public void TearDown()
        {
            foreach (string line in _log) StringAssert.DoesNotContain(Secret, line, "no secret in the log");
            SignInStores.Keychain = null;
            CoreLog.InfoWriter = _infoBefore;
            CoreLog.WarningWriter = _warningBefore;
            _sandbox.Dispose();
        }

        /// <summary>A new start of the app: a player reads its keychain through a cache.</summary>
        private void Start(IKeychain keychain = null) => SignInStores.Keychain = new CachedKeychain(keychain ?? _keychain);

        [Test]
        public void AnOlderBuildsSecret_MovesIntoTheKeychain_AndIsStillRead()
        {
            _sandbox.Store.SetString(Token.PrefsKey, Secret);
            Start();
            Assert.AreEqual(Secret, SecretSettings.GetOverride(Token), "before the move too");
            Assert.AreEqual(1, SecretSettings.MoveFromSettings(Keys));
            Assert.AreEqual(0, _sandbox.Store.Count, "none is left in PlayerPrefs");
            Assert.AreEqual(Secret, _keychain.Items[Token.PrefsKey]);
            Assert.AreEqual(Secret, SecretSettings.GetOverride(Token));

            Start();
            Assert.AreEqual(0, SecretSettings.MoveFromSettings(Keys), "once");
            Assert.AreEqual(Secret, SecretSettings.GetOverride(Token));
        }

        [Test]
        public void ASecretUnderItsOldName_MovesToo()
        {
            _sandbox.Store.SetString(Token.LegacyPrefsKey, " " + Secret + " ");
            Start();
            Assert.AreEqual(1, SecretSettings.MoveFromSettings(Keys));
            Assert.AreEqual(0, _sandbox.Store.Count);
            Assert.AreEqual(Secret, SecretSettings.GetOverride(Token));
        }

        [Test]
        public void ASecretTheKeychainRefuses_StaysWhereItIs_AndTheNextStartTriesAgain()
        {
            _sandbox.Store.SetString(Token.PrefsKey, Secret);
            _keychain.RefuseWrites = "KeyStoreException: no key";
            Start();
            Assert.AreEqual(0, SecretSettings.MoveFromSettings(Keys));
            Assert.AreEqual(Secret, SecretSettings.GetOverride(Token), "read from PlayerPrefs meanwhile");
            SecretSettings.MoveFromSettings(Keys);
            Assert.AreEqual(1, _log.Count, "said once a run: " + string.Join("\n", _log));
            StringAssert.Contains("KeyStoreException: no key", _log[0]);

            _keychain.RefuseWrites = null;
            Start();
            Assert.AreEqual(1, SecretSettings.MoveFromSettings(Keys));
            Assert.AreEqual(Secret, SecretSettings.GetOverride(Token));
            Assert.AreEqual(0, _sandbox.Store.Count);
        }

        [Test]
        public void ASecretTheKeychainDoesNotGiveBack_StaysWhereItIs()
        {
            // The keychain takes it but cannot read it, or keeps something else: what a cache remembers does not count.
            _sandbox.Store.SetString(Token.PrefsKey, Secret);
            _keychain.RefuseReads = "AEADBadTagException";
            Start();
            Assert.AreEqual(0, SecretSettings.MoveFromSettings(Keys));
            Assert.AreEqual(Secret, _sandbox.Store.GetString(Token.PrefsKey));
            Assert.AreEqual(Secret, SecretSettings.GetOverride(Token));

            Start(new ForgetfulKeychain());
            Assert.AreEqual(0, SecretSettings.MoveFromSettings(Keys));
            Assert.AreEqual(Secret, SecretSettings.GetOverride(Token));
        }

        [Test]
        public void AClearedSecret_NeverComesBack()
        {
            _keychain.TryWrite(Token.PrefsKey, Secret, out _);
            Start();
            Assert.AreEqual(Secret, SecretSettings.GetOverride(Token));
            _keychain.RefuseDeletes = "couldn't delete the entry";
            SecretSettings.Clear(Keys);
            Assert.IsNull(SecretSettings.GetOverride(Token), "refused, but not used any more");
            Start();
            Assert.IsNull(SecretSettings.GetOverride(Token), "nor after a restart");

            _keychain.RefuseDeletes = null;
            Start();
            Assert.AreEqual(0, SecretSettings.MoveFromSettings(Keys));
            Assert.AreEqual(0, _keychain.Count, "the next start deletes it");
            Assert.AreEqual(0, _sandbox.Store.Count);
            Assert.IsNull(SecretSettings.GetOverride(Token));
        }

        [Test]
        public void AKeychainThatCannotBeRead_ReadsAsNotSet_AndSaysSoOnce()
        {
            _keychain.TryWrite(Token.PrefsKey, Secret, out _);
            _keychain.RefuseReads = "the phone has not been unlocked since it started";
            Start();
            Assert.IsNull(SecretSettings.GetOverride(Token));
            Assert.IsNull(SecretSettings.GetOverride(Token));
            Assert.AreEqual(1, _log.Count, string.Join("\n", _log));
            _keychain.RefuseReads = null;
            Assert.AreEqual(Secret, SecretSettings.GetOverride(Token), "and is asked again");
        }

        [Test]
        public void WithoutAKeychain_ASecretStaysOnTheSettingsStore()
        {
            _sandbox.Store.SetString(Token.PrefsKey, Secret);
            Assert.AreEqual(0, SecretSettings.MoveFromSettings(Keys));
            Assert.AreEqual(Secret, SecretSettings.GetOverride(Token));
            SecretSettings.Clear(Keys);
            Assert.AreEqual(0, _sandbox.Store.Count);
            Assert.IsNull(SecretSettings.GetOverride(Token));
        }

        /// <summary>Says yes to every write and keeps none.</summary>
        private sealed class ForgetfulKeychain : IKeychain
        {
            public string Name => "a keychain that forgets";

            public bool TryRead(string account, out string value, out string problem)
            {
                value = problem = null;
                return true;
            }

            public bool TryWrite(string account, string value, out string problem)
            {
                problem = null;
                return true;
            }

            public bool TryDelete(string account, out string problem)
            {
                problem = null;
                return true;
            }

            public bool TryDeleteAll(string accountPrefix, out string problem)
            {
                problem = null;
                return true;
            }
        }
    }
}

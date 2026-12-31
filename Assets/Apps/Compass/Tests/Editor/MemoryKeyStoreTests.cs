using System;
using System.Collections.Generic;
using System.Linq;
using Companion.Core.Auth;
using Companion.Core.Settings;
using NUnit.Framework;
using UnityEngine;

namespace Companion.Apps.Compass.Tests
{
    /// <summary>
    /// The Memory key typed in Settings, over a stand-in for the Keychain or the Keystore (<see cref="MemoryKeychain"/>): it is
    /// not in PlayerPrefs, one that an older version kept there moves over, and a refusal neither loses a key nor brings a
    /// removed one back. The app's own way to it is in <c>CompassHistoryTests</c>.
    /// </summary>
    public class MemoryKeyStoreTests
    {
        private const string Key = "cik_test_the-key";
        private const string PrefsKey = LaunchOptions.MemoryApiKeyPrefsKey;

        private readonly List<string> _logs = new List<string>();
        private MemorySettingsStore _prefs;
        private MemoryKeychain _keychain;

        [SetUp]
        public void SetUp()
        {
            ConfigOverrides.Store = _prefs = new MemorySettingsStore();
            SignInStores.Keychain = _keychain = new MemoryKeychain();
            _logs.Clear();
            Application.logMessageReceived += OnLog;
        }

        [TearDown]
        public void TearDown()
        {
            Application.logMessageReceived -= OnLog;
            SignInStores.Keychain = null;
            ConfigOverrides.ResetToDefaults();
            foreach (string log in _logs) StringAssert.DoesNotContain(Key, log, "the key is never logged");
        }

        private void OnLog(string message, string stack, LogType type) => _logs.Add(message);

        [Test]
        public void ATypedKey_IsInTheKeychain_AndNotInPlayerPrefs()
        {
            Assert.IsNull(MemoryKeyStore.Read());
            MemoryKeyStore.Write(Key);
            Assert.AreEqual(Key, MemoryKeyStore.Read());
            Assert.AreEqual(Key, _keychain.Items[MemoryKeyStore.Account]);
            CollectionAssert.IsEmpty(_prefs.Keys);

            MemoryKeyStore.Write(null);
            Assert.IsNull(MemoryKeyStore.Read());
            Assert.AreEqual(0, _keychain.Count, "a removed key leaves nothing");
            CollectionAssert.IsEmpty(_prefs.Keys);
        }

        [Test]
        public void AKeyAnOlderVersionKeptInPlayerPrefs_IsReadAndMoved()
        {
            _prefs.SetString(PrefsKey, Key);
            Assert.AreEqual(Key, MemoryKeyStore.Read());
            Assert.AreEqual(Key, _keychain.Items[MemoryKeyStore.Account]);
            CollectionAssert.IsEmpty(_prefs.Keys);
            Assert.AreEqual(Key, MemoryKeyStore.Read(), "the next start");
        }

        [Test]
        public void WhenTheKeychainRefusesAKey_ItStaysInPlayerPrefs_UntilItCanMove()
        {
            _keychain.TryWrite(MemoryKeyStore.Account, "the key before", out _);
            _keychain.RefuseWrites = "the phone has not been unlocked since it started";
            MemoryKeyStore.Write(Key);
            Assert.AreEqual(Key, MemoryKeyStore.Read(), "the new key, not the one before");
            Assert.AreEqual(Key, _prefs.GetString(PrefsKey));
            Assert.IsTrue(_logs.Any(l => l.Contains("has not been unlocked")), "the log says why");

            _keychain.RefuseWrites = null;
            Assert.AreEqual(Key, MemoryKeyStore.Read());
            Assert.AreEqual(Key, _keychain.Items[MemoryKeyStore.Account]);
            CollectionAssert.IsEmpty(_prefs.Keys);
        }

        [Test]
        public void WhenTheKeychainRefusesToDeleteAKey_ItStaysRemoved()
        {
            MemoryKeyStore.Write(Key);
            _keychain.RefuseDeletes = "no Keychain is available";
            MemoryKeyStore.Write(null);
            Assert.IsNull(MemoryKeyStore.Read());

            _keychain.RefuseDeletes = null;
            Assert.IsNull(MemoryKeyStore.Read(), "and the next start deletes it");
            Assert.AreEqual(0, _keychain.Count);
            CollectionAssert.IsEmpty(_prefs.Keys);
        }

        [Test]
        public void WhenTheKeychainCannotBeRead_ThereIsNoKey_AndTheLogSaysWhy()
        {
            MemoryKeyStore.Write(Key);
            _keychain.RefuseReads = "errSecInteractionNotAllowed";
            Assert.IsNull(MemoryKeyStore.Read());
            Assert.IsTrue(_logs.Any(l => l.Contains("errSecInteractionNotAllowed")));
            _keychain.RefuseReads = null;
            Assert.AreEqual(Key, MemoryKeyStore.Read());
        }

        [Test]
        public void AFirstStart_DeletesAKeyADeletedAppLeft_AndAnUpdateKeepsItsOwn()
        {
            // Keychain items outlive an iPhone's apps, PlayerPrefs does not.
            SignInStores.Keychain = null;
            _keychain.TryWrite(MemoryKeyStore.Account, "a deleted app's key", out _);
            SignInStores.StartKeychain(_keychain, Array.Empty<string>());
            Assert.IsNull(MemoryKeyStore.Read());

            SignInStores.Keychain = null;
            ConfigOverrides.Store = _prefs = new MemorySettingsStore();
            _prefs.SetString(PrefsKey, Key);
            SignInStores.StartKeychain(_keychain, Array.Empty<string>());
            Assert.AreEqual(Key, MemoryKeyStore.Read(), "an update from a version that kept it in PlayerPrefs");
            Assert.IsNull(_prefs.GetString(PrefsKey));
        }

        [Test]
        public void WithoutAKeychain_TheKeyStaysOnTheSettingsStore()
        {
            SignInStores.Keychain = null;
            MemoryKeyStore.Write(Key);
            Assert.AreEqual(Key, _prefs.GetString(PrefsKey));
            Assert.AreEqual(Key, MemoryKeyStore.Read());
            Assert.AreEqual(Key, _prefs.GetString(PrefsKey), "reading moves nothing");
            MemoryKeyStore.Write(null);
            Assert.IsNull(_prefs.GetString(PrefsKey));
        }
    }
}

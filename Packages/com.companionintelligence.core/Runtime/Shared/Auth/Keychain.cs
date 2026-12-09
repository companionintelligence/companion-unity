using System;
using System.Collections.Generic;

namespace Companion.Core.Auth
{
    /// <summary>
    /// A place for secrets outside the settings store: text kept under an account name. The iOS Keychain in an iPhone player
    /// (<see cref="IosKeychain"/>), the Android Keystore in an Android player (<see cref="AndroidKeystore"/>), each read
    /// through a <see cref="CachedKeychain"/>; <see cref="MemoryKeychain"/> in tests. Each call says whether the keychain did
    /// it and, when it did not, why, in words for the log that never hold the secret.
    /// </summary>
    public interface IKeychain
    {
        /// <summary>What the log calls it, mid-sentence: <c>the Keychain</c>, <c>the Android Keystore</c>.</summary>
        string Name { get; }

        /// <summary>
        /// True when the keychain answered: <paramref name="value"/> is what is kept under <paramref name="account"/>, or null
        /// when nothing is. False when it could not be read: <paramref name="problem"/> says why.
        /// </summary>
        bool TryRead(string account, out string value, out string problem);

        /// <summary>Keeps <paramref name="value"/> under <paramref name="account"/>, in place of anything there. False, with why, when the keychain refused.</summary>
        bool TryWrite(string account, string value, out string problem);

        /// <summary>Deletes what is kept under <paramref name="account"/>; true also when nothing was. False, with why, when the keychain refused.</summary>
        bool TryDelete(string account, out string problem);

        /// <summary>
        /// Deletes what is kept under every account that starts with <paramref name="accountPrefix"/>, and nothing else; true
        /// also when there was none. False, with why, when the keychain refused (some may be gone).
        /// </summary>
        bool TryDeleteAll(string accountPrefix, out string problem);
    }

    /// <summary>
    /// A keychain in memory, for tests and previews: nothing leaves the process. A test can make it refuse reads, writes or
    /// deletes, as an iPhone's Keychain does before the phone's first unlock or in a build without its entitlement (or an
    /// Android Keystore that cannot use its key), and count the calls.
    /// </summary>
    public sealed class MemoryKeychain : IKeychain
    {
        private readonly Dictionary<string, string> _items = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>What the log calls it: <c>the Keychain</c> unless a test stands it in for another.</summary>
        public string Name { get; set; } = "the Keychain";

        /// <summary>What is kept, by account, for tests that check what went in.</summary>
        public IReadOnlyDictionary<string, string> Items => _items;

        public int Count => _items.Count;

        /// <summary>Set to refuse every read with this problem; null (the default) answers them.</summary>
        public string RefuseReads { get; set; }

        /// <summary>Set to refuse every write with this problem; null (the default) keeps them.</summary>
        public string RefuseWrites { get; set; }

        /// <summary>Set to refuse every delete, of one account or of all with a prefix, with this problem; null (the default) does them.</summary>
        public string RefuseDeletes { get; set; }

        /// <summary>How many reads, writes and deletes (of one account or of all with a prefix) were asked for, refused ones included.</summary>
        public int Reads { get; private set; }

        public int Writes { get; private set; }

        public int Deletes { get; private set; }

        public int DeleteAlls { get; private set; }

        public bool TryRead(string account, out string value, out string problem)
        {
            Reads++;
            problem = RefuseReads;
            value = null;
            if (problem != null) return false;
            if (account != null) _items.TryGetValue(account, out value);
            return true;
        }

        public bool TryWrite(string account, string value, out string problem)
        {
            Writes++;
            problem = RefuseWrites ?? (account == null || value == null ? "no account or no value" : null);
            if (problem != null) return false;
            _items[account] = value;
            return true;
        }

        public bool TryDelete(string account, out string problem)
        {
            Deletes++;
            problem = RefuseDeletes;
            if (problem != null) return false;
            if (account != null) _items.Remove(account);
            return true;
        }

        public bool TryDeleteAll(string accountPrefix, out string problem)
        {
            DeleteAlls++;
            problem = RefuseDeletes ?? (string.IsNullOrEmpty(accountPrefix) ? "no account prefix" : null);
            if (problem != null) return false;
            foreach (string account in new List<string>(_items.Keys))
            {
                if (account.StartsWith(accountPrefix, StringComparison.Ordinal)) _items.Remove(account);
            }
            return true;
        }
    }

    /// <summary>
    /// A keychain read once per account: after the first read, reads come from memory, and each write and delete goes
    /// through and updates what is remembered. An iOS Keychain call is a round trip to the system's security service on the
    /// calling (main) thread, an Android Keystore read a JNI call, a file read and a decryption in the Keystore, and the
    /// apps read their token at every Scan server request. Only this process writes these items, so what it remembers stays
    /// right. A refused call is not remembered: the next read asks the keychain again.
    /// </summary>
    public sealed class CachedKeychain : IKeychain
    {
        private readonly IKeychain _keychain;
        private readonly object _lock = new object();
        // What each account was last read or written as; null for nothing kept.
        private readonly Dictionary<string, string> _known = new Dictionary<string, string>(StringComparer.Ordinal);

        public CachedKeychain(IKeychain keychain)
        {
            _keychain = keychain ?? throw new ArgumentNullException(nameof(keychain));
        }

        /// <summary>The keychain behind this one.</summary>
        public IKeychain Inner => _keychain;

        public string Name => _keychain.Name;

        public bool TryRead(string account, out string value, out string problem)
        {
            lock (_lock)
            {
                problem = null;
                if (account != null && _known.TryGetValue(account, out value)) return true;
                if (!_keychain.TryRead(account, out value, out problem)) return false;
                if (account != null) _known[account] = value;
                return true;
            }
        }

        public bool TryWrite(string account, string value, out string problem)
        {
            lock (_lock)
            {
                bool kept = _keychain.TryWrite(account, value, out problem);
                Remember(account, kept, value);
                return kept;
            }
        }

        public bool TryDelete(string account, out string problem)
        {
            lock (_lock)
            {
                bool deleted = _keychain.TryDelete(account, out problem);
                Remember(account, deleted, null);
                return deleted;
            }
        }

        public bool TryDeleteAll(string accountPrefix, out string problem)
        {
            lock (_lock)
            {
                bool deleted = _keychain.TryDeleteAll(accountPrefix, out problem);
                // Done or refused part-way, what was remembered under the prefix may be gone: the next read asks.
                if (!string.IsNullOrEmpty(accountPrefix))
                {
                    foreach (string account in new List<string>(_known.Keys))
                    {
                        if (account.StartsWith(accountPrefix, StringComparison.Ordinal)) _known.Remove(account);
                    }
                }
                return deleted;
            }
        }

        // After a refusal nothing is known: the keychain may hold the old value or none.
        private void Remember(string account, bool done, string value)
        {
            if (account == null) return;
            if (done) _known[account] = value;
            else _known.Remove(account);
        }
    }
}

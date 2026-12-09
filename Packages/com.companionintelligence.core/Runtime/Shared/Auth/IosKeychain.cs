#if UNITY_IOS && !UNITY_EDITOR
#define COMPANION_KEYCHAIN_IOS
#endif
using System;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Companion.Core.Auth
{
    /// <summary>
    /// The iOS Keychain, through the core package's plug-in (<c>Plugins/iOS/CompanionKeychain.mm</c>): one generic-password
    /// item per account under <see cref="Service"/>, the app's bundle id. Items are readable from the phone's first unlock
    /// after it starts, so uploads in background time still find their token, and never restored to another phone
    /// (<c>kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly</c>); none is in iCloud Keychain. Core's start-up
    /// (<c>CoreRuntime</c>) makes it <see cref="SignInStores.Keychain"/> in an iPhone player.
    /// <para>Elsewhere, the Editor included, there is no plug-in, and every call is refused with <see cref="Unavailable"/>.
    /// Call it from the main thread, as the rest of the sign-in.</para>
    /// </summary>
    public sealed class IosKeychain : IKeychain
    {
        /// <summary>errSecSuccess.</summary>
        public const int Success = 0;

        /// <summary>errSecItemNotFound: nothing is kept under that account.</summary>
        public const int ItemNotFound = -25300;

        /// <summary>errSecUnimplemented: what every call answers outside an iPhone player.</summary>
        public const int Unavailable = -4;

#if COMPANION_KEYCHAIN_IOS
        [DllImport("__Internal")] private static extern string CompanionKeychain_Read(string service, string account, out int status);
        [DllImport("__Internal")] private static extern int CompanionKeychain_Write(string service, string account, string value);
        [DllImport("__Internal")] private static extern int CompanionKeychain_Delete(string service, string account);
        [DllImport("__Internal")] private static extern int CompanionKeychain_DeleteAll(string service, string accountPrefix);
        [DllImport("__Internal")] private static extern string CompanionKeychain_SessionKeysInDefaults();
#else
        private static string CompanionKeychain_Read(string service, string account, out int status)
        {
            status = Unavailable;
            return null;
        }
        private static int CompanionKeychain_Write(string service, string account, string value) => Unavailable;
        private static int CompanionKeychain_Delete(string service, string account) => Unavailable;
        private static int CompanionKeychain_DeleteAll(string service, string accountPrefix) => Unavailable;
        private static string CompanionKeychain_SessionKeysInDefaults() => null;
#endif

        /// <summary>
        /// The keys of the sign-in sessions kept in PlayerPrefs (<c>Companion.Account.*.Session</c>), listed from
        /// NSUserDefaults, which is PlayerPrefs on iOS; Unity's PlayerPrefs cannot list its keys. Empty outside an iPhone
        /// player.
        /// </summary>
        public static string[] SessionKeysInPlayerPrefs()
        {
            string keys = CompanionKeychain_SessionKeysInDefaults();
            return string.IsNullOrEmpty(keys) ? new string[0] : keys.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
        }

        /// <summary>The service when no bundle id is given, so that a player whose id could not be read still keeps its tokens.</summary>
        public const string DefaultService = "com.companionintelligence.unity";

        /// <summary>The Keychain items of the app whose bundle id is <paramref name="service"/> (blank: <see cref="DefaultService"/>).</summary>
        public IosKeychain(string service)
        {
            Service = string.IsNullOrWhiteSpace(service) ? DefaultService : service.Trim();
        }

        /// <summary>The items' <c>kSecAttrService</c>: the app's bundle id, such as <c>com.companionintelligence.scan.unity</c>.</summary>
        public string Service { get; }

        public string Name => "the Keychain";

        public bool TryRead(string account, out string value, out string problem)
        {
            value = null;
            problem = null;
            if (string.IsNullOrEmpty(account)) return Refuse("no account", out problem);
            string read = CompanionKeychain_Read(Service, account, out int status);
            if (status == ItemNotFound) return true;
            if (status != Success) return Refuse(Describe(status), out problem);
            value = read;
            return true;
        }

        public bool TryWrite(string account, string value, out string problem)
        {
            problem = null;
            if (string.IsNullOrEmpty(account) || value == null) return Refuse("no account or no value", out problem);
            int status = CompanionKeychain_Write(Service, account, value);
            return status == Success || Refuse(Describe(status), out problem);
        }

        public bool TryDelete(string account, out string problem)
        {
            problem = null;
            if (string.IsNullOrEmpty(account)) return Refuse("no account", out problem);
            int status = CompanionKeychain_Delete(Service, account);
            return status == Success || status == ItemNotFound || Refuse(Describe(status), out problem);
        }

        /// <summary>
        /// Deletes the items under <see cref="Service"/> whose account starts with <paramref name="accountPrefix"/>, one by one;
        /// the service's other items (another library's under the same bundle id) are left alone.
        /// </summary>
        public bool TryDeleteAll(string accountPrefix, out string problem)
        {
            problem = null;
            if (string.IsNullOrEmpty(accountPrefix)) return Refuse("no account prefix", out problem);
            int status = CompanionKeychain_DeleteAll(Service, accountPrefix);
            return status == Success || status == ItemNotFound || Refuse(Describe(status), out problem);
        }

        private static bool Refuse(string why, out string problem)
        {
            problem = why;
            return false;
        }

        /// <summary>
        /// An OSStatus in words for the log: its name and what it means for the ones a sign-in can meet, and the number
        /// always, so any other can be looked up.
        /// </summary>
        public static string Describe(int status)
        {
            string number = "OSStatus " + status.ToString(CultureInfo.InvariantCulture);
            switch (status)
            {
                case Success: return number + " (errSecSuccess)";
                case ItemNotFound: return number + " (errSecItemNotFound: nothing is kept there)";
                case Unavailable: return number + " (errSecUnimplemented: no Keychain here; it is an iPhone player's only)";
                case -25308: return number + " (errSecInteractionNotAllowed: the phone has not been unlocked since it started)";
                case -34018: return number + " (errSecMissingEntitlement: the app is not signed with Keychain access)";
                case -25291: return number + " (errSecNotAvailable: no Keychain is available)";
                case -25299: return number + " (errSecDuplicateItem)";
                case -26275: return number + " (errSecDecode: the item could not be read as text)";
                case -26276: return number + " (errSecInternalComponent)";
                case -108: return number + " (errSecAllocate: out of memory)";
                case -50: return number + " (errSecParam)";
                default: return number;
            }
        }
    }
}

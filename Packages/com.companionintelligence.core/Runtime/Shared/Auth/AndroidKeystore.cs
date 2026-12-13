using System;

namespace Companion.Core.Auth
{
    /// <summary>
    /// The Android Keystore, through the core package's plug-in (<c>Plugins/Android/CompanionKeystore.java</c>), in every
    /// Android player: Quest, PICO, the Aura and phones. Each account's value is sealed with AES-GCM under one AES-256 key
    /// that lives in <c>AndroidKeyStore</c> (the device's TEE where it has one): the key never leaves the Keystore, and
    /// Android deletes it with the app. The sealed value, with the account as additional authenticated data, is a file in
    /// the app's <c>noBackupFilesDir</c>: app-private, and in no backup or device-to-device transfer, so a sign-in never
    /// reaches another device, as an iPhone's Keychain items do not (<see cref="IosKeychain"/>). Core's start-up
    /// (<c>CoreRuntime</c>) makes it <see cref="SignInStores.Keychain"/> in an Android player, read through a
    /// <see cref="CachedKeychain"/>.
    /// <para>Every call goes through a <see cref="PluginCall"/>: in an Android player the engine side's JNI call
    /// (<c>AndroidKeystorePlugin.Call</c>), in tests a stand-in for the plug-in. Without one, as in the Editor, every call
    /// is refused with <see cref="Unavailable"/>. Call it from the main thread, as the rest of the sign-in.</para>
    /// <para>The plug-in answers each call with one string: <c>+</c> done, <c>=</c> and the value read, <c>-</c> nothing
    /// kept, <c>!</c> and the problem when it was refused. A reply of any other shape is refused without its text, which
    /// could hold the value.</para>
    /// </summary>
    public sealed class AndroidKeystore : IKeychain
    {
        /// <summary>The plug-in's Java class.</summary>
        public const string PluginClass = "com.companionintelligence.core.CompanionKeystore";

        /// <summary>What every call answers outside an Android player, the Editor included: there is no plug-in to call.</summary>
        public const string Unavailable = "no Android Keystore here; it is an Android player's only";

        internal const char Done = '+';
        internal const char Value = '=';
        internal const char Nothing = '-';
        internal const char Refused = '!';

        /// <summary>
        /// A call to the plug-in's static <paramref name="method"/>, which gets the app's context and then
        /// <paramref name="arguments"/>; returns its reply.
        /// </summary>
        public delegate string PluginCall(string method, params string[] arguments);

        private readonly PluginCall _call;

        /// <summary>The Keystore the plug-in reaches through <paramref name="call"/> (null: none, every call refused).</summary>
        public AndroidKeystore(PluginCall call)
        {
            _call = call ?? ((method, arguments) => Refused + Unavailable);
        }

        public string Name => "the Android Keystore";

        public bool TryRead(string account, out string value, out string problem)
        {
            value = null;
            problem = null;
            if (string.IsNullOrEmpty(account)) return Refuse("no account", out problem);
            string reply = Ask("read", account);
            if (Is(reply, Nothing)) return true;
            if (!Is(reply, Value)) return Refuse(ProblemIn(reply), out problem);
            value = reply.Substring(1);
            return true;
        }

        public bool TryWrite(string account, string value, out string problem)
        {
            problem = null;
            if (string.IsNullOrEmpty(account) || value == null) return Refuse("no account or no value", out problem);
            return Did(Ask("write", account, value), out problem);
        }

        public bool TryDelete(string account, out string problem)
        {
            problem = null;
            if (string.IsNullOrEmpty(account)) return Refuse("no account", out problem);
            return Did(Ask("delete", account), out problem);
        }

        public bool TryDeleteAll(string accountPrefix, out string problem)
        {
            problem = null;
            if (string.IsNullOrEmpty(accountPrefix)) return Refuse("no account prefix", out problem);
            return Did(Ask("deleteAll", accountPrefix), out problem);
        }

        /// <summary>
        /// The keys of the sign-in sessions kept in PlayerPrefs (<c>Companion.Account.*.Session</c>), which the plug-in lists
        /// from the SharedPreferences file Unity keeps PlayerPrefs in; Unity's PlayerPrefs cannot list its keys. Each comes as
        /// the file has it and URL-decoded, and the move takes only a key the sign-in store would write
        /// (<see cref="SignInStores.MoveAllFromSettings"/>). Empty, with why in <paramref name="problem"/>, when they could not
        /// be listed.
        /// </summary>
        public string[] SessionKeysInPlayerPrefs(out string problem)
        {
            problem = null;
            string reply = Ask("sessionKeysInPlayerPrefs");
            if (!Is(reply, Value))
            {
                problem = ProblemIn(reply);
                return new string[0];
            }
            return reply.Substring(1).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
        }

        // A plug-in call that throws (a JNI failure the engine side did not catch) is a refusal that names the exception.
        private string Ask(string method, params string[] arguments)
        {
            try
            {
                return _call(method, arguments);
            }
            catch (Exception e)
            {
                return Refused + e.GetType().Name;
            }
        }

        private static bool Is(string reply, char kind) => !string.IsNullOrEmpty(reply) && reply[0] == kind;

        private static bool Did(string reply, out string problem)
        {
            problem = null;
            return Is(reply, Done) || Refuse(ProblemIn(reply), out problem);
        }

        /// <summary>Why a reply is not the one asked for, in words for the log: a refusal's own, else never the reply's text.</summary>
        internal static string ProblemIn(string reply)
        {
            if (string.IsNullOrEmpty(reply)) return "no reply from the plug-in";
            if (reply[0] != Refused) return "a reply the plug-in should not give to that call";
            string why = reply.Substring(1).Trim();
            return why.Length > 0 ? why : "refused, without a reason";
        }

        private static bool Refuse(string why, out string problem)
        {
            problem = why;
            return false;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace Companion.Capture
{
    /// Local routing only. The Scan server still authenticates every request. Never infer an owner from a display
    /// name or email. The server address is checked separately, as it was before queues had an owner.
    public static class ScanQueueOwner
    {
        public const string Public = "public";
        public const string Held = "Uploads held. Sign in to the original account and server to resume.";

        /// Stable across access token rotation, and different for another Portal or another selected device.
        public static string Portal(string origin, string subject, string resource)
        {
            if (string.IsNullOrWhiteSpace(origin) || string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(resource))
                return null;
            return AccountPrefix + Digest(origin.Length + ":" + origin + subject.Length + ":" + subject + resource);
        }

        private const string AccountPrefix = "portal.";

        /// Whether <paramref name="owner"/> is a Companion Account's (Portal). False for a server typed or built in, whatever
        /// its token, and for a record that notes no owner.
        public static bool IsAccount(string owner) => owner != null && owner.StartsWith(AccountPrefix, StringComparison.Ordinal);

        /// What has to happen before the app may ask for a delete kept for <paramref name="owner"/>, as the status says it
        /// after "once". Another person may read it: it names nobody.
        public static string Returns(string owner) =>
            IsAccount(owner) ? "you sign in again with the Companion Account it was made with" : "the sign-in it was made with is back";

        /// A manually configured opaque credential has no stable subject. Only the exact same credential can resume.
        public static string Configured(string token) => string.IsNullOrEmpty(token) ? Public : "configured." + Digest(token);

        /// The panel's line while <paramref name="count"/> scans wait on the device for another sign-in or Scan server; null for
        /// none. Like DescribeHeld it names no account, server or session: another person may read it.
        public static string HeldLine(int count) =>
            count <= 0 ? null : (count == 1 ? "1 scan is" : count + " scans are") + " held on this device: see Settings.";

        /// What Settings say of held scans, by the <paramref name="owners"/> their records note (null for one kept before
        /// records had an owner): a line for each thing that sends them. <paramref name="inUse"/>: the owner of what the app
        /// would send now, null while a Companion Account's Scan server has no sign-in for it. Null for no scan.
        public static string DescribeHeld(IEnumerable<string> owners, string inUse)
        {
            bool account = string.IsNullOrEmpty(inUse) || IsAccount(inUse);
            int signIn = 0, signOut = 0, unknown = 0, server = 0;
            foreach (string owner in owners)
            {
                if (IsAccount(owner)) signIn++;
                else if (!account) server++;
                else if (string.IsNullOrEmpty(owner)) unknown++;
                else signOut++;
            }
            var lines = new List<string>();
            void Say(int scans, string made, string send)
            {
                if (scans == 0) return;
                lines.Add((scans == 1 ? "1 scan" : scans + " scans") + " " + made + ": " + send + ", to send " + (scans == 1 ? "it" : "them") + ".");
            }
            // That account may be signed in here already, while the Portal does not say where its Scan server is.
            if (signIn > 0)
            {
                lines.Add((signIn == 1 ? "1 scan" : signIn + " scans") + " made with a Companion Account: sent once that account is signed in here and " +
                          "the same Scan server is found.");
            }
            Say(signOut, "made without a Companion Account", "sign out, with the same Scan server set");
            Say(unknown, "from an earlier version, which noted no account", "sign out, with the same Scan server set");
            Say(server, "made for another Scan server or access token", "set that one again");
            return lines.Count == 0 ? null : string.Join("\n", lines);
        }

        private static string Digest(string value)
        {
            using (var digest = SHA256.Create())
                return Convert.ToBase64String(digest.ComputeHash(Encoding.UTF8.GetBytes(value)));
        }
    }
}

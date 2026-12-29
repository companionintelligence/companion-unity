using System;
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
        public const string Legacy = "Older uploads held on this device. Their original account is unknown.";

        /// Stable across access token rotation, and different for another Portal or another selected device.
        public static string Portal(string origin, string subject, string resource)
        {
            if (string.IsNullOrWhiteSpace(origin) || string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(resource))
                return null;
            return "portal." + Digest(origin.Length + ":" + origin + subject.Length + ":" + subject + resource);
        }

        /// A manually configured opaque credential has no stable subject. Only the exact same credential can resume.
        public static string Configured(string token) => string.IsNullOrEmpty(token) ? Public : "configured." + Digest(token);

        private static string Digest(string value)
        {
            using (var digest = SHA256.Create())
                return Convert.ToBase64String(digest.ComputeHash(Encoding.UTF8.GetBytes(value)));
        }
    }
}

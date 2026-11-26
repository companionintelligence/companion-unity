using System;
using System.Security.Cryptography;
using System.Text;

namespace Companion.Core.Auth
{
    /// <summary>
    /// A PKCE pair as RFC 7636 makes one with S256, and as Companion-Scan's Quest app makes its own
    /// (<c>meta/.../auth/Pkce.kt</c>): a verifier of 32 random bytes in base64url without padding, and the
    /// base64url SHA-256 of it. Both are 43 characters, the shape the Scan server checks
    /// (<c>server/portal_auth.ts</c>, PKCE_SHAPE). Only this app holds the verifier, so a code another app
    /// catches from the return link is useless to it.
    /// </summary>
    public readonly struct Pkce
    {
        public string Verifier { get; }
        public string Challenge { get; }

        private Pkce(string verifier, string challenge)
        {
            Verifier = verifier;
            Challenge = challenge;
        }

        /// <summary>A new pair from 32 bytes of the system's cryptographic random source.</summary>
        public static Pkce Create(RandomNumberGenerator random = null)
        {
            var bytes = new byte[32];
            if (random != null) random.GetBytes(bytes);
            else using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            return FromVerifier(Base64Url(bytes));
        }

        public static Pkce FromVerifier(string verifier) => new Pkce(verifier, ChallengeOf(verifier));

        public static string ChallengeOf(string verifier)
        {
            using (var sha = SHA256.Create())
                return Base64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier ?? string.Empty)));
        }

        /// <summary>True for the 43-character base64url shape of a verifier, a challenge or a return code.</summary>
        public static bool HasCodeShape(string value)
        {
            if (value == null || value.Length != 43) return false;
            foreach (char c in value)
            {
                bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_';
                if (!ok) return false;
            }
            return true;
        }

        internal static string Base64Url(byte[] bytes) =>
            Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}

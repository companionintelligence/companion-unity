using System;
using System.Collections.Generic;
using System.Text;

namespace Companion.Core.Auth
{
    /// <summary>
    /// The claims of a JWT access token, read on the device for display (email, name) and for its audience. The
    /// signature is not checked here: the token came straight from the server that issued it, over TLS, and the
    /// services it is sent to (Companion Memory) verify it themselves. Nothing read here decides what a server decides.
    /// </summary>
    internal static class JwtClaims
    {
        /// <summary>Tokens longer than this are not decoded.</summary>
        public const int MaxTokenLength = 16 * 1024;

        /// <summary>
        /// The payload of a JWS in compact form (<c>header.payload.signature</c>) as JSON text, or null when
        /// <paramref name="jwt"/> is not one: another token (a Scan-server session), or a part that is not base64url JSON.
        /// </summary>
        public static string PayloadJson(string jwt)
        {
            if (string.IsNullOrEmpty(jwt) || jwt.Length > MaxTokenLength) return null;
            int first = jwt.IndexOf('.');
            if (first <= 0) return null;
            int second = jwt.IndexOf('.', first + 1);
            if (second <= first + 1 || jwt.IndexOf('.', second + 1) >= 0) return null;
            byte[] bytes = Base64UrlDecode(jwt.Substring(first + 1, second - first - 1));
            if (bytes == null) return null;
            string text;
            try
            {
                text = new UTF8Encoding(false, true).GetString(bytes);
            }
            catch (ArgumentException)
            {
                return null;
            }
            return text.TrimStart().StartsWith("{", StringComparison.Ordinal) ? text : null;
        }

        /// <summary>The bytes of base64url text (RFC 4648 section 5), padded or not; null when it is not that.</summary>
        public static byte[] Base64UrlDecode(string text)
        {
            if (text == null) return null;
            var plain = new StringBuilder(text.Length + 3);
            int end = text.Length;
            while (end > 0 && text[end - 1] == '=') end--;
            for (int i = 0; i < end; i++)
            {
                char c = text[i];
                if (c == '-') plain.Append('+');
                else if (c == '_') plain.Append('/');
                else if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')) plain.Append(c);
                else return null;
            }
            switch (plain.Length % 4)
            {
                case 1: return null;
                case 2: plain.Append("=="); break;
                case 3: plain.Append('='); break;
            }
            try
            {
                return Convert.FromBase64String(plain.ToString());
            }
            catch (FormatException)
            {
                return null;
            }
        }

        /// <summary>The audiences in a payload's <c>aud</c> (a string or an array of them); empty when it has none.</summary>
        public static List<string> Audiences(string payloadJson) =>
            MiniJson.TryGetStrings(payloadJson, "aud", out List<string> audiences) ? audiences : new List<string>();
    }

    /// <summary>An OAuth token endpoint's answer (RFC 6749 section 5.1), as the device grant and the refresh grant give it.</summary>
    internal static class TokenReply
    {
        /// <summary>The longest <c>expires_in</c> taken: ten years.</summary>
        public const double MaxExpiresInSeconds = 10 * 365 * 86400.0;

        /// <summary>
        /// Reads a 200 reply: the access token, and the refresh token, expiry and scope when it has them (null, 0 and
        /// null when not). The expiry is <c>expires_in</c> from <paramref name="unixNowMs"/>, this device's wall clock, so
        /// a skewed clock does not shorten it. False when the reply carries no access token, or a type other than Bearer.
        /// </summary>
        public static bool TryRead(string json, long unixNowMs, out string accessToken, out string refreshToken, out long expiresAtUnixMs, out string scope)
        {
            refreshToken = null;
            expiresAtUnixMs = 0;
            scope = null;
            MiniJson.TryGetString(json, "access_token", out accessToken);
            MiniJson.TryGetString(json, "token_type", out string type);
            if (string.IsNullOrEmpty(accessToken) || (type != null && !string.Equals(type, "Bearer", StringComparison.OrdinalIgnoreCase)))
            {
                accessToken = null;
                return false;
            }
            if (MiniJson.TryGetString(json, "refresh_token", out string refresh) && !string.IsNullOrEmpty(refresh)) refreshToken = refresh;
            if (MiniJson.TryGetString(json, "scope", out string granted) && !string.IsNullOrWhiteSpace(granted)) scope = granted.Trim();
            if (MiniJson.TryGetNumber(json, "expires_in", out double expiresIn) && expiresIn > 0)
                expiresAtUnixMs = unixNowMs + (long)(Math.Min(expiresIn, MaxExpiresInSeconds) * 1000);
            return true;
        }
    }
}

using System;

namespace Companion.Core.Auth
{
    /// <summary>
    /// The return from a sign-in. The server's callback redirects to <c>&lt;scheme&gt;://auth?code=…</c> with a
    /// one-time code that lasts 60 seconds. Any web page can open a link to the app's scheme, so a link without a
    /// code of the server's shape changes nothing. Ported from Companion-Scan's Quest app (<c>SignInReturn.kt</c>).
    /// </summary>
    public static class SignInReturn
    {
        public const string Host = "auth";

        /// <summary>The one-time code in <paramref name="url"/>, or null when it is not a return the server makes.</summary>
        public static string CodeOf(string url, string scheme)
        {
            if (string.IsNullOrEmpty(url) || string.IsNullOrEmpty(scheme)) return null;
            string prefix = scheme + "://" + Host + "?";
            if (!url.StartsWith(prefix, StringComparison.Ordinal)) return null;

            string query = url.Substring(prefix.Length);
            int hash = query.IndexOf('#');
            if (hash >= 0) query = query.Substring(0, hash);

            foreach (var part in query.Split('&'))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0 || part.Substring(0, eq) != "code") continue;
                string code;
                try { code = Uri.UnescapeDataString(part.Substring(eq + 1)); }
                catch (UriFormatException) { return null; }
                return Pkce.HasCodeShape(code) ? code : null;
            }
            return null;
        }
    }
}

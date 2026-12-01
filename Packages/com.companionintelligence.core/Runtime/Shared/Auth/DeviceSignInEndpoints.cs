using System;

namespace Companion.Core.Auth
{
    /// <summary>
    /// Where a <see cref="DeviceSignIn"/> sends its requests and what its messages call the server: a Companion Scan
    /// server's routes (<see cref="ScanServer"/>, the default) or CI Portal's (<see cref="Portal"/>). Paths are relative
    /// to the server's address.
    /// </summary>
    public sealed class DeviceSignInEndpoints
    {
        /// <summary>
        /// A Companion Scan server: <see cref="DeviceSignIn.StatusPath"/> says whether it signs in at all,
        /// <see cref="DeviceSignIn.WhoAmIPath"/> checks a kept token, and the code request names no scope.
        /// </summary>
        public static readonly DeviceSignInEndpoints ScanServer = new DeviceSignInEndpoints(
            DeviceSignIn.CodePath, DeviceSignIn.TokenPath, DeviceSignIn.StatusPath, DeviceSignIn.WhoAmIPath, null, "Scan server");

        /// <summary>
        /// CI Portal's device grant (under <c>/api/auth</c>): no status route, since the Portal always signs in; no whoami,
        /// since its tokens are renewed instead (<see cref="PortalSignIn"/>); the code request asks for
        /// <see cref="PortalSignIn.DefaultScope"/>.
        /// </summary>
        public static readonly DeviceSignInEndpoints Portal = new DeviceSignInEndpoints(
            PortalSignIn.CodePath, PortalSignIn.TokenPath, null, null, PortalSignIn.DefaultScope, "CI Portal");

        public DeviceSignInEndpoints(string codePath, string tokenPath, string statusPath, string whoAmIPath, string scope, string serverLabel)
        {
            if (string.IsNullOrWhiteSpace(codePath)) throw new ArgumentException("A code path is needed.", nameof(codePath));
            if (string.IsNullOrWhiteSpace(tokenPath)) throw new ArgumentException("A token path is needed.", nameof(tokenPath));
            if (string.IsNullOrWhiteSpace(serverLabel)) throw new ArgumentException("A name for the server is needed.", nameof(serverLabel));
            CodePath = codePath.Trim();
            TokenPath = tokenPath.Trim();
            StatusPath = Blank(statusPath);
            WhoAmIPath = Blank(whoAmIPath);
            Scope = Blank(scope);
            ServerLabel = serverLabel.Trim();
        }

        /// <summary>Where the code is asked for (<c>POST</c>).</summary>
        public string CodePath { get; }

        /// <summary>Where the code is polled for a token (<c>POST</c>).</summary>
        public string TokenPath { get; }

        /// <summary>
        /// The route that says whether the server signs in at all (<c>{"enabled": bool}</c>), or null when it always does:
        /// then no status request is sent, <see cref="DeviceSignIn.Enabled"/> is true from the start, and a 404 from the
        /// code route means a wrong address rather than "no sign-in needed".
        /// </summary>
        public string StatusPath { get; }

        /// <summary>
        /// The route that checks a kept token, or null when there is none: then a kept token is not checked at start
        /// (<see cref="DeviceSignIn.ValidateStoredSession"/> leaves it as it is) and is renewed or refused where it is used.
        /// </summary>
        public string WhoAmIPath { get; }

        /// <summary>The scope the code request asks for (space-separated), or null to send no scope.</summary>
        public string Scope { get; }

        /// <summary>What the messages call the server: "Scan server" gives "Couldn't reach the Scan server (…)".</summary>
        public string ServerLabel { get; }

        private static string Blank(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}

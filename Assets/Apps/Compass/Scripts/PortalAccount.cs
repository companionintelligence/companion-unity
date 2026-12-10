using System;
using System.Collections;
using System.Collections.Generic;
using Companion.Core.Auth;
using Companion.Core.Net;
using UnityEngine;
using UnityEngine.Networking;

namespace Companion.Apps.Compass
{
    /// <summary>
    /// Companion Account sign-in for Compass: Authorization Code + PKCE through the system browser. The access token
    /// stays in memory for this run; Compass never puts an OAuth credential in PlayerPrefs.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class PortalAccount : MonoBehaviour
    {
        public const string ClientId = "companion-compass";
        public const string RedirectUri = "companion://oidc/callback";
        private const string CallbackScheme = "companion";
        private const string CallbackHost = "oidc";
        private const string CallbackPath = "/callback";
        private const float PendingLifetimeSeconds = 300f;

        [Serializable]
        private sealed class TokenReply
        {
            public string access_token;
            public string token_type;
            public string error;
            public string error_description;
        }

        [Serializable]
        private sealed class UserInfoReply
        {
            public string email;
            public string name;
        }

        private string _issuer;
        private string _state;
        private string _verifier;
        private float _pendingSince;
        private string _accessToken;
        private string _email;
        private bool _isExchanging;
        private Coroutine _exchangeRoutine;

        public event Action Changed;

        public bool IsSignedIn => !string.IsNullOrEmpty(_accessToken);
        public bool IsWaiting => !string.IsNullOrEmpty(_state) || _isExchanging;
        public string Email => _email ?? string.Empty;
        public string AccessToken => _accessToken;
        public string StatusMessage { get; private set; } = string.Empty;

        private void OnEnable()
        {
            Application.deepLinkActivated += OnDeepLink;
        }

        private void Start()
        {
            if (!string.IsNullOrEmpty(Application.absoluteURL)) OnDeepLink(Application.absoluteURL);
        }

        private void OnDisable()
        {
            Application.deepLinkActivated -= OnDeepLink;
        }

        private void Update()
        {
            if (IsWaiting && Time.unscaledTime - _pendingSince > PendingLifetimeSeconds)
            {
                ClearPending();
                StatusMessage = "Sign-in timed out. Start again to continue.";
                Changed?.Invoke();
            }
        }

        /// <summary>Sets the Portal issuer, such as https://hub.ci.computer/api/auth.</summary>
        public void Configure(string issuer)
        {
            if (!EndpointUrl.TryParse(issuer, out EndpointUrl endpoint, out _) || !endpoint.IsHttps)
            {
                _issuer = null;
                StatusMessage = "Companion sign-in is not configured.";
                return;
            }

            _issuer = endpoint.ToString();
            StatusMessage = string.Empty;
        }

        public bool BeginSignIn(out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(_issuer))
            {
                error = "Companion sign-in is not configured for this build.";
                StatusMessage = error;
                Changed?.Invoke();
                return false;
            }

            if (!CleartextPolicy.CheckRequestUrl(_issuer + "/oauth2/authorize", CleartextPolicy.IsDevelopmentBuild, out string reason))
            {
                error = "Refusing the Companion sign-in URL: " + reason;
                StatusMessage = error;
                Changed?.Invoke();
                return false;
            }

            Pkce pair = Pkce.Create();
            _verifier = pair.Verifier;
            _state = Pkce.Create().Verifier;
            _pendingSince = Time.unscaledTime;
            StatusMessage = "Continue in the Companion account page, then return to Compass.";

            string authorizeUrl = _issuer + "/oauth2/authorize" +
                                  "?response_type=code" +
                                  "&client_id=" + Uri.EscapeDataString(ClientId) +
                                  "&redirect_uri=" + Uri.EscapeDataString(RedirectUri) +
                                  "&scope=" + Uri.EscapeDataString("openid profile email") +
                                  "&code_challenge=" + Uri.EscapeDataString(pair.Challenge) +
                                  "&code_challenge_method=S256" +
                                  "&state=" + Uri.EscapeDataString(_state);
            Application.OpenURL(authorizeUrl);
            Changed?.Invoke();
            return true;
        }

        public void CancelSignIn()
        {
            if (_exchangeRoutine != null)
            {
                StopCoroutine(_exchangeRoutine);
                _exchangeRoutine = null;
            }
            _isExchanging = false;
            ClearPending();
            StatusMessage = "Sign-in cancelled.";
            Changed?.Invoke();
        }

        public void SignOut()
        {
            _accessToken = null;
            _email = null;
            StatusMessage = "Signed out.";
            Changed?.Invoke();
        }

        private void OnDeepLink(string url)
        {
            if (!TryReadCallback(url, out Dictionary<string, string> query)) return;
            if (string.IsNullOrEmpty(_state))
            {
                StatusMessage = "This sign-in attempt expired. Start again from Compass.";
                Changed?.Invoke();
                return;
            }

            if (!query.TryGetValue("state", out string returnedState) || !string.Equals(returnedState, _state, StringComparison.Ordinal))
                return;

            string verifier = _verifier;
            ClearPending();
            if (query.TryGetValue("error", out string oauthError))
            {
                query.TryGetValue("error_description", out string description);
                StatusMessage = "Companion sign-in failed: " + Clip(string.IsNullOrEmpty(description) ? oauthError : description, 180);
                Changed?.Invoke();
                return;
            }

            if (!query.TryGetValue("code", out string code) || string.IsNullOrWhiteSpace(code) || code.Length > 512)
            {
                StatusMessage = "Companion did not return an authorization code. Try again.";
                Changed?.Invoke();
                return;
            }

            _exchangeRoutine = StartCoroutine(ExchangeCode(code, verifier));
        }

        private IEnumerator ExchangeCode(string code, string verifier)
        {
            _isExchanging = true;
            StatusMessage = "Finishing Companion sign-in…";
            Changed?.Invoke();

            var form = new WWWForm();
            form.AddField("grant_type", "authorization_code");
            form.AddField("client_id", ClientId);
            form.AddField("redirect_uri", RedirectUri);
            form.AddField("code", code);
            form.AddField("code_verifier", verifier);

            using (UnityWebRequest request = UnityWebRequest.Post(_issuer + "/oauth2/token", form))
            {
                request.timeout = 20;
                request.SetRequestHeader("Accept", "application/json");
                yield return request.SendWebRequest();

                TokenReply reply = Parse<TokenReply>(request.downloadHandler?.text);
                if (request.result != UnityWebRequest.Result.Success || reply == null || string.IsNullOrEmpty(reply.access_token))
                {
                    string reason = reply != null && !string.IsNullOrEmpty(reply.error_description)
                        ? reply.error_description
                        : request.error ?? (reply != null ? reply.error : null) ?? "The token exchange failed.";
                    _isExchanging = false;
                    _exchangeRoutine = null;
                    StatusMessage = "Could not finish sign-in: " + Clip(reason, 180);
                    Changed?.Invoke();
                    yield break;
                }

                _accessToken = reply.access_token;
            }

            yield return LoadUserInfo();
            _isExchanging = false;
            _exchangeRoutine = null;
            StatusMessage = string.IsNullOrEmpty(_email) ? "Signed in to your Companion Account." : "Signed in as " + _email + ".";
            Changed?.Invoke();
        }

        private IEnumerator LoadUserInfo()
        {
            using (UnityWebRequest request = UnityWebRequest.Get(_issuer + "/oauth2/userinfo"))
            {
                request.timeout = 15;
                request.SetRequestHeader("Authorization", "Bearer " + _accessToken);
                request.SetRequestHeader("Accept", "application/json");
                yield return request.SendWebRequest();

                if (request.result != UnityWebRequest.Result.Success) yield break;
                UserInfoReply reply = Parse<UserInfoReply>(request.downloadHandler?.text);
                if (reply != null) _email = reply.email;
            }
        }

        private static bool TryReadCallback(string url, out Dictionary<string, string> query)
        {
            query = null;
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri uri) ||
                !string.Equals(uri.Scheme, CallbackScheme, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(uri.Host, CallbackHost, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(uri.AbsolutePath, CallbackPath, StringComparison.Ordinal)) return false;

            query = new Dictionary<string, string>(StringComparer.Ordinal);
            string raw = uri.Query.TrimStart('?');
            foreach (string part in raw.Split('&'))
            {
                int equal = part.IndexOf('=');
                if (equal <= 0) continue;
                string key = Decode(part.Substring(0, equal));
                string value = Decode(part.Substring(equal + 1));
                if (!query.ContainsKey(key)) query.Add(key, value);
            }
            return true;
        }

        private static string Decode(string value)
        {
            try { return Uri.UnescapeDataString((value ?? string.Empty).Replace("+", "%20")); }
            catch (UriFormatException) { return string.Empty; }
        }

        private static T Parse<T>(string json) where T : class
        {
            if (string.IsNullOrEmpty(json)) return null;
            try { return JsonUtility.FromJson<T>(json); }
            catch (ArgumentException) { return null; }
        }

        private void ClearPending()
        {
            _state = null;
            _verifier = null;
        }

        private static string Clip(string text, int max) =>
            string.IsNullOrEmpty(text) || text.Length <= max ? text : text.Substring(0, max) + "…";
    }
}

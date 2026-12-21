using System;
using System.Net.Http;
using System.Text;
using System.Threading;
using Companion.Core.Net;
using UnityEngine;

namespace Companion.Core
{
    /// Added only to the built player by DiagnosticsBuild. No background queue or raw log forwarding.
    [DefaultExecutionOrder(-10000)]
    public sealed class OptionalDiagnostics : MonoBehaviour
    {
        [SerializeField, HideInInspector] private string product;
        [SerializeField, HideInInspector] private string publicDsn;
        private static OptionalDiagnostics _active;
        private DiagnosticTarget _target;
        private CancellationTokenSource _session;
        private bool _limited;

        public static bool Available => _active != null;
        public static bool Sharing => Available && _active._session != null;
        public static string ActionLabel => Sharing ? "Turn off" : "Turn on";
        public static string Explanation => "Share error codes: " + (Sharing ? "on" : "off") +
            ". Optional. Sentry receives the app, error category, time, random event ID and network address. No logs, images, location or account details. Change this here anytime.";

        public void Configure(string app, string dsn)
        {
            product = app;
            publicDsn = dsn;
        }

        private void Awake()
        {
            _target = DiagnosticTarget.Parse(product, publicDsn);
            if (Application.isEditor || Available || _target == null ||
                Application.identifier != "com.companionintelligence." + product + ".unity")
            {
                Destroy(gameObject);
                return;
            }
            _active = this;
            DontDestroyOnLoad(gameObject);
            if (PlayerPrefs.GetInt(_target.ConsentKey, 0) == 1) SetSharing(true);
        }

        public static void Toggle()
        {
            if (!Available) return;
            bool enable = !Sharing;
            if (!enable) _active.SetSharing(false);
            PlayerPrefs.SetInt(_active._target.ConsentKey, enable ? 1 : 0);
            PlayerPrefs.Save();
            if (enable) _active.SetSharing(true);
        }

        private void OnDestroy()
        {
            if (_active != this) return;
            SetSharing(false);
            _active = null;
        }

        private void SetSharing(bool enabled)
        {
            Application.logMessageReceived -= OnLog;
            _session?.Cancel();
            _session?.Dispose();
            _session = enabled ? new CancellationTokenSource() : null;
            if (enabled) Application.logMessageReceived += OnLog;
        }

        private async void OnLog(string ignoredMessage, string ignoredStack, LogType type)
        {
            if (_session == null || _limited) return;
            DiagnosticTarget.Failure code;
            switch (type)
            {
                case LogType.Exception: code = DiagnosticTarget.Failure.Exception; break;
                case LogType.Assert: code = DiagnosticTarget.Failure.Assertion; break;
                case LogType.Error: code = DiagnosticTarget.Failure.Error; break;
                default: return;
            }

            try
            {
                string body = _target.Envelope(Sharing, code);
                if (body == null) return;
                var token = _session.Token;
                using (var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
                using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) })
                using (var content = new StringContent(body, Encoding.UTF8, "application/x-sentry-envelope"))
                using (var response = await client.PostAsync(_target.Endpoint, content, token))
                    if ((int)response.StatusCode == 429 || response.Headers.Contains("X-Sentry-Rate-Limits")) _limited = true;
            }
            catch (Exception) { /* Reporting failures must not generate more logs or interrupt the app. */ }
        }
    }
}

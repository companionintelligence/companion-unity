using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Companion.Capture;
using Companion.Core.Auth;
using Companion.Core.Net;

namespace Companion.Apps.Scan
{
    public sealed partial class ScanApp
    {
        // Keep the model choice for this sign-in only, including between walks.
        // A typed URL or built-in fallback must never receive a Portal token or a question.
        private ScanAsk _ask;
        private ScanServerClient _askServer, _askRecordingServer;
        private string _askSession, _askSubject;
        private CancellationTokenSource _askPending;
        private string AskSource { get; set; }

        private ScanServerClient AskServer =>
            _capture != null && _capture.Client == _client && ClientFromAccount && !_serverChangeWaits &&
            _accountServer?.Check == ScanServerCheck.Accepted && _accountServer.Resource == _clientResource &&
            _clientServer.IsUsable && _clientServer.Url.ToString() == _accountServerCheck.Url.ToString() &&
            _account?.SignIn?.State == DeviceSignInState.SignedIn && !string.IsNullOrEmpty(AccountToken(_account, _clientResource))
                ? _client : null;

        internal IReadOnlyList<string> AskModels => _askServer != null && _askServer == AskServer
            ? _ask.Models : Array.Empty<string>();
        internal string AskSelectedModel => _askServer != null && _askServer == AskServer ? _ask.Selected : null;

        private void ObserveAskAccount()
        {
            if (AskServer != null && AskServer == (_askServer ?? _askRecordingServer) &&
                !string.IsNullOrEmpty(_askSubject) && _askSubject == _account.Portal.Subject) return;
            InvalidateAskRequests();
            _askRecordingServer = _askServer = null;
            _askSubject = null;
            _ask = null;
        }

        private void ObserveAskSession()
        {
            // Bind at the beginning of recording, never when the person first asks.
            // A sign-out revokes this binding even if somebody else selects the same server.
            string session = Recording ? _capture.SessionId : null;
            if (_askSession == session) return;
            _askSession = session;
            _askRecordingServer = session != null ? AskServer : null;
            if (_askRecordingServer != null) _askSubject = _account.Portal.Subject;
            if (session == null) InvalidateAskRequests();
        }

        private void InvalidateAskRequests()
        {
            AskSource = null;
            var old = _askPending;
            _askPending = null;
            if (old != null && !old.IsCancellationRequested) old.Cancel();
        }

        internal bool SelectAskModel(string modelId)
        {
            if (_askServer == null || _askServer != AskServer || !_ask.Select(modelId)) return false;
            InvalidateAskRequests();
            return true;
        }

        internal IEnumerator LoadAskModels(Action<string> done) => AskRequest(null, done);
        internal IEnumerator AskCurrentScan(string question, Action<string> done) => AskRequest(question ?? "", done);

        private bool MayAskAboutWalk(ScanServerClient server) =>
            server != null && server == _askRecordingServer && Recording && _capture.SessionId == _askSession &&
            _capture.LastScanServer == server.Address && !PosesOnly && ScanConsent.IsGranted(server.Address) &&
            !ScanConsent.IsHeld(server.Address);

        // Share the Portal's renewal with capture. Only a 401 can trigger a single retry,
        // never a timeout or a 403. A change of user, server or recording cancels even a
        // pending renewal, before its result could be used for the old scan.
        private async Task<HttpReply> SendAskAsync(ScanServerClient server, string body, CancellationToken cancel)
        {
            var portal = _account.Portal;
            string owner = _askSubject;
            bool Current() => !cancel.IsCancellationRequested && this != null && server == AskServer &&
                portal == _account.Portal && !string.IsNullOrEmpty(owner) && owner == portal.Subject && (body == null || MayAskAboutWalk(server));
            try
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    string token = await portal.GetAccessTokenAsync(cancel);
                    if (!Current() || string.IsNullOrEmpty(token) || token != AccountToken(_account, _clientResource)) return null;
                    var request = ScanAsk.Request(_clientServer, token, body);
                    HttpReply reply = await PortalTransport.SendAsync(request, cancel);
                    if (!Current()) return null;
                    if (attempt == 1 || reply?.Status != 401 || !await portal.RenewAfterUnauthorizedAsync(token, cancel) ||
                        !Current()) return reply;
                }
            }
            catch (Exception) { /* No transport exception or server prose belongs in the headset or logs. */ }
            return null;
        }

        private IEnumerator AskRequest(string question, Action<string> done)
        {
            InvalidateAskRequests();
            var server = AskServer;
            if (server == null || string.IsNullOrEmpty(_account.Portal.Subject))
            {
                done("Connect your Scan account first.");
                yield break;
            }
            if (server != _askServer)
            {
                _askSubject = _account.Portal.Subject;
                _askServer = server;
                _ask = new ScanAsk();
            }
            bool catalog = question == null;
            string body = null;
            if (!catalog)
            {
                if (!MayAskAboutWalk(server))
                {
                    done("Start a scan with this account to ask about the room.");
                    yield break;
                }
                var camera = _rig.Camera != null ? _rig.Camera.transform : null;
                bool tracked = new DevicePose(camera, _profile, PoseF.Identity, false).TrackingStateName() == "tracking";
                body = _ask.Question(question, _pinner.Book.Listed(), tracked, _capture.Gate?.Sent ?? 0, _scene?.Graph.Planes);
                if (body == null)
                {
                    done("Enter a question up to 1,000 characters.");
                    yield break;
                }
            }

            using (var pending = new CancellationTokenSource())
            {
                _askPending = pending;
                Task<HttpReply> sending = SendAskAsync(server, body, pending.Token);
                while (!sending.IsCompleted && !pending.IsCancellationRequested) yield return null;
                if (pending != _askPending || pending.IsCancellationRequested) yield break;
                _askPending = null;
                if (server != AskServer || (!catalog && !MayAskAboutWalk(server)))
                {
                    done("This session changed. Open Ask again.");
                    yield break;
                }

                var reply = sending.Status == TaskStatus.RanToCompletion ? sending.Result : null;
                if (reply != null && reply.IsSuccess)
                {
                    if (catalog && _ask.AcceptModels(reply.Text))
                    {
                        done(null);
                        yield break;
                    }
                    if (!catalog)
                    {
                        string answer = ScanAsk.Answer(reply.Text, out string source);
                        if (answer != null)
                        {
                            AskSource = source;
                            done(answer);
                            yield break;
                        }
                    }
                }
                done(ScanAsk.Failure(reply, catalog));
            }
        }
    }
}

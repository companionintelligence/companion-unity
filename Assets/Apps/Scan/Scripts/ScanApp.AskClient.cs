using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Companion.Capture;
using Companion.Core.Auth;
using Companion.Core.Net;
using Companion.Perception;
using Companion.Perception.Tagging;

namespace Companion.Apps.Scan
{
    public sealed partial class ScanApp
    {
        // Keep the model choice for this sign-in only, including between walks.
        // A typed URL or built-in fallback must never receive a Portal token or a question.
        private ScanAsk _ask;
        private ScanServerClient _askServer;
        private string _askSession, _askSubject, _askGrant;
        private ScanCapture.Phase _askPhase;
        private ScanAsk.Room _stoppedRoom;
        private ScanAsk.Focus _askFocus, _inspectingFocus;
        private PinView _inspectionPin;
        private const string FocusChanged = "Tracking or tag changed. Select a tag again.";
        private int _stoppedEdits;
        private CancellationTokenSource _askPending;
        private string AskSource { get; set; }

        private ScanServerClient AskServer =>
            _capture != null && _client != null && _client.OwnerCurrent && _capture.Client == _client &&
            ClientFromAccount && !_serverChangeWaits &&
            _accountServer?.Check == ScanServerCheck.Accepted && _accountServer.Resource == _clientResource &&
            _clientServer.IsUsable && _clientServer.Url.ToString() == _accountServerCheck.Url.ToString() &&
            _account?.SignIn?.State == DeviceSignInState.SignedIn && !string.IsNullOrEmpty(AccountToken(_account, _clientResource))
                ? _client : null;

        private bool SameAskAccount(ScanServerClient server) =>
            server != null && server == _askServer && _askSubject == _account.Portal.Subject;

        internal IReadOnlyList<string> AskModels => SameAskAccount(AskServer)
            ? _ask.Models : Array.Empty<string>();
        internal string AskSelectedModel => SameAskAccount(AskServer) ? _ask.Selected : null;

        private void ForgetAskRoom()
        {
            EndInspection();
            _askSession = _askGrant = null;
            _stoppedRoom = null;
            _askFocus = null;
        }

        private void ObserveAskAccount()
        {
            if (_askServer == null || SameAskAccount(AskServer)) return;
            CloseCompanion();
            ForgetAskRoom();
            _askServer = null;
            _askSubject = null;
            _ask = null;
        }

        private bool BindAskAccount(ScanServerClient server)
        {
            if (server == null || string.IsNullOrEmpty(_account.Portal.Subject)) return false;
            if (SameAskAccount(server)) return true;
            ForgetAskRoom();
            _askSubject = _account.Portal.Subject;
            _askServer = server;
            _ask = new ScanAsk();
            return true;
        }

        private void ObserveAskSession()
        {
            // SetClient also raises Changed while idle. Revoke even if a different
            // client later points back at the same address.
            if (_askServer != null && _askServer != _capture.Client) ObserveAskAccount();
            var phase = _capture.CurrentPhase;
            if (_askPhase == phase) return;
            EndInspection();
            _askPhase = phase;
            _askFocus = null;
            _questionDraft = null;
            if (_askSession != null && !_loadingModels) CloseCompanion();
            switch (phase)
            {
                case ScanCapture.Phase.Preparing:
                    // Pin the account before even the session-open request. A later
                    // sign-in or consent cannot adopt a scan already under way.
                    ForgetAskRoom();
                    var server = AskServer;
                    if (!PosesOnly && BindAskAccount(server) && !ScanConsent.IsHeld(server.Address))
                        ScanConsent.TryGetGrant(server.Address, out _askGrant);
                    break;
                case ScanCapture.Phase.Recording:
                    if (_askGrant != null) _askSession = _capture.SessionId;
                    break;
                case ScanCapture.Phase.Finalizing:
                    if (SameAskWalk(AskServer))
                    {
                        _stoppedRoom = ReadAskRoom();
                        _stoppedEdits = _pinner.EditCount;
                    }
                    break;
                case ScanCapture.Phase.Idle:
                    if (!MayAskAboutWalk(AskServer)) ForgetAskRoom();
                    break;
                case ScanCapture.Phase.Withdrawing:
                    ForgetAskRoom();
                    break;
            }
        }

        // The user explicitly asks from a tag sheet. A room question must not
        // inherit the last pin touched, or the last target in a stopped scan.
        private void AskAboutTag(TaggedObject item)
        {
            if (_mode != Mode.Tag || item != TagItem || !Recording || !MayAskAboutWalk(AskServer)) return;
            _askFocus = ScanAsk.Focus.Select(_pinner.Book, item, _capture.HasCurrentTracking, _capture.Gate?.Epoch ?? -1);
            if (_askFocus == null)
            {
                _notice = "Wait for tracking, then select the tag again.";
                Refresh();
                return;
            }
            _askReturn = Mode.Main;
            _questionDraft = null;
            _tagQuestionIndex = 0;
            Show(Mode.Ask);
        }

        private bool CurrentFocus(ScanAsk.Focus focus) => focus == _askFocus && (focus == null ||
            (Recording && focus.IsCurrent(_pinner.Book, _capture.HasCurrentTracking, _capture.Gate?.Epoch ?? -1)));

        private PinView InspectionTarget(ScanAsk.Focus focus)
        {
            if (focus == null || !Recording) return null;
            var item = TagItem;
            return focus.CanInspect(_pinner.Book, item, _capture.HasCurrentTracking, _capture.Gate?.Epoch ?? -1,
                UnityEngine.Time.unscaledTime - _askingSince) ? _pinner.InspectionPin(item) : null;
        }

        private void InspectAnswer()
        {
            if (_mode != Mode.Ask || _response.Count == 0 || !MayAskAboutWalk(AskServer)) return;
            var pin = InspectionTarget(_askFocus);
            if (pin == null) { Refresh(); return; }
            var focus = _askFocus;
            ResetTagPages();
            Show(Mode.Tag, false);
            _inspectingFocus = focus;
            _inspectionPin = pin;
            pin.SetInspecting(true);
            Refresh();
        }

        private void EndInspection()
        {
            if (_inspectionPin != null) _inspectionPin.SetInspecting(false);
            _inspectionPin = null;
            _inspectingFocus = null;
        }

        private void CheckAskFocus()
        {
            if (_inspectingFocus != null && (_inspectionPin == null || _inspectionPin != InspectionTarget(_inspectingFocus)))
            {
                EndInspection();
                Refresh();
            }
            if (_askFocus == null || CurrentFocus(_askFocus)) return;
            // Cancel even while the model picker or keyboard is open. No
            // automatic retry with a more general room-only interpretation.
            _notice = FocusChanged;
            Show(Mode.Main);
        }

        private ScanAsk.Room ReadAskRoom(ScanAsk.Focus focus = null)
        {
            try
            {
                var camera = _rig.Camera != null ? _rig.Camera.transform : null;
                bool tracked = new DevicePose(camera, _profile, PoseF.Identity, false).TrackingStateName() == "tracking";
                return new ScanAsk.Room(_pinner.Book.Listed(), tracked, _capture.Gate?.Sent ?? 0, _scene?.Graph.Planes, focus);
            }
            catch (Exception)
            {
                // Stop must still run the scan finisher if XR sensing became unavailable.
                return null;
            }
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
            if (!SameAskAccount(AskServer) || !_ask.Select(modelId)) return false;
            InvalidateAskRequests();
            return true;
        }

        internal IEnumerator LoadAskModels(Action<string> done) => AskRequest(null, done);
        internal IEnumerator AskCurrentScan(string question, Action<string> done) => AskRequest(question ?? "", done);

        private bool SameAskWalk(ScanServerClient server) =>
            !string.IsNullOrEmpty(_askSession) && _capture.SessionId == _askSession && SameAskAccount(server) &&
            _capture.LastScanServer == server.Address && !PosesOnly && !ScanConsent.IsHeld(server.Address) &&
            ScanConsent.TryGetGrant(server.Address, out string grant) && grant == _askGrant;

        private bool MayAskAboutWalk(ScanServerClient server) =>
            SameAskWalk(server) && (Recording ||
                (Phase == ScanCapture.Phase.Idle && _stoppedRoom != null && !_capture.LastFinalizeFailed &&
                 !_capture.IsResaving && _pinner.EditCount == _stoppedEdits &&
                 _pinner.Export == DetectionPinner.ExportStep.Uploaded && !string.IsNullOrEmpty(_capture.LastGlbFilename) &&
                 _capture.LastGlbFilename == _pinner.UploadedFile));

        // Share the Portal's renewal with capture. Only a 401 can trigger a single retry,
        // never a timeout or a 403. A change of user, server or recording cancels even a
        // pending renewal, before its result could be used for the old scan.
        private async Task<HttpReply> SendAskAsync(ScanServerClient server, string body, ScanAsk.Focus focus, CancellationToken cancel)
        {
            var portal = _account.Portal;
            string owner = _askSubject;
            bool Current() => !cancel.IsCancellationRequested && this != null && server == AskServer &&
                portal == _account.Portal && !string.IsNullOrEmpty(owner) && owner == portal.Subject && (body == null || (MayAskAboutWalk(server) && CurrentFocus(focus)));
            try
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    string token = await portal.GetAccessTokenAsync(cancel);
                    if (!Current() || string.IsNullOrEmpty(token) || token != AccountToken(_account, _clientResource)) return null;
                    var request = ScanAsk.Request(_clientServer, token, body);
                    HttpReply reply = await PortalTransport.SendAsync(request, cancel);
                    if (!Current()) return null;
                    if (attempt == 1 || reply?.Status != 401 || reply.TimedOut || reply.Cancelled ||
                        !await portal.RenewAfterUnauthorizedAsync(token, cancel) ||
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
            if (!BindAskAccount(server))
            {
                done("Connect your Scan account first.");
                yield break;
            }
            bool catalog = question == null;
            var focus = _askFocus;
            string body = null;
            if (!catalog)
            {
                if (!MayAskAboutWalk(server))
                {
                    done("Start a scan with this account to ask about the room.");
                    yield break;
                }
                var room = Recording ? ReadAskRoom(focus) : _stoppedRoom;
                if (focus != null && (!CurrentFocus(focus) || room?.Json == null))
                {
                    done(FocusChanged);
                    yield break;
                }
                if (room == null)
                {
                    done("Could not read this scan. Try again.");
                    yield break;
                }
                body = _ask.Question(question, room);
                if (body == null)
                {
                    done("Enter a question up to 1,000 characters.");
                    yield break;
                }
            }

            using (var pending = new CancellationTokenSource())
            {
                _askPending = pending;
                Task<HttpReply> sending = SendAskAsync(server, body, focus, pending.Token);
                while (!sending.IsCompleted && !pending.IsCancellationRequested) yield return null;
                if (pending != _askPending || pending.IsCancellationRequested) yield break;
                _askPending = null;
                if (server != AskServer || !SameAskAccount(server) || (!catalog && !MayAskAboutWalk(server)))
                {
                    done("This session changed. Open Ask again.");
                    yield break;
                }

                if (!catalog && !CurrentFocus(focus))
                {
                    done(FocusChanged);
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
                        string answer = ScanAsk.Answer(reply.Text, out string source, focus);
                        if (answer != null)
                        {
                            AskSource = source;
                            done(answer);
                            yield break;
                        }
                    }
                }
                // Strict older servers reject live.focus. Let the wearer
                // deliberately choose a room question rather than resending.
                done(ScanAsk.Failure(reply, catalog, focus != null && !catalog));
            }
        }
    }
}

using System;
using Companion.Capture;
using Companion.Core.Auth;
using Companion.Core.UI;
using Companion.Core.XR;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Apps.Scan
{
    public sealed partial class ScanApp
    {
        // The Portal shows the QR on the computer. Its single-use ticket fills the pending
        // device code there. Only the existing device grant and explicit approval can sign in.
        private BrowserPair _portalPair;
        private Button _portalEntry, _portalScan;
        private bool _startReaderWhenReady, _returnAfterApproval;
        private Mode _accountReturn = Mode.Settings;
        private Text[] _accountFields;
        private bool _signInRequired;
        private const string PortalPage = "hub.ci.computer/device?app=scan";
        private bool _showDestination;
        private bool? _signedOutLayout;
        private int _accountColumns;
        private bool? _scanning;

        private void AccountControls(int columns)
        {
            if (_accountColumns == columns) return;
            _accountColumns = columns;
            PlaceInGrid((RectTransform)_accountPage.CancelButton.transform, Mode.Account, 0, 0, columns, 1);
            PlaceInGrid((RectTransform)_accountPage.NewCodeButton.transform, Mode.Account, 0, 1, columns, 1);
            PlaceInGrid((RectTransform)_portalScan.transform, Mode.Account, 0, columns - 1, columns, 1);
            PlaceInGrid((RectTransform)_accountPage.SignOutButton.transform, Mode.Account, 0, columns - 1, columns, 1);
        }
#if UNITY_EDITOR
        // Tests run the real in-memory device grant and substitute only the camera.
        internal static Action<string> PortalReaderForTests;
        internal void LinkPortalForTests() => _portalPair.LinkForTests();
#endif

        private bool ReaderAllowed
        {
            get
            {
                var grant = _account?.Portal?.SignIn;
                if (grant == null || grant != _account.SignIn || grant.ClientId != DeviceClientIds.Scan ||
                    !string.Equals(grant.Origin?.TrimEnd('/'), DefaultPortal, StringComparison.OrdinalIgnoreCase)) return false;
#if UNITY_EDITOR
                if (PortalReaderForTests != null) return true;
#endif
                return BrowserPair.Supported(grant.Origin);
            }
        }

        private bool CanReadPortalQr => _portalPair != null && Phase == ScanCapture.Phase.Idle &&
            !_capture.IsResaving && ReaderAllowed && !_account.SignIn.HasToken;

        private void BuildPortalPair(UiTheme theme)
        {
            if (_dock != null || (_profile.DeviceId != "aura" && _profile.DeviceId != "quest3")) return;
            _accountPage.HideQr = true;
            _showDestination = SignedInToPortal;
            if (!ReaderAllowed) return;
            _portalPair = new BrowserPair();
#if UNITY_EDITOR
            _portalPair.CameraForTests = PortalReaderForTests;
#endif
            _accountFields = new[] { _accountPage.AddressText, _accountPage.CodeText, _accountPage.UriText,
                _accountPage.CountdownText, _accountPage.HeadlineText, _accountPage.StatusText };
            _portalEntry = PairButton(_wrist != null ? _start : _addTag, "PortalQr", () =>
            {
                if (_mode != Mode.Main || !CanReadPortalQr) return;
                Debug.Log("[Account] Portal QR requested from wrist.");
                _startReaderWhenReady = _returnAfterApproval = true;
                OpenAccount();
            });
            SetLabel(_portalEntry, "Sign in");
            if (_wrist != null)
            {
                var signIn = _portalEntry.GetComponent<IconButton>();
                signIn.SetStackedIconSize(29f);
                signIn.SetStacked(true);
            }
            Register(Mode.Main, _portalEntry);
            // The sign-out slot is free while a device code is pending.
            _portalScan = PairButton(_accountPage.SignOutButton, "ReadPortalQr", () =>
            {
                if (_portalPair.Active) _portalPair.Reset();
                else if (!_portalPair.Linked) StartPortalReader();
            });
            _accountPage.NewCodeButton.onClick.AddListener(StopPortalReader);
            _accountPage.SignOutButton.onClick.AddListener(() =>
            {
                if (_account.SignIn.HasToken) return;
                _showDestination = false;
                Show(Mode.Main);
            });

            Button PairButton(Button slot, string name, Action pressed)
            {
                var button = WorldUi.AddButton(slot.transform.parent, name, "Scan QR", theme, _layout.Font,
                    UiIcon.Keyframes, ButtonTone.Primary, _layout.Icon, _layout.Corner);
                var box = (RectTransform)slot.transform;
                WorldUi.Stretch((RectTransform)button.transform, box.anchorMin, box.anchorMax, box.offsetMin, box.offsetMax);
                button.GetComponent<IconButton>().Layout();
                if (_wrist != null)
                {
                    button.image.raycastPadding = Vector4.one * -4f;
                    button.gameObject.AddComponent<AuraTouchAction>();
                }
                DisarmsWithdraw(button);
                button.onClick.AddListener(() => pressed());
                button.gameObject.SetActive(false);
                return button;
            }
        }

        // Lowering the wrist to look at the computer parks the panel. That must not
        // cancel the explicitly requested read, even if the grant is still loading.
        // Explicitly hiding the menu, leaving Account and pausing still stop it.
        private bool PortalPageOpen => _accountPage.Visible && (_panel.ContentVisible ||
            (_anchor != null && _anchor.Shown && _anchor.State == HandPanelAnchor.Placement.Parked));

        private void StartPortalReader()
        {
            _startReaderWhenReady = false;
            if (_mode != Mode.Account || !PortalPageOpen || !CanReadPortalQr) return;
            var grant = _account.SignIn;
            if (grant.State != DeviceSignInState.ShowingCode || grant.SecondsLeft <= 0 || string.IsNullOrEmpty(grant.UserCode)) return;
            _portalPair.Begin(grant.UserCode);
        }

        private void StopPortalReader()
        {
            _startReaderWhenReady = false;
            if (_portalPair != null && (_portalPair.Active || _portalPair.Linked || _portalPair.Message != null))
                _portalPair.Reset();
            if (_portalScan != null) _portalScan.gameObject.SetActive(false);
        }

        private void OnDisable() => StopPortalReader();

        // Signed out, Sign in gets the prominent square. Keep a secondary path for
        // servers that allow anonymous scans until that server actually requires login.
        private void LayoutWristEntry(bool offer)
        {
            if (_signedOutLayout == offer) return;
            _signedOutLayout = offer;
            RectTransform slot = (RectTransform)(offer ? _addTag : _stop).transform;
            WorldUi.Stretch((RectTransform)_start.transform, slot.anchorMin, slot.anchorMax, slot.offsetMin, slot.offsetMax);
            var visual = _start.GetComponent<IconButton>();
            visual.SetStacked(!offer);
            visual.Layout();
            var tone = offer ? ButtonTone.Normal : ButtonTone.Primary;
            _start.colors = WorldUi.Colors(AuraWrist.Palette.FillFor(tone));
            visual.Label.color = visual.Icon.color = AuraWrist.Palette.InkFor(tone);
        }

        private void RefreshWristEntry()
        {
            if (_portalPair == null || _wrist == null) return;
            bool offer = CanReadPortalQr;
            LayoutWristEntry(offer);
            bool idle = Phase == ScanCapture.Phase.Idle && !_capture.IsResaving;
            // Never obscure save failures or an active upload with the welcome screen.
            if (!idle || _capture.IsSendingKept || _capture.LastFinalizeFailed ||
                _capture.WithdrawalStatus != null || _capture.GivenUp.Length > 0)
            {
                _wrist.Show(true);
                _steps.Hide();
                return;
            }
            if (offer)
            {
                if (_signInRequired || !_clientServer.IsUsable) _start.gameObject.SetActive(false);
                _wrist.Show(false);
                _status.SetBadge("SIGN IN", StatusTone.Idle);
                _steps.Present(ButtonsTop(Mode.Main), 0, UiIcon.Computer, "ON YOUR COMPUTER",
                    "Open the Scan QR", PortalPage, "Tap Sign in to open the camera.\nLook at the square on your computer.");
            }
            else if (_showDestination && SignedInToPortal)
            {
                bool waiting = _findingServer || _serverChangeWaits;
                bool ready = !waiting && ClientFromAccount && _clientServer.IsUsable &&
                    (_accountServer?.Check == ScanServerCheck.Accepted || _accountServer?.Check == ScanServerCheck.Open);
                _start.interactable = ready;
                _wrist.Show(false);
                _status.SetBadge(waiting ? "CHECKING" : ready ? "READY" : "CHECK", ready ? StatusTone.Ok : StatusTone.Busy);
                _steps.Present(ButtonsTop(Mode.Main), 3, UiIcon.Server, "3   /   SCAN SERVER",
                    waiting ? "Checking your server…" : ready ? "Ready to scan" : "Check your connection",
                    ClientFromAccount ? ServerShown(_clientServer, "") : "Waiting for your Scan server",
                    waiting ? "Keep Scan open while we check access." : ready
                        ? "Check the address before you start.\nWrong server? Sign out in Settings → Account."
                        : "Check your network or sign in again.\nSettings → Account lets you switch servers.");
            }
            else
            {
                _wrist.Show(true);
                _steps.Hide();
            }
        }

        // AccountPage owns the grant, cooldown and cancellation. Present only the
        // current step on supported headsets. Never render a QR in the glasses.
        private void LateUpdate()
        {
            if (_portalPair == null || _mode != Mode.Account) return;
            var grant = _account.SignIn;
            if (grant != null && grant.State == DeviceSignInState.SignedIn && _returnAfterApproval)
            {
                _notice = "";
                _showDestination = true;
                _signInRequired = false;
                Show(Mode.Main);
                return;
            }
            if (!PortalPageOpen || !CanReadPortalQr ||
                grant.State != DeviceSignInState.ShowingCode || grant.SecondsLeft <= 0)
            {
                bool pending = _startReaderWhenReady && PortalPageOpen &&
                    CanReadPortalQr && grant.State == DeviceSignInState.Checking;
                if (!pending) StopPortalReader();
                _steps.Hide();
                AccountControls(2);
                foreach (var field in _accountFields) field.enabled = true;
                if (grant != null && grant.State == DeviceSignInState.SignedIn && !Recording)
                {
                    _accountPage.HeadlineText.text = "Signed in";
                    _accountPage.StatusText.text = grant.Account + "\n" + ServerShown(_clientServer, "Check your server") +
                        "\n\nTo switch servers, sign out and sign in again.";
                    _accountPage.StatusText.supportRichText = false;
                    _accountPage.SignOutButton.interactable = Phase == ScanCapture.Phase.Idle && !_capture.IsSendingKept;
                }
                else if (grant != null && grant.HasToken) _accountPage.SignOutButton.interactable = false;
                else if (grant != null && (grant.State == DeviceSignInState.Expired || grant.State == DeviceSignInState.Denied))
                {
                    _panel.Title.text = "Sign in";
                    _status.SetBadge("RETRY", StatusTone.Busy);
                    _accountPage.StatusText.text = "Choose New code here and open a fresh QR on your computer.";
                }
                return;
            }
            _returnAfterApproval = true;
            _portalPair.CheckCode(grant.UserCode);
            if (_startReaderWhenReady) StartPortalReader();
            _portalPair.Tick();
            bool linked = _portalPair.Linked, busy = _portalPair.Active;
            _portalScan.gameObject.SetActive(!linked);
            _portalScan.interactable = !linked;
            AccountControls(busy || linked ? 2 : 3);
            SetLabel(_portalScan, busy ? "Use code" : "Scan QR");
            SetLabel(_accountPage.CancelButton, "Cancel login");
            if (_scanning != busy)
            {
                _scanning = busy;
                Tone(_portalScan, busy ? ButtonTone.Normal : ButtonTone.Primary);
                _portalScan.GetComponent<IconButton>().SetIcon(busy ? UiIcon.Keyboard : UiIcon.Keyframes);
            }
            _accountPage.NewCodeButton.gameObject.SetActive(!busy && !linked);
            foreach (var field in _accountFields) field.enabled = false;
            _panel.Title.text = "Sign in";
            bool matching = linked || !busy;
            string action = linked ? "Match these letters" : _portalPair.Linking ? "Checking the QR…" :
                _portalPair.Reading ? "Look at the whole QR" : busy ? "Starting camera…" : "Enter this code or scan";
            string detail = linked ? "Pick your Scan server. If the letters match,\ncheck the box and select Connect this device." :
                _portalPair.Linking ? "Keep this screen open." :
                _portalPair.Reading ? "Lower your hand and hold still.\nCamera images stay on your glasses." :
                _portalPair.Message ?? (busy ? "Allow camera access when asked." : "On the computer, choose Enter code instead.\nOr tap Scan QR here to use the camera.");
            _steps.Present(ButtonsTop(Mode.Account), linked ? 2 : 1, linked ? UiIcon.Check : busy ? UiIcon.Keyframes : UiIcon.Keyboard,
                linked ? "2   /   ON YOUR COMPUTER" : busy ? "1   /   SCAN THE CODE" : "1   /   " + PortalPage,
                action, matching ? grant.GroupedCode : PortalPage, detail, matching);
        }
    }
}

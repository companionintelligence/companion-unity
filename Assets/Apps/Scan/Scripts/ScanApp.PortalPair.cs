using System;
using Companion.Capture;
using Companion.Core.Auth;
using Companion.Core.UI;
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
#if UNITY_EDITOR
        // Tests run the real in-memory device grant and substitute only the camera.
        internal static Action<string> PortalReaderForTests;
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
            if (!ReaderAllowed) return;
            _portalPair = new BrowserPair();
            // The idle wrist has an unused Add tag position. Keep the live scan controls unchanged.
            _portalEntry = PairButton(_addTag, "PortalQr", () =>
            {
                if (_mode != Mode.Main || !CanReadPortalQr) return;
                _startReaderWhenReady = _returnAfterApproval = true;
                OpenAccount();
            });
            Register(Mode.Main, _portalEntry);
            // The sign-out slot is free while a device code is pending.
            _portalScan = PairButton(_accountPage.SignOutButton, "ReadPortalQr", () =>
            {
                if (_portalPair.Active) _portalPair.Reset();
                else if (!_portalPair.Linked) StartPortalReader();
            });
            _accountPage.NewCodeButton.onClick.AddListener(StopPortalReader);

            Button PairButton(Button slot, string name, Action pressed)
            {
                var button = WorldUi.AddButton(slot.transform.parent, name, "Scan Portal QR", theme, _layout.Font,
                    UiIcon.Keyframes, ButtonTone.Primary, _layout.Icon, _layout.Corner);
                var box = (RectTransform)slot.transform;
                WorldUi.Stretch((RectTransform)button.transform, box.anchorMin, box.anchorMax, box.offsetMin, box.offsetMax);
                button.GetComponent<IconButton>().Layout();
                DisarmsWithdraw(button);
                button.onClick.AddListener(() => pressed());
                button.gameObject.SetActive(false);
                return button;
            }
        }

        private void StartPortalReader()
        {
            _startReaderWhenReady = false;
            if (_mode != Mode.Account || !_accountPage.Visible || !_panel.ContentVisible || !CanReadPortalQr) return;
            var grant = _account.SignIn;
            if (grant.State != DeviceSignInState.ShowingCode || grant.SecondsLeft <= 0 || string.IsNullOrEmpty(grant.UserCode)) return;
#if UNITY_EDITOR
            if (PortalReaderForTests != null) { PortalReaderForTests(grant.UserCode); return; }
#endif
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

        // AccountPage refreshes its text in Update. Keep the browser instructions and the
        // camera action in sync after it, even during a code change or an expired approval.
        private void LateUpdate()
        {
            if (_portalPair == null || _mode != Mode.Account) return;
            var grant = _account.SignIn;
            if (grant != null && grant.State == DeviceSignInState.SignedIn && _returnAfterApproval)
            {
                _notice = "";
                // Show where photos will go before the next scan, even if discovery fell back.
                Show(Mode.Settings);
                return;
            }
            if (!_accountPage.Visible || !_panel.ContentVisible || !CanReadPortalQr ||
                grant.State != DeviceSignInState.ShowingCode || grant.SecondsLeft <= 0)
            {
                bool pending = _startReaderWhenReady && _accountPage.Visible && _panel.ContentVisible &&
                    CanReadPortalQr && grant.State == DeviceSignInState.Checking;
                if (!pending) StopPortalReader();
                return;
            }
            _portalPair.CheckCode(grant.UserCode);
            if (_startReaderWhenReady) StartPortalReader();
            _portalPair.Tick();
            _portalScan.gameObject.SetActive(true);
            _portalScan.interactable = !_portalPair.Linked;
            SetLabel(_portalScan, _portalPair.Linked ? "QR linked" : _portalPair.Active ? "Stop camera" : "Scan Portal QR");
            _accountPage.AddressText.text = "Open this page on your computer. Show the QR or enter the code above.";
            _accountPage.UriText.text = DefaultPortal + "/device?app=scan";
            _accountPage.StatusText.text = _portalPair.Message ?? "Point at the QR on your computer, then approve Scan there. Camera frames stay on this headset.";
        }
    }
}

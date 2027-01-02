using System;
using System.Collections.Generic;
using System.Globalization;
using Companion.Core.Auth;
using Companion.Core.Qr;
using Companion.Core.UI;
using UnityEngine;

namespace Companion.Apps.Compass
{
    /// <summary>
    /// "Sign in to Companion" in Compass: the CI Portal sign-in (<see cref="CompassPortal"/>) on Compass's own panel, as a
    /// <see cref="CompassUi.Screen"/>. While a code is shown: the code in large type at the top (the screen's lead line),
    /// the address to enter it at and how long it lasts under it, New code and Cancel; on a phone or a computer also Open
    /// link, which opens the Portal's page there, and the QR code of the address with the code in it. Signed in: the
    /// account, the Memory Compass reads with it (or why none), Sign out and Back. With no usable Portal address: why, and
    /// Portal address to type one.
    /// <para>On a headset the large code comes first. When mirroring to a private display, QR for cast lets a second device
    /// scan it there. Changing or closing the code restores the large-code view.</para>
    /// <para>The panel's text is cut off past <c>CompassUi</c>'s greatest body height (about nine lines), so each state's text
    /// is kept within it, and the QR code is under the text: beside it, the text's column was narrower than a Portal's
    /// address (<c>hub.companionintelligence.com</c> alone).</para>
    /// <para>Core's AccountPage draws the Scan server's sign-in (<c>CompanionAccount</c>) only, so Compass builds its own
    /// from the same parts until core's page takes a Portal sign-in.</para>
    /// </summary>
    public sealed class PortalAccountPage
    {
        /// <summary>The page's title until signed in, and after (core's AccountPage's own).</summary>
        public const string Title = "Sign in with Companion Account";
        public const string SignedInTitle = "Companion Account";

        /// <summary>The QR code's side, under the text.</summary>
        public const float QrMm = 140f;

        /// <summary>The line under the QR code.</summary>
        public const string ScanCaption = "Or scan this with a phone: the code is filled in.";

        /// <summary>Tests only: where Open link goes instead of the system's browser.</summary>
        internal static Action<string> OpenUrlForTests;

        private readonly CompassUi _ui;
        private readonly CompassPortal _portal;
        private readonly string _purpose;
        private readonly bool _onScreen;
        private readonly Action _closed;
        private readonly Action _typeAddress;
        private Texture2D _qr;
        private string _qrPayload;
        private bool _mirrorQr;
        private readonly BrowserPair _pair = new BrowserPair(forScan: false);
        private bool CanScan => !_onScreen && !_mirrorQr && BrowserPair.Supported(_portal.Origin);
        public void PauseScan() => _pair.Pause();
        public void StopScan() { if (_pair.Active || _pair.Message != null) _pair.Reset(); }
        private int _shownVersion = -1;
        private string _shownActions;

        /// <param name="onScreen">
        /// A phone or a computer, not a headset: Open link takes the person to the Portal's page in a browser, and the QR code
        /// shows, as a phone's camera can see this screen.
        /// </param>
        /// <param name="closed">Back or Cancel was pressed.</param>
        /// <param name="typeAddress">Portal address was pressed: the system keyboard for one.</param>
        public PortalAccountPage(CompassUi ui, CompassPortal portal, string purpose, bool onScreen, Action closed, Action typeAddress)
        {
            _ui = ui;
            _portal = portal ?? throw new ArgumentNullException(nameof(portal));
            _purpose = purpose ?? string.Empty;
            _onScreen = onScreen;
            _closed = closed;
            _typeAddress = typeAddress;
        }

        /// <summary>True while the panel shows this page (no other screen since).</summary>
        public bool IsShowing => _ui != null && _ui.ScreenVersion == _shownVersion;

        /// <summary>The QR code shown now (tests read it); null when none is.</summary>
        public Texture2D Qr => _qr;

        /// <summary>Opens the page and starts the sign-in (a code is asked for unless signed in, or one is shown already).</summary>
        public void Open()
        {
            _confirmPairing = false;
            _portal.SignIn?.SignIn.Begin();
            Show();
        }

        /// <summary>Draws the page as the sign-in stands now.</summary>
        public void Show()
        {
            if (_ui == null) return;
            CompassUi.Screen screen = Build();
            _ui.Show(screen);
            _shownVersion = _ui.ScreenVersion;
            _shownActions = ActionsKey(screen);
        }

        /// <summary>
        /// The sign-in changed while the page shows: the page is drawn again when its buttons change, else only its text (so
        /// a renewal or a poll does not rebuild the buttons under the person's finger).
        /// </summary>
        public void Refresh()
        {
            if (!IsShowing) return;
            CompassUi.Screen screen = Build();
            if (ActionsKey(screen) != _shownActions || screen.Picture != _ui.Picture.texture)
            {
                Show();
                return;
            }
            // The large-code view can change its lead text without a picture or button change.
            _ui.SetLead(screen.Lead);
            _ui.SetBody(screen.Body);
        }

        /// <summary>Each half second while it shows: the code's countdown.</summary>
        public void Tick()
        {
            if (!IsShowing || State != DeviceSignInState.ShowingCode) { StopScan(); return; }
            _pair.CheckCode(_portal.SignIn.SignIn.UserCode);
            _pair.Tick();
            if (CanScan) Refresh();
            else _ui.SetBody(Body());
        }

        private bool _confirmPairing;

        private DeviceSignInState State => _portal.SignIn != null ? _portal.SignIn.SignIn.State : DeviceSignInState.Idle;

        /// <summary>The screen as the sign-in stands now (EditMode tests read it without a panel).</summary>
        public CompassUi.Screen Build()
        {
            DeviceSignIn signIn = _portal.SignIn?.SignIn;
            DeviceSignInState state = State;
            bool failed = _portal.SignedIn && _portal.State == CompassPortal.MemoryState.Failed;
            bool missing = failed && _portal.SignIn.MemoryAudience == null;
            if (!failed) _confirmPairing = false;
            if (_confirmPairing)
            {
                var confirm = new CompassUi.Screen
                {
                    Title = "Choose a Memory",
                    TitleIcon = UiIcon.Account,
                    Primary = "Pair again",
                    Body = "Sign out of Compass on this device and request a new code? " +
                        "Choose a Memory when approving the code in your browser."
                };
                confirm.Actions.Add(("Pair again", () =>
                {
                    _confirmPairing = false;
                    _portal.SignOut();
                    Open();
                }));
                confirm.Actions.Add(("Back", () => { _confirmPairing = false; Show(); }));
                return confirm;
            }
            bool code = state == DeviceSignInState.ShowingCode && _portal.HasAddress;
            _pair.CheckCode(code && CanScan ? signIn.UserCode : null);
            // Never leave the previous code in a cast view after expiry, renewal or approval.
            if (!code || (_qrPayload != null && _qrPayload != signIn.VerificationUriComplete)) _mirrorQr = false;
            ShowQr(code && (_onScreen || _mirrorQr) ? signIn.VerificationUriComplete : null);
            var screen = new CompassUi.Screen
            {
                Title = _portal.SignedIn ? SignedInTitle : Title,
                TitleIcon = UiIcon.Account,
                Primary = !_portal.HasAddress ? "Portal address" : _portal.SignedIn
                    ? (missing ? "Choose a Memory" : failed ? "Retry" : "Back")
                    : code ? (_onScreen ? "Open link" : CanScan ? (_pair.Active ? "Stop scan" : "Scan browser QR") : _mirrorQr ? "Hide QR" : "QR for cast") : "New code",
                Lead = code ? signIn.GroupedCode : null,
                Body = Body(),
                Picture = _qr,
                PictureLarge = _qr != null,
                PictureMaxMm = QrMm,
                Caption = _qr == null ? null : signIn.VerificationUriComplete == signIn.VerificationUri
                    ? "Scan, then enter the code above."
                    : _onScreen ? ScanCaption : "Scan on your private mirrored display.",
            };

            if (!_portal.HasAddress)
            {
                screen.Actions.Add(("Portal address", () => _typeAddress?.Invoke()));
                screen.Actions.Add(("Back", Close));
                return screen;
            }
            if (_portal.SignedIn)
            {
                if (failed)
                {
                    if (!missing) screen.Actions.Add(("Retry", _portal.FindMemoryAgain));
                    screen.Actions.Add(("Choose a Memory", () => { _confirmPairing = true; Show(); }));
                }
                screen.Actions.Add(("Sign out", _portal.SignOut));
                screen.Actions.Add(("Back", Close));
                return screen;
            }
            if (code && CanScan)
                screen.Actions.Add((_pair.Active ? "Stop scan" : "Scan browser QR", () =>
                {
                    if (_pair.Active) StopScan();
                    else _pair.Begin(signIn.UserCode);
                    Refresh();
                }));
            bool underWay = state == DeviceSignInState.Checking || code;
            if (state != DeviceSignInState.Checking && signIn != null && signIn.CanAskForCode)
                screen.Actions.Add(("New code", () => { StopScan(); _portal.SignIn?.SignIn.NewCode(); }));
            if (code && _onScreen && !string.IsNullOrEmpty(signIn.VerificationUriComplete))
                screen.Actions.Add(("Open link", () => OpenLink(signIn.VerificationUriComplete)));
            if (code && !_onScreen && !string.IsNullOrEmpty(signIn.VerificationUriComplete))
                screen.Actions.Add((_mirrorQr ? "Hide QR" : "QR for cast", () =>
                {
                    StopScan();
                    _mirrorQr = !_mirrorQr;
                    Show();
                }));
            if (!underWay) screen.Actions.Add(("Portal address", () => _typeAddress?.Invoke()));
            screen.Actions.Add((underWay ? "Cancel" : "Back", Close));
            return screen;
        }

        /// <summary>The page's text as the sign-in stands now. Never a token.</summary>
        public string Body()
        {
            var lines = new List<string>();
            if (!_portal.HasAddress)
            {
                // Compass falls back to the public Portal (CompassApp), so on a device this is an address that can't be used, with
                // why. One never looked up has no why (and no status but the default's): none is set.
                bool none = _portal.Address.Status == Companion.Core.Net.EndpointStatus.NotConfigured || string.IsNullOrEmpty(_portal.Address.Message);
                lines.Add(none ? "No CI Portal address is set." : "The CI Portal address can't be used.");
                if (!none) lines.Add(_portal.Address.Message);
                lines.Add("Press Portal address to type one, such as " + AsTyped(CompassPortal.PublicAddress) + ".");
                // Why it can't be used, rather than what signing in is for: both ran past the panel's text (two lines over).
                if (none) lines.Add(_purpose);
                return Join(lines);
            }
            DeviceSignIn signIn = _portal.SignIn.SignIn;
            switch (signIn.State)
            {
                case DeviceSignInState.ShowingCode:
                    if (CanScan)
                    {
                        lines.Add("Open hub.ci.computer/device");
                        lines.Add("Choose Show QR for Compass headset.");
                        lines.Add(_pair.Message ?? "Scan it here or enter the letters above in your browser.");
                        lines.Add("Approve only if the letters match.");
                        if (signIn.Problem != DeviceSignInProblem.None) lines.Add(signIn.Message);
                        return Join(lines);
                    }
                    // The code is the lead line above this text (Build). The address is the Portal's own, on a line of its own
                    // (one person types it), with no "CI Portal" line under it. Each line fits the panel's width at the body's size.
                    lines.Add("1. On your phone, open");
                    lines.Add(AsTyped(signIn.VerificationUri));
                    lines.Add("2. Enter the code above.");
                    lines.Add("It expires in " + (signIn.SecondsLeft / 60).ToString(CultureInfo.InvariantCulture) + ":" +
                              (signIn.SecondsLeft % 60).ToString("00", CultureInfo.InvariantCulture) + ".");
                    if (_onScreen) lines.Add("Or use Open link on this device.");
                    else if (!_mirrorQr) lines.Add("QR for cast is optional.");
                    lines.Add("3. Sign in and choose your Memory.");
                    // The sign-in's own "Approve this code on your phone." says again what the first line does, and its
                    // line pushed the page's last one off a phone's panel: only a problem shows.
                    if (signIn.Problem != DeviceSignInProblem.None) lines.Add(signIn.Message);
                    return Join(lines);
                case DeviceSignInState.Checking:
                    lines.Add("Asking the CI Portal for a code…");
                    break;
                case DeviceSignInState.SignedIn:
                    // What the sign-in reads is the Memory line's to say: no purpose under it.
                    lines.Add("Signed in as " + signIn.Account + ".");
                    lines.Add(MemoryLine());
                    lines.Add(_portal.SignIn.RenewalMessage);
                    break;
                default:
                    lines.Add(Headline(signIn));
                    lines.Add(signIn.Message);
                    if (signIn.CanAskForCode) lines.Add("Press New code to sign in with your phone.");
                    lines.Add(_purpose);
                    break;
            }
            lines.Add("CI Portal: " + _portal.Origin);
            return Join(lines);
        }

        /// <summary>What the sign-in reads, for the page and Settings.</summary>
        public string MemoryLine()
        {
            switch (_portal.State)
            {
                case CompassPortal.MemoryState.Finding: return "Finding your Memory on the CI Portal…";
                case CompassPortal.MemoryState.Found:
                    return "Your Memory: " + (_portal.Memory.Name != null ? _portal.Memory.Name + ", " : string.Empty) + HostOf(_portal.Memory.Url) +
                           ". Compass reads your history, places and photos from it, read only.";
                case CompassPortal.MemoryState.Failed: return _portal.MemoryProblem;
                default: return string.Empty;
            }
        }

        private static string Headline(DeviceSignIn signIn)
        {
            switch (signIn.State)
            {
                case DeviceSignInState.Expired: return "The code expired.";
                case DeviceSignInState.Denied: return "Sign-in declined.";
                case DeviceSignInState.Failed: return "Couldn't sign in.";
                default:
                    return signIn.Problem == DeviceSignInProblem.SignedOut ? "Signed out." :
                           signIn.Problem == DeviceSignInProblem.SessionEnded ? "Your sign-in has ended: sign in again." : "Not signed in.";
            }
        }

        private void Close()
        {
            StopScan();
            DeviceSignIn signIn = _portal.SignIn?.SignIn;
            if (signIn != null && (signIn.State == DeviceSignInState.Checking || signIn.State == DeviceSignInState.ShowingCode)) signIn.Cancel();
            _mirrorQr = false;
            ShowQr(null);
            _shownVersion = -1;
            _closed?.Invoke();
        }

        private static void OpenLink(string url)
        {
            if (OpenUrlForTests != null) OpenUrlForTests(url);
            else Application.OpenURL(url);
        }

        /// <summary>The QR code of <paramref name="payload"/>, made once per payload; null drops it.</summary>
        private void ShowQr(string payload)
        {
            if (payload == _qrPayload) return;
            if (_qr != null)
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(_qr);
                else UnityEngine.Object.DestroyImmediate(_qr);
                _qr = null;
            }
            _qrPayload = payload;
            if (string.IsNullOrEmpty(payload)) return;
            try
            {
                _qr = QrTexture.Render(QrCode.EncodeText(payload, QrEcc.Medium));
            }
            catch (Exception e)
            {
                // Too long for a QR code (never for the Portal's address): the address and the code are there to type.
                Debug.LogWarning("[Compass] No QR code for the sign-in address: " + e.Message);
                _qr = null;
            }
        }

        private static string ActionsKey(CompassUi.Screen screen)
        {
            var labels = new List<string>();
            foreach ((string label, Action action) entry in screen.Actions) labels.Add(entry.label);
            return string.Join("|", labels);
        }

        private static string Join(List<string> lines) => string.Join("\n", lines.FindAll(l => !string.IsNullOrEmpty(l)));

        /// <summary>An address as a person types it: an https one without its scheme, which browsers add.</summary>
        internal static string AsTyped(string url) =>
            url != null && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? url.Substring("https://".Length) : url;

        internal static string HostOf(string url) =>
            Uri.TryCreate(url, UriKind.Absolute, out Uri uri) ? uri.Host + (uri.IsDefaultPort ? string.Empty : ":" + uri.Port) : url;
    }
}

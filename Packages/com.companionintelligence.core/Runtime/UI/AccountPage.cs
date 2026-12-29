using System;
using System.Collections.Generic;
using System.Globalization;
using Companion.Core.Auth;
using Companion.Core.Qr;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Core.UI
{
    /// <summary>
    /// "Sign in to Companion": the page that signs an app in to its Companion Account with a code
    /// (<see cref="CompanionAccount"/>, RFC 8628). It is built into a panel's content area, so the same page works in a
    /// headset's hand panel, on a phone's screen card and on a desktop panel; the host sizes it with <see cref="Metrics"/>
    /// and shows its title (<see cref="Title"/>, <see cref="UiIcon.Account"/>). While a code is shown:
    /// <list type="bullet">
    /// <item>the code, grouped <c>XXXX-XXXX</c>, in large letters;</item>
    /// <item>the QR code of the address with the code in it, and beside it the code again, the short address to open
    /// and the time left;</item>
    /// <item>a status line ("Approve this code on your phone") and what signing in does in this app
    /// (<see cref="CompanionAccount.Purpose"/>).</item>
    /// </list>
    /// Otherwise a headline and the details: the account and Sign out once signed in, why not, or that the server needs no
    /// sign-in. The buttons, in a row along the bottom: Cancel (Back when nothing is under way), New code, Sign out. Cancel
    /// stops the sign-in and closes the page (<see cref="Closed"/>); the host goes back to its settings. On a phone the host
    /// names a button that opens the address in the phone's browser (<see cref="OpenInBrowserLabel"/>), shown with a code
    /// in Sign out's place, so the code is approved on the phone itself.
    /// </summary>
    public sealed class AccountPage : MonoBehaviour
    {
        public const string Title = "Sign in to Companion";
        /// <summary>The page's title once signed in (it kept "Sign in to Companion" before 2026-12-01).</summary>
        public const string SignedInTitle = "Companion Account";
        public const string CancelName = "AccountCancel";
        public const string NewCodeName = "AccountNewCode";
        public const string SignOutName = "AccountSignOut";
        public const string OpenInBrowserName = "AccountOpenInBrowser";

        /// <summary>The page's measurements in canvas units: the host's button row and its panel's text sizes.</summary>
        public readonly struct Metrics
        {
            public readonly float ButtonHeight;
            public readonly float Gap;
            public readonly int ButtonFont;
            public readonly float IconSize;
            public readonly float Corner;
            public readonly int BodySize;
            public readonly int TitleSize;
            /// <summary>The code's size: large letters.</summary>
            public readonly int CodeSize;

            public Metrics(float buttonHeight, float gap, int buttonFont, float iconSize, float corner, int bodySize, int titleSize, int codeSize)
            {
                ButtonHeight = buttonHeight;
                Gap = gap;
                ButtonFont = buttonFont;
                IconSize = iconSize;
                Corner = corner;
                BodySize = bodySize;
                TitleSize = titleSize;
                CodeSize = codeSize;
            }

            /// <summary>A host's buttons with its panel's text sizes; the code is twice the title size.</summary>
            public static Metrics For(PanelStyle style, float buttonHeight, float gap, int buttonFont, float iconSize, float corner) =>
                new Metrics(buttonHeight, gap, buttonFont, iconSize, corner, style.BodySize, style.TitleSize, style.TitleSize * 2);
        }

        /// <summary>
        /// Lets a panel's title shrink (to 55%) rather than wrap and lose its end: <see cref="Title"/> is long for a narrow
        /// panel's large title (Compass's, the Aura's settings).
        /// </summary>
        public static void FitTitle(WorldPanel panel)
        {
            if (panel == null || panel.Title == null) return;
            Text title = panel.Title;
            title.resizeTextForBestFit = true;
            title.resizeTextMaxSize = title.fontSize;
            title.resizeTextMinSize = Mathf.Max(1, Mathf.RoundToInt(title.fontSize * 0.55f));
        }

        public CompanionAccount Account { get; private set; }
        public Button CancelButton { get; private set; }
        public Button NewCodeButton { get; private set; }
        public Button SignOutButton { get; private set; }
        /// <summary>
        /// Opens the address with the code in it in this device's browser (<see cref="OpenInBrowserLabel"/>). It is not in
        /// <see cref="Buttons"/>: a host that names it adds it to its page list itself.
        /// </summary>
        public Button OpenInBrowserButton { get; private set; }
        /// <summary>Cancel, New code and Sign out, for the host's page list (and its tests).</summary>
        public IReadOnlyList<Button> Buttons => _buttons;

        /// <summary>
        /// The label of a button that opens the address with the code in it (<c>verification_uri_complete</c>) in this
        /// device's browser, where the person approves the code and comes back: "Open in Safari" on an iPhone. It shows
        /// while a code does, in Sign out's place, and the page then says to tap it. The sign-in polls on meanwhile, so
        /// the page is signed in on the person's return. Null (the default): no such button, as on a headset, whose
        /// browser is not where the person approves (review of the iOS clients, 2026-12-02, U-06).
        /// </summary>
        public string OpenInBrowserLabel
        {
            get => _openInBrowserLabel;
            set
            {
                _openInBrowserLabel = string.IsNullOrWhiteSpace(value) ? null : value;
                if (_openInBrowserLabel != null && OpenInBrowserButton != null) OpenInBrowserButton.GetComponent<IconButton>().SetLabel(_openInBrowserLabel);
                _dirty = true;
            }
        }

        /// <summary>Tests only: where the open button sends the address instead of the system's browser.</summary>
        internal static Action<string> OpenUrlForTests;

        /// <summary>The code in large letters (shown while a code is).</summary>
        public Text CodeText { get; private set; }
        /// <summary>The code again, beside the QR code.</summary>
        public Text CodeBesideText { get; private set; }
        /// <summary>What to do on the phone: open the address and enter the code, or scan the QR code.</summary>
        public Text AddressText { get; private set; }
        /// <summary>The short address to open (<c>verification_uri</c>), on one line, smaller rather than broken.</summary>
        public Text UriText { get; private set; }
        public Text CountdownText { get; private set; }
        /// <summary>The headline when no code is shown: signed in, not needed, the problem.</summary>
        public Text HeadlineText { get; private set; }
        /// <summary>The status line, what signing in does in this app, and the server.</summary>
        public Text StatusText { get; private set; }
        /// <summary>For headsets that read the browser's code. The headset only shows matching letters.</summary>
        public bool HideQr
        {
            get => _hideQr;
            set
            {
                if (_hideQr == value) return;
                _hideQr = value;
                if (Account != null) Refresh();
            }
        }
        private bool _hideQr;
        public Image QrImage { get; private set; }
        /// <summary>The QR code's texture now (null without a code).</summary>
        public Texture2D QrTexture2D => _qrTexture;
        /// <summary>What the QR code holds: the address with the code in it.</summary>
        public string QrPayload { get; private set; }

        /// <summary>True while the page is shown.</summary>
        public bool Visible => gameObject.activeSelf;

        /// <summary>The title for the sign-in as it stands: <see cref="SignedInTitle"/> once signed in, else <see cref="Title"/>.</summary>
        public string PageTitle =>
            Account != null && Account.SignIn != null && Account.SignIn.State == DeviceSignInState.SignedIn ? SignedInTitle : Title;

        /// <summary>The host panel's title, kept to <see cref="PageTitle"/> while the page shows (null: the host keeps its own).</summary>
        public Text TitleTarget { get; set; }

        /// <summary>Cancel or Back was pressed: the host closes the page.</summary>
        public event Action Closed;

        private readonly List<Button> _buttons = new List<Button>();
        private RectTransform _root;
        private UiTheme _theme;
        private Metrics _metrics;
        private Texture2D _qrTexture;
        private Sprite _qrSprite;
        private string _openInBrowserLabel;
        private bool _dirty = true;
        private bool _layoutDirty = true;
        private int _shownSeconds = -1;
        // New code is offered but held back by a 429's Retry-After: refreshed when the wait is over (no change says so).
        private bool _waitingToAsk;

        /// <summary>Builds the page under <paramref name="parent"/> (a panel's content), hidden until <see cref="Open"/>.</summary>
        public static AccountPage Create(RectTransform parent, UiTheme theme, Metrics metrics, CompanionAccount account)
        {
            if (parent == null) throw new ArgumentNullException(nameof(parent));
            if (account == null) throw new ArgumentNullException(nameof(account));
            var go = new GameObject("Account Page", typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var page = go.AddComponent<AccountPage>();
            page.Build(theme, metrics, account);
            go.SetActive(false);
            return page;
        }

        private void Build(UiTheme theme, Metrics metrics, CompanionAccount account)
        {
            _root = (RectTransform)transform;
            WorldUi.Stretch(_root, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            _theme = theme;
            _metrics = metrics;
            Account = account;

            CodeText = Label("Code", metrics.CodeSize, theme.Accent, TextAnchor.MiddleCenter, FontStyle.Bold, 0.5f);
            HeadlineText = Label("Headline", metrics.TitleSize, theme.Title, TextAnchor.UpperLeft, FontStyle.Bold, 0.75f);
            CodeBesideText = Label("Code Beside", Mathf.RoundToInt(metrics.BodySize * 1.6f), theme.Title, TextAnchor.UpperLeft, FontStyle.Bold, 0.6f);
            AddressText = Label("Address", metrics.BodySize, theme.Body, TextAnchor.UpperLeft, FontStyle.Normal, 0.75f);
            // One line: a long address gets smaller (down to half size) instead of breaking in the middle of a word.
            UriText = Label("Address URI", metrics.BodySize, theme.Title, TextAnchor.UpperLeft, FontStyle.Normal, 0.5f);
            CountdownText = Label("Countdown", metrics.BodySize, theme.Title, TextAnchor.LowerLeft, FontStyle.Bold, 0.75f);
            StatusText = Label("Status", metrics.BodySize, theme.Body, TextAnchor.UpperLeft, FontStyle.Normal, 0.7f);

            QrImage = WorldUi.AddImage(_root, "QR Code", Color.white);
            QrImage.preserveAspect = true;
            QrImage.raycastTarget = false;

            CancelButton = AddButton(CancelName, "Cancel", UiIcon.Close, ButtonTone.Normal, 0, OnCancel);
            NewCodeButton = AddButton(NewCodeName, "New code", UiIcon.Reset, ButtonTone.Normal, 1, OnNewCode);
            SignOutButton = AddButton(SignOutName, "Sign out", UiIcon.SignOut, ButtonTone.Caution, 2, OnSignOut);
            OpenInBrowserButton = AddButton(OpenInBrowserName, "Open in browser", UiIcon.Phone, ButtonTone.Primary, 2, OnOpenInBrowser, listed: false);
            OpenInBrowserButton.gameObject.SetActive(false);

            Account.Changed += MarkDirty;
        }

        private Text Label(string name, int size, Color color, TextAnchor anchor, FontStyle style, float minScale)
        {
            Text text = WorldUi.AddText(_root, name, string.Empty, size, color, anchor, style);
            text.resizeTextForBestFit = true;
            text.resizeTextMaxSize = size;
            text.resizeTextMinSize = Mathf.Max(1, Mathf.RoundToInt(size * minScale));
            return text;
        }

        /// <summary>
        /// A button in column <paramref name="column"/> of three along the bottom, the host's gap between them; in
        /// <see cref="Buttons"/> unless <paramref name="listed"/> is false.
        /// </summary>
        private Button AddButton(string name, string text, UiIcon icon, ButtonTone tone, int column, Action onClick, bool listed = true)
        {
            Button button = WorldUi.AddButton(_root, name, text, _theme, _metrics.ButtonFont, icon, tone, _metrics.IconSize, _metrics.Corner);
            float gap = _metrics.Gap;
            float from = column / 3f, to = (column + 1) / 3f;
            WorldUi.Stretch((RectTransform)button.transform, new Vector2(from, 0f), new Vector2(to, 0f),
                            new Vector2(from * gap, 0f), new Vector2(to * gap - gap, _metrics.ButtonHeight));
            button.GetComponent<IconButton>().Layout();
            button.onClick.AddListener(() => onClick());
            if (listed) _buttons.Add(button);
            return button;
        }

        // ── Showing it ───────────────────────────────────────────────────────────────────────────────────────────────

        /// <summary>Shows the page and starts the sign-in: a code to approve, or the account when signed in already.</summary>
        public void Open()
        {
            SetVisible(true);
            Account.SignIn?.Begin();
            Refresh();
        }

        /// <summary>Shows or hides the page without starting anything (a host that shows its pages for tests).</summary>
        public void SetVisible(bool visible)
        {
            if (gameObject.activeSelf != visible) gameObject.SetActive(visible);
            if (!visible) return;
            _dirty = true;
            Refresh();
        }

        private void OnCancel()
        {
            DeviceSignIn signIn = Account.SignIn;
            if (signIn != null && (signIn.State == DeviceSignInState.Checking || signIn.State == DeviceSignInState.ShowingCode)) signIn.Cancel();
            Closed?.Invoke();
        }

        private void OnNewCode() => Account.SignIn?.NewCode();

        private void OnSignOut() => Account.SignIn?.SignOut();

        private void OnOpenInBrowser()
        {
            DeviceSignIn signIn = Account.SignIn;
            if (signIn == null || signIn.State != DeviceSignInState.ShowingCode || string.IsNullOrEmpty(signIn.VerificationUriComplete)) return;
            if (OpenUrlForTests != null) OpenUrlForTests(signIn.VerificationUriComplete);
            else Application.OpenURL(signIn.VerificationUriComplete);
        }

        private void MarkDirty() => _dirty = true;

        private void OnEnable()
        {
            _dirty = true;
            _layoutDirty = true;
        }

        private void OnRectTransformDimensionsChange() => _layoutDirty = true;

        private void Update()
        {
            if (_waitingToAsk && Account.SignIn != null && Account.SignIn.CanAskForCode) _dirty = true;
            if (_dirty) Refresh();
            else if (_layoutDirty) Layout();
            UpdateCountdown();
        }

        private void OnDestroy()
        {
            if (Account != null) Account.Changed -= MarkDirty;
            DropQr();
        }

        // ── What it says ─────────────────────────────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Brings the page up to date with the sign-in: its texts, the QR code, which buttons show and what they say. The
        /// buttons change only here, when the sign-in changed, so a host's own show and hide of them stands in between.
        /// </summary>
        public void Refresh()
        {
            _dirty = false;
            DeviceSignIn signIn = Account.SignIn;
            DeviceSignInState state = signIn != null ? signIn.State : DeviceSignInState.Idle;
            bool code = state == DeviceSignInState.ShowingCode;
            bool openHere = code && _openInBrowserLabel != null;

            CodeText.gameObject.SetActive(code);
            CodeBesideText.gameObject.SetActive(code && !HideQr);
            AddressText.gameObject.SetActive(code);
            UriText.gameObject.SetActive(code);
            CountdownText.gameObject.SetActive(code);
            HeadlineText.gameObject.SetActive(!code);
            if (code)
            {
                CodeText.text = signIn.GroupedCode;
                CodeBesideText.text = signIn.GroupedCode;
                AddressText.text = HideQr ? "On your computer, open this address and enter the letters above." : openHere
                    ? "Tap " + _openInBrowserLabel + " to approve on this device, then come back here. Or open this address on another device and enter the code:"
                    : "On your phone, open this address and enter the code, or scan the QR code:";
                UriText.text = signIn.VerificationUri;
                // With the open button, the line above says what to do: the sign-in's own "Approve this code on your phone"
                // would only say it again, and less exactly. A problem still shows.
                StatusText.text = (openHere || HideQr) && signIn.Problem == DeviceSignInProblem.None ? Account.Purpose : signIn.Message + "\n" + Account.Purpose;
                StatusText.color = _theme.Body;
                ShowQr(HideQr ? null : signIn.VerificationUriComplete);
            }
            else
            {
                HeadlineText.text = Headline(signIn);
                HeadlineText.color = IsProblem(state) ? _theme.CautionText : _theme.Title;
                StatusText.text = Details(signIn);
                StatusText.color = _theme.Body;
                ShowQr(null);
            }
            QrImage.gameObject.SetActive(code && QrImage.sprite != null);

            bool underWay = state == DeviceSignInState.Checking || code;
            var cancel = CancelButton.GetComponent<IconButton>();
            cancel.SetLabel(underWay ? "Cancel" : "Back");
            cancel.SetIcon(underWay ? UiIcon.Close : UiIcon.Back);
            bool offerCode = signIn != null && signIn.Server.IsValid && !signIn.HasToken &&
                             (state == DeviceSignInState.ShowingCode || state == DeviceSignInState.Expired || state == DeviceSignInState.Denied ||
                              state == DeviceSignInState.Idle || state == DeviceSignInState.Failed);
            NewCodeButton.gameObject.SetActive(offerCode);
            NewCodeButton.interactable = offerCode && signIn.CanAskForCode;
            _waitingToAsk = offerCode && !signIn.CanAskForCode;
            SignOutButton.gameObject.SetActive(!openHere && signIn != null && signIn.HasToken && state != DeviceSignInState.Checking);
            OpenInBrowserButton.gameObject.SetActive(openHere);
            if (TitleTarget != null && gameObject.activeInHierarchy) TitleTarget.text = PageTitle;
            _shownSeconds = -1;
            UpdateCountdown();
            Layout();
        }

        private static bool IsProblem(DeviceSignInState state) =>
            state == DeviceSignInState.Failed || state == DeviceSignInState.Expired || state == DeviceSignInState.Denied;

        private string Headline(DeviceSignIn signIn)
        {
            if (signIn == null) return "Not signed in";
            switch (signIn.State)
            {
                case DeviceSignInState.Checking: return "Checking…";
                case DeviceSignInState.NotNeeded: return "No sign-in needed";
                case DeviceSignInState.SignedIn: return "Signed in";
                case DeviceSignInState.Expired: return "The code expired";
                case DeviceSignInState.Denied: return "Sign-in declined";
                case DeviceSignInState.Failed:
                    return signIn.Problem == DeviceSignInProblem.NoServer ? "No " + Account.ServerLabel + " set" : "Couldn't sign in";
                default:
                    return signIn.Problem == DeviceSignInProblem.SignedOut ? "Signed out" :
                           signIn.Problem == DeviceSignInProblem.SessionEnded ? "Your sign-in has ended" : "Not signed in";
            }
        }

        private string Details(DeviceSignIn signIn)
        {
            var lines = new List<string>();
            if (signIn == null)
            {
                lines.Add(Account.Purpose);
                return string.Join("\n", lines);
            }
            switch (signIn.State)
            {
                case DeviceSignInState.SignedIn:
                    lines.Add("Signed in as " + signIn.Account + ".");
                    if (!string.IsNullOrEmpty(signIn.Message)) lines.Add(signIn.Message);
                    lines.Add(Account.Purpose);
                    break;
                case DeviceSignInState.NotNeeded:
                    lines.Add(signIn.Message);
                    lines.Add("This app sends no sign-in to it.");
                    break;
                case DeviceSignInState.Failed when signIn.Problem == DeviceSignInProblem.NoServer:
                    lines.Add(signIn.Message);
                    if (!string.IsNullOrEmpty(Account.ServerProblem)) lines.Add(Account.ServerProblem);
                    if (!string.IsNullOrEmpty(Account.ServerHint)) lines.Add(Account.ServerHint);
                    lines.Add(Account.Purpose);
                    break;
                case DeviceSignInState.Idle:
                    if (!string.IsNullOrEmpty(signIn.Message)) lines.Add(signIn.Message);
                    lines.Add("Press New code to sign in with a code from your phone.");
                    lines.Add(Account.Purpose);
                    break;
                default:
                    if (!string.IsNullOrEmpty(signIn.Message)) lines.Add(signIn.Message);
                    if (signIn.State == DeviceSignInState.Expired || signIn.State == DeviceSignInState.Denied) lines.Add(Account.Purpose);
                    break;
            }
            string origin = Account.Origin;
            if (origin.Length > 0) lines.Add(Account.ServerLabel + ": " + origin);
            return string.Join("\n", lines.FindAll(l => !string.IsNullOrEmpty(l)));
        }

        private void UpdateCountdown()
        {
            DeviceSignIn signIn = Account != null ? Account.SignIn : null;
            if (signIn == null || signIn.State != DeviceSignInState.ShowingCode) return;
            int seconds = signIn.SecondsLeft;
            if (seconds == _shownSeconds) return;
            _shownSeconds = seconds;
            CountdownText.text = "Expires in " + (seconds / 60).ToString(CultureInfo.InvariantCulture) + ":" +
                                 (seconds % 60).ToString("00", CultureInfo.InvariantCulture);
        }

        // ── The QR code ──────────────────────────────────────────────────────────────────────────────────────────────

        private void ShowQr(string payload)
        {
            if (payload == QrPayload && (payload == null || _qrTexture != null)) return;
            DropQr();
            QrPayload = null;
            if (string.IsNullOrEmpty(payload)) return;
            QrCode code;
            try
            {
                code = QrCode.EncodeText(payload, QrEcc.Medium);
            }
            catch (ArgumentException)
            {
                // Too long for a QR code (thousands of characters): the code and the address are still shown.
                return;
            }
            _qrTexture = QrTexture.Render(code);
            _qrSprite = QrTexture.SpriteOf(_qrTexture);
            QrImage.sprite = _qrSprite;
            QrPayload = payload;
        }

        private void DropQr()
        {
            if (QrImage != null) QrImage.sprite = null;
            Release(_qrSprite);
            Release(_qrTexture);
            _qrSprite = null;
            _qrTexture = null;
        }

        /// Destroy in play mode, DestroyImmediate in edit mode (where Destroy is an error).
        private static void Release(UnityEngine.Object made)
        {
            if (made == null) return;
            if (Application.isPlaying) Destroy(made);
            else DestroyImmediate(made);
        }

        // ── Layout ───────────────────────────────────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Places the texts and the QR code in the space above the buttons. With a code: the code across the top, the
        /// status at the bottom, and between them the QR code. Where the space is wide (a hand panel, a phone held sideways)
        /// the QR code is on the left, at most 45% of the width, with the code again, what to do, the address and the time
        /// left beside it; where it is tall (a phone held upright) the QR code is centred and larger, with those under it.
        /// Without a code: the headline at the top and the details under it.
        /// </summary>
        private void Layout()
        {
            _layoutDirty = false;
            Rect r = _root.rect;
            float w = r.width, h = r.height;
            if (w <= 0f || h <= 0f) return;
            Metrics m = _metrics;
            float bottom = m.ButtonHeight + m.Gap;
            float gap = m.Gap * 0.5f;
            if (!CodeText.gameObject.activeSelf)
            {
                float headline = m.TitleSize * 2.6f;
                Place(HeadlineText.rectTransform, 0f, h - headline, w, headline);
                Place(StatusText.rectTransform, 0f, bottom, w, Mathf.Max(1f, h - headline - gap - bottom));
                return;
            }
            float codeHeight = m.CodeSize * 1.3f;
            float line = m.BodySize * 1.3f, codeBeside = m.BodySize * 1.6f * 1.3f;
            Place(CodeText.rectTransform, 0f, h - codeHeight, w, codeHeight);
            float midTop = h - codeHeight - gap;
            float statusHeight = m.BodySize * 1.25f * 3f;
            if (HideQr)
            {
                // A single full-width column, with room for a two-line scanning hint.
                float available = Mathf.Max(0f, midTop - bottom - 3f * gap);
                float row = Mathf.Min(line, available / 6f);
                float status = Mathf.Min(statusHeight, available - 4f * row);
                float top = midTop;
                Place(AddressText.rectTransform, 0f, top - row * 2f, w, row * 2f);
                top -= row * 2f + gap;
                Place(UriText.rectTransform, 0f, top - row, w, row);
                top -= row + gap;
                Place(CountdownText.rectTransform, 0f, top - row, w, row);
                Place(StatusText.rectTransform, 0f, bottom, w, status);
                AddressText.alignment = UriText.alignment = CountdownText.alignment = TextAnchor.MiddleCenter;
                return;
            }
            bool tall = midTop - (bottom + statusHeight + gap) > w;
            if (tall) statusHeight = m.BodySize * 1.25f * 4f; // narrow: its lines wrap more
            Place(StatusText.rectTransform, 0f, bottom, w, statusHeight);
            float midBottom = bottom + statusHeight + gap;
            float midHeight = Mathf.Max(1f, midTop - midBottom);
            CodeBesideText.alignment = tall ? TextAnchor.UpperCenter : TextAnchor.UpperLeft;
            AddressText.alignment = tall ? TextAnchor.UpperCenter : TextAnchor.UpperLeft;
            UriText.alignment = tall ? TextAnchor.UpperCenter : TextAnchor.UpperLeft;
            CountdownText.alignment = tall ? TextAnchor.UpperCenter : TextAnchor.LowerLeft;
            if (tall)
            {
                // What to do takes two lines, three when it also says to tap the open button.
                float address = line * (OpenInBrowserButton.gameObject.activeSelf ? 3f : 2f);
                float below = codeBeside + address + line + line + gap * 2f;
                float qrSide = Mathf.Max(1f, Mathf.Min(w * 0.72f, midHeight - below - gap));
                float top = midTop - Mathf.Max(0f, (midHeight - (qrSide + gap + below)) * 0.5f);
                Place(QrImage.rectTransform, (w - qrSide) * 0.5f, top - qrSide, qrSide, qrSide);
                float y = top - qrSide - gap;
                Place(CodeBesideText.rectTransform, 0f, y - codeBeside, w, codeBeside);
                y -= codeBeside + gap * 0.5f;
                Place(AddressText.rectTransform, 0f, y - address, w, address);
                y -= address;
                Place(UriText.rectTransform, 0f, y - line, w, line);
                y -= line + gap;
                Place(CountdownText.rectTransform, 0f, y - line, w, line);
                return;
            }
            float qr = Mathf.Max(1f, Mathf.Min(midHeight, w * 0.45f));
            float qrY = midBottom + (midHeight - qr) * 0.5f;
            Place(QrImage.rectTransform, 0f, qrY, qr, qr);
            float sideX = qr + m.Gap, sideWidth = Mathf.Max(1f, w - sideX);
            float sideTop = qrY + qr;
            // Beside the QR code, from its top: the code again, what to do (up to three lines, fewer and smaller when the QR
            // code is short), the address; the time left along its bottom.
            Place(CodeBesideText.rectTransform, sideX, sideTop - codeBeside, sideWidth, codeBeside);
            Place(CountdownText.rectTransform, sideX, qrY, sideWidth, line);
            float addressTop = sideTop - codeBeside - gap * 0.5f;
            float countdownTop = qrY + line;
            float addressHeight = Mathf.Clamp(addressTop - countdownTop - line, line, line * 3f);
            Place(AddressText.rectTransform, sideX, addressTop - addressHeight, sideWidth, addressHeight);
            Place(UriText.rectTransform, sideX, Mathf.Max(countdownTop, addressTop - addressHeight - line), sideWidth, line);
        }

        private static void Place(RectTransform rect, float x, float y, float width, float height)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.zero;
            rect.pivot = Vector2.zero;
            rect.anchoredPosition = new Vector2(x, y);
            rect.sizeDelta = new Vector2(width, height);
        }
    }
}

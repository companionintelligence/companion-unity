using System.Collections.Generic;
using Companion.AI;
using Companion.AI.Unity;
using Companion.Core.Auth;
using Companion.Core.Devices;
using Companion.Core.Settings;
using Companion.Core.UI;
using Companion.Core.XR;
using Companion.AI.Net;
using Companion.Core.Net;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Avatar
{
    /// <summary>
    /// The avatar's settings, on the core package's UI: a world panel on headsets, the Aura's glasses and the desktop (the
    /// old panel was uGUI driven by thumbsticks; the scanner found IMGUI does not draw on the glasses at all), and a
    /// full-screen card with a scrolling list on phones and tablets (the world panel was about 85 degrees tall there). The
    /// first row chooses the avatar (the CI Companion model or the Green Orb, <see cref="AvatarStylePreference"/>). Where a
    /// Scan server's address is set, the second opens the Companion Account's sign-in page (core's
    /// <see cref="AccountPage"/>, in this panel). Every other row comes from <see cref="AiSettingsModel"/>: the LLM server
    /// and model (the server's own list, read when the panel opens), the reply check, speech, the cloud opt-in, report a
    /// reply, the AI line, and Reset. Rays, hands, touch and the mouse press its buttons. An address is typed in a field
    /// that opens the system keyboard where there is one.
    /// </summary>
    public sealed class AvatarSettingsPanel : MonoBehaviour
    {
        /// <summary>What signing in does in the avatar today, on the sign-in page.</summary>
        public const string AccountPurpose = "The avatar does not use your Companion Account yet: its language model and voice servers " +
                                             "keep their own settings, and your sign-in is never sent to them. Signing in only links " +
                                             "this device to your account on the Scan server.";

        // A phone's sizes, in dp: text, the 48 dp buttons (a finger's size), the column they stand in beside a row's text.
        private const int PhoneLabelSize = 15;
        private const int PhoneDetailSize = 13;
        private const int PhoneButtonSize = 14;
        private const float PhoneButtonHeight = 48f;
        private const float PhoneButtonsWidth = 104f;
        private const float PhoneGap = 8f;
        private const float PhoneRowPadding = 8f;
        // The world row's buttons stand in its rightmost quarter, from this fraction of its width.
        private const float WorldButtonsFrom = 0.74f;

        [SerializeField] private AiConfig config;
        [SerializeField] private LanguageModelBackend languageModel;

        private int _rowHeight = 92;
        private int _labelFontSize = 24;
        private int _detailFontSize = 18;
        private AiSettingsModel _model;
        private WorldPanel _panel;
        // Where the rows go: a child of the panel, or the phone's scrolling content.
        private RectTransform _rows;
        // What shows and hides the rows: the rows themselves, or the phone's scroll view around them.
        private GameObject _rowsArea;
        private Text _notice;
        private InputField _editor;
        private SettingId _editing;
        private bool _listing;
        private CompanionAccount _account;
        private AccountPage _accountPage;
        private GameObject _saveButton;
        private GameObject _closeButton;
        private bool _aura;
        private bool _phone;
        private ScrollRect _scroll;
        private readonly List<PhoneRow> _phoneRows = new List<PhoneRow>();

        public bool IsOpen => _panel != null && _panel.gameObject.activeSelf;

        /// <summary>The panel (null until it first opens) and its sign-in page (null until the account row opens it).</summary>
        public WorldPanel Panel => _panel;
        public AccountPage AccountPage => _accountPage;

        /// <summary>Tests only: the phone's scrolling list (null elsewhere), the notice and the address field.</summary>
        internal ScrollRect Scroll => _scroll;
        internal string NoticeShown => _notice != null ? _notice.text : null;
        internal InputField Editor => _editor;

        /// <summary>
        /// The Companion Account on the Scan server's address (PlayerPrefs, the environment or the build: the avatar has no
        /// Scan server of its own). The avatar sends its token nowhere. Made at start, so a kept sign-in is checked then.
        /// </summary>
        public CompanionAccount Account
        {
            get
            {
                if (_account == null)
                {
                    _account = CompanionAccount.Attach(gameObject, DeviceClientIds.Avatar, AccountPurpose);
                    if (isActiveAndEnabled)
                    {
                        _account.Changed += RefreshRowsIfOpen;
                        StartCoroutine(_account.UseScanServerOf(null));
                    }
                    else
                    {
                        _account.SetServer(ServiceEndpoints.CreateEmpty().Resolve(CompanionService.ScanServer));
                    }
                }
                return _account;
            }
        }

        /// <summary>
        /// Whether a Scan server address is set anywhere (the in-app setting, the environment or a build's), usable or
        /// refused. Without one the account row is left out: an iOS build has no way to set one, and the avatar sends the
        /// sign-in nowhere yet.
        /// </summary>
        private bool HasScanServer
        {
            get
            {
                EndpointCheck server = Account.Server;
                return server.IsUsable || server.Status == EndpointStatus.Invalid || server.Status == EndpointStatus.CleartextBlocked;
            }
        }

        private void Start()
        {
            _ = Account;
        }

        public AiSettingsModel Model
        {
            get
            {
                if (_model == null && config != null)
                {
                    _model = new AiSettingsModel(config.Configuration, CleartextPolicy.IsDevelopmentBuild, CleartextPolicy.DevAllowlist)
                    {
                        SendReport = report => ReplyReportSender.Send(report),
                    };
                }
                return _model;
            }
        }

        public void Configure(AiConfig aiConfig, LanguageModelBackend llm)
        {
            config = aiConfig;
            languageModel = llm;
            _model = null;
        }

        public void Open()
        {
            if (Model == null) return;
            if (_panel == null) Build();
            if (_scroll != null && !IsOpen) _scroll.content.anchoredPosition = Vector2.zero; // from the top each time
            _panel.gameObject.SetActive(true);
            _panel.PlaceInFront();
            Refresh();
            ListServerModels();
        }

        public void Close()
        {
            Model?.CancelPending();
            EndEdit();
            HideAccountPage();
            if (_panel != null) _panel.gameObject.SetActive(false);
        }

        private void OnEnable()
        {
            ReplySafety.Changed += RefreshIfOpen;
            AiReplies.Recorded += OnReply;
            if (_account != null) _account.Changed += RefreshRowsIfOpen;
        }

        private void OnDisable()
        {
            ReplySafety.Changed -= RefreshIfOpen;
            AiReplies.Recorded -= OnReply;
            if (_account != null) _account.Changed -= RefreshRowsIfOpen;
        }

        /// <summary>The account row follows the sign-in (whoami at start, a sign-in on the page); not while the page shows.</summary>
        private void RefreshRowsIfOpen()
        {
            if (IsOpen && (_accountPage == null || !_accountPage.Visible)) Refresh();
        }

        private void OnReply(AiReply reply) => RefreshIfOpen();

        private void Build()
        {
            var rig = CompanionRig.Instance;
            var traits = rig != null ? rig.Traits : BuildIdentity.Traits;
            var viewer = rig != null && rig.Camera != null ? rig.Camera : Camera.main;
            _phone = AvatarApp.UsesScreenLayout(traits);
            if (_phone) BuildOnScreen(traits, viewer);
            else BuildInWorld(traits, viewer);
        }

        private void BuildInWorld(DeviceTraits traits, Camera viewer)
        {
            bool aura = traits.Display == DisplayKind.OpticalSeeThrough;
            _aura = aura;
            _rowHeight = aura ? 44 : 92;
            _labelFontSize = aura ? 18 : 24;
            _detailFontSize = aura ? 14 : 18;
            // Twelve rows (the avatar, the Companion Account, then the AI settings) fit above the endpoint editor and Close
            // button, on Aura's narrower optical display too: one row taller than before the account row.
            var size = aura ? new Vector2(520f, 844f) : new Vector2(1000f, 1382f);
            _panel = WorldPanel.Create("Settings", size, traits.Display, viewer);
            _panel.transform.SetParent(transform, false);
            // "Sign in to Companion" is wider than the Aura's narrow panel at the title's size: it gets smaller there.
            AccountPage.FitTitle(_panel);
            _panel.distance = aura ? 1.7f : traits.IsHeadset ? 1.0f : 0.75f;
            _panel.follow = false;
            _panel.Body.text = string.Empty;

            var rows = new GameObject("Rows", typeof(RectTransform));
            rows.transform.SetParent(_panel.Content, false);
            _rows = (RectTransform)rows.transform;
            _rowsArea = rows;
            WorldUi.Stretch(_rows, Vector2.zero, Vector2.one, new Vector2(0, 150), Vector2.zero);

            _notice = WorldUi.AddText(_panel.Content, "Notice", string.Empty, 22, _panel.Theme.Accent, TextAnchor.UpperLeft, FontStyle.Italic);
            WorldUi.Stretch(_notice.rectTransform, new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 76), new Vector2(0, 144));

            _editor = AvatarApp.AddInputField(_panel.Content, "Editor", "https://host:port", _panel.Theme);
            WorldUi.Stretch((RectTransform)_editor.transform, new Vector2(0, 0), new Vector2(0.74f, 0), Vector2.zero, new Vector2(-8, 64));
            _editor.contentType = InputField.ContentType.Standard;
            _editor.keyboardType = TouchScreenKeyboardType.URL;
            _editor.gameObject.SetActive(false);

            var save = WorldUi.AddButton(_panel.Content, "Save", "Save", _panel.Theme, 26);
            WorldUi.Stretch((RectTransform)save.transform, new Vector2(0.74f, 0), new Vector2(0.87f, 0), new Vector2(0, 0), new Vector2(-4, 64));
            save.onClick.AddListener(CommitEdit);
            save.gameObject.SetActive(false);
            _saveButton = save.gameObject;

            var close = WorldUi.AddButton(_panel.Content, "Close", "Close", _panel.Theme, 26);
            WorldUi.Stretch((RectTransform)close.transform, new Vector2(0.87f, 0), new Vector2(1, 0), new Vector2(4, 0), new Vector2(0, 64));
            close.onClick.AddListener(Close);
            _closeButton = close.gameObject;
        }

        /// <summary>
        /// A phone's or tablet's settings: a card over the whole screen with the rows in a scrolling list, each as tall as
        /// its text; under the list the notice, the address field with Save while one is being typed, and Close.
        /// </summary>
        private void BuildOnScreen(DeviceTraits traits, Camera viewer)
        {
            _panel = WorldPanel.CreateOnScreen("Settings", traits.Display, viewer, PanelStyle.Screen);
            _panel.transform.SetParent(transform, false);
            _panel.Canvas.sortingOrder = WorldUi.ScreenSortingOrder + 1; // above the main screen's dock
            AccountPage.FitTitle(_panel);
            _panel.SetTitleIcon(UiIcon.Settings);
            _panel.Body.text = string.Empty;
            UiTheme theme = _panel.Theme;

            _scroll = AvatarScreenUi.AddScroll(_panel.Content, "Rows", Color.clear);
            _rows = _scroll.content;
            _rowsArea = _scroll.gameObject;

            _notice = WorldUi.AddText(_panel.Content, "Notice", string.Empty, PhoneDetailSize, theme.Accent, TextAnchor.LowerLeft, FontStyle.Italic);

            _editor = AvatarApp.AddInputField(_panel.Content, "Editor", "https://host:port", theme, PhoneButtonSize + 1);
            _editor.contentType = InputField.ContentType.Standard;
            _editor.keyboardType = TouchScreenKeyboardType.URL;
            _editor.gameObject.SetActive(false);

            var save = WorldUi.AddButton(_panel.Content, "Save", "Save", theme, PhoneButtonSize, UiIcon.Check, ButtonTone.Primary, 20f, 10f);
            save.onClick.AddListener(CommitEdit);
            save.gameObject.SetActive(false);
            _saveButton = save.gameObject;

            var close = WorldUi.AddButton(_panel.Content, "Close", "Close", theme, PhoneButtonSize, UiIcon.Close, ButtonTone.Normal, 20f, 10f);
            close.onClick.AddListener(Close);
            _closeButton = close.gameObject;

            _panel.ScreenArea.Changed += RefreshIfOpen; // the screen turned: the rows are measured again
        }

        // ── The Companion Account ────────────────────────────────────────────────────────────────────────────────────

        /// <summary>The account row: its state, and Open, which shows the sign-in page in this panel.</summary>
        private void AddAccountRow(int index)
        {
            var line = AddLine("CompanionAccount", index, "Companion Account:  " + AccountValue(),
                               "Sign in with a code on the Scan server. The avatar sends your sign-in nowhere yet.", false);
            AddButton(line, "Open", WorldButtonsFrom, 1f, OpenAccount, name: "Account");
        }

        private string AccountValue()
        {
            DeviceSignIn signIn = Account.SignIn;
            if (signIn == null) return "not set up";
            switch (signIn.State)
            {
                case DeviceSignInState.SignedIn: return "signed in as " + signIn.Account;
                case DeviceSignInState.NotNeeded: return "the Scan server needs no sign-in";
                case DeviceSignInState.ShowingCode: return "waiting for the code to be approved";
                default: return signIn.Problem == DeviceSignInProblem.NoServer ? "needs a Scan server address" : "not signed in";
            }
        }

        /// <summary>Shows the sign-in page in place of the rows, and starts the sign-in.</summary>
        public void OpenAccount()
        {
            if (_panel == null) return;
            EndEdit();
            if (_accountPage == null)
            {
                var metrics = _phone
                    ? AccountPage.Metrics.For(_panel.Style, PhoneButtonHeight, PhoneGap, PhoneButtonSize, 20f, 12f)
                    : _aura
                        ? new AccountPage.Metrics(44f, 8f, 18, 26f, 8f, 18, 28, 48)
                        : new AccountPage.Metrics(64f, 12f, 26, 36f, 12f, 26, 44, 88);
                _accountPage = AccountPage.Create(_panel.Content, _panel.Theme, metrics, Account);
                _accountPage.Closed += CloseAccount;
                // "Companion Account" once signed in, "Sign in to Companion" until then, as the page changes.
                _accountPage.TitleTarget = _panel.Title;
            }
            ShowRows(false);
            _panel.Title.text = _accountPage.PageTitle;
            _panel.SetTitleIcon(UiIcon.Account);
            _accountPage.Open();
        }

        /// <summary>Back from the sign-in page to the rows.</summary>
        private void CloseAccount()
        {
            HideAccountPage();
            Refresh();
        }

        /// <summary>The rows again in place of the sign-in page (a code shown is still polled for: the account ticks).</summary>
        private void HideAccountPage()
        {
            if (_accountPage == null || !_accountPage.Visible) return;
            _accountPage.SetVisible(false);
            ShowRows(true);
            _panel.Title.text = "Settings";
            _panel.SetTitleIcon(_phone ? UiIcon.Settings : UiIcon.None);
        }

        private void ShowRows(bool visible)
        {
            _rowsArea.SetActive(visible);
            _notice.gameObject.SetActive(visible);
            if (_closeButton != null) _closeButton.SetActive(visible);
        }

        private void RefreshIfOpen()
        {
            if (IsOpen) Refresh();
        }

        private void Refresh()
        {
            if (_rows == null || Model == null) return;
            for (int i = _rows.childCount - 1; i >= 0; i--) Destroy(_rows.GetChild(i).gameObject);
            _phoneRows.Clear();

            int index = 0;
            AddAvatarRow(index++);
            if (HasScanServer) AddAccountRow(index++);
            foreach (SettingRow row in Model.BuildRows()) AddRow(row, index++);
            LayoutPhone();
        }

        /// <summary>A row's line: its label and value on top, its detail under them, its buttons on the right.</summary>
        private Transform AddLine(string lineName, int index, string label, string detail, bool warning)
        {
            if (_phone) return AddPhoneLine(lineName, label, detail, warning);
            var theme = _panel.Theme;
            var line = new GameObject(lineName, typeof(RectTransform));
            line.transform.SetParent(_rows, false);
            var rect = (RectTransform)line.transform;
            WorldUi.Stretch(rect, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, -(index + 1) * _rowHeight), new Vector2(0, -index * _rowHeight));

            var title = WorldUi.AddText(line.transform, "Label", label, _labelFontSize, warning ? theme.Accent : theme.Title, TextAnchor.UpperLeft, FontStyle.Bold);
            WorldUi.Stretch(title.rectTransform, new Vector2(0, 0.5f), new Vector2(0.7f, 1), Vector2.zero, Vector2.zero);
            var body = WorldUi.AddText(line.transform, "Detail", detail, _detailFontSize, theme.Body, TextAnchor.UpperLeft, FontStyle.Normal);
            WorldUi.Stretch(body.rectTransform, new Vector2(0, 0), new Vector2(0.7f, 0.52f), Vector2.zero, Vector2.zero);
            return line.transform;
        }

        /// <summary>The avatar: the CI Companion model or the Green Orb. The app follows the choice at once.</summary>
        private void AddAvatarRow(int index)
        {
            var style = AvatarStylePreference.Current;
            var line = AddLine("AvatarStyle", index, "Avatar:  " + AvatarStyles.Label(style), AvatarStyles.Detail(style), false);
            AddButton(line, "<", WorldButtonsFrom, 0.86f, () => ChangeAvatar(-1));
            AddButton(line, ">", 0.88f, 1f, () => ChangeAvatar(1));
        }

        private void ChangeAvatar(int step)
        {
            AvatarStylePreference.Current = AvatarStyles.Cycle(AvatarStylePreference.Current, step);
            SetNotice("The avatar is now " + AvatarStyles.Label(AvatarStylePreference.Current) + ".");
            Refresh();
        }

        private void AddRow(SettingRow row, int index)
        {
            var line = AddLine(row.Id.ToString(), index, row.Label + (string.IsNullOrEmpty(row.Value) ? "" : ":  " + row.Value), row.Detail,
                row.IsWarning);

            switch (row.Kind)
            {
                case SettingKind.Endpoint:
                    AddButton(line, "Edit", WorldButtonsFrom, 1f, () => BeginEdit(row.Id));
                    break;
                case SettingKind.Choice:
                    AddButton(line, "<", WorldButtonsFrom, 0.86f, () => Show(Model.Cycle(row.Id, -1), row.Id));
                    AddButton(line, ">", 0.88f, 1f, () => Show(Model.Cycle(row.Id, 1), row.Id));
                    if (row.Id == SettingId.ReportReply)
                        AddButton(line, "Send", WorldButtonsFrom, 1f, () => Show(Model.Activate(row.Id), row.Id), lower: true);
                    break;
                case SettingKind.Toggle:
                case SettingKind.Action:
                    AddButton(line, row.Id == SettingId.ReportReply ? "Report" : row.Id == SettingId.ResetAll ? "Reset" : "Select",
                        WorldButtonsFrom, 1f, () => Show(Model.Activate(row.Id), row.Id));
                    break;
            }
        }

        /// <summary>
        /// A row's button from <paramref name="from"/> to <paramref name="to"/> across the row's width (its rightmost
        /// quarter), in its upper half or, with <paramref name="lower"/>, its lower one. On a phone the same fractions place
        /// it in the column beside the text, a line down when <paramref name="lower"/>.
        /// </summary>
        private void AddButton(Transform parent, string text, float from, float to, System.Action onClick, bool lower = false, string name = null)
        {
            var button = _phone
                ? WorldUi.AddButton(parent, name ?? text, text, _panel.Theme, PhoneButtonSize, UiIcon.None, ButtonTone.Normal, 0f, 10f)
                : WorldUi.AddButton(parent, name ?? text, text, _panel.Theme, 24);
            var rect = (RectTransform)button.transform;
            if (_phone)
            {
                PhoneRow row = _phoneRows.Find(r => r.Root == parent);
                row.Buttons.Add(new PhoneButton(rect, from, to, lower));
            }
            else
            {
                WorldUi.Stretch(rect, new Vector2(from, lower ? 0f : 0.5f), new Vector2(to, lower ? 0.48f : 1f), new Vector2(2, 2), new Vector2(-2, -2));
            }
            button.onClick.AddListener(() => onClick());
        }

        // ── A phone's rows ───────────────────────────────────────────────────────────────────────────────────────────

        private readonly struct PhoneButton
        {
            public readonly RectTransform Rect;
            public readonly float From;
            public readonly float To;
            public readonly bool Lower;

            public PhoneButton(RectTransform rect, float from, float to, bool lower)
            {
                Rect = rect;
                From = from;
                To = to;
                Lower = lower;
            }
        }

        private sealed class PhoneRow
        {
            public RectTransform Root;
            public Text Label;
            public Text Detail;
            public readonly List<PhoneButton> Buttons = new List<PhoneButton>();
        }

        private Transform AddPhoneLine(string lineName, string label, string detail, bool warning)
        {
            var theme = _panel.Theme;
            var line = new GameObject(lineName, typeof(RectTransform));
            line.transform.SetParent(_rows, false);
            var row = new PhoneRow
            {
                Root = (RectTransform)line.transform,
                Label = WorldUi.AddText(line.transform, "Label", label, PhoneLabelSize, warning ? theme.Accent : theme.Title, TextAnchor.UpperLeft, FontStyle.Bold),
                Detail = WorldUi.AddText(line.transform, "Detail", detail, PhoneDetailSize, theme.Body),
            };
            // Never cut: the row grows to hold them (a long address or reason wraps).
            row.Label.verticalOverflow = VerticalWrapMode.Overflow;
            row.Detail.verticalOverflow = VerticalWrapMode.Overflow;
            var divider = WorldUi.AddImage(line.transform, "Divider", new Color(theme.Frame.r, theme.Frame.g, theme.Frame.b, 0.35f));
            divider.raycastTarget = false;
            WorldUi.Stretch(divider.rectTransform, Vector2.zero, new Vector2(1f, 0f), Vector2.zero, new Vector2(0f, 1f));
            _phoneRows.Add(row);
            return line.transform;
        }

        /// <summary>The content's width in dp, as the screen card is fitted (its safe area less the card's margins and padding).</summary>
        private float PhoneContentWidth()
        {
            PanelStyle style = _panel.Style;
            float width = _panel.ScreenArea.SafeDp.width - 2f * style.ScreenMargin;
            if (style.MaxWidth > 0f) width = Mathf.Min(width, style.MaxWidth);
            return Mathf.Max(1f, width - 2f * style.Frame - 2f * style.Padding);
        }

        /// <summary>Stacks Close, the address field and Save, and the notice from the bottom; the list fills the rest.</summary>
        private void LayoutPhone()
        {
            if (!_phone || _panel == null) return;
            float width = PhoneContentWidth();
            var bottom = Vector2.zero;
            float y = 0f;
            AvatarScreenUi.Place((RectTransform)_closeButton.transform, bottom, 0f, y, width, PhoneButtonHeight);
            y += PhoneButtonHeight + PhoneGap;
            if (_editor.gameObject.activeSelf)
            {
                AvatarScreenUi.Place((RectTransform)_editor.transform, bottom, 0f, y, width - PhoneButtonsWidth - PhoneGap, PhoneButtonHeight);
                AvatarScreenUi.Place((RectTransform)_saveButton.transform, bottom, width - PhoneButtonsWidth, y, PhoneButtonsWidth, PhoneButtonHeight);
                y += PhoneButtonHeight + PhoneGap;
            }
            float notice = Mathf.Ceil(Mathf.Min(AvatarScreenUi.TextHeight(_notice, width), PhoneDetailSize * 1.3f * 4f));
            AvatarScreenUi.Place(_notice.rectTransform, bottom, 0f, y, width, notice);
            if (notice > 0f) y += notice + PhoneGap;
            WorldUi.Stretch((RectTransform)_scroll.transform, Vector2.zero, Vector2.one, new Vector2(0f, y), Vector2.zero);

            float top = 0f;
            foreach (PhoneRow row in _phoneRows) top += LayoutPhoneRow(row, width, top);
            _rows.sizeDelta = new Vector2(0f, top);
        }

        /// <summary>One row at <paramref name="top"/> below the list's top: its texts, its buttons beside them; returns its height.</summary>
        private static float LayoutPhoneRow(PhoneRow row, float width, float top)
        {
            float textWidth = row.Buttons.Count > 0 ? width - PhoneButtonsWidth - PhoneGap : width;
            float label = Mathf.Ceil(AvatarScreenUi.TextHeight(row.Label, textWidth));
            float detail = Mathf.Ceil(AvatarScreenUi.TextHeight(row.Detail, textWidth));
            int lines = 0;
            foreach (PhoneButton button in row.Buttons) lines = Mathf.Max(lines, button.Lower ? 2 : 1);
            float text = label + (detail > 0f ? 2f + detail : 0f);
            float buttons = lines > 0 ? lines * PhoneButtonHeight + (lines - 1) * PhoneGap * 0.5f : 0f;
            float height = Mathf.Max(text, buttons) + 2f * PhoneRowPadding;

            WorldUi.Stretch(row.Root, new Vector2(0f, 1f), Vector2.one, new Vector2(0f, -(top + height)), new Vector2(0f, -top));
            var corner = new Vector2(0f, 1f);
            AvatarScreenUi.Place(row.Label.rectTransform, corner, 0f, -PhoneRowPadding, textWidth, label);
            AvatarScreenUi.Place(row.Detail.rectTransform, corner, 0f, -(PhoneRowPadding + label + 2f), textWidth, detail);
            foreach (PhoneButton button in row.Buttons)
            {
                float from = (button.From - WorldButtonsFrom) / (1f - WorldButtonsFrom);
                float to = (button.To - WorldButtonsFrom) / (1f - WorldButtonsFrom);
                float left = width - PhoneButtonsWidth + from * PhoneButtonsWidth;
                float y = PhoneRowPadding + (button.Lower ? PhoneButtonHeight + PhoneGap * 0.5f : 0f);
                AvatarScreenUi.Place(button.Rect, corner, left, -y, (to - from) * PhoneButtonsWidth, PhoneButtonHeight);
            }
            return height;
        }

        // ── Changes ──────────────────────────────────────────────────────────────────────────────────────────────────

        private void SetNotice(string message)
        {
            _notice.text = message;
            LayoutPhone();
        }

        private void Show(string message, SettingId changed)
        {
            if (message != null) _notice.text = message;
            if (changed == SettingId.LlmModel && languageModel != null) languageModel.Reconnect(); // load the new model at its context size
            if (changed == SettingId.ResetAll)
            {
                AvatarStylePreference.Current = AvatarStyle.Model; // Reset removes every change made here, the avatar too
                languageModel?.Reconnect();
                ListServerModels();
            }
            Refresh();
        }

        private void BeginEdit(SettingId id)
        {
            var entry = Model.BeginTextEntry(id);
            _editing = id;
            _editor.text = entry.InitialText;
            _editor.gameObject.SetActive(true);
            _saveButton.SetActive(true);
            SetNotice("Type the address, then Save. Saving it empty removes what was typed here.");
            _editor.Select();
            _editor.ActivateInputField();
        }

        private void CommitEdit()
        {
            if (!_editor.gameObject.activeSelf) return;
            var id = _editing;
            bool saved = Model.TrySetEndpoint(id, _editor.text, out string message);
            _notice.text = message;
            if (saved) EndEdit();
            if (saved && id == SettingId.LlmEndpoint)
            {
                languageModel?.Reconnect();
                ListServerModels();
            }
            Refresh();
        }

        private void EndEdit()
        {
            if (_editor == null) return;
            _editor.DeactivateInputField();
            _editor.gameObject.SetActive(false);
            _saveButton.SetActive(false);
            LayoutPhone();
        }

        /// <summary>Asks the LLM server which models it has, for the model row; nothing is sent while the endpoint is unusable.</summary>
        private void ListServerModels()
        {
            if (_listing || languageModel == null || Model == null) return;
            _listing = true;
            languageModel.ListModels(result =>
            {
                _listing = false;
                if (result.Models != null) Model.SetServerModels(result.Models);
                else Model.SetServerModelsProblem(result.Problem);
                RefreshIfOpen();
            });
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using Companion.AI.Avatar;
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
    /// full-screen card on phones and tablets (the world panel was about 85 degrees tall there). On both, each row is as
    /// tall as its words and the rows scroll while they do not all fit. The first row chooses the shared web avatar
    /// catalog, bundled CI Companion or Green Orb. The second opens CI Portal's Companion Account page. Personality and
    /// voice rows then tune the conversation and animation; other rows come from <see cref="AiSettingsModel"/>: the LLM
    /// server and model (the server's own list, read when the panel opens), the reply check, speech, the cloud opt-in,
    /// report a reply, the AI line, and Reset. Rays, hands, touch and the mouse press its buttons. An address is typed in a
    /// field that opens the system keyboard where there is one.
    /// </summary>
    public sealed class AvatarSettingsPanel : MonoBehaviour
    {
        /// <summary>What signing in does in the avatar today, on the sign-in page.</summary>
        public const string AccountPurpose = "This signs the app in to your Companion Intelligence account. The avatar currently uses " +
                                             "this account for its profile only; AI and voice server settings stay on this device.";

        // A phone's sizes, in dp: text, the 48 dp buttons (a finger's size), the column they stand in beside a row's text.
        private const int PhoneLabelSize = 15;
        private const int PhoneDetailSize = 13;
        private const int PhoneButtonSize = 14;
        private const float PhoneButtonHeight = 48f;
        private const float PhoneButtonsWidth = 104f;
        private const float PhoneGap = 8f;
        private const float PhoneRowPadding = 8f;
        // The world row's buttons stand in its rightmost quarter, from this fraction of its width. The wider Aura panel gives
        // them a column of their own width instead, so that a row's words get the rest.
        private const float WorldButtonsFrom = 0.74f;
        private const float AuraButtonsWidth = 118f;
        private const float AuraButtonsGap = 10f;
        // Under a world panel's rows, in mm: Close, the address field and Save, and the notice over them, as tall as its words.
        // Rows that fit above WorldRowsBottom (a two-line notice) are all in view at once.
        private const float WorldButtonHeight = 64f;
        private const float WorldNoticeBottom = 76f;
        private const float WorldRowsBottom = 150f;
        private const float WorldGap = 6f;
        // Between a row's words and the next row, when the row is taller than its least height.
        private const float WorldRowGap = 4f;

        [SerializeField] private AiConfig config;
        [SerializeField] private LanguageModelBackend languageModel;

        private int _rowHeight = 92;
        private int _labelFontSize = 24;
        private int _detailFontSize = 18;
        private AiSettingsModel _model;
        private WorldPanel _panel;
        // Where the rows go: the content of a list that scrolls.
        private RectTransform _rows;
        private GameObject _more; // a world list's scrollbar, shown while rows are out of view
        private Text _notice;
        private InputField _editor;
        private SettingId _editing;
        private int _listAsked; // counts the requests for a model list: only the latest one's answer counts
        private bool _editingAvatarUrl;
        private CompanionAccount _account;
        private AccountPage _accountPage;
        // The OAuth session is runtime-only. Signing in again after an app restart avoids storing tokens in plain-text PlayerPrefs.
        private readonly MemorySettingsStore _portalSessionStore = new MemorySettingsStore();
        private GameObject _saveButton;
        private GameObject _closeButton;
        private GameObject _licencesButton;
        private LicencesPage _licencesPage;
        private bool _aura;
        private bool _phone;
        private ScrollRect _scroll;
        private readonly List<Row> _lines = new List<Row>();

        private static readonly string[] TtsVoices =
        {
            "alloy", "ash", "coral", "echo", "fable", "nova", "onyx", "sage", "shimmer", "bf_emma", "af_heart"
        };

        private static readonly AvatarModelChoice[] AvatarModels =
        {
            new AvatarModelChoice("RPM Mixamo T-Pose", "rpm-mixamo-t-posed.glb"),
            new AvatarModelChoice("Aria", "humgen-aria-02.vrm"),
            new AvatarModelChoice("Ash", "25-1-3_CI_model_female_Ash.glb"),
            new AvatarModelChoice("Cara", "25-1-3_CI_model_female_Cara.glb"),
            new AvatarModelChoice("Greg", "25-1-3_CI_model_male_Greg.glb"),
            new AvatarModelChoice("Brit", "25-1-3_CI_model_female_Brit.glb"),
            new AvatarModelChoice("Jack", "25-1-3_CI_model_male_Jack.glb"),
            new AvatarModelChoice("Courtney", "25-1-3_CI_model_female_Courtney.glb"),
            new AvatarModelChoice("Liam", "LiamCES2.glb"),
            new AvatarModelChoice("Glasses Short Hair", "25-1-3_CI_model_female_glasses_short_hair.glb"),
            new AvatarModelChoice("Liam CES", "LiamCES.glb"),
            new AvatarModelChoice("Shanee", "25-1-3_CI_model_female_Shanee.glb"),
            new AvatarModelChoice("Brad", "25-1-3_CI_model_male_Brad.glb"),
            new AvatarModelChoice("Unbranded Woman Short Hair", "unbranded-woman-short-hair.glb"),
            new AvatarModelChoice("Work Boy", "vrm/workboy.vrm"),
            new AvatarModelChoice("Casual Person", "vrm/casualperson.vrm"),
            new AvatarModelChoice("Erik", "vrm/erik.vrm"),
            new AvatarModelChoice("Yuki", "vrm/yuki.vrm"),
            new AvatarModelChoice("Sport Woman", "vrm/sportwoman.vrm"),
            new AvatarModelChoice("Casual Man", "vrm/casualman.vrm"),
            new AvatarModelChoice("Scout", "vrm/scout.vrm"),
            new AvatarModelChoice("Maya", "vrm/maya.vrm"),
            new AvatarModelChoice("Sport Boy", "vrm/sportboy.vrm"),
            new AvatarModelChoice("Kenji", "vrm/kenji.vrm"),
        };

        public readonly struct AvatarModelChoice
        {
            public AvatarModelChoice(string name, string path) { Name = name; Path = path; }
            public string Name { get; }
            public string Path { get; }
        }

        /// <summary>The 24 unique model files offered by the web and native settings catalog.</summary>
        public static IReadOnlyList<AvatarModelChoice> SharedAvatarCatalog => AvatarModels;

        /// <summary>Common OpenAI-compatible TTS voice IDs exposed in the web/native settings.</summary>
        public static IReadOnlyList<string> SharedVoiceCatalog => TtsVoices;

        public bool IsOpen => _panel != null && _panel.gameObject.activeSelf;

        /// <summary>The panel (null until it first opens) and its sign-in page (null until the account row opens it).</summary>
        public WorldPanel Panel => _panel;
        public AccountPage AccountPage => _accountPage;

        /// <summary>Tests only: the list of rows, the notice, the address field and the licences.</summary>
        internal ScrollRect Scroll => _scroll;
        internal LicencesPage LicencesPage => _licencesPage;
        internal string NoticeShown => _notice != null ? _notice.text : null;
        internal InputField Editor => _editor;

        /// <summary>
        /// The Companion Account on CI Portal (the environment or build). Portal OAuth tokens stay in memory and renew during this app run.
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
                        StartCoroutine(_account.UsePortalServerOf(null, _portalSessionStore));
                    }
                    else
                    {
                        ServiceEndpoints endpoints = ServiceEndpoints.CreateEmpty();
                        endpoints.SetAssetValue(CompanionService.Portal, "https://hub.ci.computer");
                        _account.SetPortalServer(endpoints.Resolve(CompanionService.Portal), _portalSessionStore);
                    }
                }
                return _account;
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
            HidePages();
            if (_panel != null) _panel.gameObject.SetActive(false);
        }

        /// <summary>
        /// Android's Back: closes the sign-in page or the licences, else the address being typed, else the panel. False when
        /// the panel is not open. The pages' own buttons are pressed, so a sign-in under way is cancelled as Cancel does.
        /// </summary>
        public bool GoBack()
        {
            if (!IsOpen) return false;
            if (_accountPage != null && _accountPage.Visible) _accountPage.CancelButton.onClick.Invoke();
            else if (_licencesPage != null && _licencesPage.Visible) _licencesPage.BackButton.onClick.Invoke();
            else if (_editor.gameObject.activeSelf)
            {
                EndEdit();
                SetNotice(string.Empty);
            }
            else Close();
            return true;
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
            _rowHeight = aura ? 44 : 92; // at most for a one-line row: LayoutWorld fits them all above the notice
            _labelFontSize = aura ? 18 : 24;
            _detailFontSize = aura ? 14 : 18;
            // The Aura's glasses see about 61 by 41 degrees (70 across the diagonal). At 1.7 m this panel takes 29 by 30 of
            // them: it cannot get much taller, so it is wide enough for each row's words to take one line. A headset's panel
            // is already about 70 degrees tall, so its rows get shorter instead.
            var size = aura ? new Vector2(860f, 900f) : new Vector2(1000f, 1382f);
            _panel = WorldPanel.Create("Settings", size, traits.Display, viewer);
            _panel.transform.SetParent(transform, false);
            AccountPage.FitTitle(_panel); // a long title gets smaller rather than lose its end
            _panel.distance = aura ? 1.7f : traits.IsHeadset ? 1.0f : 0.75f;
            _panel.follow = false;
            _panel.Body.text = string.Empty;

            _scroll = AvatarScreenUi.AddScroll(_panel.Content, "Rows", Color.clear);
            _scroll.scrollSensitivity = 20f; // millimetres for a notch of a desktop's mouse wheel
            _rows = _scroll.content;
            _more = AddScrollbar(_scroll);

            _notice = WorldUi.AddText(_panel.Content, "Notice", string.Empty, 22, _panel.Theme.Accent, TextAnchor.UpperLeft, FontStyle.Italic);

            const float saveFrom = 0.74f;
            const float closeFrom = 0.87f;

            _editor = AvatarApp.AddInputField(_panel.Content, "Editor", "https://host:port", _panel.Theme);
            WorldUi.Stretch((RectTransform)_editor.transform, new Vector2(0, 0), new Vector2(saveFrom, 0), Vector2.zero, new Vector2(-8, WorldButtonHeight));
            _editor.contentType = InputField.ContentType.Standard;
            _editor.keyboardType = TouchScreenKeyboardType.URL;
            _editor.gameObject.SetActive(false);

            var save = WorldUi.AddButton(_panel.Content, "Save", "Save", _panel.Theme, 26);
            WorldUi.Stretch((RectTransform)save.transform, new Vector2(saveFrom, 0), new Vector2(closeFrom, 0), new Vector2(0, 0), new Vector2(-4, WorldButtonHeight));
            save.onClick.AddListener(CommitEdit);
            save.gameObject.SetActive(false);
            _saveButton = save.gameObject;

            var close = WorldUi.AddButton(_panel.Content, "Close", "Close", _panel.Theme, 26);
            WorldUi.Stretch((RectTransform)close.transform, new Vector2(closeFrom, 0), new Vector2(1, 0), new Vector2(4, 0), new Vector2(0, WorldButtonHeight));
            close.onClick.AddListener(Close);
            _closeButton = close.gameObject;

            var licences = WorldUi.AddButton(_panel.Content, LicencesPage.Title, LicencesPage.Title, _panel.Theme, 26);
            WorldUi.Stretch((RectTransform)licences.transform, Vector2.zero, new Vector2(0.2f, 0), Vector2.zero, new Vector2(0, WorldButtonHeight));
            licences.onClick.AddListener(OpenLicences);
            _licencesButton = licences.gameObject;
        }

        /// <summary>
        /// A phone's or tablet's settings: a card over the whole screen with the rows in a scrolling list, each as tall as
        /// its text; under the list the notice, the address field with Save while one is being typed, Licences and Close.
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

            _labelFontSize = PhoneLabelSize;
            _detailFontSize = PhoneDetailSize;
            _scroll = AvatarScreenUi.AddScroll(_panel.Content, "Rows", Color.clear);
            _rows = _scroll.content;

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

            var licences = WorldUi.AddButton(_panel.Content, LicencesPage.Title, LicencesPage.Title, theme, PhoneButtonSize, UiIcon.None, ButtonTone.Normal, 0f, 10f);
            licences.onClick.AddListener(OpenLicences);
            _licencesButton = licences.gameObject;

            _panel.ScreenArea.Changed += RefreshIfOpen; // the screen turned: the rows are measured again
        }

        /// <summary>
        /// A thin bar beside a world list, in the panel's right margin, shown while some of its rows are out of view: it says
        /// there is more, which a drag of the list brings up (a pinch or trigger held and moved, or the mouse).
        /// </summary>
        private GameObject AddScrollbar(ScrollRect scroll)
        {
            UiTheme theme = _panel.Theme;
            Image track = WorldUi.AddImage(_panel.Content, "More", new Color(theme.Frame.r, theme.Frame.g, theme.Frame.b, 0.25f));
            track.raycastTarget = false;
            Image handle = WorldUi.AddImage(track.transform, "Handle", theme.Frame);
            handle.raycastTarget = false;
            var bar = track.gameObject.AddComponent<Scrollbar>();
            bar.transition = Selectable.Transition.None;
            bar.interactable = false;
            bar.handleRect = handle.rectTransform;
            bar.direction = Scrollbar.Direction.BottomToTop;
            scroll.verticalScrollbar = bar;
            return track.gameObject;
        }

        // ── The Companion Account ────────────────────────────────────────────────────────────────────────────────────

        /// <summary>The account row: its state, and Open, which shows the sign-in page in this panel.</summary>
        private void AddAccountRow()
        {
            var line = AddLine("CompanionAccount", "Companion Account:  " + AccountValue(),
                               "Sign in to CI Portal with a short code. Profile only; AI server settings stay on this device.", false);
            AddButton(line, "Open", WorldButtonsFrom, 1f, OpenAccount, name: "Account");
        }

        private string AccountValue()
        {
            CompanionAccount account = Account;
            if (!account.Server.IsUsable) return "needs a CI Portal address";
            DeviceSignIn signIn = account.SignIn;
            if (signIn == null) return "not set up";
            switch (signIn.State)
            {
                case DeviceSignInState.SignedIn: return "signed in as " + signIn.Account;
                case DeviceSignInState.NotNeeded: return "the account server needs no sign-in";
                case DeviceSignInState.ShowingCode: return "waiting for the code to be approved";
                default: return signIn.Problem == DeviceSignInProblem.NoServer ? "needs a CI Portal address" : "not signed in";
            }
        }

        /// <summary>Shows the sign-in page in place of the rows, and starts the sign-in.</summary>
        public void OpenAccount()
        {
            if (_panel == null) return;
            EndEdit();
            if (_accountPage == null)
            {
                _accountPage = AccountPage.Create(_panel.Content, _panel.Theme, PageMetrics(), Account);
                _accountPage.Closed += ClosePage;
                // "Companion Account" once signed in, "Sign in to Companion" until then, as the page changes.
                _accountPage.TitleTarget = _panel.Title;
            }
            ShowRows(false);
            _panel.Title.text = _accountPage.PageTitle;
            _panel.SetTitleIcon(UiIcon.Account);
            _accountPage.Open();
        }

        private AccountPage.Metrics PageMetrics() => _phone
            ? AccountPage.Metrics.For(_panel.Style, PhoneButtonHeight, PhoneGap, PhoneButtonSize, 20f, 12f)
            : _aura
                ? new AccountPage.Metrics(44f, 8f, 18, 26f, 8f, 18, 28, 48)
                : new AccountPage.Metrics(64f, 12f, 26, 36f, 12f, 26, 44, 88);

        /// <summary>Shows the licence notices of the code and content by others in the avatar, in place of the rows.</summary>
        public void OpenLicences()
        {
            if (_panel == null) return;
            EndEdit();
            if (_licencesPage == null)
            {
                _licencesPage = LicencesPage.Create(_panel.Content, _panel.Theme, PageMetrics());
                _licencesPage.Closed += ClosePage;
            }
            ShowRows(false);
            _panel.Title.text = LicencesPage.Title;
            _licencesPage.Open();
        }

        /// <summary>Back from the sign-in page or the licences to the rows.</summary>
        private void ClosePage()
        {
            HidePages();
            Refresh();
        }

        /// <summary>
        /// The rows again in place of the sign-in page (a code shown is still polled for: the account ticks) or the licences.
        /// </summary>
        private void HidePages()
        {
            if ((_accountPage == null || !_accountPage.Visible) && (_licencesPage == null || !_licencesPage.Visible)) return;
            if (_accountPage != null) _accountPage.SetVisible(false);
            if (_licencesPage != null) _licencesPage.SetVisible(false);
            ShowRows(true);
            _panel.Title.text = "Settings";
            _panel.SetTitleIcon(_phone ? UiIcon.Settings : UiIcon.None);
        }

        private void ShowRows(bool visible)
        {
            _scroll.gameObject.SetActive(visible);
            _notice.gameObject.SetActive(visible);
            if (_closeButton != null) _closeButton.SetActive(visible);
            if (_licencesButton != null) _licencesButton.SetActive(visible);
            if (_more != null) _more.SetActive(visible && _scroll.enabled);
        }

        private void RefreshIfOpen()
        {
            if (IsOpen) Refresh();
        }

        private void Refresh()
        {
            if (_rows == null || Model == null) return;
            for (int i = _rows.childCount - 1; i >= 0; i--) Destroy(_rows.GetChild(i).gameObject);
            _lines.Clear();

            var room = FindAnyObjectByType<TapeRoom>();
            if (room) AddTourRows(room);
            AddAvatarRow();
            AddAccountRow();
            if (MuseumRoute.Available(MuseumRoute.Museum))
            {
                var gallery = AddLine("ComputerMuseum", "Computer museum",
                    "Visit four decades with June. Leaving closes this chat.", false);
                AddButton(gallery, "Visit", WorldButtonsFrom, 1f, () => MuseumRoute.Open(MuseumRoute.Museum));
            }
            AddPersonalityRow();
            AddVoiceRow();
            foreach (SettingRow row in Model.BuildRows()) AddRow(row);
            Layout();
        }

        /// <summary>
        /// A row's line: its label and value on top, its detail under them, its buttons on the right. Its words are never
        /// cut: <see cref="Layout"/> makes the row as tall as they are (a long address or reason wraps).
        /// </summary>
        private Transform AddLine(string lineName, string label, string detail, bool warning)
        {
            var theme = _panel.Theme;
            var line = new GameObject(lineName, typeof(RectTransform));
            line.transform.SetParent(_rows, false);
            var row = new Row
            {
                Root = (RectTransform)line.transform,
                Label = WorldUi.AddText(line.transform, "Label", label, _labelFontSize, warning ? theme.Accent : theme.Title, TextAnchor.UpperLeft, FontStyle.Bold),
                Detail = WorldUi.AddText(line.transform, "Detail", detail, _detailFontSize, theme.Body),
            };
            row.Label.verticalOverflow = VerticalWrapMode.Overflow;
            row.Detail.verticalOverflow = VerticalWrapMode.Overflow;
            if (_phone)
            {
                var divider = WorldUi.AddImage(line.transform, "Divider", new Color(theme.Frame.r, theme.Frame.g, theme.Frame.b, 0.35f));
                divider.raycastTarget = false;
                WorldUi.Stretch(divider.rectTransform, Vector2.zero, new Vector2(1f, 0f), Vector2.zero, new Vector2(0f, 1f));
            }
            _lines.Add(row);
            return line.transform;
        }

        private void Layout()
        {
            if (_panel == null) return;
            if (_phone) LayoutPhone();
            else LayoutWorld();
        }

        /// <summary>
        /// A world panel's notice over Close, as tall as its words; the list has the room above it. Each row is
        /// <see cref="_rowHeight"/> tall, or less so that all of them end above a two-line notice, or as tall as its words
        /// where that is more. While they do not all fit, the list scrolls.
        /// </summary>
        private void LayoutWorld()
        {
            Rect content = _panel.Content.rect;
            // An address being typed has Licences' place.
            _licencesButton.SetActive(_closeButton.activeSelf && !_editor.gameObject.activeSelf);
            float notice = Mathf.Ceil(Mathf.Min(TextHeight(_notice, content.width), _notice.fontSize * 1.2f * 4f));
            WorldUi.Stretch(_notice.rectTransform, Vector2.zero, new Vector2(1f, 0f), new Vector2(0f, WorldNoticeBottom), new Vector2(0f, WorldNoticeBottom + notice));
            float bottom = notice > 0f ? WorldNoticeBottom + notice + WorldGap : WorldButtonHeight + WorldGap;
            WorldUi.Stretch((RectTransform)_scroll.transform, Vector2.zero, Vector2.one, new Vector2(0f, bottom), Vector2.zero);

            float least = Mathf.Min(_rowHeight, Mathf.Floor((content.height - WorldRowsBottom) / Mathf.Max(1, _lines.Count)));
            float top = 0f;
            foreach (Row row in _lines) top += LayoutWorldRow(row, content.width, least, top);
            _rows.sizeDelta = new Vector2(0f, top);

            // A list with nothing to scroll takes no drags, so a pinch that moves a little still presses its button.
            bool scrolls = top > content.height - bottom + 0.5f;
            _scroll.enabled = scrolls;
            if (!scrolls) _rows.anchoredPosition = Vector2.zero;
            _more.SetActive(scrolls && _scroll.gameObject.activeSelf);
            WorldUi.Stretch((RectTransform)_more.transform, new Vector2(1f, 0f), Vector2.one, new Vector2(8f, bottom), new Vector2(18f, 0f));
        }

        /// <summary>
        /// One row at <paramref name="top"/> below the list's top: its words in their own height, its buttons beside them in
        /// the upper and lower half of the row's <paramref name="least"/> height; returns the row's height.
        /// </summary>
        private float LayoutWorldRow(Row row, float width, float least, float top)
        {
            float buttons = _aura ? AuraButtonsWidth : width * (1f - WorldButtonsFrom);
            float textWidth = row.Buttons.Count == 0 ? width : _aura ? width - buttons - AuraButtonsGap : width * 0.7f;
            float label = Mathf.Ceil(TextHeight(row.Label, textWidth));
            float detail = Mathf.Ceil(TextHeight(row.Detail, textWidth));
            float height = Mathf.Max(least, label + detail + WorldRowGap);

            WorldUi.Stretch(row.Root, new Vector2(0f, 1f), Vector2.one, new Vector2(0f, -(top + height)), new Vector2(0f, -top));
            PlaceFromTop(row.Label.rectTransform, 0f, 0f, textWidth, label);
            PlaceFromTop(row.Detail.rectTransform, 0f, label, textWidth, detail);
            foreach (RowButton button in row.Buttons)
            {
                float from = (button.From - WorldButtonsFrom) / (1f - WorldButtonsFrom);
                float to = (button.To - WorldButtonsFrom) / (1f - WorldButtonsFrom);
                // The insets already separate the two rows. A smaller lower half clips the URL label on Aura.
                float tall = least * 0.5f;
                float y = button.Lower ? tall : 0f;
                PlaceFromTop(button.Rect, width - buttons + from * buttons + 2f, y + 2f, (to - from) * buttons - 4f, tall - 4f);
            }
            return height;
        }

        // A rect of the given size at x from its row's left and top below the row's top; its pivot stays in its middle.
        private static void PlaceFromTop(RectTransform rect, float x, float top, float width, float height) =>
            WorldUi.Stretch(rect, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(x, -(top + height)), new Vector2(x + width, -top));

        // A world canvas draws its text at the panel's density, but says so only from its first frame on.
        private float TextHeight(Text text, float width) => AvatarScreenUi.TextHeight(text, width, _panel.Style.PixelsPerMm);

        /// <summary>The shared web GLB/VRM catalog, bundled CI Companion, or Green Orb.</summary>
        private void AddAvatarRow()
        {
            var style = AvatarStylePreference.Current;
            string label = CurrentAvatarLabel(style);
            string detail = style == AvatarStyle.GreenOrb
                ? "Animated Green Orb. Use arrows to select one of the 24 shared GLB/VRM models."
                : string.IsNullOrWhiteSpace(AvatarModelSourcePreference.Url)
                    ? "Bundled model or 24 shared GLB/VRM models. URL imports must use HTTPS and stay under 64 MB."
                    : "Shared catalog or custom URL avatar. File downloads from the configured public avatar host.";
            var line = AddLine("AvatarStyle", "Avatar:  " + label, detail, false);
            AddButton(line, "<", WorldButtonsFrom, 0.86f, () => ChangeAvatar(-1));
            AddButton(line, ">", 0.88f, 1f, () => ChangeAvatar(1));
            AddButton(line, "URL", WorldButtonsFrom, 1f, BeginAvatarUrlEdit, lower: true);
        }

        private void ChangeAvatar(int step)
        {
            int orbIndex = AvatarModels.Length + 1;
            int current = AvatarStylePreference.Current == AvatarStyle.GreenOrb
                ? orbIndex
                : FindAvatarModel(AvatarModelSourcePreference.Url) + 1;
            int next = (current + step + AvatarModels.Length + 2) % (AvatarModels.Length + 2);
            if (next == orbIndex)
            {
                AvatarStylePreference.Current = AvatarStyle.GreenOrb;
                SetNotice("The avatar is now the Green Orb.");
            }
            else
            {
                string url = next == 0 ? string.Empty : CatalogUrl(AvatarModels[next - 1].Path);
                if (!AvatarModelSourcePreference.TrySetUrl(url, out string message))
                    SetNotice(message);
                else
                {
                    AvatarStylePreference.Current = AvatarStyle.Model;
                    SetNotice("Loading " + (next == 0 ? "CI Companion" : AvatarModels[next - 1].Name) + "…");
                }
            }
            Refresh();
        }

        private static int FindAvatarModel(string url)
        {
            for (int i = 0; i < AvatarModels.Length; i++)
                if (string.Equals(url, CatalogUrl(AvatarModels[i].Path), StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        private static string CatalogUrl(string path) => "https://avatar.ci.computer/assets/avatars/" + path;

        private static string CurrentAvatarLabel(AvatarStyle style)
        {
            if (style == AvatarStyle.GreenOrb) return AvatarStyles.Label(style);
            string url = AvatarModelSourcePreference.Url;
            int catalogIndex = FindAvatarModel(url);
            if (catalogIndex >= 0) return AvatarModels[catalogIndex].Name;
            if (string.IsNullOrWhiteSpace(url)) return "CI Companion";
            return Path.GetFileNameWithoutExtension(url);
        }

        private void BeginAvatarUrlEdit()
        {
            EndEdit();
            _editingAvatarUrl = true;
            _editor.text = AvatarModelSourcePreference.Url;
            SetEditorPlaceholder("https://example/avatar.glb");
            _editor.gameObject.SetActive(true);
            _saveButton.SetActive(true);
            _editor.Select();
            _editor.ActivateInputField();
            SetNotice("Paste an HTTPS .glb or .vrm URL. Files over 64 MB are rejected.");
        }

        private void SetEditorPlaceholder(string value)
        {
            var placeholder = _editor != null ? _editor.placeholder as Text : null;
            if (placeholder != null) placeholder.text = value;
        }

        private void AddPersonalityRow()
        {
            var line = AddLine("Personality", "Personality:  " + CompanionPersonalityPreference.Label,
                "Sets the conversation tone and the avatar's gesture energy.", false);
            AddButton(line, "<", WorldButtonsFrom, 0.86f, () => ChangePersonality(-1));
            AddButton(line, ">", 0.88f, 1f, () => ChangePersonality(1));
        }

        private void ChangePersonality(int step)
        {
            CompanionPersonalityPreference.Cycle(step);
            SetNotice("Personality set to " + CompanionPersonalityPreference.Label + ".");
            Refresh();
        }

        private void AddTourRows(TapeRoom room)
        {
            var sound = AddLine("RoomSound", "Night Shift", "Machine room ambience", false);
            AddButton(sound, room.RoomSound ? "Mute" : "Listen", WorldButtonsFrom, 1f, () =>
            {
                room.SetAmbience(!room.RoomSound);
                Refresh();
            });
            void Offer(string id, string label, string caption, int clip)
            {
                var line = AddLine(id, label, caption, false);
                AddButton(line, "Play", WorldButtonsFrom, 1f, () =>
                    SetNotice(room.PlayTour(clip) ? "June · recorded tour" : "Wait for the current turn to finish."));
            }
            Offer("TourStart", "Meet June", "Welcome to Bay Seven. I’m June, your guide on the night shift.", 0);
            Offer("TourTape", "Tape drives", "Those reels hold magnetic tape. To reach the last record, we have to wind past every record before it.", 1);
            Offer("TourScreen", "Green screen", "See that green trace? An electron beam draws it on phosphor, which keeps glowing for a moment after the beam moves on.", 2);
        }

        private void AddVoiceRow()
        {
            string voice = config != null && config.Configuration.Speech != null
                ? config.Configuration.Speech.EffectiveTtsVoice
                : TtsVoices[0];
            var line = AddLine("SpeechVoice", "Voice:  " + voice,
                "OpenAI-compatible TTS voice. The speech server may offer a smaller set.", false);
            AddButton(line, "<", WorldButtonsFrom, 0.86f, () => ChangeVoice(-1));
            AddButton(line, ">", 0.88f, 1f, () => ChangeVoice(1));
        }

        private void ChangeVoice(int step)
        {
            string current = config != null && config.Configuration.Speech != null
                ? config.Configuration.Speech.EffectiveTtsVoice
                : TtsVoices[0];
            int index = Array.IndexOf(TtsVoices, current);
            if (index < 0) index = 0;
            int next = (index + step + TtsVoices.Length) % TtsVoices.Length;
            ConfigOverrides.SetOverride(AiKeys.SpeechVoice, TtsVoices[next]);
            SetNotice("Voice set to " + TtsVoices[next] + ". The speech service must support this ID.");
            Refresh();
        }

        private void AddRow(SettingRow row)
        {
            var line = AddLine(row.Id.ToString(), row.Label + (string.IsNullOrEmpty(row.Value) ? "" : ":  " + row.Value), row.Detail,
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
        /// A row's button in the column beside its text, from <paramref name="from"/> to <paramref name="to"/> as fractions
        /// of a world row's width (<see cref="WorldButtonsFrom"/> to 1 is the whole column), in the row's upper half or, with
        /// <paramref name="lower"/>, its lower one. On a phone the same fractions place it in the column, a line down when
        /// <paramref name="lower"/>. <see cref="Layout"/> puts it there.
        /// </summary>
        private void AddButton(Transform parent, string text, float from, float to, System.Action onClick, bool lower = false, string name = null)
        {
            // A world button is half its row high: at 24 an Aura's would show no words at all.
            var button = _phone
                ? WorldUi.AddButton(parent, name ?? text, text, _panel.Theme, PhoneButtonSize, UiIcon.None, ButtonTone.Normal, 0f, 10f)
                : WorldUi.AddButton(parent, name ?? text, text, _panel.Theme, _aura ? 18 : 24);
            _lines.Find(r => r.Root == parent).Buttons.Add(new RowButton((RectTransform)button.transform, from, to, lower));
            button.onClick.AddListener(() => onClick());
        }

        // ── A row ────────────────────────────────────────────────────────────────────────────────────────────────────

        private readonly struct RowButton
        {
            public readonly RectTransform Rect;
            public readonly float From;
            public readonly float To;
            public readonly bool Lower;

            public RowButton(RectTransform rect, float from, float to, bool lower)
            {
                Rect = rect;
                From = from;
                To = to;
                Lower = lower;
            }
        }

        private sealed class Row
        {
            public RectTransform Root;
            public Text Label;
            public Text Detail;
            public readonly List<RowButton> Buttons = new List<RowButton>();
        }

        // ── A phone's rows ───────────────────────────────────────────────────────────────────────────────────────────

        /// <summary>The content's width in dp, as the screen card is fitted (its safe area less the card's margins and padding).</summary>
        private float PhoneContentWidth()
        {
            PanelStyle style = _panel.Style;
            float width = _panel.ScreenArea.SafeDp.width - 2f * style.ScreenMargin;
            if (style.MaxWidth > 0f) width = Mathf.Min(width, style.MaxWidth);
            return Mathf.Max(1f, width - 2f * style.Frame - 2f * style.Padding);
        }

        /// <summary>Stacks Licences and Close, the address field and Save, and the notice from the bottom; the list fills the rest.</summary>
        private void LayoutPhone()
        {
            float width = PhoneContentWidth();
            var bottom = Vector2.zero;
            float y = 0f;
            AvatarScreenUi.Place((RectTransform)_licencesButton.transform, bottom, 0f, y, PhoneButtonsWidth, PhoneButtonHeight);
            AvatarScreenUi.Place((RectTransform)_closeButton.transform, bottom, PhoneButtonsWidth + PhoneGap, y, width - PhoneButtonsWidth - PhoneGap, PhoneButtonHeight);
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
            foreach (Row row in _lines) top += LayoutPhoneRow(row, width, top);
            _rows.sizeDelta = new Vector2(0f, top);
        }

        /// <summary>One row at <paramref name="top"/> below the list's top: its texts, its buttons beside them; returns its height.</summary>
        private static float LayoutPhoneRow(Row row, float width, float top)
        {
            float textWidth = row.Buttons.Count > 0 ? width - PhoneButtonsWidth - PhoneGap : width;
            float label = Mathf.Ceil(AvatarScreenUi.TextHeight(row.Label, textWidth));
            float detail = Mathf.Ceil(AvatarScreenUi.TextHeight(row.Detail, textWidth));
            int lines = 0;
            foreach (RowButton button in row.Buttons) lines = Mathf.Max(lines, button.Lower ? 2 : 1);
            float text = label + (detail > 0f ? 2f + detail : 0f);
            float buttons = lines > 0 ? lines * PhoneButtonHeight + (lines - 1) * PhoneGap * 0.5f : 0f;
            float height = Mathf.Max(text, buttons) + 2f * PhoneRowPadding;

            WorldUi.Stretch(row.Root, new Vector2(0f, 1f), Vector2.one, new Vector2(0f, -(top + height)), new Vector2(0f, -top));
            var corner = new Vector2(0f, 1f);
            AvatarScreenUi.Place(row.Label.rectTransform, corner, 0f, -PhoneRowPadding, textWidth, label);
            AvatarScreenUi.Place(row.Detail.rectTransform, corner, 0f, -(PhoneRowPadding + label + 2f), textWidth, detail);
            foreach (RowButton button in row.Buttons)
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
            Layout();
        }

        private void Show(string message, SettingId changed)
        {
            if (message != null) _notice.text = message;
            if (changed == SettingId.LlmModel && languageModel != null) languageModel.Reconnect(); // load the new model at its context size
            if (changed == SettingId.ResetAll)
            {
                AvatarStylePreference.Current = AvatarStyle.Model; // Reset removes every change made here, the avatar too
                AvatarModelSourcePreference.TrySetUrl(string.Empty, out _);
                languageModel?.Reconnect();
                ListServerModels();
            }
            Refresh();
        }

        private void BeginEdit(SettingId id)
        {
            EndEdit(); // the avatar's link may still be open in the same field, and Save would store this address there
            var entry = Model.BeginTextEntry(id);
            _editing = id;
            _editor.text = entry.InitialText;
            SetEditorPlaceholder("https://host:port");
            _editor.gameObject.SetActive(true);
            _saveButton.SetActive(true);
            SetNotice("Type the address, then Save. Saving it empty removes what was typed here.");
            _editor.Select();
            _editor.ActivateInputField();
        }

        private void CommitEdit()
        {
            if (!_editor.gameObject.activeSelf) return;
            if (_editingAvatarUrl)
            {
                bool savedAvatar = AvatarModelSourcePreference.TrySetUrl(_editor.text, out string avatarMessage);
                SetNotice(avatarMessage);
                if (savedAvatar)
                {
                    AvatarStylePreference.Current = AvatarStyle.Model;
                    EndEdit();
                }
                Refresh();
                return;
            }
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
            _editingAvatarUrl = false;
            SetEditorPlaceholder("https://host:port");
            _editor.DeactivateInputField();
            _editor.gameObject.SetActive(false);
            _saveButton.SetActive(false);
            Layout();
        }

        /// <summary>
        /// Asks the LLM server which models it has, for its row and the model's; nothing is sent while the endpoint is
        /// unusable. A late answer from the server before says nothing about the one set now, and is dropped.
        /// </summary>
        private void ListServerModels()
        {
            if (languageModel == null || Model == null) return;
            int asked = ++_listAsked;
            languageModel.ListModels(result =>
            {
                if (asked != _listAsked) return;
                if (result.Models != null) Model.SetServerModels(result.Models);
                else Model.SetServerModelsProblem(result.Problem);
                RefreshIfOpen();
            });
        }
    }
}

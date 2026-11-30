using System.Collections.Generic;
using Companion.AI;
using Companion.AI.Unity;
using Companion.Core.Devices;
using Companion.Core.UI;
using Companion.Core.XR;
using Companion.AI.Net;
using Companion.Core.Net;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Avatar
{
    /// <summary>
    /// The avatar's settings, on the core package's world-space UI, so it draws on every headset and on the Aura's glasses
    /// (the old panel was uGUI driven by thumbsticks; the scanner found IMGUI does not draw on the glasses at all). The
    /// first row chooses the avatar (the CI Companion model or the Green Orb, <see cref="AvatarStylePreference"/>); every
    /// other row comes from <see cref="AiSettingsModel"/>: the LLM server and model (the server's own list, read when the
    /// panel opens), the reply check, speech, the cloud opt-in, report a reply, the AI line, and Reset. Rays, hands, touch and
    /// the mouse press its buttons. An address is typed in a field that opens the system keyboard where there is one.
    /// </summary>
    public sealed class AvatarSettingsPanel : MonoBehaviour
    {
        [SerializeField] private AiConfig config;
        [SerializeField] private LanguageModelBackend languageModel;

        private int _rowHeight = 92;
        private int _labelFontSize = 24;
        private int _detailFontSize = 18;
        private AiSettingsModel _model;
        private WorldPanel _panel;
        private RectTransform _rows;
        private Text _notice;
        private InputField _editor;
        private SettingId _editing;
        private bool _listing;

        public bool IsOpen => _panel != null && _panel.gameObject.activeSelf;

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
            _panel.gameObject.SetActive(true);
            _panel.PlaceInFront();
            Refresh();
            ListServerModels();
        }

        public void Close()
        {
            Model?.CancelPending();
            EndEdit();
            if (_panel != null) _panel.gameObject.SetActive(false);
        }

        private void OnEnable()
        {
            ReplySafety.Changed += RefreshIfOpen;
            AiReplies.Recorded += OnReply;
        }

        private void OnDisable()
        {
            ReplySafety.Changed -= RefreshIfOpen;
            AiReplies.Recorded -= OnReply;
        }

        private void OnReply(AiReply reply) => RefreshIfOpen();

        private void Build()
        {
            var rig = CompanionRig.Instance;
            var traits = rig != null ? rig.Traits : BuildIdentity.Traits;
            var viewer = rig != null && rig.Camera != null ? rig.Camera : Camera.main;
            bool aura = traits.Display == DisplayKind.OpticalSeeThrough;
            _rowHeight = aura ? 44 : 92;
            _labelFontSize = aura ? 18 : 24;
            _detailFontSize = aura ? 14 : 18;
            // Eleven rows fit above the endpoint editor and Close button on Aura's narrower optical display.
            var size = aura ? new Vector2(520f, 800f) : new Vector2(1000f, 1290f);
            _panel = WorldPanel.Create("Settings", size, traits.Display, viewer);
            _panel.transform.SetParent(transform, false);
            _panel.distance = aura ? 1.7f : traits.IsHeadset ? 1.0f : 0.75f;
            _panel.follow = false;
            _panel.Body.text = string.Empty;

            var rows = new GameObject("Rows", typeof(RectTransform));
            rows.transform.SetParent(_panel.Content, false);
            _rows = (RectTransform)rows.transform;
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
        }

        private GameObject _saveButton;

        private void RefreshIfOpen()
        {
            if (IsOpen) Refresh();
        }

        private void Refresh()
        {
            if (_rows == null || Model == null) return;
            for (int i = _rows.childCount - 1; i >= 0; i--) Destroy(_rows.GetChild(i).gameObject);

            AddAvatarRow(0);
            var rows = Model.BuildRows();
            for (int i = 0; i < rows.Count; i++) AddRow(rows[i], i + 1);
        }

        /// <summary>A row's line: its label and value on top, its detail under them, its buttons on the right.</summary>
        private Transform AddLine(string lineName, int index, string label, string detail, bool warning)
        {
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
            AddButton(line, "<", 0.74f, 0.86f, () => ChangeAvatar(-1));
            AddButton(line, ">", 0.88f, 1f, () => ChangeAvatar(1));
        }

        private void ChangeAvatar(int step)
        {
            AvatarStylePreference.Current = AvatarStyles.Cycle(AvatarStylePreference.Current, step);
            _notice.text = "The avatar is now " + AvatarStyles.Label(AvatarStylePreference.Current) + ".";
            Refresh();
        }

        private void AddRow(SettingRow row, int index)
        {
            var line = AddLine(row.Id.ToString(), index, row.Label + (string.IsNullOrEmpty(row.Value) ? "" : ":  " + row.Value), row.Detail,
                row.IsWarning).gameObject;

            switch (row.Kind)
            {
                case SettingKind.Endpoint:
                    AddButton(line.transform, "Edit", 0.74f, 1f, () => BeginEdit(row.Id));
                    break;
                case SettingKind.Choice:
                    AddButton(line.transform, "<", 0.74f, 0.86f, () => Show(Model.Cycle(row.Id, -1), row.Id));
                    AddButton(line.transform, ">", 0.88f, 1f, () => Show(Model.Cycle(row.Id, 1), row.Id));
                    if (row.Id == SettingId.ReportReply)
                        AddButton(line.transform, "Send", 0.74f, 1f, () => Show(Model.Activate(row.Id), row.Id), lower: true);
                    break;
                case SettingKind.Toggle:
                case SettingKind.Action:
                    AddButton(line.transform, row.Id == SettingId.ReportReply ? "Report" : row.Id == SettingId.ResetAll ? "Reset" : "Select",
                        0.74f, 1f, () => Show(Model.Activate(row.Id), row.Id));
                    break;
            }
        }

        private void AddButton(Transform parent, string text, float from, float to, System.Action onClick, bool lower = false)
        {
            var button = WorldUi.AddButton(parent, text, text, _panel.Theme, 24);
            WorldUi.Stretch((RectTransform)button.transform, new Vector2(from, lower ? 0f : 0.5f), new Vector2(to, lower ? 0.48f : 1f),
                new Vector2(2, 2), new Vector2(-2, -2));
            button.onClick.AddListener(() => onClick());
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
            _editor.Select();
            _editor.ActivateInputField();
            _notice.text = "Type the address, then Save. Leave it empty to use the configured one.";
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

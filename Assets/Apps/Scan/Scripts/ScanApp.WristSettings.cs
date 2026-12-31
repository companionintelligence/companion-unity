using Companion.Capture;
using Companion.Core.Net;
using Companion.Core.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Apps.Scan
{
    public sealed partial class ScanApp
    {
        // The same three columns on Quest and Aura. Settings only change the
        // number of rows when a separate detector needs its own address.
        private RectTransform _settingsRows;
        private readonly RectTransform[] _settingsLines = new RectTransform[5];
        private Text _wristAccount, _wristModel, _wristServer, _wristTags, _wristDetector;
        private Button _settingsModel, _settingsInfo, _serverEdit, _serverReset;
        private const float LabelStart = 20f, ValueStart = 88f, ActionWidth = 94f;
        private const float SettingsHeader = 18f;
        private static readonly Color ValueInk = UiTheme.Hex(0xb5d2d5);

        private void BuildWristSettings(UiTheme theme)
        {
            RectTransform Child(Transform parent, string name)
            {
                var child = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
                child.SetParent(parent, false);
                return child;
            }

            var rows = _settingsRows = Child(_panel.Content, "Settings rows");
            WorldUi.Stretch(rows, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            rows.gameObject.SetActive(false);
            Text Cell(RectTransform parent, string name, string text, int size, Color color,
                      float left, float right, FontStyle fontStyle = FontStyle.Bold)
            {
                var cell = WorldUi.AddText(parent, name, text, size, color, TextAnchor.MiddleLeft, fontStyle);
                cell.raycastTarget = cell.supportRichText = false;
                WorldUi.Stretch(cell.rectTransform, new Vector2(left < 0 ? 1 : 0, 0),
                    new Vector2(right <= 0 ? 1 : 0, 1), new Vector2(left, 1), new Vector2(right, -1));
                return cell;
            }

            var heading = Child(rows, "Columns");
            WorldUi.Stretch(heading, Vector2.up, Vector2.one, new Vector2(0, -SettingsHeader), Vector2.zero);
            Cell(heading, "Setting", "SETTING", 8, theme.Accent, LabelStart, ValueStart - 6);
            Cell(heading, "Current", "CURRENT", 8, theme.Accent, ValueStart, -ActionWidth - 6);
            Cell(heading, "Action", "ACTION", 8, theme.Accent, -ActionWidth, 0).alignment = TextAnchor.MiddleCenter;

            Text Row(int row, UiIcon icon, string label)
            {
                var line = _settingsLines[row] = Child(rows, label);
                var symbol = WorldUi.AddIcon(line, "Icon", icon, theme.Accent, 13);
                symbol.raycastTarget = false;
                var middle = new Vector2(0, .5f);
                WorldUi.Stretch(symbol.rectTransform, middle, middle, new Vector2(1, -7), new Vector2(15, 7));
                if (row == 1) SetOrb(symbol);
                var rule = WorldUi.AddImage(line, "Rule", UiTheme.Hex(0x83c8be, .26f));
                rule.raycastTarget = false;
                WorldUi.Stretch(rule.rectTransform, Vector2.up, Vector2.one, new Vector2(0, -.5f), Vector2.zero);
                Cell(line, "Name", label, 10, theme.Body, LabelStart, ValueStart - 5);
                var value = Cell(line, "Value", "", 10, ValueInk, ValueStart, -ActionWidth - 7, FontStyle.Normal);
                value.resizeTextForBestFit = true;
                value.resizeTextMinSize = 8;
                value.resizeTextMaxSize = 10;
                value.lineSpacing = 1.05f;
                return value;
            }

            _wristAccount = Row(0, UiIcon.Account, "Account");
            _wristModel = Row(1, UiIcon.Tagging, "AI model");
            _wristServer = Row(2, UiIcon.Server, "Scan server");
            _wristTags = Row(3, UiIcon.Tag, "Object tags");
            _wristDetector = Row(4, UiIcon.Detect, "Detector");

            var keys = _buttons[Mode.Settings];
            _serverEdit = keys.Find(k => k.name == "EditServer");
            _serverReset = keys.Find(k => k.name == "ResetServer");
            _settingsModel = Add(Mode.Settings, "SettingsModel", "Choose", UiIcon.Tagging, ButtonTone.Normal, theme,
                0, 0, 1, () => { if (_mode == Mode.Settings && AskServer != null) OpenModels(); });
            if (_wrist != null) _settingsModel.gameObject.AddComponent<AuraTouchAction>();
            _settingsInfo = Add(Mode.Settings, "SettingsInfo", "Info", UiIcon.Settings, ButtonTone.Normal, theme,
                0, 0, 1, () => Show(Mode.Connection));
            Add(Mode.Connection, "Back", "Back", UiIcon.Back, ButtonTone.Normal, theme, 0, 0, 3, () => Show(Mode.Settings));
            AddLicencesEntry(Mode.Connection, 0, 1, theme);

            int col = 0;
            foreach (var name in new[] { "Back", "Place", "SettingsInfo", "AskCompanion" })
            {
                var key = keys.Find(k => k.name == name);
                PlaceInGrid((RectTransform)key.transform, Mode.Settings, 0, col++, 4, 1);
                key.GetComponent<IconButton>().Layout();
                Tone(key, name == "Back" ? ButtonTone.Primary : ButtonTone.Normal);
            }
        }

        private void LayoutWristSettings(bool external)
        {
            float footer = _layout.Button + _layout.Gap * .5f;
            int count = external ? 5 : 4;
            float height = (_panel.Content.rect.height - SettingsHeader - footer) / count;
            float Center(int index) => footer + (count - index - .5f) * height;
            _settingsLines[4].gameObject.SetActive(external);
            for (int i = 0; i < count; i++)
            {
                float y = Center(i);
                WorldUi.Stretch(_settingsLines[i], Vector2.zero, Vector2.right,
                    new Vector2(0, y - height * .5f), new Vector2(0, y + height * .5f));
            }

            // Both the full buttons and the two-button pairs share the exact
            // same edges. The middle gap is also the minimum poke separation.
            float half = (ActionWidth - _layout.Gap) * .5f;
            void Position(Button button, int row, string label, float width = ActionWidth, float right = 0)
            {
                float y = Center(row), h = _layout.Button / 2;
                WorldUi.Stretch((RectTransform)button.transform, Vector2.right, Vector2.right,
                    new Vector2(-right - width, y - h), new Vector2(-right, y + h));
                var key = button.GetComponent<IconButton>();
                // Paired actions share the icon in the first column.
                if (width < ActionWidth) key.SetIcon(UiIcon.None);
                key.SetLabel(label);
                key.Layout();
            }

            Position(_accountEntry, 0, "Manage");
            Position(_settingsModel, 1, "Choose");
            Position(_serverEdit, 2, "Edit", half, half + _layout.Gap);
            Position(_serverReset, 2, "Reset", half);
            Position(_backend, 3, external ? "Use Scan" : "Use external");
            if (!external) return;
            Position(_editDetection, 4, "Edit", half, half + _layout.Gap);
            Position(_clearDetection, 4, "Clear", half);
        }

        // Only the preview is shortened. Info always has the full address and
        // transport diagnostics and sharing consent still names each destination.
        private static string SettingsPreview(string value, int limit)
        {
            if (string.IsNullOrEmpty(value)) return "Not set";
            value = value.Replace('\r', ' ').Replace('\n', ' ');
            if (value.StartsWith("https://", System.StringComparison.OrdinalIgnoreCase)) value = value.Substring(8);
            if (value.Length <= limit) return value;
            int cut = limit / 2, end = value.Length - limit + cut + 1;
            if (char.IsLowSurrogate(value[cut])) cut--;
            if (char.IsLowSurrogate(value[end])) end++;
            return value.Substring(0, cut) + "…" + value.Substring(end);
        }

        private void RefreshWristSettings(string withdrawal, string givenUp, string held, string problem)
        {
            bool connected = AskServer != null;
            bool signedIn = SignedInToPortal;
            bool idle = Phase == ScanCapture.Phase.Idle;
            _panel.Body.gameObject.SetActive(false);
            SetLabel(_accountEntry, signedIn ? "Manage" : "Sign in");
            _wristAccount.text = signedIn ? "Signed in" : "Signed out";
            _wristAccount.color = signedIn ? AuraWrist.Palette.Accent : ValueInk;
            _wristModel.text = connected ? SettingsPreview(AskSelectedModel ?? "Server default", 34) :
                !signedIn ? "Sign in first" : _findingServer ? "Connecting…" : "Check your server";
            _settingsModel.interactable = connected;
            _wristServer.text = _serverChangeWaits ? "Next scan" : _findingServer ? "Connecting…" :
                _clientServer.Status == EndpointStatus.NotConfigured ? "Add an address" :
                SettingsPreview(ServerShown(_clientServer, "Invalid address"), 36);
            _wristServer.color = !_clientServer.IsUsable || _health.Current == ScanServerHealth.State.Unreachable ||
                _health.Current == ScanServerHealth.State.Refused ? ScanStatusView.BusyColor : ValueInk;
            // Portal credentials never follow a manual address. While paired,
            // make the effect of both actions clear before taking input.
            SetLabel(_serverEdit, ClientFromAccount ? "Edit\nfallback" : "Edit");
            SetLabelUnlessAsking(_serverReset, ClientFromAccount ? "Reset\nfallback" : "Reset");
            // This page shows no notice: the row says what the second press does.
            if (_askedButton == _serverReset) _wristServer.text = "Remove the typed address?";
            _serverEdit.interactable = _serverReset.interactable = idle && _capture.CanSetClient;
            _wristTags.text = OnDetect ? "External" : _clientServer.IsUsable ? "Scan server" : "No server";
            _wristTags.color = _pinner.BackendUsable ? ValueInk : ScanStatusView.BusyColor;
            _wristDetector.text = problem != null ? "Set address" : OnDetect ? SettingsPreview(_pinner.BackendAddress, 34) : "";
            if (_askedButton == _clearDetection) _wristDetector.text = "Remove the typed address?";
            _wristDetector.color = problem != null ? ScanStatusView.BusyColor : ValueInk;
            _backend.interactable = _editDetection.interactable = _clearDetection.interactable = idle;
            // The account and current destination stay visible during a warning.
            // The Info page shows the full message even after a sign-out or restart.
            string issue = !string.IsNullOrEmpty(withdrawal) ? "Deletion pending" :
                !string.IsNullOrEmpty(givenUp) ? "Unsent scan" :
                !string.IsNullOrEmpty(held) ? "Held scans" :
                !string.IsNullOrEmpty(_buildProblem) ? "Check setup" : null;
            bool fallback = _notice == TypedAddressKeptNotice || _notice == TypedAddressClearedNotice;
            // A successfully changed address is already visible in its own row.
            bool applied = _notice == ServerSetNotice || _notice == ServerResetNotice ||
                           _notice == DetectorSetNotice || _notice == DetectorClearedNotice ||
                           _notice == ServerRemovedNotice || _askedButton != null;
            bool alert = issue != null || (!fallback && !applied && !string.IsNullOrEmpty(_notice));
            if (alert)
            {
                _wristAccount.color = ScanStatusView.BusyColor;
                _wristAccount.text = issue != null ? issue + " · See Info" : _wristAccount.text + " · See Info";
            }
            else if (fallback && ClientFromAccount)
                _wristAccount.text += _notice == TypedAddressKeptNotice ? " · Fallback saved" : " · Fallback reset";
            Tone(_settingsInfo, alert ? ButtonTone.Caution : ButtonTone.Normal);
        }
    }
}

using Companion.Capture;
using Companion.Core.Net;
using Companion.Core.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Apps.Scan
{
    public sealed partial class ScanApp
    {
        // The handheld panel has five touch rows. Keep their centres fixed through
        // login, model reloads, address changes and changes of the supporting hand.
        private RectTransform _settingsRows;
        private Text _wristAccount, _wristModel, _wristServer, _wristTags;
        private Button _settingsModel, _settingsInfo, _serverEdit, _serverReset;
        private float SettingsRowY(int row) => (4 - row) * (_layout.Button + _layout.Gap) + _layout.Button / 2;

        private void BuildWristSettings(UiTheme theme)
        {
            var rows = _settingsRows = new GameObject("Settings rows", typeof(RectTransform)).GetComponent<RectTransform>();
            rows.SetParent(_panel.Content, false);
            WorldUi.Stretch(rows, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            rows.gameObject.SetActive(false);
            var ink = AuraWrist.Palette;
            Text Row(int row, UiIcon icon, string label)
            {
                float y = SettingsRowY(row);
                var symbol = WorldUi.AddIcon(rows, label + " icon", icon, ink.Accent, 13);
                symbol.raycastTarget = false;
                WorldUi.Stretch(symbol.rectTransform, Vector2.zero, Vector2.zero,
                    new Vector2(1, y - 7), new Vector2(15, y + 7));
                if (row == 1) SetOrb(symbol);
                var rule = WorldUi.AddImage(rows, label + " separator", UiTheme.Hex(0x83c8be, .23f));
                rule.raycastTarget = false;
                WorldUi.Stretch(rule.rectTransform, Vector2.zero, Vector2.right,
                    new Vector2(0, y - 21), new Vector2(0, y - 20.55f));
                var title = WorldUi.AddText(rows, label, label, 11, ink.Body, TextAnchor.MiddleLeft, FontStyle.Bold);
                title.raycastTarget = false;
                WorldUi.Stretch(title.rectTransform, Vector2.zero, Vector2.right,
                    new Vector2(22, y), new Vector2(-110, y + 16));
                var value = WorldUi.AddText(rows, label + " value", "", 9, UiTheme.Hex(0xb5d2d5), TextAnchor.MiddleLeft);
                value.raycastTarget = value.supportRichText = false;
                value.resizeTextForBestFit = true;
                value.resizeTextMinSize = 8;
                value.resizeTextMaxSize = 9;
                WorldUi.Stretch(value.rectTransform, Vector2.zero, Vector2.right,
                    new Vector2(22, y - 17), new Vector2(-110, y));
                return value;
            }

            _wristAccount = Row(0, UiIcon.Account, "Companion account");
            _wristModel = Row(1, UiIcon.Tagging, "AI model");
            _wristServer = Row(2, UiIcon.Server, "Scan server");
            _wristTags = Row(3, UiIcon.Tag, "Object tags");

            var keys = _buttons[Mode.Settings];
            _serverEdit = keys.Find(k => k.name == "EditServer");
            _serverReset = keys.Find(k => k.name == "ResetServer");
            _settingsModel = Add(Mode.Settings, "SettingsModel", "Choose", UiIcon.None, ButtonTone.Normal, theme,
                0, 0, 1, () => { if (_mode == Mode.Settings && AskServer != null) OpenModels(); });
            _settingsModel.gameObject.AddComponent<AuraTouchAction>();
            _settingsInfo = Add(Mode.Settings, "SettingsInfo", "Info", UiIcon.Settings, ButtonTone.Normal, theme,
                0, 0, 1, () => Show(Mode.Connection));
            Add(Mode.Connection, "Back", "Back", UiIcon.Back, ButtonTone.Normal, theme, 0, 0, 3, () => Show(Mode.Settings));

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
            void Position(Button button, int row, string label, float width = 98, float right = 0)
            {
                float y = SettingsRowY(row), h = _layout.Button / 2;
                WorldUi.Stretch((RectTransform)button.transform, Vector2.right, Vector2.right,
                    new Vector2(-right - width, y - h), new Vector2(-right, y + h));
                var key = button.GetComponent<IconButton>();
                key.SetIcon(UiIcon.None);
                key.SetLabel(label);
                key.Layout();
            }

            Position(_accountEntry, 0, "Manage");
            Position(_settingsModel, 1, "Choose");
            Position(_serverEdit, 2, "Edit", 43, 55);
            Position(_serverReset, 2, "Reset", 43);
            if (external)
            {
                Position(_backend, 3, "Use Scan", 55, 110);
                Position(_editDetection, 3, "Edit", 43, 55);
                Position(_clearDetection, 3, "Clear", 43);
            }
            else Position(_backend, 3, "External server");
            _wristTags.rectTransform.offsetMax = new Vector2(external ? -177 : -110, SettingsRowY(3));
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

        private void RefreshWristSettings(string withdrawal, string givenUp, string problem)
        {
            bool connected = AskServer != null;
            bool signedIn = SignedInToPortal;
            bool idle = Phase == ScanCapture.Phase.Idle;
            _panel.Body.gameObject.SetActive(false);
            SetLabel(_accountEntry, signedIn ? "Manage" : "Sign in");
            _wristAccount.text = signedIn ? "Signed in" : "Signed out";
            _wristAccount.color = signedIn ? AuraWrist.Palette.Accent : AuraWrist.Palette.Body;
            _wristModel.text = connected ? SettingsPreview(AskSelectedModel ?? "Server default", 34) :
                !signedIn ? "Sign in to choose a model" : _findingServer ? "Connecting…" : "Check your server";
            _settingsModel.interactable = connected;
            _wristServer.text = _serverChangeWaits ? "Changes after this scan" : _findingServer ? "Connecting…" :
                _clientServer.Status == EndpointStatus.NotConfigured ? "Add an address" :
                SettingsPreview(ServerShown(_clientServer, "Invalid address"), 36);
            _wristServer.color = !_clientServer.IsUsable || _health.Current == ScanServerHealth.State.Unreachable ||
                _health.Current == ScanServerHealth.State.Refused ? ScanStatusView.BusyColor : UiTheme.Hex(0xb5d2d5);
            // Portal credentials never follow a manual address. While paired,
            // make the effect of both actions clear before taking input.
            SetLabel(_serverEdit, ClientFromAccount ? "Edit\nfallback" : "Edit");
            SetLabel(_serverReset, ClientFromAccount ? "Reset\nfallback" : "Reset");
            _serverEdit.interactable = _serverReset.interactable = idle && _capture.CanSetClient;
            _wristTags.text = !OnDetect ? (_clientServer.IsUsable ? "Scan server" : "Needs a scan server") : problem != null ? "Set address" :
                SettingsPreview(_pinner.BackendAddress, 17);
            _wristTags.color = problem != null ? ScanStatusView.BusyColor : UiTheme.Hex(0xb5d2d5);
            _backend.interactable = _editDetection.interactable = _clearDetection.interactable = idle;
            // The account and current destination stay visible during a warning.
            // The Info page shows the full message even after a sign-out or restart.
            string issue = !string.IsNullOrEmpty(withdrawal) ? "Deletion pending" :
                !string.IsNullOrEmpty(givenUp) ? "Unsent scan" :
                !string.IsNullOrEmpty(_buildProblem) ? "Check setup" : null;
            bool fallback = _notice == TypedAddressKeptNotice || _notice == TypedAddressClearedNotice;
            bool alert = issue != null || (!fallback && !string.IsNullOrEmpty(_notice));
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

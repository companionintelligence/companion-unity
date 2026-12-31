using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Companion.Capture;
using Companion.Core.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Apps.Scan
{
    /// Settings on a headset that sends nothing (the PICO 4 Pro and Steam Frame): how many scans are kept on it, also from
    /// before the app was started again, and the buttons that delete them. Withdraw on the main page knows only the scan of
    /// this run. The server's and the tagging service's settings are left out there, as nothing uses them.
    public sealed partial class ScanApp
    {
        /// Whether Settings is this page. Fixed when the panel is built.
        private bool _localSettings;
        private Button _deleteLatest, _deleteAllKept;
        private List<KeptScans.Kept> _kept;
        private float _keptReadAt;

        /// The scans kept on this device, newest first, without the one recording now. Read again every two seconds at most.
        private List<KeptScans.Kept> KeptNow(bool again = false)
        {
            if (_kept == null || again || Time.unscaledTime - _keptReadAt > 2f)
            {
                _kept = KeptScans.In(ScanFolders.Sessions, Phase == ScanCapture.Phase.Idle ? null : _capture.SessionId);
                _keptReadAt = Time.unscaledTime;
            }
            return _kept;
        }

        private static string Scans(int count) => count == 1 ? "1 scan" : count.ToString(CultureInfo.InvariantCulture) + " scans";

        private static string BeganShown(KeptScans.Kept scan) =>
            scan.BeganUtc is DateTime began ? began.ToLocalTime().ToString("d MMM, HH:mm", CultureInfo.InvariantCulture) : "at an unknown time";

        private void AddLocalSettings(UiTheme theme)
        {
            Add(Mode.Settings, "Back", "Back", UiIcon.Back, ButtonTone.Normal, theme, 0, 0, 3, () => Show(Mode.Main));
            _deleteLatest = Add(Mode.Settings, "DeleteLatest", "Delete latest", UiIcon.Delete, ButtonTone.Caution, _panel.Theme, 0, 1, 3, () => OnDeleteKept(false));
            _deleteAllKept = Add(Mode.Settings, "DeleteAllKept", "Delete all", UiIcon.Delete, ButtonTone.Caution, _panel.Theme, 0, 2, 3, () => OnDeleteKept(true));
            AddHelpButton(Mode.Settings, theme);
            AddAccountPage(theme);
            BuildCompanion(theme);
            // The row over them: the account, Place and the licences, a column each.
            PlaceInGrid((RectTransform)_accountEntry.transform, Mode.Settings, 1, 0, 3, 1);
            SetLabel(_accountEntry, "Account");
            AddPlaceEntry(Mode.Settings, 1, 1);
            AddLicencesEntry(Mode.Settings, 1, 2, theme);
        }

        private void RefreshLocalSettings()
        {
            List<KeptScans.Kept> kept = KeptNow();
            _panel.Title.text = "Settings";
            var sb = new StringBuilder();
            sb.AppendLine("Kept on this headset: " + (kept.Count == 0 ? "no scans" : Scans(kept.Count)));
            if (kept.Count == 1) sb.AppendLine("From: " + BeganShown(kept[0]));
            else if (kept.Count > 1) sb.AppendLine("Latest: " + BeganShown(kept[0]) + ". Oldest: " + BeganShown(kept[kept.Count - 1]));
            if (kept.Count > 0) sb.AppendLine("Nothing is sent, so there is no other copy. A scan stays here until you delete it.");
            else sb.AppendLine("Nothing is sent. Your scans stay here until you delete them.");
            if (_buildProblem != null) sb.AppendLine(_buildProblem);
            sb.AppendLine("Companion Account: " + AccountLine());
            if (!string.IsNullOrEmpty(_notice)) sb.AppendLine(_notice);
            _panel.Body.text = sb.ToString();
            _deleteLatest.interactable = _deleteAllKept.interactable = kept.Count > 0 && Phase == ScanCapture.Phase.Idle;
        }

        /// Deletes the latest kept scan, or all of them, on the second press. When other scans are kept by then than the first
        /// press asked about, it asks again.
        private void OnDeleteKept(bool all)
        {
            List<KeptScans.Kept> scans = KeptNow(again: true);
            if (Phase != ScanCapture.Phase.Idle || scans.Count == 0)
            {
                Refresh();
                return;
            }
            if (!all) scans = scans.GetRange(0, 1);
            string what = "This deletes " + (all && scans.Count > 1 ? "all " + Scans(scans.Count) + " kept on this headset, tags included."
                : "the scan from " + BeganShown(scans[0]) + " from this headset, tags included.") + " There is no other copy.";
            if (!AskTwice(all ? _deleteAllKept : _deleteLatest, string.Join("|", scans.ConvertAll(scan => scan.Id)), what)) return;

            int left = 0;
            foreach (KeptScans.Kept scan in scans)
            {
                // The capture still holds this run's last scan: its own deletion lets go of it too, so that Withdraw does not
                // go on offering a scan that is gone.
                if (scan.Id == _capture.WithdrawTarget) _capture.WithdrawConsent();
                if (!KeptScans.Delete(scan)) left++;
            }
            int deleted = scans.Count - left;
            KeptNow(again: true);
            _notice = left > 0 ? Scans(left) + " could not be deleted from this headset: try again"
                               : Scans(deleted) + (deleted == 1 ? " is" : " are") + " deleted from this headset";
            Refresh();
        }
    }
}

using Companion.Capture;
using Companion.Core.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Apps.Scan
{
    /// The summary above the wrist. The full delivery and server diagnostics live in Details.
    internal sealed class AuraWrist
    {
        internal static PanelStyle Style => new PanelStyle(1f, 11f, 35f, 7f, 7f, 11f, 13, 9, WorldUi.PixelsPerMm(PanelStyle.HandheldDistance),
            cornerRadius: 11f, titleIcon: 13f, readingDistance: PanelStyle.HandheldDistance);
        internal static UiTheme Palette => new UiTheme(UiTheme.Hex(0x041620), UiTheme.Additive.Frame, UiTheme.Sage,
            UiTheme.Hex(0xe8f2f4), UiTheme.Hex(0x74e6cd), UiTheme.Hex(0x0c323c), UiTheme.Hex(0xe8f2f4));

        private readonly GameObject _root;
        private readonly Text _guide, _photos, _room, _tags, _mapNote;
        private readonly Image _pin;
        private readonly Image[] _trail = new Image[42];
        private int _lastCount = -1, _epoch, _pathStart;
        private string _session;
        private readonly GameObject _sharing;
        private readonly Text[] _bullets = new Text[6];
        private static readonly UiIcon[] BulletIcons = {
            UiIcon.Keyframes, UiIcon.Room, UiIcon.Settings, UiIcon.Withdraw, UiIcon.Server, UiIcon.Detect
        };
        private float _radius = 0.5f;
        private readonly Button _settings, _details;
        private readonly float _side, _gap;

        public AuraWrist(WorldPanel panel, float bottom, float gap, Button start, Button stop, params Button[] controls)
        {
            float side = bottom - gap;
            _settings = controls[0];
            _details = controls[1];
            _side = side;
            _gap = gap;
            foreach (var action in new[] { start, stop })
            {
                WorldUi.Stretch((RectTransform)action.transform, Vector2.zero, Vector2.zero, Vector2.zero, new Vector2(side, side));
                var visual = action.GetComponent<IconButton>();
                visual.SetStackedIconSize(29f);
                visual.SetStacked(true);
                visual.Layout();
            }
            for (int i = 0; i < controls.Length; i++)
            {
                float left = side + gap, split = (left + gap) / 2f;
                float height = (side - gap) / 2f;
                float y = i < 2 ? height + gap : 0f;
                bool first = i % 2 == 0;
                WorldUi.Stretch((RectTransform)controls[i].transform, new Vector2(first ? 0 : 0.5f, 0), new Vector2(first ? 0.5f : 1, 0),
                    new Vector2(first ? left : split, y), new Vector2(first ? split - gap : 0, y + height));
                controls[i].GetComponent<IconButton>().Layout();
            }

            _sharing = new GameObject("Sharing summary", typeof(RectTransform));
            var summary = (RectTransform)_sharing.transform;
            summary.SetParent(panel.Content, false);
            WorldUi.Stretch(summary, Vector2.zero, Vector2.one, new Vector2(0, 45), new Vector2(0, -4));
            for (int i = 0; i < _bullets.Length; i++)
            {
                var line = new GameObject("Sharing point " + (i + 1), typeof(RectTransform));
                line.transform.SetParent(summary, false);
                var icon = WorldUi.AddIcon(line.transform, "Symbol", BulletIcons[i], Palette.Accent, 13);
                WorldUi.Stretch(icon.rectTransform, new Vector2(0, 0.5f), new Vector2(0, 0.5f),
                    new Vector2(0, -6.5f), new Vector2(13, 6.5f));
                var text = WorldUi.AddText(line.transform, "Point", "", 10, i >= 4 ? Palette.Accent : Palette.Body,
                    TextAnchor.MiddleLeft, i >= 4 ? FontStyle.Bold : FontStyle.Normal);
                WorldUi.Stretch(text.rectTransform, Vector2.zero, Vector2.one, new Vector2(21, 0), Vector2.zero);
                text.lineSpacing = 1.13f;
                _bullets[i] = text;
            }
            HideSharing();
            _root = new GameObject("Walk summary", typeof(RectTransform));
            var root = (RectTransform)_root.transform;
            root.SetParent(panel.Content, false);
            WorldUi.Stretch(root, Vector2.zero, Vector2.one, new Vector2(0, bottom), new Vector2(0, -7));
            var map = WorldUi.AddImage(root, "Walk path", UiTheme.Hex(0x0c343e));
            map.raycastTarget = false;
            WorldUi.MakeRounded(map, 7f);
            ScanSurface.Inset(map);
            WorldUi.Stretch(map.rectTransform, Vector2.zero, Vector2.up, Vector2.zero, new Vector2(102, 0));
            for (int i = -3; i <= 3; i++)
                for (int j = -5; j <= 5; j++) Dot(map.transform, "Grid", 1.2f, UiTheme.Hex(0x396b71), i * 12, j * 12 + 6);
            for (int i = 0; i < _trail.Length; i++)
            {
                _trail[i] = Dot(map.transform, "Path", 3.6f, Palette.Accent, 0, 0);
                _trail[i].enabled = false;
            }
            _pin = Dot(map.transform, "Current position", 9f, Palette.Accent, 0, 6);
            _pin.enabled = false;
            _mapNote = WorldUi.AddText(map.transform, "Path legend", "", 9, UiTheme.Sage, TextAnchor.MiddleCenter);
            WorldUi.Stretch(_mapNote.rectTransform, Vector2.zero, Vector2.right, new Vector2(0, 2), new Vector2(0, 17));
            _guide = WorldUi.AddText(root, "Next step", "", 11, UiTheme.Hex(0x65e0c6), TextAnchor.UpperLeft, FontStyle.Bold);
            _guide.lineSpacing = 1.16f;
            WorldUi.Stretch(_guide.rectTransform, Vector2.zero, Vector2.one, new Vector2(113, 96), Vector2.zero);
            _photos = Row(root, "Photos", UiIcon.Upload, 68);
            _room = Row(root, "Room", UiIcon.Room, 34);
            _tags = Row(root, "Tags", UiIcon.Tagging, 0);
        }

        // Match the native Quest controls. The square on the left and both rows
        // share their outer edges. Never shrink the physical gap between targets.
        public void SetQuickAsk(Button ask, bool available)
        {
            int count = available ? 3 : 2;
            float y = (_side + _gap) * 0.5f;
            for (int column = 0; column < count; column++)
            {
                var button = column == 0 ? _settings : column == 1 ? _details : ask;
                // Give "Settings" the space that the shorter "Ask" label frees.
                // Both dividers move together, preserving the 12 mm touch gaps.
                float from = (float)column / count, to = (float)(column + 1) / count;
                float shift = available ? 9f : 0f;
                WorldUi.Stretch((RectTransform)button.transform, new Vector2(from, 0), new Vector2(to, 0),
                    new Vector2(_gap + (1 - from) * _side + (column == 0 ? 0 : shift), y),
                    new Vector2((1 - to) * _side + (column == count - 1 ? 0 : shift), _side));
                button.GetComponent<IconButton>().Layout();
            }
        }

        public void SetRecordingActions(Button tag, Button sync, Button detect, bool recording)
        {
            // Stack icons on the narrower recording row so Add tag and the Detect state stay on one line.
            int count = recording ? 3 : 2;
            for (int i = 0; i < count; i++)
            {
                var button = i == 0 ? tag : i == count - 1 ? detect : sync;
                float from = (float)i / count, to = (float)(i + 1) / count;
                WorldUi.Stretch((RectTransform)button.transform, new Vector2(from, 0), new Vector2(to, 0),
                    new Vector2(_gap + (1 - from) * _side, 0),
                    new Vector2((1 - to) * _side, (_side - _gap) * 0.5f));
                var visual = button.GetComponent<IconButton>();
                visual.SetStacked(recording);
                visual.Layout();
            }
        }

        private static Image Dot(Transform parent, string name, float side, Color tint, float x, float y)
        {
            var dot = WorldUi.AddImage(parent, name, tint);
            dot.raycastTarget = false;
            WorldUi.MakeRounded(dot, side * 0.5f);
            var r = dot.rectTransform;
            r.anchorMin = r.anchorMax = new Vector2(0.5f, 0.5f);
            r.sizeDelta = new Vector2(side, side);
            r.anchoredPosition = new Vector2(x, y);
            return dot;
        }

        private static Text Row(Transform parent, string name, UiIcon symbol, float y)
        {
            Image icon = WorldUi.AddIcon(parent, name + " icon", symbol, Palette.Accent, 11f);
            WorldUi.Stretch(icon.rectTransform, Vector2.zero, Vector2.zero, new Vector2(113, y + 7), new Vector2(124, y + 18));
            var value = WorldUi.AddText(parent, name, "", 10, Palette.Body, TextAnchor.MiddleLeft);
            WorldUi.Stretch(value.rectTransform, Vector2.zero, Vector2.right, new Vector2(130, y), new Vector2(0, y + 25));
            return value;
        }

        public void Show(bool visible) => _root.SetActive(visible);
        public void HideSharing() => _sharing.SetActive(false);

        public void Sharing(string server, string detector)
        {
            _sharing.SetActive(true);
            _bullets[0].text = "Photos upload as you scan. They can show people, screens and papers.";
            _bullets[1].text = "Your position, room surfaces and available depth help build the 3D map.";
            _bullets[2].text = "Device details include model, software, battery and temperature.";
            _bullets[3].text = detector == null
                ? "Details → Withdraw stops uploads and deletes this scan on the server. Earlier scans stay."
                : "Withdraw stops uploads and deletes this scan. It cannot erase copies at the detector.";
            _bullets[4].text = "Scan server  " + server;
            _bullets[5].text = detector == null ? "" : "Photos also go to  " + detector;
            int count = detector == null ? 5 : 6;
            for (int i = 0; i < _bullets.Length; i++)
            {
                var row = (RectTransform)_bullets[i].transform.parent;
                row.gameObject.SetActive(i < count);
                if (i >= count) continue;
                WorldUi.Stretch(row, new Vector2(0, 1f - (i + 1f) / count), new Vector2(1, 1f - (float)i / count),
                    Vector2.zero, Vector2.zero);
                _bullets[i].fontSize = count == 6 ? 9 : 10;
                _bullets[i].resizeTextForBestFit = i >= 4;
                _bullets[i].resizeTextMaxSize = _bullets[i].fontSize;
                _bullets[i].resizeTextMinSize = 7;
            }
        }

        public void Refresh(ScanCapture scan, ScanCapture.Phase phase, ScanStatusView status, int planes,
                            int tags, bool detect, string notice, bool configured, bool reachable, bool savedForAsk, string depthCue = null)
        {
            var gate = scan.Gate;
            int waiting = Mathf.Max(gate?.Waiting ?? 0, scan.WaitingKeyframes);
            int sent = gate?.Sent ?? 0;
            int lost = (gate?.Failed ?? 0) - (gate?.Waiting ?? 0);
            bool recording = phase == ScanCapture.Phase.Recording;
            bool offline = status.Tone(ScanStatusView.Server) == StatusTone.Bad;
            bool queued = waiting > 0;
            _photos.text = lost > 0 ? $"{sent} sent · {lost} missed" : queued ? $"{sent} sent · {waiting} queued" :
                sent > 0 ? $"{sent} photos sent" : recording ? "Waiting for a photo" : "No photos sent";
            _photos.color = lost > 0 ? ScanStatusView.BadColor : queued ? ScanStatusView.BusyColor : Palette.Body;
            _room.text = status.Tone(ScanStatusView.Room) == StatusTone.Bad ? "Allow room access" :
                planes == 0 ? "No surfaces yet" : planes == 1 ? "1 surface" : $"{planes} surfaces";
            _tags.text = (tags == 1 ? "1 tag" : $"{tags} tags") + (!detect ? " · manual" :
                status.Tone(ScanStatusView.Tagging) == StatusTone.Bad ? " · check Details" :
                status.Tone(ScanStatusView.Tagging) == StatusTone.Busy ? " · identifying" : "");
            _guide.color = offline || queued || lost > 0 ? ScanStatusView.BusyColor : UiTheme.Hex(0x65e0c6);
            _guide.text = scan.AwaitingPermission != null || status.Tone(ScanStatusView.Room) == StatusTone.Busy
                ? "Check the permission prompt on the puck."
                : phase == ScanCapture.Phase.Idle && scan.Status == ScanCapture.CameraRefusedStatus ? "Allow camera in puck settings."
                : phase == ScanCapture.Phase.Idle && scan.Status?.StartsWith(ScanCapture.CameraUnansweredStatus, System.StringComparison.Ordinal) == true
                ? "Tap Start to retry camera access."
                : phase == ScanCapture.Phase.Idle && notice?.StartsWith(ScanApp.RoomUnansweredNotice, System.StringComparison.Ordinal) == true
                ? "Tap Start to retry room access."
                : phase == ScanCapture.Phase.Withdrawing ? "Removing this scan."
                : scan.HeldForSignIn || scan.ResaveAwaitsSignIn || (!string.IsNullOrEmpty(notice) && notice.IndexOf("sign in", System.StringComparison.OrdinalIgnoreCase) >= 0) ? "Sign in from Settings."
                : phase == ScanCapture.Phase.Finalizing || scan.IsResaving ? "Saving your walk. Keep Scan open."
                : queued && scan.IsSendingKept ? "Retrying upload. Keep Scan open."
                : !offline && !recording && (scan.LastFinalizeFailed || status.BadgeTone == StatusTone.Bad) ? "Save incomplete. Check Details."
                : !configured ? "Choose a server in Settings."
                : queued && offline ? "Photos kept here. Reconnect to send."
                : queued ? "Photos queued here. Keep Scan open."
                : lost > 0 ? "Some photos failed. Check Details."
                : offline ? "Reconnect to the server in Settings."
                : recording && status.Tone(ScanStatusView.Frames) == StatusTone.Bad ? "Check camera access on the puck."
                : recording && !string.IsNullOrEmpty(depthCue) ? depthCue
                : recording && planes == 0 ? "Look down at the floor, then up."
                : recording ? "Move slowly. Keep each view connected."
                : phase != ScanCapture.Phase.Idle ? "Hold still while Scan connects."
                : savedForAsk ? "Walk saved. Tap Ask about this room."
                : !string.IsNullOrEmpty(notice) ? (notice.Length <= 46 ? notice : "Check Details for the latest update.")
                : status.Badge == "SAVED" ? "Walk saved. Review tags before starting."
                : reachable && scan.HeldUploads != null ? "Ready to scan. Held scans: see Settings."
                : reachable ? "Ready to scan. Point and pinch Start."
                : "Point and pinch Start to scan.";
            Plot(scan, gate?.Epoch ?? 0);
        }

        // Top-down path of tracked samples. Never draw guessed walls or connect two tracking epochs.
        private void Plot(ScanCapture scan, int epoch)
        {
            var path = scan.CameraPath;
            int n = path.Count;
            if (_session != scan.SessionId || n < _lastCount || _epoch != epoch)
            {
                _pathStart = epoch == 0 ? 0 : n;
                _session = scan.SessionId;
                _radius = 0.5f;
                _lastCount = -1;
            }
            if (_lastCount == n) return;
            _epoch = epoch;
            _lastCount = n;
            n -= _pathStart;
            bool show = n > 0;
            _pin.enabled = show;
            _mapNote.text = !show ? (epoch != 0 ? "Tracking reset" : "Walk path") : "Your path";
            if (!show)
            {
                foreach (var dot in _trail) dot.enabled = false;
                _radius = 0.5f;
                return;
            }
            var origin = path[_pathStart];
            // Scale the two axes equally. The taller grid can show more forward travel.
            int total = Mathf.Min(n, _trail.Length);
            for (int i = 0; i < total; i++)
            {
                var step = path[_pathStart + i * (n - 1) / Mathf.Max(1, total - 1)];
                _radius = Mathf.Max(_radius, Mathf.Max(Mathf.Abs(step.X - origin.X), Mathf.Abs(step.Z - origin.Z) * (36f / 60f)));
            }
            for (int i = 0; i < _trail.Length; i++)
            {
                Image dot = _trail[i];
                dot.enabled = i < total;
                if (!dot.enabled) continue;
                var step = path[_pathStart + i * (n - 1) / Mathf.Max(1, total - 1)];
                dot.rectTransform.anchoredPosition = new Vector2(36 * (step.X - origin.X) / _radius, 6 + 36 * (step.Z - origin.Z) / _radius);
            }
            _pin.rectTransform.anchoredPosition = _trail[total - 1].rectTransform.anchoredPosition;
        }
    }
}

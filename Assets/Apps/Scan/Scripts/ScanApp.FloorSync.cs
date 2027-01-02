using Companion.Core.UI;
using Companion.Core.XR;
using Companion.Perception.Scene;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

namespace Companion.Apps.Scan
{
    public sealed partial class ScanApp
    {
        private Button _sync, _syncBack, _syncUndo, _syncRetake;
        private bool _recordingRow, _syncLost;
        private XRRayInteractor _armedFloorRay;
        private string _floorHint;
        private int _shownMarks;
        private Material _floorInk;
        private LineRenderer _floorAim, _firstMark, _secondMark, _floorArrow;

        private void BuildFloorSync(UiTheme theme)
        {
            _sync = Add(Mode.Main, "FloorSync", "Sync", UiIcon.Pin, ButtonTone.Normal, theme, HasQuestToolsRow ? 2 : 0, HasQuestToolsRow ? 2 : 1, 3, () =>
            {
                if (Recording && _mode == Mode.Main) Show(Mode.FloorSync);
            });
            _sync.gameObject.AddComponent<AuraTouchAction>();
            _syncBack = Add(Mode.FloorSync, "Back", "Back", UiIcon.Back, ButtonTone.Normal, theme, 0, 0, 4, () => Show(Mode.Main));
            _syncUndo = Add(Mode.FloorSync, "UndoPoint", "Undo", UiIcon.Back, ButtonTone.Normal, theme, 0, 1, 4, () =>
            {
                _pinner.UndoFloorSync();
                _shownMarks = 0; // A deliberate undo does not mean tracking was lost.
                ClearFloorAim();
                Refresh();
            });
            _syncRetake = Add(Mode.FloorSync, "RetakePoints", "Retake", UiIcon.Reset, ButtonTone.Normal, theme, 0, 2, 4, () =>
            {
                _pinner.ResetFloorSync();
                _shownMarks = 0;
                ClearFloorAim();
                Refresh();
            });
            Add(Mode.FloorSync, "SyncStop", "Stop", UiIcon.Stop, ButtonTone.Danger, theme, 0, 3, 4, () =>
            {
                if (!Recording || _mode != Mode.FloorSync) return;
                Show(Mode.Main);
                OnStop();
            });
        }

        private void LayoutFloorSync(bool recording)
        {
            _sync.gameObject.SetActive(recording);
            if (_recordingRow != recording)
            {
                _wrist?.SetRecordingActions(_addTag, _sync, _detect, recording);
                _recordingRow = recording;
            }
            if (!recording) { _syncLost = false; _shownMarks = 0; return; }
            ObserveFloorMarks();
            SyncLabel(_sync, _shownMarks == 2, UiIcon.Pin,
                _syncLost ? "Re-sync" : _shownMarks == 2 ? "Sync 2/2" : _shownMarks == 1 ? "Sync 1/2" : "Sync");
            if (_syncLost)
            {
                var visual = _sync.GetComponent<IconButton>();
                visual.Label.color = visual.Icon.color = ScanStatusView.BusyColor;
            }
        }

        private void ObserveFloorMarks()
        {
            int current = _pinner.FloorSyncCount;
            if (current > 0) _syncLost = false;
            else if (_shownMarks > 0) _syncLost = true;
            _shownMarks = current;
        }

        private static void SyncLabel(Button button, bool done, UiIcon icon, string label)
        {
            var visual = button.GetComponent<IconButton>();
            visual.SetIcon(done ? UiIcon.Check : icon);
            visual.SetLabel(label);
            visual.Label.color = visual.Icon.color = done ? AuraWrist.Palette.Accent : AuraWrist.Palette.Body;
        }

        private void RefreshFloorSync()
        {
            if (!Recording) { Show(Mode.Main); return; }
            _panel.Title.text = "Floor sync";
            _panel.Body.gameObject.SetActive(false);
            ObserveFloorMarks();
            bool done = _shownMarks == 2;
            _syncUndo.interactable = _syncRetake.interactable = _shownMarks > 0;
            SyncLabel(_syncBack, done, UiIcon.Back, done ? "Done" : "Back");
            string distance = null;
            if (done && _pinner.TryGetFloorSyncPoint(0, out var a) && _pinner.TryGetFloorSyncPoint(1, out var b))
                distance = $"{Vector3.Distance(a, b):0.00} m apart";
            _steps.Present(ButtonsTop(Mode.FloorSync), _shownMarks + 1, done ? UiIcon.Check : UiIcon.Pin,
                done ? "2 OF 2   /   READY" : _shownMarks == 0 ? "1 OF 2   /   START" : "2 OF 2   /   DIRECTION",
                done ? "Both points set" : _shownMarks == 0 ? "Aim at a floor landmark" : "Aim at a second landmark",
                done ? distance : _floorHint ?? "Point at the measured floor.",
                done ? "Stop to save with this scan. Repeat the same points in the same order on the other device."
                     : _syncLost ? "The tracked floor changed. Mark both points again before saving."
                     : _shownMarks == 0 ? "Choose a spot you can find again. Pinch or pull the trigger when the ring turns mint."
                     : "Leave at least 60 cm between points. Pinch or pull the trigger again. One point alone won’t sync.");
        }

        private void ClearFloorAim()
        {
            _floorHint = null;
            _armedFloorRay = null;
            if (_floorAim != null) _floorAim.enabled = false;
        }

        private void CloseFloorSync()
        {
            ClearFloorAim();
            if (_firstMark == null) return;
            _firstMark.enabled = _secondMark.enabled = _floorArrow.enabled = false;
        }

        // A button-free gap between controls is still menu glass. Reject both UI ray hits
        // and the panel's full rectangle, including while a finger is reaching for it.
        private bool FloorRayBlocked(XRRayInteractor source, Ray ray)
        {
            if (source.hasSelection || (source.TryGetCurrentUIRaycastResult(out var ui) && ui.gameObject != null)) return true;
            if (!_panel.ContentVisible) return false;
            if (_anchor.PokeNearPanel()) return true;
            var rect = (RectTransform)_panel.transform;
            var face = new Plane(rect.forward, rect.position);
            return face.Raycast(ray, out float t) && rect.rect.Contains(rect.InverseTransformPoint(ray.GetPoint(t)));
        }

        private void UpdateFloorSync()
        {
            if (!Recording) { Show(Mode.Main); return; }
            int count = _pinner.FloorSyncCount;
            if (_shownMarks != count)
            {
                ClearFloorAim();
                RefreshFloorSync();
            }
            DrawFloorPoints(count);
            if (count == 2) { ClearFloorAim(); return; }

            bool left = _anchor.Hand == PanelHand.Right;
            if (_anchor.Pinned && !_rig.IsHandTracked(left)) left = !left;
            XRRayInteractor source = _rig.Ray(left);
            bool tracked = _anchor.Shown && source != null && source.isActiveAndEnabled && _rig.IsHandTracked(left);
            Ray ray = tracked ? RayOf(source) : default;
            string hint = tracked ? "Aim away from the menu." : "Raise your pointing hand.";
            Vector3 hit = default;
            bool measured = tracked && !FloorRayBlocked(source, ray) && _pinner.TryGetFloorSyncHit(ray, out hit, out hint);
            bool valid = measured && (count == 0 || (_pinner.TryGetFloorSyncPoint(0, out var first) &&
                         Vector3.Distance(hit, first) >= MeasuredFloorSync.MinimumDistance));
            if (measured)
            {
                hint = valid ? "Pinch or pull the trigger." : "Aim at least 60 cm from point 1.";
                Ring(_floorAim, hit, valid ? AuraWrist.Palette.Accent : ScanStatusView.BusyColor);
            }
            else if (_floorAim != null) _floorAim.enabled = false;

            // Require an open hand on a valid target before each new press. Holding an
            // input across a UI boundary, tracking loss or wrist swap never places a mark.
            bool pressed = tracked && (source.selectInput.ReadIsPerformed() || source.uiPressInput.ReadIsPerformed());
            if (valid && _armedFloorRay == source && pressed &&
                (source.selectInput.ReadWasPerformedThisFrame() || source.uiPressInput.ReadWasPerformedThisFrame()))
            {
                ClearFloorAim();
                if (!_pinner.TryMarkFloorSync(ray, out _floorHint)) { RefreshFloorSync(); return; }
                DrawFloorPoints(_pinner.FloorSyncCount);
                RefreshFloorSync();
                return;
            }
            _armedFloorRay = valid && !pressed ? source : null;
            if (_floorHint == hint) return;
            _floorHint = hint;
            RefreshFloorSync();
        }

        private bool PrepareMarkerInk()
        {
            if (_floorInk == null)
            {
                _floorInk = FaintFill("Floor sync", 1f);
                if (_floorInk == null) return false;
                _floorInk.color = Color.white;
            }
            return true;
        }

        private void DrawFloorPoints(int count)
        {
            if (!PrepareMarkerInk()) return;
            if (_floorAim == null)
            {
                _floorAim = FloorLine("Floor target", true);
                _firstMark = FloorLine("Sync origin", true);
                _secondMark = FloorLine("Sync direction", true);
                _floorArrow = FloorLine("Sync axis", false);
            }
            Vector3 a = default, b = default;
            _firstMark.enabled = count > 0 && _pinner.TryGetFloorSyncPoint(0, out a);
            _secondMark.enabled = count == 2 && _pinner.TryGetFloorSyncPoint(1, out b);
            _floorArrow.enabled = _firstMark.enabled && _secondMark.enabled;
            if (_firstMark.enabled) Ring(_firstMark, a, UiTheme.Sage);
            if (!_floorArrow.enabled) return;
            Ring(_secondMark, b, AuraWrist.Palette.Accent);
            Vector3 direction = (b - a).normalized;
            Vector3 wing = Vector3.Cross(Vector3.up, direction) * 0.05f;
            Vector3 tip = _secondMark.transform.position;
            _floorArrow.SetPosition(0, _firstMark.transform.position);
            _floorArrow.SetPosition(1, tip);
            _floorArrow.SetPosition(2, tip - direction * 0.1f + wing);
            _floorArrow.SetPosition(3, tip);
            _floorArrow.SetPosition(4, tip - direction * 0.1f - wing);
        }

        private LineRenderer FloorLine(string label, bool loop)
        {
            var line = new GameObject(label).AddComponent<LineRenderer>();
            line.transform.SetParent(transform, false);
            line.sharedMaterial = _floorInk;
            line.startColor = line.endColor = AuraWrist.Palette.Accent;
            line.startWidth = line.endWidth = 0.008f;
            line.enabled = false;
            line.loop = loop;
            line.useWorldSpace = !loop;
            line.positionCount = loop ? 32 : 5;
            if (loop)
                for (int i = 0; i < line.positionCount; i++)
                {
                    float angle = i * 2f * Mathf.PI / line.positionCount;
                    line.SetPosition(i, new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)) * 0.066f);
                }
            return line;
        }

        private static void Ring(LineRenderer line, Vector3 point, Color color)
        {
            if (line == null) return;
            line.transform.position = point + Vector3.up * 0.012f;
            line.startColor = line.endColor = color;
            line.enabled = true;
        }
    }
}

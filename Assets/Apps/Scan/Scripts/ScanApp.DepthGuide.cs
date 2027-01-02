using Companion.Capture;
using UnityEngine;

namespace Companion.Apps.Scan
{
    public sealed partial class ScanApp
    {
        private readonly ScanDepthGuide _depthGuide = new ScanDepthGuide();
        private LineRenderer _depthMarker;

        private void InspectDepth(KeyframeDepthRecord depth, ushort[] mm, int sequence, int epoch)
        {
            if (!Recording || (_wrist == null && !HasQuestToolsRow) || _scene == null) return;
            _depthGuide.Observe(_scene.Graph, _capture.SessionId, epoch, sequence, depth, mm, Time.unscaledTime);
        }

        private void UpdateDepthMarker()
        {
            if (_capture == null) return;
            _depthGuide.Tick(Recording ? _capture.SessionId : null, _capture.Gate?.Epoch ?? -1,
                             _capture.HasCurrentTracking, Time.unscaledTime);
            if (_depthGuide.Cue != null) _depthGuide.CheckMap(_scene?.Graph);
            if (_mode != Mode.Main || _depthGuide.Cue == null || _capture.WaitingKeyframes > 0)
            {
                if (_depthMarker != null) _depthMarker.enabled = false;
                return;
            }
            if (_depthMarker == null)
            {
                if (!PrepareMarkerInk()) return;
                _depthMarker = FloorLine("Depth review", true);
            }
            var p = _depthGuide.Point;
            var n = _depthGuide.Normal;
            var normal = new Vector3((float)n.X, (float)n.Y, -(float)n.Z);
            _depthMarker.transform.position = new Vector3((float)p.X, (float)p.Y, -(float)p.Z) + normal * .012f;
            _depthMarker.transform.rotation = Quaternion.FromToRotation(Vector3.up, normal);
            _depthMarker.startColor = _depthMarker.endColor = _depthGuide.Verified ?
                AuraWrist.Palette.Accent : new Color(1f, .76f, .29f);
            _depthMarker.enabled = true;
        }
    }
}

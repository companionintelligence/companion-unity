using System;
using System.Collections.Generic;
using Companion.Core.UI;
using Companion.Geo.Unity;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Apps.Compass
{
    /// Bearing and elevation are directions, not navigable places. Keep these out of the place feed and history.
    internal sealed class LayerLabels : IDisposable
    {
        private readonly Camera _camera;
        private readonly GeoSession _session;
        private readonly List<(Canvas canvas, Text text)> _pool = new List<(Canvas, Text)>();
        private readonly List<Vector3> _occupied = new List<Vector3>();
        private int _used;
        private const float Distance = 2.2f;

        internal LayerLabels(Camera camera, GeoSession session)
        {
            _camera = camera;
            _session = session;
        }

        internal static Vector3 LocalDirection(double azimuth, double elevation, double yaw) =>
            Quaternion.Euler((float)-elevation, (float)(azimuth - yaw), 0) * Vector3.forward;

        private void Place(string label, Vector3 direction, Color color)
        {
            if (_pool.Count <= _used)
            {
                var root = WorldUi.CreateCanvas("Compass layer", new Vector2(355, 72), _camera, _session.transform, 1.4f);
                foreach (var ray in root.GetComponents<UnityEngine.EventSystems.BaseRaycaster>()) ray.enabled = false;
                var background = WorldUi.AddImage(root.transform, "Backdrop", new Color(.02f, .11f, .13f, .93f));
                background.raycastTarget = false;
                WorldUi.MakeRounded(background, 24);
                var text = WorldUi.AddText(root.transform, "Name", "", 38, color, TextAnchor.MiddleCenter, FontStyle.Bold);
                text.supportRichText = false;
                text.raycastTarget = false;
                text.resizeTextForBestFit = true;
                text.resizeTextMinSize = 23;
                text.resizeTextMaxSize = 38;
                WorldUi.Stretch(text.rectTransform, Vector2.zero, Vector2.one, new Vector2(10, 2), new Vector2(-10, -2));
                _pool.Add((root, text));
            }
            var pin = _pool[_used++];
            if (pin.text.text != label) pin.text.text = label;
            pin.text.color = color;
            pin.canvas.transform.SetPositionAndRotation(_camera.transform.position + direction * Distance,
                Quaternion.LookRotation(direction, _camera.transform.up));
            if (!pin.canvas.gameObject.activeSelf) pin.canvas.gameObject.SetActive(true);
            _occupied.Add(direction);
        }

        internal void Draw(IReadOnlyList<LayerTarget> targets, IEnumerable<PlaceLabel> places, string weather)
        {
            if (!_camera || !_session || !_session.Estimate.IsPlaced) { Hide(); return; }
            _occupied.Clear();
            _used = 0;
            Transform viewer = _camera.transform;
            if (weather != null) Place(weather, (viewer.forward + viewer.up * .38f).normalized, Color.white);
            foreach (var place in places)
                if (place && place.Card && place.Card.gameObject.activeInHierarchy)
                    _occupied.Add((place.Card.position - viewer.position).normalized);
            foreach (var target in targets)
            {
                if (_used >= 16) break;
                var local = LocalDirection(target.Azimuth, target.Elevation, _session.Estimate.YawDeg);
                var dir = _session.trackingSpace ? _session.trackingSpace.TransformDirection(local) : local;
                if (Vector3.Dot(dir, viewer.forward) < .4f) continue;
                bool overlaps = false;
                foreach (var used in _occupied)
                {
                    // About 11 degrees across by 3 degrees tall. Existing place cards always win.
                    var delta = dir - used;
                    if (Vector3.Dot(used, dir) > .96f && Math.Abs(Vector3.Dot(viewer.right, delta)) < .195f &&
                        Math.Abs(Vector3.Dot(viewer.up, delta)) < .059f) { overlaps = true; break; }
                }
                if (overlaps) continue;
                Place(target.Name, dir, target.Kind <= LayerKind.Satellites ? new Color(1f, .84f, .42f) : new Color(.45f, 1f, .9f));
            }
            HideUnused();
        }

        private void HideUnused()
        {
            for (int i = _used; i < _pool.Count; i++)
                if (_pool[i].canvas && _pool[i].canvas.gameObject.activeSelf) _pool[i].canvas.gameObject.SetActive(false);
        }

        internal void Hide() { _used = 0; HideUnused(); }

        public void Dispose()
        {
            foreach (var pin in _pool)
                if (pin.canvas) UnityEngine.Object.Destroy(pin.canvas.gameObject);
            _pool.Clear();
        }
    }
}

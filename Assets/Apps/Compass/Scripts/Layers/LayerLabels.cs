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
        private sealed class Pin
        {
            public Canvas Canvas;
            public Text Text;
            public Button Button;
            public string Id;
            public string ShortName, Title;
            public long Metres;
            public string Key;
        }
        private readonly Action<string> _select;
        private readonly List<Pin> _pool = new List<Pin>();
        private readonly List<Canvas> _trail = new List<Canvas>();
        private static readonly Color Mint = new Color(.45f, 1f, .9f);
        private static readonly Color Gold = new Color(1f, .84f, .42f);
        private static readonly Color Dark = new Color(.02f, .11f, .13f, .93f);
        private string _description;
        private LayerTarget? _previous;
        private readonly List<Vector3> _occupied = new List<Vector3>();
        private int _used;
        private string _sky;
        internal static Color Ink(LayerKind kind) => kind switch
        {
            LayerKind.Aircraft => UiTheme.Hex(0xffad78),
            LayerKind.Buses => UiTheme.Hex(0x75e5a0),
            LayerKind.Trains => UiTheme.Hex(0x78c6ff),
            LayerKind.Satellites => UiTheme.Hex(0xd6afff),
            LayerKind.Planets => Gold,
            _ => UiTheme.Hex(0xeff7ff)
        };

        private void Pick(string id)
        {
            if (id == null) return;
            if (id.StartsWith("sky/", StringComparison.Ordinal))
            {
                _sky = _sky == id ? null : id;
                return;
            }
            _sky = null;
            _select(id);
        }
        private const float Distance = 2.2f;

        internal LayerLabels(Camera camera, GeoSession session, Action<string> select)
        {
            _select = select;
            _camera = camera;
            _session = session;
        }

        internal static Vector3 LocalDirection(double azimuth, double elevation, double yaw) =>
            Quaternion.Euler((float)-elevation, (float)(azimuth - yaw), 0) * Vector3.forward;

        private void Place(string label, Vector3 direction, Color color, string id = null, bool selected = false, bool card = false)
        {
            if (_pool.Count <= _used)
            {
                var root = WorldUi.CreateCanvas("Compass layer", new Vector2(224, 78), _camera, _session.transform, 1.4f);
                var background = WorldUi.AddImage(root.transform, "Backdrop", new Color(.02f, .11f, .13f, .93f));
                background.raycastTarget = false;
                WorldUi.MakeRounded(background, 24);
                var text = WorldUi.AddText(root.transform, "Name", "", 38, color, TextAnchor.MiddleCenter, FontStyle.Bold);
                text.supportRichText = false;
                text.raycastTarget = false;
                text.resizeTextForBestFit = true;
                text.resizeTextMinSize = 19;
                text.resizeTextMaxSize = 38;
                WorldUi.Stretch(text.rectTransform, Vector2.zero, Vector2.one, new Vector2(5, 1), new Vector2(-10, -2));
                var button = background.gameObject.AddComponent<Button>();
                button.targetGraphic = background;
                button.transition = Selectable.Transition.None;
                PinDrag.Attach(button);
                var item = new Pin { Canvas = root, Text = text, Button = button };
                button.onClick.AddListener(() => { Pick(item.Id); });
                _pool.Add(item);
            }
            var pin = _pool[_used++];
            if (pin.Id != id)
            {
                // Reset the button state when a label is reused.
                pin.Button.gameObject.SetActive(false);
                pin.Id = id;
                pin.Button.gameObject.SetActive(true);
            }
            pin.Button.interactable = id != null;
            pin.Button.targetGraphic.raycastTarget = id != null;
            pin.Button.targetGraphic.color = selected ? Mint : Dark;
            if (pin.Text.text != label) pin.Text.text = label;
            pin.Text.color = selected ? Dark : color;
            ((RectTransform)pin.Canvas.transform).sizeDelta = card ? new Vector2(900, 184) : new Vector2(224, 78);
            pin.Canvas.transform.SetPositionAndRotation(_camera.transform.position + direction * Distance,
                Quaternion.LookRotation(direction, _camera.transform.up));
            if (!pin.Canvas.gameObject.activeSelf) pin.Canvas.gameObject.SetActive(true);
            _occupied.Add(direction);
        }

        private Vector3 Direction(LayerTarget target)
        {
            var local = LocalDirection(target.Azimuth, target.Elevation, _session.Estimate.YawDeg);
            return _session.trackingSpace ? _session.trackingSpace.TransformDirection(local) : local;
        }

        private void DrawPath(List<LayerTarget> path)
        {
            int n = 0;
            if (path != null)
            {
                foreach (var target in path)
                {
                    var dir = Direction(target);
                    if (Vector3.Dot(dir, _camera.transform.forward) < .4f) continue;
                    if (n == _trail.Count)
                    {
                        var dot = WorldUi.CreateCanvas("Predicted path", new Vector2(10, 10), _camera, _session.transform);
                        foreach (var ray in dot.GetComponents<UnityEngine.EventSystems.BaseRaycaster>()) ray.enabled = false;
                        var image = WorldUi.AddImage(dot.transform, "Point", Mint);
                        image.raycastTarget = false;
                        WorldUi.MakeRounded(image, 5);
                        _trail.Add(dot);
                    }
                    var mark = _trail[n++];
                    mark.transform.SetPositionAndRotation(_camera.transform.position + dir * (Distance + .04f),
                        Quaternion.LookRotation(dir, _camera.transform.up));
                    if (!mark.gameObject.activeSelf) mark.gameObject.SetActive(true);
                }
            }
            for (int i = n; i < _trail.Count; i++)
                if (_trail[i].gameObject.activeSelf) _trail[i].gameObject.SetActive(false);
        }

        internal static string Description(LayerTarget t)
        {
            // Keep small changes visible on a selected vehicle beyond the first kilometre.
            string distance = t.Kind == LayerKind.Satellites ? $"{t.RangeM / 1000:0.0} km" :
                t.RangeM >= 10000 ? $"{t.RangeM / 1000:0.00} km" : $"{t.RangeM:0} m";
            string detail = t.Kind == LayerKind.Satellites ? "Predicted · visibility unknown" :
                t.Kind == LayerKind.Aircraft ? $"Altitude {t.AltitudeM:0} m" : "Vehicle position";
            return $"{t.Name}  ·  {distance}\n{Math.Round(t.Azimuth, 1) % 360:0.0}° true  ·  {t.Elevation:+0.0;-0.0;0}° elevation\n{detail}  ·  Tap to stop";
        }

        internal void Draw(IReadOnlyList<LayerTarget> targets, IEnumerable<PlaceLabel> places, string weather,
            LayerTarget? selected, List<LayerTarget> path)
        {
            if (!_camera || !_session || !_session.Estimate.IsPlaced) { Hide(); return; }
            _occupied.Clear();
            _used = 0;
            Transform viewer = _camera.transform;
            DrawPath(path);
            if (selected.HasValue)
            {
                var focus = selected.Value;
                if (!_previous.HasValue || !_previous.Value.Equals(focus)) _description = Description(focus);
                _previous = focus;
                Place(_description, (viewer.forward + viewer.up * .213f).normalized, Mint, focus.Id, card: true);
                var aim = Direction(focus);
                if (Vector3.Dot(aim, viewer.forward) > .4f)
                    Place(focus.Name, aim, Mint, focus.Id, selected: true);
            }
            if (_sky != null)
            {
                bool found = false;
                foreach (var t in targets)
                {
                    if (t.Trackable || "sky/" + t.Kind + "/" + t.Name != _sky) continue;
                    found = true;
                    Place($"{t.Name}  ·  {t.Kind}\n{t.Azimuth:0.0}° true  ·  {t.Elevation:+0.0;-0.0;0}° elevation",
                        (viewer.forward + viewer.up * (selected.HasValue ? .328f : .213f)).normalized, Ink(t.Kind), _sky, card: true);
                    break;
                }
                if (!found) _sky = null;
            }
            if (weather != null) Place(weather, (viewer.forward + viewer.up * .38f).normalized, Color.white);
            foreach (var place in places)
                if (place && place.Card && place.Card.gameObject.activeInHierarchy)
                    _occupied.Add((place.Card.position - viewer.position).normalized);
            foreach (var target in targets)
            {
                if (_used >= 40) break;
                if (selected.HasValue && target.Id == selected.Value.Id) continue;
                var dir = Direction(target);
                if (Vector3.Dot(dir, viewer.forward) < .4f) continue;
                bool overlaps = false;
                foreach (var used in _occupied)
                {
                    // About 6 degrees across by 2 degrees tall. Existing place cards always win.
                    var delta = dir - used;
                    if (Vector3.Dot(used, dir) > .96f && Math.Abs(Vector3.Dot(viewer.right, delta)) < .113f &&
                        Math.Abs(Vector3.Dot(viewer.up, delta)) < .046f) { overlaps = true; break; }
                }
                if (overlaps) continue;
                string key = target.Trackable ? target.Id : "sky/" + target.Kind + "/" + target.Name;
                string name = target.Name;
                if (target.Trackable)
                {
                    long metres = (long)Math.Round(target.RangeM);
                    var previous = _used < _pool.Count ? _pool[_used] : null;
                    name = previous != null && previous.Key == key && previous.Title == target.Name && previous.Metres == metres
                        ? previous.ShortName
                        : SearchPages.Short(target.Name, 13) + "\n" + Companion.Geo.Geodesy.FormatDistance(target.RangeM);
                    Place(name, dir, Ink(target.Kind), key);
                    var pin = _pool[_used - 1];
                    pin.ShortName = name;
                    pin.Metres = metres;
                    pin.Title = target.Name;
                    pin.Key = key;
                }
                else Place(name, dir, Ink(target.Kind), key, selected: key == _sky);
            }
            HideUnused();
        }

        private void HideUnused()
        {
            for (int i = _used; i < _pool.Count; i++)
                if (_pool[i].Canvas && _pool[i].Canvas.gameObject.activeSelf) _pool[i].Canvas.gameObject.SetActive(false);
        }

        internal void Hide() { _used = 0; HideUnused(); DrawPath(null); }

        public void Dispose()
        {
            foreach (var pin in _pool)
                if (pin.Canvas) UnityEngine.Object.Destroy(pin.Canvas.gameObject);
            _pool.Clear();
            foreach (var mark in _trail)
                if (mark) UnityEngine.Object.Destroy(mark.gameObject);
            _trail.Clear();
        }
    }
}

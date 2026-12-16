using System;
using System.Collections.Generic;
using Companion.Core.UI;
using Companion.Geo;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Companion.Apps.Compass
{
    /// One ray target for the bearing scale. A drag previews, release commits one still-visible ID.
    internal sealed class HorizonStrip : MaskableGraphic, IPointerDownHandler, IDragHandler, IPointerUpHandler
    {
        private struct Mark
        {
            public Vector2 Point;
            public string Id, Name;
            public PlaceLabel Place;
            public Color Ink;
            public float Bearing, Metres;
        }

        private readonly List<Mark> _marks = new List<Mark>(128);
        private Text _readout;
        private Action<PlaceLabel> _place;
        private Action<string> _track;
        private int? _pointer;
        private int _hover = -1;
        private Vector2 _cursor;
        private float _next;
        private const float Width = 1440, Height = 172;
        private const string Hint = "Drag to explore   ·   Release for details";
        private static readonly Color Paper = UiTheme.Hex(0xf5fcf7);

        internal static HorizonStrip Create(Camera camera, Action<PlaceLabel> place, Action<string> track)
        {
            var canvas = WorldUi.CreateCanvas("Horizon", new Vector2(Width, Height), camera, camera.transform, 1.5f);
            canvas.transform.localPosition = new Vector3(0, -.337f, 1.62f);
            var go = new GameObject("Bearing scale", typeof(RectTransform), typeof(CanvasRenderer));
            go.transform.SetParent(canvas.transform, false);
            var strip = go.AddComponent<HorizonStrip>();
            WorldUi.Stretch(strip.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            strip._place = place;
            strip._track = track;
            strip._readout = WorldUi.AddText(go.transform, "Selection", Hint, 30, Paper, TextAnchor.MiddleCenter, FontStyle.Bold);
            strip._readout.supportRichText = false;
            strip._readout.raycastTarget = false;
            WorldUi.Stretch(strip._readout.rectTransform, new Vector2(.08f,.68f), new Vector2(.92f,1), Vector2.zero, Vector2.zero);
            var scale = WorldUi.AddText(go.transform, "Range", "2 km+\n250 m+\nNear", 22, Paper, TextAnchor.MiddleLeft, FontStyle.Bold);
            scale.raycastTarget = false;
            WorldUi.Stretch(scale.rectTransform, Vector2.zero, new Vector2(.084f,.66f), new Vector2(18,0), Vector2.zero);
            canvas.gameObject.SetActive(false);
            return strip;
        }

        internal static float Offset(float bearing, float heading) => Mathf.DeltaAngle(heading, bearing);
        internal static float Lane(float metres) => metres >= 2000 ? 8 : metres >= 250 ? -22 : -52;
        internal int Count => _marks.Count;

        internal void Refresh(bool visible, Transform eye, IEnumerable<PlaceLabel> places, LayerController layers, double? heading)
        {
            if (!visible || !heading.HasValue)
            {
                if (transform.parent.gameObject.activeSelf) transform.parent.gameObject.SetActive(false);
                _marks.Clear();
                _next = 0;
                return;
            }
            if (Time.unscaledTime < _next && !_pointer.HasValue) return;
            _next = Time.unscaledTime + .065f;
            _marks.Clear();
            float north = (float)heading.Value;
            var forward = Vector3.ProjectOnPlane(eye.forward, Vector3.up);
            foreach (var place in places)
            {
                if (!place || !place.isActiveAndEnabled || place.Hidden) continue;
                var delta = Vector3.ProjectOnPlane(place.transform.position - eye.position, Vector3.up);
                float angle = Vector3.SignedAngle(forward, delta, Vector3.up);
                Add(angle, north + angle, delta.magnitude, place.Place.Name, place.Place.Id, place,
                    PlaceStyle.Colour(place.Place.Category));
            }
            var targets = layers.Targets;
            for (var i = 0; i < targets.Count; ++i)
            {
                var t = targets[i];
                if (!t.Trackable) continue;
                Add(Offset((float)t.Azimuth, north), (float)t.Azimuth, (float)t.RangeM, t.Name, t.Id, null, LayerLabels.Ink(t.Kind));
            }
            if (transform.parent.gameObject.activeSelf != (_marks.Count > 0)) transform.parent.gameObject.SetActive(_marks.Count > 0);
            if (_pointer.HasValue) Preview(_cursor);
            SetVerticesDirty();
        }

        private void Add(float delta, float bearing, float metres, string title, string id, PlaceLabel place, Color ink)
        {
            if (Mathf.Abs(delta) > 50 || float.IsNaN(delta)) return;
            var point = new Vector2(delta * 11.6f, Lane(metres));
            // Spread coincident ticks within a lane. The world anchor and the bearing readout remain exact.
            float x = point.x;
            for (int slot = 0; slot < 11; ++slot)
            {
                point.x = x + (slot % 2 == 0 ? 1 : -1) * ((slot + 1) / 2) * 21;
                if (Mathf.Abs(point.x) > 596) continue;
                bool busy = false;
                foreach (var m in _marks)
                    if (m.Point.y == point.y && Mathf.Abs(m.Point.x - point.x) < 20) { busy = true; break; }
                if (busy) continue;
                _marks.Add(new Mark { Point = point, Bearing = Mathf.Repeat(bearing, 360), Metres = metres,
                    Name = title, Id = id, Place = place, Ink = ink });
                return;
            }
        }

        private bool Read(PointerEventData e, out Vector2 local)
        {
            var hit = e.pointerCurrentRaycast;
            if (hit.gameObject == gameObject)
            {
                local = transform.InverseTransformPoint(hit.worldPosition);
                return rectTransform.rect.Contains(local);
            }
            local = default;
            return false;
        }

        private void Preview(Vector2 point)
        {
            _cursor = point;
            _hover = -1;
            float best = 86 * 86;
            for (int i = 0; i < _marks.Count; ++i)
            {
                var d = _marks[i].Point - point;
                float score = d.x * d.x + d.y * d.y;
                if (score < best) { _hover = i; best = score; }
            }
            if (_hover >= 0)
            {
                var m = _marks[_hover];
                _readout.text = $"{SearchPages.Short(m.Name, 34)}   ·   {Geodesy.FormatDistance(m.Metres)}   ·   {Mathf.RoundToInt(m.Bearing) % 360:000}°";
                _readout.color = Color.Lerp(m.Ink, Paper, .5f);
            }
            else ResetHint();
            SetVerticesDirty();
        }

        private void ResetHint()
        {
            _hover = -1;
            _readout.text = Hint;
            _readout.color = Paper;
        }

        public void OnPointerDown(PointerEventData e)
        {
            if (_pointer.HasValue || e.button != PointerEventData.InputButton.Left || !Read(e, out var p)) return;
            _pointer = e.pointerId;
            Preview(p);
        }

        public void OnDrag(PointerEventData e)
        {
            if (e.pointerId != _pointer) return;
            if (Read(e, out var p)) Preview(p);
            else Preview(new Vector2(-2000, 0));
        }

        public void OnPointerUp(PointerEventData e)
        {
            if (e.pointerId != _pointer) return;
            _pointer = null;
            int pick = -1;
            if (Read(e, out var p)) { Preview(p); pick = _hover; }
            ResetHint();
            SetVerticesDirty();
            if (pick < 0) return;
            var m = _marks[pick];
            if (m.Place && m.Place.isActiveAndEnabled) _place(m.Place);
            else if (ReferenceEquals(m.Place, null)) _track(m.Id);
        }

        protected override void OnDisable()
        {
            _pointer = null;
            if (_readout) ResetHint();
            base.OnDisable();
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            void Box(float x, float y, float w, float h, Color ink)
            {
                int n = vh.currentVertCount;
                vh.AddVert(new Vector3(x-w/2, y-h/2), ink, Vector2.zero);
                vh.AddVert(new Vector3(x-w/2, y+h/2), ink, Vector2.zero);
                vh.AddVert(new Vector3(x+w/2, y+h/2), ink, Vector2.zero);
                vh.AddVert(new Vector3(x+w/2, y-h/2), ink, Vector2.zero);
                vh.AddTriangle(n,n+1,n+2);
                vh.AddTriangle(n,n+2,n+3);
            }
            Box(0,0,Width,Height,new Color(.02f,.067f,.073f,.87f));
            for (int i = 0; i < 3; i++) Box(0, 8-i*30, 1200, 2, new Color(.49f,.65f,.64f,.48f));
            Box(0,22,4,16,Paper);
            for (int i = 0; i < _marks.Count; ++i)
            {
                var m = _marks[i];
                float size = m.Metres >= 2000 ? 10 : m.Metres >= 250 ? 15 : 20;
                if (i == _hover) Box(m.Point.x, m.Point.y, 23, 27, Paper);
                Box(m.Point.x, m.Point.y, 14, size, m.Ink);
            }
        }
    }
}

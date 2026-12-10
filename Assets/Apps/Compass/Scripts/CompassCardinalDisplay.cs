using System;
using System.Collections.Generic;
using Companion.Core.UI;
using Companion.Geo;
using Companion.Geo.Places;
using Companion.Geo.Unity;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Apps.Compass
{
    /// <summary>
    /// Four world-space cardinal markers and an optional destination waypoint. They stay hidden until the session has both
    /// a position and a calibrated north, so the AR cues never imply an orientation the headset has not established.
    /// </summary>
    public sealed class CompassCardinalDisplay : IDisposable
    {
        private const float AirLiftM = 0.242f;
        private double _radiusM = 4.2;
        private static readonly Vector2 MarkerSizeMm = new Vector2(240f, 220f);
        private readonly GeoSession _session;
        private readonly Transform _viewer;
        private readonly List<Marker> _markers = new List<Marker>(5);
        private Marker _navigationMarker;
        private Place _navigationPlace;
        private float _nextPositionUpdate;
        private float _nextNavigationTextUpdate;

        public double RadiusM => _radiusM;

        private sealed class Marker
        {
            public string Letter;
            public string Name;
            public double EastM;
            public double NorthM;
            public GeoAnchor Anchor;
            public Canvas Canvas;
            public Text Glyph;
            public Text Caption;
            public bool IsNavigation;
        }

        public CompassCardinalDisplay(GeoSession session, Camera viewer)
        {
            _session = session;
            _viewer = viewer != null ? viewer.transform : null;
            CreateMarker("N", "NORTH", 0.0, _radiusM, UiTheme.Hex(0x5ce9c4), CompassIconKind.North);
            CreateMarker("E", "EAST", _radiusM, 0.0, UiTheme.Hex(0x75bfff), CompassIconKind.East);
            CreateMarker("S", "SOUTH", 0.0, -_radiusM, UiTheme.Hex(0xffbd69), CompassIconKind.South);
            CreateMarker("W", "WEST", -_radiusM, 0.0, UiTheme.Hex(0xc3a5ff), CompassIconKind.West);
            _navigationMarker = CreateMarker("GO", "WAYPOINT", 0.0, 0.0, UiTheme.Hex(0xffd36c),
                                              CompassIconKind.Target, isNavigation: true);
        }

        public void SetNavigationTarget(Place place)
        {
            _navigationPlace = place;
            _nextPositionUpdate = 0f;
            _nextNavigationTextUpdate = 0f;
        }

        public void ClearNavigationTarget()
        {
            _navigationPlace = null;
            if (_navigationMarker != null) _navigationMarker.Canvas.gameObject.SetActive(false);
        }

        public void SetRadiusM(double radiusM)
        {
            _radiusM = Math.Max(2.5, Math.Min(8.0, radiusM));
            _markers[0].NorthM = _radiusM;
            _markers[1].EastM = _radiusM;
            _markers[2].NorthM = -_radiusM;
            _markers[3].EastM = -_radiusM;
            _nextPositionUpdate = 0f;
        }

        public void Refresh()
        {
            if (_session == null || _viewer == null) return;
            GeoPoint? here = _session.DevicePosition;
            bool placed = _session.Estimate.IsPlaced && here.HasValue;
            if (!placed)
            {
                foreach (Marker marker in _markers) marker.Canvas.gameObject.SetActive(false);
                return;
            }

            bool updatePosition = Time.unscaledTime >= _nextPositionUpdate;
            if (updatePosition)
            {
                _nextPositionUpdate = Time.unscaledTime + 0.25f;
                var frame = new EnuFrame(here.Value.LatitudeDeg, here.Value.LongitudeDeg);
                foreach (Marker marker in _markers)
                {
                    if (marker.IsNavigation)
                    {
                        if (_navigationPlace == null) continue;
                        double bearing = Geodesy.BearingDeg(here.Value, _navigationPlace.Point);
                        double distance = _radiusM + 1.6;
                        double radians = bearing * Angles.DegToRad;
                        marker.EastM = Math.Sin(radians) * distance;
                        marker.NorthM = Math.Cos(radians) * distance;
                    }
                    GeoPoint point = frame.ToGeodetic(marker.EastM, marker.NorthM, 0);
                    marker.Anchor.latitude = point.LatitudeDeg;
                    marker.Anchor.longitude = point.LongitudeDeg;
                    marker.Anchor.heightM = point.HeightM;
                    marker.Anchor.Place();
                }
            }

            if (_navigationPlace != null && Time.unscaledTime >= _nextNavigationTextUpdate)
            {
                _nextNavigationTextUpdate = Time.unscaledTime + 0.5f;
                double bearing = Geodesy.BearingDeg(here.Value, _navigationPlace.Point);
                double distance = Geodesy.HaversineDistanceM(here.Value, _navigationPlace.Point);
                _navigationMarker.Glyph.text = Short(_navigationPlace.Name, 16);
                _navigationMarker.Caption.text = Geodesy.FormatDistance(distance) + " · " + Geodesy.BearingToCardinal(bearing);
            }

            foreach (Marker marker in _markers)
            {
                if (marker.IsNavigation && _navigationPlace == null)
                {
                    marker.Canvas.gameObject.SetActive(false);
                    continue;
                }
                marker.Canvas.gameObject.SetActive(true);
                Vector3 position = marker.Anchor.transform.position +
                                   Vector3.up * (marker.IsNavigation ? AirLiftM + 0.28f : AirLiftM);
                marker.Canvas.transform.SetPositionAndRotation(position, Quaternion.LookRotation(position - _viewer.position, Vector3.up));
            }
        }

        public void Dispose()
        {
            foreach (Marker marker in _markers)
                if (marker.Anchor != null) UnityEngine.Object.Destroy(marker.Anchor.gameObject);
            _markers.Clear();
        }

        private Marker CreateMarker(string letter, string name, double eastM, double northM, Color accent,
                                    CompassIconKind arrow, bool isNavigation = false)
        {
            var root = new GameObject("Compass direction " + letter);
            GeoAnchor anchor = root.AddComponent<GeoAnchor>();
            anchor.Attach(_session, new GeoPoint(0, 0), atEyeLevel: true);

            Vector2 size = isNavigation ? new Vector2(300f, 250f) : MarkerSizeMm;
            Canvas canvas = WorldUi.CreateCanvas("Direction " + letter, size, _viewer != null ? _viewer.GetComponent<Camera>() : null,
                                                 root.transform, WorldUi.PixelsPerMm(4f));
            canvas.transform.localPosition = Vector3.zero;
            canvas.transform.localRotation = Quaternion.identity;

            WorldUi.AddImage(canvas.transform, "Frame", new Color(accent.r, accent.g, accent.b, 0.92f));
            Image fill = WorldUi.AddImage(canvas.transform, "Fill", UiTheme.Hex(0x071827, 0.92f));
            WorldUi.Stretch(fill.rectTransform, Vector2.zero, Vector2.one, new Vector2(3f, 3f), new Vector2(-3f, -3f));
            var outline = fill.gameObject.AddComponent<Outline>();
            outline.effectColor = new Color(accent.r, accent.g, accent.b, 0.55f);
            outline.effectDistance = new Vector2(2f, 2f);
            fill.raycastTarget = false;

            var arrowObject = new GameObject("Arrow", typeof(RectTransform));
            arrowObject.transform.SetParent(fill.transform, false);
            RectTransform arrowRect = (RectTransform)arrowObject.transform;
            arrowRect.anchorMin = arrowRect.anchorMax = new Vector2(0.5f, 0.79f);
            arrowRect.pivot = new Vector2(0.5f, 0.5f);
            arrowRect.sizeDelta = new Vector2(38f, 38f);
            CompassIconGraphic arrowGraphic = arrowObject.AddComponent<CompassIconGraphic>();
            arrowGraphic.SetKind(arrow);
            arrowGraphic.color = accent;
            arrowGraphic.raycastTarget = false;

            Text glyph = WorldUi.AddText(fill.transform, "Cardinal", letter, isNavigation ? 48 : 136,
                                         accent, TextAnchor.MiddleCenter, FontStyle.Bold);
            WorldUi.Stretch(glyph.rectTransform, new Vector2(0.06f, 0.20f), new Vector2(0.94f, 0.73f), Vector2.zero, Vector2.zero);
            Text caption = WorldUi.AddText(fill.transform, "Direction", name, 20, UiTheme.Hex(0xd9e8f2),
                                           TextAnchor.MiddleCenter, FontStyle.Bold);
            WorldUi.Stretch(caption.rectTransform, new Vector2(0.08f, 0.02f), new Vector2(0.92f, 0.20f), Vector2.zero, Vector2.zero);

            var marker = new Marker
            {
                Letter = letter,
                Name = name,
                EastM = eastM,
                NorthM = northM,
                Anchor = anchor,
                Canvas = canvas,
                Glyph = glyph,
                Caption = caption,
                IsNavigation = isNavigation,
            };
            _markers.Add(marker);
            canvas.gameObject.SetActive(false);
            return marker;
        }

        private static string Short(string value, int maxLength) =>
            string.IsNullOrEmpty(value) || value.Length <= maxLength ? value : value.Substring(0, maxLength - 1) + "…";
    }
}

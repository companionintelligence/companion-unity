using System;
using System.Collections.Generic;
using Companion.Geo;
using Newtonsoft.Json.Linq;

namespace Companion.Apps.Compass
{
    /// <summary>Valhalla pedestrian geometry. Keep the place anchor separate from the next turn.</summary>
    internal sealed class WalkingRoute
    {
        internal enum Status { Walking, Weak, OffPath, Arrived }
        internal readonly List<(double Start, string Text)> Steps = new List<(double, string)>();
        private readonly List<GeoPoint> _points = new List<GeoPoint>();
        private readonly List<double> _distance = new List<double>();
        internal double Total => _distance[_distance.Count - 1];
        internal double Progress { get; private set; }
        internal double Bearing { get; private set; }
        internal int Step { get; private set; }
        internal Status State { get; private set; }
        private double _seconds;

        /// <summary>How near the person the path must start: farther away, they would be off it from the first step.</summary>
        internal const double StartWithinM = 20;
        /// <summary>
        /// How far from a place's point the path may end. The point is the middle of the building or the grounds, and paths
        /// end at the street or the door.
        /// </summary>
        internal const double EndWithinM = 100;

        /// <summary>From the path's end to the place's point, metres.</summary>
        internal double EndGapM { get; private set; }

        /// <summary>A route came, and it does not lead from here to there; the message is for the person.</summary>
        internal sealed class DoesNotFit : FormatException
        {
            internal DoesNotFit(string message) : base(message) { }
        }

        internal string Summary => Geodesy.FormatDistance(Total - Progress) +
            $"  ·  about {Math.Max(1, Math.Round(_seconds * (Total - Progress) / Total / 60))} min";

        internal string Cue
        {
            get
            {
                if (State == Status.Arrived) return "Arrived near destination";
                if (State == Status.OffPath) return "Off route · Return or reroute";
                if (State == Status.Weak) return "Waiting for better location";
                var next = Steps[Step + 1];
                double left = next.Start - Progress;
                if (Step + 2 == Steps.Count) return "Continue to destination · " + Geodesy.FormatDistance(left);
                return (left < 5 ? "" : "In " + Geodesy.FormatDistance(left) + " · ") + next.Text;
            }
        }

        private static void Check(bool ok)
        {
            if (!ok) throw new FormatException("Invalid pedestrian route.");
        }

        private static int Delta(string shape, ref int i)
        {
            int result = 0;
            for (int shift = 0; shift <= 25; shift += 5)
            {
                Check(i < shape.Length);
                int value = shape[i++] - 63;
                Check(value >= 0 && value <= 63);
                result |= (value & 31) << shift;
                if (value < 32) return (result & 1) == 0 ? result >> 1 : ~(result >> 1);
            }
            throw new FormatException("Invalid geometry.");
        }

        internal static WalkingRoute Parse(string json, GeoPoint from, GeoPoint to)
        {
            var route = new WalkingRoute();
            var legs = JObject.Parse(json)["trip"]?["legs"] as JArray;
            Check(legs?.Count == 1);
            var leg = legs[0];
            route._seconds = (double?)leg["summary"]?["time"] ?? 0;
            string shape = (string)leg["shape"];
            Check(route._seconds > 0 && !double.IsInfinity(route._seconds) && !string.IsNullOrEmpty(shape));
            var points = route._points;
            for (int i = 0, lat = 0, lon = 0; i < shape.Length;)
            {
                lat += Delta(shape, ref i);
                lon += Delta(shape, ref i);
                Check(Math.Abs(lat) <= 90000000 && Math.Abs(lon) <= 180000000 && points.Count < 20000);
                var p = new GeoPoint(lat / 1e6, lon / 1e6);
                route._distance.Add(points.Count == 0 ? 0 : route.Total + Geodesy.HaversineDistanceM(points[points.Count - 1], p));
                points.Add(p);
            }
            int last = points.Count - 1;
            Check(last > 0 && route.Total > 0);
            double startGap = Geodesy.HaversineDistanceM(from, points[0]);
            route.EndGapM = Geodesy.HaversineDistanceM(to, points[last]);
            if (startGap > StartWithinM)
                throw new DoesNotFit("The nearest path starts " + Geodesy.FormatDistance(startGap) + " from you. Go closer to a street or path, then try again.");
            if (route.EndGapM > EndWithinM)
                throw new DoesNotFit("The nearest path ends " + Geodesy.FormatDistance(route.EndGapM) + " from this place, too far to guide you there.");
            var steps = leg["maneuvers"] as JArray;
            Check(steps != null && steps.Count >= 2 && steps.Count <= 500);
            int expected = 0;
            foreach (var m in steps)
            {
                int end = (int)m["end_shape_index"];
                string text = (string)m["instruction"];
                Check((string)m["travel_mode"] == "pedestrian" && !string.IsNullOrWhiteSpace(text)
                      && m["begin_shape_index"]?.Type == JTokenType.Integer && m["end_shape_index"]?.Type == JTokenType.Integer
                      && (int)m["begin_shape_index"] == expected && end >= expected && end <= last);
                if (route.Steps.Count == steps.Count - 1)
                    Check(expected == last && (int)m["type"] >= 4 && (int)m["type"] <= 6);
                route.Steps.Add((route._distance[expected], text.Trim().Replace('<', '‹').Replace('>', '›')));
                expected = end;
            }
            return route;
        }

        private static double Wrap(double angle) => (angle + 540) % 360 - 180;

        internal void Pause()
        {
            if (State != Status.Arrived) State = Status.Weak;
        }

        internal void Locate(GeoPoint fix, double accuracy)
        {
            if (State == Status.Arrived) return;
            if (!(accuracy >= 0 && accuracy <= 25) || !(Math.Abs(fix.LatitudeDeg) <= 90 && Math.Abs(fix.LongitudeDeg) <= 180))
            {
                Pause();
                return;
            }
            double best = double.PositiveInfinity, progress = 0;
            double cos = Math.Cos(fix.LatitudeDeg * Math.PI / 180);
            for (int i = 1; i < _points.Count && _distance[i - 1] <= Progress + 100; i++)
            {
                var a = _points[i - 1];
                var b = _points[i];
                double x = Wrap(a.LongitudeDeg - fix.LongitudeDeg) * cos, y = a.LatitudeDeg - fix.LatitudeDeg;
                double dx = Wrap(b.LongitudeDeg - a.LongitudeDeg) * cos, dy = b.LatitudeDeg - a.LatitudeDeg;
                double d = dx * dx + dy * dy;
                double t = d == 0 ? 0 : Math.Max(0, Math.Min(1, -(x * dx + y * dy) / d));
                x += dx * t;
                y += dy * t;
                double away = Math.Sqrt(x * x + y * y) * 111195;
                double at = _distance[i - 1] + t * (_distance[i] - _distance[i - 1]);
                if (away < best && at <= Progress + 100) { best = away; progress = at; }
            }
            if (best > 22) { State = Status.OffPath; return; }
            Progress = progress;
            if (Total - Progress <= 7 && best <= 8 && accuracy <= 12 &&
                Geodesy.HaversineDistanceM(fix, _points[_points.Count - 1]) <= 9)
            {
                State = Status.Arrived;
                Step = Steps.Count - 1;
                return;
            }
            State = Status.Walking;
            Step = 0;
            while (Step < Steps.Count - 2 && Steps[Step + 1].Start <= Progress + 2) Step++;
            double ahead = Math.Min(Steps[Step + 1].Start, Progress + 12);
            int j = 1;
            while (j < _points.Count - 1 && _distance[j] < ahead) j++;
            var p = _points[j - 1];
            var q = _points[j];
            double ratio = (ahead - _distance[j - 1]) / Math.Max(1e-6, _distance[j] - _distance[j - 1]);
            Bearing = Geodesy.BearingDeg(fix.LatitudeDeg, fix.LongitudeDeg, p.LatitudeDeg + ratio * (q.LatitudeDeg - p.LatitudeDeg),
                p.LongitudeDeg + ratio * Wrap(q.LongitudeDeg - p.LongitudeDeg));
        }
    }
}

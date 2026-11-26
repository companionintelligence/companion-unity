using System;
using System.Globalization;
using Companion.Geo.Registration;

namespace Companion.Geo.Unity
{
    /// <summary>
    /// A position that is set rather than measured: the Editor's and macOS's simulated location, a position passed to
    /// the app at launch (an Android intent extra), or a test. It gives its position once, and again each time it is set.
    /// </summary>
    public sealed class FixedLocationSource : ILocationSource
    {
        private GeoPoint? _position;
        private double _accuracyM;
        private bool _pending;
        private bool _started;

        public FixedLocationSource(string name, FixKind kind = FixKind.Manual)
        {
            Name = name;
            Kind = kind;
        }

        public string Name { get; }
        public FixKind Kind { get; }
        public SourceState State => !_started ? SourceState.Unavailable : _position.HasValue ? SourceState.Running : SourceState.Starting;

        public string Status => _position.HasValue
            ? string.Format(CultureInfo.InvariantCulture, "{0:0.000000}, {1:0.000000} ±{2:0} m", _position.Value.LatitudeDeg, _position.Value.LongitudeDeg, _accuracyM)
            : "no position set";

        public void Set(GeoPoint position, double accuracyM)
        {
            _position = position;
            _accuracyM = accuracyM;
            _pending = true;
        }

        public void Clear()
        {
            _position = null;
            _pending = false;
        }

        public void Start() => _started = true;

        public void Stop() => _started = false;

        public bool TryDequeue(out LocationReading reading)
        {
            reading = default;
            if (!_started || !_pending || !_position.HasValue) return false;
            _pending = false;
            reading = new LocationReading(_position.Value, _accuracyM, double.NaN, DateTime.UtcNow, Kind, Name);
            return true;
        }

        /// <summary>
        /// "lat,lon" or "lat,lon,accuracy" in degrees and metres, invariant culture: how a position is passed on the
        /// command line or in an intent extra.
        /// </summary>
        public static bool TryParse(string text, out GeoPoint position, out double accuracyM)
        {
            position = default;
            accuracyM = 15;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string[] parts = text.Split(',');
            if (parts.Length < 2 || parts.Length > 3) return false;
            if (!double.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double lat) ||
                !double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double lon)) return false;
            if (parts.Length == 3 && (!double.TryParse(parts[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out accuracyM) || !(accuracyM > 0)))
                return false;
            position = new GeoPoint(lat, lon, 0);
            return position.IsValid && lon >= -180 && lon <= 180;
        }
    }
}

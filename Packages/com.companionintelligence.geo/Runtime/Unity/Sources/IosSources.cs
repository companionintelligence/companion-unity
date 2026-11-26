#if UNITY_IOS && !UNITY_EDITOR
#define COMPANION_GEO_IOS
#endif
using System;
using System.Runtime.InteropServices;
using Companion.Geo.Registration;
using UnityEngine;

namespace Companion.Geo.Unity
{
    /// <summary>The native side, Plugins/iOS/CompanionGeoLocation.mm. Elsewhere every call says "not here".</summary>
    internal static class IosGeoNative
    {
#if COMPANION_GEO_IOS
        [DllImport("__Internal")] public static extern void CompanionGeo_Start(int wantHeading, int wantMotion);
        [DllImport("__Internal")] public static extern void CompanionGeo_Stop();
        [DllImport("__Internal")] public static extern int CompanionGeo_AuthorizationStatus();
        [DllImport("__Internal")] public static extern int CompanionGeo_LocationServicesEnabled();
        [DllImport("__Internal")] public static extern int CompanionGeo_GetLocation(double[] values);
        [DllImport("__Internal")] public static extern int CompanionGeo_GetHeading(double[] values);
        [DllImport("__Internal")] public static extern int CompanionGeo_GetMagneticField(double[] values);
        public static readonly bool Available = true;
#else
        public static void CompanionGeo_Start(int wantHeading, int wantMotion) { }
        public static void CompanionGeo_Stop() { }
        public static int CompanionGeo_AuthorizationStatus() => -1;
        public static int CompanionGeo_LocationServicesEnabled() => 0;
        public static int CompanionGeo_GetLocation(double[] values) => 0;
        public static int CompanionGeo_GetHeading(double[] values) => 0;
        public static int CompanionGeo_GetMagneticField(double[] values) => 0;
        public static readonly bool Available = false;
#endif

        private static int s_starts;

        public static void Start()
        {
            if (s_starts++ == 0) CompanionGeo_Start(1, 1);
        }

        public static void Stop()
        {
            if (s_starts > 0 && --s_starts == 0) CompanionGeo_Stop();
        }
    }

    /// <summary>Positions from CoreLocation on an iPhone, in double precision with both accuracies.</summary>
    public sealed class IosLocationSource : ILocationSource
    {
        private readonly double[] _values = new double[6];
        private int _sequence;
        private bool _started;
        private string _status = "not started";

        public string Name => "iOS location";

        public SourceState State
        {
            get
            {
                if (!IosGeoNative.Available) return SourceState.Unavailable;
                if (!_started) return SourceState.Unavailable;
                switch (IosGeoNative.CompanionGeo_AuthorizationStatus())
                {
                    case 0: return SourceState.NeedsPermission;
                    case 1:
                    case 2: return SourceState.NeedsPermission;
                    case 3:
                    case 4: return _sequence > 0 ? SourceState.Running : SourceState.Starting;
                    default: return SourceState.Starting;
                }
            }
        }

        public string Status
        {
            get
            {
                if (!IosGeoNative.Available) return "iOS only";
                int auth = IosGeoNative.CompanionGeo_AuthorizationStatus();
                if (auth == 1 || auth == 2) return "location refused in Settings";
                if (IosGeoNative.CompanionGeo_LocationServicesEnabled() == 0) return "Location Services are off";
                return _status;
            }
        }

        public void Start()
        {
            if (!IosGeoNative.Available)
            {
                _status = "iOS only";
                return;
            }
            if (_started) return;
            _started = true;
            IosGeoNative.Start();
            _status = "starting";
        }

        public void Stop()
        {
            if (!_started) return;
            _started = false;
            IosGeoNative.Stop();
        }

        public bool TryDequeue(out LocationReading reading)
        {
            reading = default;
            if (!_started) return false;
            int sequence = IosGeoNative.CompanionGeo_GetLocation(_values);
            if (sequence == 0 || sequence == _sequence) return false;
            _sequence = sequence;
            double horizontal = _values[3];
            if (!(horizontal > 0)) return false; // CoreLocation marks an invalid fix with a negative accuracy
            double vertical = _values[4] > 0 ? _values[4] : double.NaN;
            DateTime time = DateTimeOffset.FromUnixTimeMilliseconds((long)(_values[5] * 1000)).UtcDateTime;
            // iOS gives height above mean sea level; the package uses heights as given (see EnuFrame).
            reading = new LocationReading(new GeoPoint(_values[0], _values[1], _values[2]), horizontal, vertical, time,
                horizontal <= 50 ? FixKind.Gnss : FixKind.Network, "corelocation");
            _status = string.Format(System.Globalization.CultureInfo.InvariantCulture, "±{0:0} m", horizontal);
            return true;
        }
    }

    /// <summary>
    /// North on an iPhone from CoreMotion's calibrated magnetic field (see <see cref="MagnetometerHeading"/>); CLHeading's
    /// own heading is kept for diagnostics.
    /// </summary>
    public sealed class IosHeadingSource : IHeadingSource
    {
        private readonly double[] _field = new double[4];
        private readonly double[] _heading = new double[4];
        private readonly MagnetometerHeading _maths = new MagnetometerHeading();
        private bool _started;

        public string Name => "iOS compass";

        public SourceState State => !IosGeoNative.Available ? SourceState.Unavailable : _started ? SourceState.Running : SourceState.Unavailable;

        public string Status
        {
            get
            {
                if (!IosGeoNative.Available) return "iOS only";
                string heading = IosGeoNative.CompanionGeo_GetHeading(_heading) > 0
                    ? string.Format(System.Globalization.CultureInfo.InvariantCulture, "CLHeading {0:0} magnetic, ±{1:0}", _heading[0], _heading[2])
                    : "no CLHeading yet";
                return _maths.Status + "; " + heading;
            }
        }

        public void Start()
        {
            if (!IosGeoNative.Available || _started) return;
            _started = true;
            IosGeoNative.Start();
        }

        public void Stop()
        {
            if (!_started) return;
            _started = false;
            IosGeoNative.Stop();
        }

        public bool TryGetYaw(in HeadingContext context, out double yawDeg, out double sigmaDeg)
        {
            yawDeg = 0;
            sigmaDeg = 0;
            if (!_started || IosGeoNative.CompanionGeo_GetMagneticField(_field) == 0) return false;
            int accuracy = (int)_field[3];
            // CMMagneticFieldCalibrationAccuracy: uncalibrated readings carry the phone's own hard-iron offset.
            double baseSigma;
            switch (accuracy)
            {
                case 2: baseSigma = 4; break;
                case 1: baseSigma = 7; break;
                case 0: baseSigma = 15; break;
                default: _maths.Note("magnetometer not calibrated yet: move the phone in a figure of eight"); return false;
            }
            return _maths.TryYaw(new Vec3d(_field[0], _field[1], _field[2]), baseSigma, context, out yawDeg, out sigmaDeg);
        }
    }
}

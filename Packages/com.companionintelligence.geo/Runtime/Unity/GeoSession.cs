using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Companion.Core.Settings;
using Companion.Geo.Heading;
using Companion.Geo.Magnetic;
using Companion.Geo.Places;
using Companion.Geo.Registration;
using UnityEngine;

namespace Companion.Geo.Unity
{
    /// <summary>
    /// Ties the device's tracking frame to the earth, every frame, and lays out a content root in east-up-north metres of
    /// a floating origin, so anything placed under <see cref="ContentRoot"/> by its geodetic position
    /// (<see cref="GeoAnchor"/>) sits where it is in the world.
    ///
    /// The session reads positions from its location sources (GPS, the network location, the user's phone's trail, a
    /// hand-set position) and north from its heading sources (a magnetometer), feeds them to a
    /// <see cref="TrackingRegistration"/>, and takes an aim at the sun or a place when the user gives one. The tracking
    /// frame is <see cref="trackingSpace"/>'s local space: the XR Origin, so that AR Foundation's or a headset's tracking
    /// moves the camera inside it and the session never fights it.
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public sealed class GeoSession : MonoBehaviour
    {
        public const string ManualPositionPrefsKey = "Companion.Geo.ManualPosition";

        [Tooltip("The tracking frame: the XR Origin's transform (or the desktop rig's root).")]
        public Transform trackingSpace;

        [Tooltip("The viewer: the camera that tracking moves.")]
        public Transform viewer;

        [Tooltip("Eye height over the ground, metres, for heights when no fix has a trusted altitude.")]
        public float eyeHeightM = 1.6f;

        [Tooltip("Whether the compass always counts after the user has aimed. Off: an aim wins only while it is better than one compass reading, so \"I face north\" (about 20 degrees) sits beside the compass unless a reading is worse still.")]
        public bool compassAfterAim;

        [Tooltip("Remember a hand-set position between runs (in the settings store: PlayerPrefs on a device).")]
        public bool rememberManualPosition = true;

        [Tooltip("Compass readings per second fed to the filter.")]
        public float headingRateHz = 10f;

        private readonly List<ILocationSource> _locations = new List<ILocationSource>();
        private readonly List<IHeadingSource> _headings = new List<IHeadingSource>();
        private TrackingRegistration _registration;
        private Transform _contentRoot;
        private double _nextHeadingTime;
        private Declination _declination = new Declination(DeclinationStatus.NotYetValid, double.NaN, double.NaN, double.NaN);
        private double _expectedFieldMicroTesla;
        private GeoPoint? _declinationAt;
        private DateTime _declinationTimeUtc;
        private bool _wasPlaced;
        // Where the last automatic fix came from, and where the position set by hand came from: the page names the one in
        // use (before 2026-12-01 it named the last one set, so a nudge GPS outweighed still read "set by hand").
        private string _lastFixSource = "none";
        private string _manualSource = "none";
        private LocationReading? _lastReading;
        private bool _hasPairedReading;
        // The last position a source gave as set by hand (a launch option), as it was added: Forget puts it back.
        private PositionFix? _givenFix;
        private string _givenFixSource;

        public TrackingRegistration Registration => _registration ?? (_registration = CreateRegistration());

        public RegistrationEstimate Estimate => Registration.Current;

        /// <summary>Children of this are laid out in east-up-north metres of the floating origin (Unity axes).</summary>
        public Transform ContentRoot
        {
            get
            {
                if (_contentRoot == null)
                {
                    _contentRoot = new GameObject("Geo Content (east-up-north)").transform;
                    _contentRoot.SetParent(trackingSpace != null ? trackingSpace : transform, false);
                }
                return _contentRoot;
            }
        }

        public IReadOnlyList<ILocationSource> LocationSources => _locations;
        public IReadOnlyList<IHeadingSource> HeadingSources => _headings;

        /// <summary>The declination at the user, from WMM2025.</summary>
        public Declination Declination => _declination;

        /// <summary>Raised the first time content can be placed (a position and a north), and again after a reset.</summary>
        public event Action Placed;

        /// <summary>Raised when the floating origin moves: everything under the content root must be laid out again.</summary>
        public event Action OriginMoved;

        public void AddLocationSource(ILocationSource source)
        {
            _locations.Add(source);
            if (isActiveAndEnabled) source.Start();
        }

        public void AddHeadingSource(IHeadingSource source)
        {
            _headings.Add(source);
            if (isActiveAndEnabled) source.Start();
        }

        /// <summary>The tracking frame's clock: seconds since start-up.</summary>
        public static double Now => Time.realtimeSinceStartupAsDouble;

        private TrackingRegistration CreateRegistration()
        {
            var registration = new TrackingRegistration(new RegistrationSettings { EyeHeightM = eyeHeightM, CompassAfterAim = compassAfterAim });
            registration.OriginMoved += _ => OriginMoved?.Invoke();
            return registration;
        }

        private void OnEnable()
        {
            foreach (ILocationSource s in _locations) s.Start();
            foreach (IHeadingSource s in _headings) s.Start();
        }

        // Back from the system settings, where the person may have allowed location: a source that waits for it looks again.
        private void OnApplicationPause(bool paused)
        {
            if (!paused) StartAllowedSources();
        }

        private void OnApplicationFocus(bool focused)
        {
            if (focused) StartAllowedSources();
        }

        private void StartAllowedSources()
        {
            if (!isActiveAndEnabled) return;
            foreach (ILocationSource s in _locations)
            {
                if (s.State == SourceState.NeedsPermission) s.Start();
            }
        }

        private void Start()
        {
            // After the app has set the tracking space and viewer (AddComponent runs OnEnable before it can).
            if (rememberManualPosition) RestoreManualPosition();
        }

        private void OnDisable()
        {
            foreach (ILocationSource s in _locations) s.Stop();
            foreach (IHeadingSource s in _headings) s.Stop();
        }

        /// <summary>The viewer's pose in the tracking frame.</summary>
        public void ViewerPose(out Vec3d position, out Quatd rotation)
        {
            if (viewer == null || trackingSpace == null)
            {
                position = Vec3d.Zero;
                rotation = Quatd.Identity;
                return;
            }
            position = trackingSpace.InverseTransformPoint(viewer.position).ToVec3d();
            rotation = (Quaternion.Inverse(trackingSpace.rotation) * viewer.rotation).ToQuatd();
        }

        private void Update()
        {
            if (trackingSpace == null || viewer == null) return;
            double now = Now;
            ViewerPose(out Vec3d viewerPosition, out Quatd viewerRotation);
            TrackingRegistration registration = Registration;

            foreach (ILocationSource source in _locations)
            {
                if (source is ITickingSource ticking) ticking.Tick();
                while (source.TryDequeue(out LocationReading reading))
                {
                    var fix = new PositionFix(reading.Position, reading.HorizontalAccuracyM, reading.VerticalAccuracyM,
                        viewerPosition, now, reading.Kind);
                    registration.AddFix(fix);
                    if (reading.Kind == FixKind.Paired) _hasPairedReading = true;
                    string name = source.Name + " (" + reading.Provider + ")";
                    if (reading.Kind == FixKind.Manual) _manualSource = name;
                    else _lastFixSource = name;
                    _lastReading = reading;
                    if (reading.Kind == FixKind.Manual && TrackingRegistration.IsUsable(fix))
                    {
                        _givenFix = fix;
                        _givenFixSource = name;
                    }
                }
            }

            UpdateDeclination();
            if (now >= _nextHeadingTime && _declination.HasValue)
            {
                _nextHeadingTime = now + 1.0 / Math.Max(1, headingRateHz);
                var context = new HeadingContext(viewerRotation, Screen.orientation, _declination.DeclinationDeg, _expectedFieldMicroTesla);
                foreach (IHeadingSource source in _headings)
                {
                    if (source.TryGetYaw(context, out double yaw, out double sigma)) registration.AddCompassYaw(yaw, sigma, now);
                }
            }

            RegistrationEstimate estimate = registration.Solve(now);
            if (estimate.HasPosition)
            {
                registration.EnuRootPose(out Vec3d rootPosition, out double rootYaw);
                Transform root = ContentRoot;
                root.localPosition = rootPosition.ToVector3();
                root.localRotation = Quaternion.Euler(0f, (float)rootYaw, 0f);
            }
            if (estimate.IsPlaced && !_wasPlaced) Placed?.Invoke();
            _wasPlaced = estimate.IsPlaced;
        }

        /// <summary>When changing accounts, drop every position contributed by the previous phone's trail.</summary>
        public bool ForgetPairedPosition()
        {
            if (!_hasPairedReading) return false;
            _hasPairedReading = false;
            Registration.ClearPairedPosition(Now);
            if (_lastReading?.Kind == FixKind.Paired)
            {
                _lastReading = null;
                _lastFixSource = "device";
            }
            _declinationAt = null;
            _declination = new Declination(DeclinationStatus.NotYetValid, double.NaN, double.NaN, double.NaN);
            UpdateDeclination();
            return true;
        }

        private void UpdateDeclination()
        {
            GeoPoint? here = DevicePosition;
            if (!here.HasValue) return;
            DateTime nowUtc = DateTime.UtcNow;
            if (_declinationAt.HasValue && Geodesy.HaversineDistanceM(_declinationAt.Value, here.Value) < 5000 &&
                (nowUtc - _declinationTimeUtc).TotalHours < 6) return;
            _declinationAt = here;
            _declinationTimeUtc = nowUtc;
            _declination = MagneticModel.GetDeclination(here.Value.LatitudeDeg, Wrap(here.Value.LongitudeDeg), 0, nowUtc);
            _expectedFieldMicroTesla = MagneticModel.TryGetField(here.Value.LatitudeDeg, Wrap(here.Value.LongitudeDeg), 0, nowUtc, out MagneticFieldVector field)
                ? field.FNT / 1000.0
                : 0;
        }

        private static double Wrap(double lon) => Angles.Wrap180(lon);

        /// <summary>The viewer's own geodetic position, when there is a position.</summary>
        public GeoPoint? DevicePosition
        {
            get
            {
                if (!Estimate.HasPosition) return null;
                ViewerPose(out Vec3d p, out _);
                return Registration.TrackingToGeodetic(p);
            }
        }

        /// <summary>The true bearing the viewer faces (the middle of the view), when the session is placed.</summary>
        public double? ViewerBearingDeg
        {
            get
            {
                if (!Estimate.IsPlaced) return null;
                ViewerPose(out _, out Quatd q);
                double azimuth = HeadingMath.ForwardAzimuthDeg(q);
                return double.IsNaN(azimuth) ? (double?)null : Angles.Wrap360(azimuth + Estimate.YawDeg);
            }
        }

        /// <summary>Where the sun is to aim at, or why not.</summary>
        public AimTarget TargetSun()
        {
            GeoPoint? here = DevicePosition;
            return here.HasValue ? AimCalibration.Sun(here.Value, DateTime.UtcNow) : AimTarget.Refused("Waiting for your position.");
        }

        /// <summary>Where a place is to aim at, or why not.</summary>
        public AimTarget TargetPlace(Place place)
        {
            GeoPoint? here = DevicePosition;
            return here.HasValue
                ? AimCalibration.Place(here.Value, Estimate.PositionSigmaM, place.Point, place.Name)
                : AimTarget.Refused("Waiting for your position.");
        }

        /// <summary>
        /// The user has the target in the middle of the view: north is now whatever makes the view face it. Refused when
        /// the view points nearly straight up or down, where its azimuth means little.
        /// </summary>
        public bool ConfirmAim(AimTarget target, out string problem)
        {
            problem = null;
            if (!target.Ok)
            {
                problem = target.Problem;
                return false;
            }
            ViewerPose(out _, out Quatd q);
            if (Math.Abs(HeadingMath.ForwardPitchDeg(q)) > 75)
            {
                problem = "Hold the view closer to level, then try again.";
                return false;
            }
            double yaw = HeadingMath.YawFromBearing(target.BearingDeg, HeadingMath.ForwardAzimuthDeg(q));
            Registration.SetAim(yaw, target.SigmaDeg, Now);
            // The confirmation screen reads Estimate in this frame, before the next Update.
            Registration.Solve(Now);
            return true;
        }

        public void ClearAim() => Registration.ClearAim();

        /// <summary>
        /// A position set by hand (a map, a list, a typed one, a nudge) for where the viewer is now. It replaces the one
        /// set before, and <see cref="Estimate"/> has it at once.
        /// </summary>
        public void SetManualPosition(GeoPoint position, double accuracyM)
        {
            ViewerPose(out Vec3d p, out _);
            Registration.SetManualPosition(position, accuracyM, p, Now);
            _manualSource = "set by hand";
            if (rememberManualPosition)
            {
                ISettingsStore store = ConfigOverrides.Store;
                store.SetString(ManualPositionPrefsKey, string.Format(CultureInfo.InvariantCulture, "{0:R},{1:R},{2:R}",
                    position.LatitudeDeg, position.LongitudeDeg, accuracyM));
                store.Save();
            }
            Registration.Solve(Now);
        }

        /// <summary>Moves the hand-set position by metres east and north (the user lining labels up by eye).</summary>
        public bool NudgeManualPosition(double eastM, double northM)
        {
            GeoPoint? here = DevicePosition;
            if (!here.HasValue) return false;
            var frame = new EnuFrame(here.Value.LatitudeDeg, here.Value.LongitudeDeg);
            GeoPoint moved = frame.ToGeodetic(eastM, northM, 0);
            SetManualPosition(new GeoPoint(moved.LatitudeDeg, moved.LongitudeDeg, 0), Math.Max(5, Estimate.PositionSigmaM));
            return true;
        }

        /// <summary>
        /// Forgets the position set by hand and the one remembered from last time. A position a source gave as set by hand
        /// (a launch option) is not the user's to forget here: it applies again, tied to where the device was when it
        /// came. Before 2026-12-01 Forget removed it too, and a headset without GPS was left with no position at all.
        /// </summary>
        public void ForgetManualPosition()
        {
            Registration.ClearManualPosition();
            _manualSource = "none";
            if (_givenFix.HasValue)
            {
                Registration.AddFix(_givenFix.Value);
                _manualSource = _givenFixSource;
            }
            if (rememberManualPosition)
            {
                ISettingsStore store = ConfigOverrides.Store;
                store.DeleteKey(ManualPositionPrefsKey);
                store.Save();
            }
            Registration.Solve(Now);
        }

        private void RestoreManualPosition()
        {
            string saved = ConfigOverrides.Store.GetString(ManualPositionPrefsKey);
            if (FixedLocationSource.TryParse(saved, out GeoPoint position, out double accuracy))
            {
                // A remembered position is where the user was last time: weaker than it was when set.
                ViewerPose(out Vec3d p, out _);
                Registration.SetManualPosition(position, Math.Max(accuracy, 50), p, Now);
                _manualSource = "remembered from last time";
            }
        }

        /// <summary>The tracking frame restarted (a new AR session, a headset recentre).</summary>
        public void OnTrackingReset(bool userStayedPut)
        {
            ViewerPose(out Vec3d p, out _);
            Registration.ResetTracking(p, Now, userStayedPut);
            // The launch position Forget would put back is tied to the new frame as the registration ties its own.
            if (_givenFix.HasValue && userStayedPut)
            {
                PositionFix g = _givenFix.Value;
                _givenFix = new PositionFix(g.Position, g.HorizontalAccuracyM, g.VerticalAccuracyM, p, Now, g.Kind);
            }
            else
            {
                _givenFix = null;
            }
            _wasPlaced = false;
            // Whoever shows the state next (Compass's Home, at once) sees north gone.
            Registration.Solve(Now);
        }

        /// <summary>
        /// True while a position set by hand is kept but not used, because a better automatic fix (a phone's GPS) is recent.
        /// </summary>
        public bool ManualPositionSetAside => Registration.ManualSetAside;

        /// <summary>A few lines for a diagnostics panel: what each source says and what the registration found.</summary>
        public string Describe()
        {
            var sb = new StringBuilder();
            RegistrationEstimate e = Estimate;
            sb.Append("Position: ");
            if (e.HasPosition)
            {
                GeoPoint? here = DevicePosition;
                string from = e.PositionKind == FixKind.Manual ? _manualSource : _lastFixSource;
                sb.AppendFormat(CultureInfo.InvariantCulture, "{0:0.00000}, {1:0.00000} ±{2:0} m, from {3}", here?.LatitudeDeg, here?.LongitudeDeg,
                    e.PositionSigmaM, from);
                if (Registration.ManualSetAside)
                    sb.Append('\n').Append("The position set by hand is set aside while ").Append(from).Append(" is better.");
            }
            else
            {
                sb.Append("none yet");
            }
            sb.Append('\n').Append("North: ");
            if (e.HasYaw) sb.AppendFormat(CultureInfo.InvariantCulture, "{0} ±{1:0.0}°", Describe(e.YawSource), e.YawSigmaDeg);
            else sb.Append(_registration != null && _registration.Compass.Refused > 0 ? "compass readings refused as disturbed" : "not found yet");
            sb.Append('\n').Append("Declination: ");
            if (!_declinationAt.HasValue) sb.Append("not worked out yet (it needs a position)");
            else if (_declination.HasValue)
                sb.AppendFormat(CultureInfo.InvariantCulture, "{0:0.0}° {1} ({2})", Math.Abs(_declination.DeclinationDeg),
                    _declination.DeclinationDeg >= 0 ? "E" : "W", MagneticModel.ModelName);
            else sb.Append(_declination.Status).Append(" (").Append(MagneticModel.ModelName).Append(')');
            foreach (ILocationSource s in _locations) sb.Append('\n').Append(s.Name).Append(": ").Append(s.State).Append(", ").Append(s.Status);
            foreach (IHeadingSource s in _headings) sb.Append('\n').Append(s.Name).Append(": ").Append(s.State).Append(", ").Append(s.Status);
            return sb.ToString();
        }

        private static string Describe(YawSource source)
        {
            switch (source)
            {
                case YawSource.Aim: return "aimed by hand";
                case YawSource.Compass: return "compass";
                case YawSource.Trajectory: return "your walk";
                case YawSource.Combined: return "compass, aim and walk";
                default: return "none";
            }
        }
    }
}

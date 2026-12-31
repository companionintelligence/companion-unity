using System;
using System.Collections.Generic;

namespace Companion.Geo.Registration
{
    /// <summary>Where a position came from.</summary>
    public enum FixKind
    {
        /// <summary>Satellite positioning on the device (a phone's GPS).</summary>
        Gnss,
        /// <summary>The OS's network location (Wi-Fi or cell), where a device without GPS has one.</summary>
        Network,
        /// <summary>Another device the user carries: their phone, directly or through their own CI-Server trail.</summary>
        Paired,
        /// <summary>Set by hand: picked on a map or typed. It never expires.</summary>
        Manual,
    }

    /// <summary>What the current north comes from.</summary>
    public enum YawSource
    {
        None,
        Compass,
        Aim,
        Trajectory,
        Combined,
    }

    /// <summary>A position, with where the device was in its tracking frame when the position was true.</summary>
    public readonly struct PositionFix
    {
        public readonly GeoPoint Position;
        /// <summary>Horizontal accuracy, metres (1 sigma, or the platform's 68 % radius).</summary>
        public readonly double HorizontalAccuracyM;
        /// <summary>Vertical accuracy, metres; NaN when the height is not known.</summary>
        public readonly double VerticalAccuracyM;
        /// <summary>The device's position in the tracking frame at <see cref="TimeS"/>.</summary>
        public readonly Vec3d TrackingPosition;
        public readonly double TimeS;
        public readonly FixKind Kind;

        public PositionFix(GeoPoint position, double horizontalAccuracyM, double verticalAccuracyM, Vec3d trackingPosition, double timeS, FixKind kind)
        {
            Position = position;
            HorizontalAccuracyM = horizontalAccuracyM;
            VerticalAccuracyM = verticalAccuracyM;
            TrackingPosition = trackingPosition;
            TimeS = timeS;
            Kind = kind;
        }
    }

    /// <summary>Tuning for <see cref="TrackingRegistration"/>. The defaults suit a phone or a headset walked about outdoors.</summary>
    public sealed class RegistrationSettings
    {
        /// <summary>Eye height above the ground, metres: where the device is assumed to be when no height is known.</summary>
        public double EyeHeightM { get; set; } = 1.6;

        /// <summary>A fix's weight halves every this many seconds: the tracking frame drifts, so old fixes say less.</summary>
        public double FixHalfLifeS { get; set; } = 90;

        /// <summary>
        /// Fixes older than this are dropped (manual ones never are). Longer than the 600 s that Android leaves between two
        /// fixes for an app with approximate location only, or its position would go before the next one comes.
        /// </summary>
        public double MaxFixAgeS { get; set; } = 900;

        /// <summary>At most this many fixes are kept; the oldest go first.</summary>
        public int MaxFixes { get; set; } = 120;

        /// <summary>No fix is trusted to better than this, metres.</summary>
        public double AccuracyFloorM { get; set; } = 3;

        /// <summary>A height whose vertical accuracy is this good or better is used, metres.</summary>
        public double TrustedVerticalAccuracyM { get; set; } = 25;

        /// <summary>
        /// Consecutive GPS fixes share most of their error (multipath, the same satellites), so the walked track is worth
        /// this many times less than independent fixes would be when it sets north.
        /// </summary>
        public double TrajectoryCorrelationFactor { get; set; } = 4;

        /// <summary>The walked track sets north only once it is this good or better, degrees (1 sigma).</summary>
        public double MaxTrajectorySigmaDeg { get; set; } = 25;

        /// <summary>
        /// Whether the compass always keeps a say after the user has aimed. Off: an aim wins only while it is better
        /// than one compass reading. One that is worse, as "I face north" (about 20 degrees) usually is, or one the
        /// tracking frame's drift has worn down, sits beside the compass instead. Either way, beside an aim the
        /// compass counts as one reading.
        /// </summary>
        public bool CompassAfterAim { get; set; }

        /// <summary>How fast an aim's variance grows, deg^2 per second: the tracking frame's own yaw drift.</summary>
        public double AimDriftDeg2PerS { get; set; } = 0.003;

        /// <summary>The floating origin moves to the user when they are this far from it, metres.</summary>
        public double RecenterDistanceM { get; set; } = FloatingOrigin.RecenterDistanceM;
    }

    /// <summary>What <see cref="TrackingRegistration.Solve"/> found.</summary>
    public readonly struct RegistrationEstimate
    {
        public readonly bool HasPosition;
        public readonly bool HasYaw;
        public readonly GeoPoint Origin;
        /// <summary>bearing = tracking azimuth + yaw, degrees, [-180, 180).</summary>
        public readonly double YawDeg;
        public readonly double YawSigmaDeg;
        public readonly YawSource YawSource;
        /// <summary>Where the tracking frame's origin is in the floating origin's east-up-north frame (Unity axes).</summary>
        public readonly Vec3d Translation;
        public readonly double PositionSigmaM;
        public readonly FixKind PositionKind;
        /// <summary>Whether heights are real (a trusted vertical fix) rather than eye level over the assumed ground.</summary>
        public readonly bool HeightKnown;

        public RegistrationEstimate(bool hasPosition, bool hasYaw, GeoPoint origin, double yawDeg, double yawSigmaDeg, YawSource yawSource,
            Vec3d translation, double positionSigmaM, FixKind positionKind, bool heightKnown)
        {
            HasPosition = hasPosition;
            HasYaw = hasYaw;
            Origin = origin;
            YawDeg = yawDeg;
            YawSigmaDeg = yawSigmaDeg;
            YawSource = yawSource;
            Translation = translation;
            PositionSigmaM = positionSigmaM;
            PositionKind = positionKind;
            HeightKnown = heightKnown;
        }

        /// <summary>Whether content can be placed in the world: a position and a north.</summary>
        public bool IsPlaced => HasPosition && HasYaw;
    }

    /// <summary>
    /// Ties a device's tracking frame (AR Foundation's session space, or a headset's) to the earth. The tracking frame
    /// is gravity-aligned (y up) with an unknown yaw and origin; the earth frame is the east-up-north frame of a floating
    /// origin near the user. The link is a turn about up by <c>yaw</c> and a translation:
    /// <c>enu = R(yaw) * tracking + translation</c>.
    ///
    /// North comes from up to three sources, combined by their information (1 / variance):
    /// <list type="bullet">
    /// <item>a compass (a magnetometer and the declination), through a gated <see cref="YawFilter"/>;</item>
    /// <item>an aim at the sun or at a place, which wins over the compass while it is the better of the two, unless
    /// <see cref="RegistrationSettings.CompassAfterAim"/>;</item>
    /// <item>the walked track: positions over time against the tracking frame's own path, a 2D Procrustes fit, which
    /// needs no magnetometer and takes over as the user walks.</item>
    /// </list>
    /// A manual position takes precedence until a more accurate automatic fix is recent. For automatic positioning,
    /// the translation is the weighted mean of the fixes, with older fixes weighing less. Heights come from
    /// fixes with a trusted vertical accuracy, or else from eye height over the assumed ground.
    /// </summary>
    public sealed class TrackingRegistration
    {
        private readonly RegistrationSettings _settings;
        private readonly List<PositionFix> _fixes = new List<PositionFix>();
        private readonly YawFilter _compass = new YawFilter();
        private FloatingOrigin _origin;
        private bool _hasAim;
        private double _aimYawDeg;
        private double _aimVarianceDeg2;
        private double _aimTimeS;
        private double? _verticalAnchor;
        private RegistrationEstimate _estimate;

        public TrackingRegistration(RegistrationSettings settings = null)
        {
            _settings = settings ?? new RegistrationSettings();
        }

        public RegistrationSettings Settings => _settings;

        public RegistrationEstimate Current => _estimate;

        public YawFilter Compass => _compass;

        public bool HasAim => _hasAim;

        public IReadOnlyList<PositionFix> Fixes => _fixes;

        /// <summary>
        /// True after <see cref="Solve"/> while a position set by hand is kept but not used, because a better automatic
        /// fix is recent (a phone's GPS): the position is the automatic fix's, not the one set by hand.
        /// </summary>
        public bool ManualSetAside { get; private set; }

        private double? _groundHeightM;

        /// <summary>
        /// The height of the ground under the user above the ellipsoid, when an elevation source knows it. Setting it
        /// lays heights out again from the next solve.
        /// </summary>
        public double? GroundHeightM
        {
            get => _groundHeightM;
            set
            {
                _groundHeightM = value;
                _verticalAnchor = null;
            }
        }

        /// <summary>Raised when the floating origin moves; everything placed by geodetic coordinates must be placed again.</summary>
        public event Action<GeoPoint> OriginMoved;

        /// <summary>Whether <see cref="AddFix"/> takes a fix: a valid position and a finite, positive accuracy.</summary>
        public static bool IsUsable(PositionFix fix) =>
            fix.Position.IsValid && fix.HorizontalAccuracyM > 0 && !double.IsInfinity(fix.HorizontalAccuracyM);

        public void AddFix(PositionFix fix)
        {
            if (!IsUsable(fix)) return;
            if (fix.Kind == FixKind.Manual)
            {
                _fixes.RemoveAll(f => f.Kind == FixKind.Manual);
            }
            _fixes.Add(fix);
            if (_origin == null)
            {
                _origin = new FloatingOrigin(new GeoPoint(fix.Position.LatitudeDeg, fix.Position.LongitudeDeg, 0));
            }
        }

        /// <summary>A position set by hand, where the device is now in its tracking frame.</summary>
        public void SetManualPosition(GeoPoint position, double accuracyM, Vec3d trackingPosition, double timeS) =>
            AddFix(new PositionFix(position, accuracyM, double.NaN, trackingPosition, timeS, FixKind.Manual));

        public void ClearManualPosition() => _fixes.RemoveAll(f => f.Kind == FixKind.Manual);

        /// <summary>Remove the phone's track and its origin, retaining independent manual and device readings.</summary>
        public void ClearPairedPosition(double nowS)
        {
            Prune(nowS);
            _fixes.RemoveAll(f => f.Kind == FixKind.Paired);
            _origin = null;
            _verticalAnchor = null;
            if (_fixes.Count > 0)
            {
                GeoPoint last = _fixes[_fixes.Count - 1].Position;
                _origin = new FloatingOrigin(new GeoPoint(last.LatitudeDeg, last.LongitudeDeg, 0));
            }
            Solve(nowS);
            if (_origin != null) OriginMoved?.Invoke(_origin.Origin);
        }

        /// <summary>A yaw from the compass; false when the filter refused it as an outlier.</summary>
        public bool AddCompassYaw(double yawDeg, double sigmaDeg, double timeS) => _compass.Update(yawDeg, sigmaDeg, timeS);

        /// <summary>A yaw from an aim at the sun or a place (see <see cref="Heading.AimCalibration"/>).</summary>
        public void SetAim(double yawDeg, double sigmaDeg, double timeS)
        {
            _hasAim = true;
            _aimYawDeg = Angles.Wrap180(yawDeg);
            _aimVarianceDeg2 = sigmaDeg * sigmaDeg;
            _aimTimeS = timeS;
        }

        public void ClearAim() => _hasAim = false;

        /// <summary>
        /// Whether the compass counts towards north, given the aim's variance now. An aim silences it only while the aim
        /// is the better of the two: a fresh aim at the sun or a place (about 1.5 to 3 degrees) wins over a compass reading
        /// (4 to 15 degrees, more where the field is steep), until the tracking frame's drift makes it worse than one.
        /// A rough aim, such as "I face north" at 20 degrees, silences it only where a reading is worse still.
        /// </summary>
        private bool CompassCounts(double aimVarianceDeg2)
        {
            if (!_hasAim || _settings.CompassAfterAim) return true;
            double reading = _compass.LastMeasurementSigmaDeg;
            return aimVarianceDeg2 > reading * reading;
        }

        /// <summary>
        /// The tracking frame was reset (a new AR session, a headset recentre): every tracking position and yaw so far is
        /// meaningless. Fixes and north are dropped. Only when the caller says the user has not moved, a manual position and
        /// the newest automatic one are kept, tied to where the device is now. The automatic one keeps its time, so that it
        /// ages as before: with approximate location only, Android gives the next one after 10 minutes.
        /// </summary>
        public void ResetTracking(Vec3d trackingPositionNow, double timeS, bool keepManualHere)
        {
            PositionFix? manual = null;
            PositionFix? automatic = null;
            foreach (PositionFix f in _fixes)
            {
                if (f.Kind == FixKind.Manual) manual = f;
                else if (!automatic.HasValue || f.TimeS >= automatic.Value.TimeS) automatic = f;
            }
            _fixes.Clear();
            _compass.Reset();
            _hasAim = false;
            _verticalAnchor = null;
            if (keepManualHere && manual.HasValue)
            {
                PositionFix m = manual.Value;
                _fixes.Add(new PositionFix(m.Position, m.HorizontalAccuracyM, m.VerticalAccuracyM, trackingPositionNow, timeS, FixKind.Manual));
            }
            if (keepManualHere && automatic.HasValue)
            {
                PositionFix a = automatic.Value;
                _fixes.Add(new PositionFix(a.Position, a.HorizontalAccuracyM, a.VerticalAccuracyM, trackingPositionNow, a.TimeS, a.Kind));
            }
        }

        /// <summary>Works out the registration at a time; also returned by <see cref="Current"/>.</summary>
        public RegistrationEstimate Solve(double nowS)
        {
            Prune(nowS);
            if (_fixes.Count == 0 || _origin == null)
            {
                ManualSetAside = false;
                _estimate = new RegistrationEstimate(false, false, _origin?.Origin ?? default, 0, double.PositiveInfinity, YawSource.None,
                    Vec3d.Zero, double.PositiveInfinity, FixKind.Manual, false);
                return _estimate;
            }

            // Select the source before recentering. A launch position can be on another continent
            // from the headset's network fix. The unused source must not move the tangent plane.
            PositionFix latest = LatestActiveFix(nowS);
            if (_origin.NeedsRecenter(latest.Position.LatitudeDeg, latest.Position.LongitudeDeg, _settings.RecenterDistanceM))
            {
                _origin.SetOrigin(new GeoPoint(latest.Position.LatitudeDeg, latest.Position.LongitudeDeg, 0));
                _verticalAnchor = null;
                OriginMoved?.Invoke(_origin.Origin);
            }

            List<(PositionFix fix, Vec3d enu, double weight)> used = WeightedFixes(nowS, latest.Kind == FixKind.Manual);

            // North.
            var sources = new List<(double deg, double weight)>();
            YawSource source = YawSource.None;
            int count = 0;
            double aimVariance = double.PositiveInfinity;
            if (_hasAim)
            {
                aimVariance = _aimVarianceDeg2 + _settings.AimDriftDeg2PerS * Math.Max(0, nowS - _aimTimeS);
                sources.Add((_aimYawDeg, 1 / aimVariance));
                source = YawSource.Aim;
                count++;
            }
            if (_compass.HasValue && CompassCounts(aimVariance))
            {
                double sigma = _compass.SigmaAt(nowS);
                // Beside an aim the compass is worth one reading: its readings share their bias, which no number of them
                // averages away, and the filter's own sigma would let ten readings a second drown the aim.
                if (_hasAim) sigma = Math.Max(sigma, _compass.LastMeasurementSigmaDeg);
                sources.Add((_compass.YawDeg, 1 / (sigma * sigma)));
                source = YawSource.Compass;
                count++;
            }
            if (TryTrajectoryYaw(used, out double trajectoryYaw, out double trajectoryInfo) &&
                1 / Math.Sqrt(trajectoryInfo) * Angles.RadToDeg <= _settings.MaxTrajectorySigmaDeg)
            {
                double sigmaDeg = 1 / Math.Sqrt(trajectoryInfo) * Angles.RadToDeg;
                sources.Add((trajectoryYaw, 1 / (sigmaDeg * sigmaDeg)));
                source = YawSource.Trajectory;
                count++;
            }
            if (count > 1) source = YawSource.Combined;

            bool hasYaw = false;
            double yaw = 0;
            double yawSigma = double.PositiveInfinity;
            if (count > 0)
            {
                double totalWeight = 0;
                foreach (var s in sources) totalWeight += s.weight;
                if (Angles.TryCircularMean(sources, out double mean, out _))
                {
                    hasYaw = true;
                    yaw = Angles.Wrap180(mean);
                    yawSigma = Math.Sqrt(1 / totalWeight);
                }
            }

            // Where the tracking frame sits.
            Quatd r = Quatd.FromYawDeg(yaw);
            double sumW = 0, sumX = 0, sumZ = 0, info = 0;
            FixKind dominant = latest.Kind;
            double best = 0;
            double bestSigma = double.PositiveInfinity;
            foreach (var (fix, enu, weight) in used)
            {
                Vec3d turned = r.Rotate(fix.TrackingPosition);
                sumW += weight;
                sumX += weight * (enu.X - turned.X);
                sumZ += weight * (enu.Z - turned.Z);
                info += weight;
                bestSigma = Math.Min(bestSigma, Math.Max(_settings.AccuracyFloorM, fix.HorizontalAccuracyM));
                if (weight > best)
                {
                    best = weight;
                    dominant = fix.Kind;
                }
            }

            double ty = VerticalTranslation(used, latest, out bool heightKnown);
            var translation = new Vec3d(sumX / sumW, ty, sumZ / sumW);
            // Consecutive fixes share most of their error (the same satellites, multipath, a phone's fused location), so
            // many of them are worth no more than the best one: the accuracy never reads better than that. Taken as
            // independent, a minute of 1 Hz GPS fixes read "±0 m" (phone emulator, 2026-12-01).
            double positionSigma = Math.Max(Math.Sqrt(1 / info), bestSigma);
            _estimate = new RegistrationEstimate(true, hasYaw, _origin.Origin, yaw, yawSigma, source, translation,
                positionSigma, dominant, heightKnown);
            return _estimate;
        }

        /// <summary>The east-up-north position (Unity axes, floating origin) of a tracking-frame point.</summary>
        public Vec3d TrackingToEnu(Vec3d tracking) =>
            Quatd.FromYawDeg(_estimate.YawDeg).Rotate(tracking) + _estimate.Translation;

        /// <summary>The tracking-frame point of an east-up-north position (Unity axes, floating origin).</summary>
        public Vec3d EnuToTracking(Vec3d enu) =>
            Quatd.FromYawDeg(-_estimate.YawDeg).Rotate(enu - _estimate.Translation);

        public GeoPoint TrackingToGeodetic(Vec3d tracking)
        {
            if (_origin == null) throw new InvalidOperationException("no position yet");
            return _origin.ToGeodetic(TrackingToEnu(tracking));
        }

        public Vec3d GeodeticToTracking(GeoPoint point)
        {
            if (_origin == null) throw new InvalidOperationException("no position yet");
            return EnuToTracking(_origin.ToLocal(point));
        }

        /// <summary>The floating origin's east-up-north position of a geodetic point (Unity axes).</summary>
        public Vec3d GeodeticToEnu(GeoPoint point)
        {
            if (_origin == null) throw new InvalidOperationException("no position yet");
            return _origin.ToLocal(point);
        }

        /// <summary>
        /// Where to put a content root whose children are laid out in east-up-north metres (Unity axes) of the floating
        /// origin: its position in the tracking frame, and its yaw (Unity: <c>Quaternion.Euler(0, rootYawDeg, 0)</c>).
        /// </summary>
        public void EnuRootPose(out Vec3d rootPosition, out double rootYawDeg)
        {
            rootYawDeg = -_estimate.YawDeg;
            rootPosition = Quatd.FromYawDeg(rootYawDeg).Rotate(-_estimate.Translation);
        }

        private void Prune(double nowS)
        {
            _fixes.RemoveAll(f => f.Kind != FixKind.Manual && nowS - f.TimeS > _settings.MaxFixAgeS);
            while (_fixes.Count > _settings.MaxFixes)
            {
                int oldest = _fixes.FindIndex(f => f.Kind != FixKind.Manual);
                if (oldest < 0) break;
                _fixes.RemoveAt(oldest);
            }
        }

        private PositionFix LatestActiveFix(double nowS)
        {
            // AddFix keeps at most one manual fix. Keep the automatic history for when the user
            // clears their position or a better fix arrives, but never average the two locations.
            PositionFix? manual = null;
            PositionFix? automatic = null;
            double bestRecent = double.PositiveInfinity;
            foreach (PositionFix fix in _fixes)
            {
                if (fix.Kind == FixKind.Manual)
                {
                    manual = fix;
                    continue;
                }
                automatic = fix;
                if (nowS - fix.TimeS < 60) bestRecent = Math.Min(bestRecent, fix.HorizontalAccuracyM);
            }
            ManualSetAside = manual.HasValue && bestRecent < manual.Value.HorizontalAccuracyM;
            return manual.HasValue && !ManualSetAside ? manual.Value : automatic.Value;
        }

        private List<(PositionFix fix, Vec3d enu, double weight)> WeightedFixes(double nowS, bool useManual)
        {
            var used = new List<(PositionFix, Vec3d, double)>(useManual ? 1 : _fixes.Count);
            foreach (PositionFix f in _fixes)
            {
                if ((f.Kind == FixKind.Manual) != useManual) continue;
                double sigma = Math.Max(_settings.AccuracyFloorM, f.HorizontalAccuracyM);
                double decay = useManual ? 1 : Math.Pow(0.5, Math.Max(0, nowS - f.TimeS) / _settings.FixHalfLifeS);
                used.Add((f, _origin.ToLocal(f.Position), decay / (sigma * sigma)));
            }
            return used;
        }

        /// <summary>
        /// North from the walked track: the turn that best lays the tracking frame's path on the fixes (weighted 2D
        /// Procrustes), and its information, rad^-2: the sum over fixes of weight times squared distance from the centroid,
        /// divided by the correlation factor.
        /// </summary>
        private bool TryTrajectoryYaw(List<(PositionFix fix, Vec3d enu, double weight)> used, out double yawDeg, out double information)
        {
            yawDeg = 0;
            information = 0;
            double w = 0, px = 0, pz = 0, gx = 0, gz = 0;
            int n = 0;
            foreach (var (fix, enu, weight) in used)
            {
                if (fix.Kind == FixKind.Manual) continue;
                w += weight;
                px += weight * fix.TrackingPosition.X;
                pz += weight * fix.TrackingPosition.Z;
                gx += weight * enu.X;
                gz += weight * enu.Z;
                n++;
            }
            if (n < 3 || w <= 0) return false;
            px /= w;
            pz /= w;
            gx /= w;
            gz /= w;

            double c = 0, s = 0, spread = 0;
            foreach (var (fix, enu, weight) in used)
            {
                if (fix.Kind == FixKind.Manual) continue;
                double ax = fix.TrackingPosition.X - px, az = fix.TrackingPosition.Z - pz;
                double bx = enu.X - gx, bz = enu.Z - gz;
                c += weight * (bx * ax + bz * az);
                s += weight * (bx * az - bz * ax);
                spread += weight * (ax * ax + az * az);
            }
            if (spread <= 0 || (Math.Abs(c) < 1e-12 && Math.Abs(s) < 1e-12)) return false;
            yawDeg = Angles.Wrap180(Math.Atan2(s, c) * Angles.RadToDeg);
            information = spread / _settings.TrajectoryCorrelationFactor;
            return information > 0;
        }

        private double VerticalTranslation(List<(PositionFix fix, Vec3d enu, double weight)> used, PositionFix latest, out bool heightKnown)
        {
            double sum = 0, weights = 0;
            foreach (var (fix, enu, _) in used)
            {
                double v = fix.VerticalAccuracyM;
                if (!(v > 0) || v > _settings.TrustedVerticalAccuracyM) continue;
                double w = 1 / (Math.Max(1, v) * Math.Max(1, v));
                sum += w * (enu.Y - fix.TrackingPosition.Y);
                weights += w;
            }
            if (weights > 0)
            {
                heightKnown = true;
                _verticalAnchor = sum / weights;
                return _verticalAnchor.Value;
            }

            heightKnown = GroundHeightM.HasValue;
            if (!_verticalAnchor.HasValue)
            {
                // Eye height over the ground, where the device was at the first fix.
                double ground = GroundHeightM ?? 0;
                double groundUp = _origin.ToLocal(new GeoPoint(latest.Position.LatitudeDeg, latest.Position.LongitudeDeg, ground)).Y;
                _verticalAnchor = groundUp + _settings.EyeHeightM - latest.TrackingPosition.Y;
            }
            return _verticalAnchor.Value;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Companion.Core.Devices;
using Companion.Core.Net;
using Companion.Core.Settings;
using Companion.Core.UI;
using Companion.Core.XR;
using Companion.Geo;
using Companion.Geo.Heading;
using Companion.Geo.Places;
using Companion.Geo.Registration;
using Companion.Geo.Unity;
using UnityEngine;
using UnityEngine.XR;

namespace Companion.Apps.Compass
{
    /// <summary>
    /// Companion Compass in Unity: places and the user's own memories around them, labelled where they are in the world.
    /// It sits beside core's <see cref="CompanionRig"/> in the Compass scene and builds the rest from code, per device:
    /// <list type="bullet">
    /// <item><b>Phones:</b> GPS and the magnetometer (Android through JNI and the Input System, iPhone through the geo
    /// package's CoreLocation plug-in), AR tracking in between, and the user's walk; aim at the sun or a place to correct
    /// north by hand.</item>
    /// <item><b>Headsets</b> (Quest 3, PICO 4 Pro, XREAL Aura), none of which has GPS: the network location where the OS
    /// has one, the newest point of the user's phone's trail on their own CI-Server, or a position set by hand (a launch
    /// option, "I am at" a place, a nudge); north only by aiming at the sun or a place, since none has a compass the app
    /// can use.</item>
    /// <item><b>macOS and the Editor:</b> a set position, north straight ahead, mouse look, and the same labels: a map of
    /// what is around, without AR.</item>
    /// </list>
    /// </summary>
    [RequireComponent(typeof(CompanionRig))]
    public sealed class CompassApp : MonoBehaviour
    {
        public CompassSettings settings;

        private enum Mode
        {
            Home,
            AimSun,
            PickPlace,
            AimPlace,
            Position,
            Account,
            NavigationPicker,
            Navigation,
        }

        private CompanionRig _rig;
        private GeoSession _session;
        private PlaceFeed _feed;
        private MemoryConnection _memory;
        private CompassUi _ui;
        private CompassCardinalDisplay _cardinals;
        private PortalAccount _portalAccount;
        private UiTheme _theme;
        private readonly Dictionary<string, PlaceLabel> _labels = new Dictionary<string, PlaceLabel>();
        private Mode _mode = Mode.Home;
        private Place _aimPlace;
        private Place _navigationTarget;
        private string _message;
        private float _nextStatus;
        private float _nextLayout;
        private float _positionStepM = 10f;
        private string _addressQuery = string.Empty;
        private string _positionMessage;
        private bool _isHeadset;
        private bool _isDesktop;
        private TrailLocationSource _trail;
        private readonly List<XRInputSubsystem> _inputSubsystems = new List<XRInputSubsystem>();
#if UNITY_ANDROID && !UNITY_EDITOR
        private UnityEngine.Android.PermissionCallbacks _handTrackingPermissionCallbacks;
#endif

        private float RenderDistance => settings != null ? settings.labelRenderDistanceM : 60f;

        private void Start()
        {
            _rig = CompanionRig.Instance != null ? CompanionRig.Instance : GetComponent<CompanionRig>();
            DeviceTraits traits = _rig.Traits;
            _isHeadset = traits.IsHeadset;
            _isDesktop = traits.Stack == XrStack.None;
#if UNITY_ANDROID && !UNITY_EDITOR
            if (traits.Device == CompanionDevice.XrealAura &&
                !UnityEngine.Android.Permission.HasUserAuthorizedPermission("android.permission.HAND_TRACKING"))
            {
                _handTrackingPermissionCallbacks = new UnityEngine.Android.PermissionCallbacks();
                _handTrackingPermissionCallbacks.PermissionGranted += permission =>
                    Debug.Log("[Compass] Android XR hand tracking permission granted.");
                _handTrackingPermissionCallbacks.PermissionDenied += permission =>
                    Debug.LogWarning("[Compass] Android XR hand tracking permission denied; the panel will stay in front of the viewer.");
                UnityEngine.Android.Permission.RequestUserPermission("android.permission.HAND_TRACKING", _handTrackingPermissionCallbacks);
            }
#endif
            _theme = UiTheme.For(traits.Display);
            LaunchOptions launch = LaunchOptions.Read();

            var sessionGo = new GameObject("Geo Session");
            sessionGo.transform.SetParent(transform, false);
            _session = sessionGo.AddComponent<GeoSession>();
            _session.trackingSpace = _rig.Origin != null ? _rig.Origin.transform : _rig.transform;
            _session.viewer = _rig.Head;
            _session.OriginMoved += () => { foreach (PlaceLabel label in _labels.Values) label.GetComponent<GeoAnchor>().Place(); };
            _session.Placed += LogPlaced;

            _memory = CreateMemoryConnection(launch);
            AddSources(traits, launch);

            _feed = new PlaceFeed
            {
                Memory = settings == null || settings.memories ? _memory : null,
                RadiusM = settings != null ? settings.placeRadiusM : 5000,
                UseWikipedia = settings == null || settings.wikipedia,
                UseOverpass = settings == null || settings.openStreetMap,
            };
            _feed.Changed += LayOutLabels;
            // Counts and failures only (no coordinates or addresses), so a device log says what each source answered.
            _feed.Changed += () => Debug.Log("[Compass] Places refreshed: " + _feed.Describe() + "; " + _labels.Count + " labels.");

            _ui = CompassUi.Create(traits, _rig);
            _portalAccount = gameObject.AddComponent<PortalAccount>();
            EndpointCheck portal = settings != null && settings.endpoints != null
                ? settings.endpoints.Resolve(CompanionService.Portal)
                : default;
            _portalAccount.Configure(portal.IsUsable ? portal.Url.ToString() : null);
            _portalAccount.Changed += OnAccountChanged;
            _cardinals = new CompassCardinalDisplay(_session, _rig.Camera);
            ShowHome();
            WatchForRecentres();
            Debug.Log("[Compass] Started on " + traits.DisplayName + " with " + SourceList() + ".");
        }

        /// <summary>The sources and their states, without their status lines (a set position's carries its coordinates).</summary>
        private string SourceList()
        {
            List<string> names = _session.LocationSources.Select(s => s.Name + " (" + s.State + ")")
                .Concat(_session.HeadingSources.Select(s => s.Name + " (" + s.State + ")")).ToList();
            return names.Count > 0 ? string.Join(", ", names) : "no sources";
        }

        /// <summary>
        /// Logs the first placement (and each one after a reset) with its accuracy and sources. No coordinates: device logs
        /// end up in bug reports.
        /// </summary>
        private void LogPlaced()
        {
            RegistrationEstimate e = _session.Estimate;
            Debug.Log(string.Format(CultureInfo.InvariantCulture, "[Compass] Placed: position ±{0:0} m ({1}), north ±{2:0.0}° ({3}).",
                e.PositionSigmaM, KindName(e.PositionKind), e.YawSigmaDeg, YawName(e.YawSource)));
        }

        private void OnDestroy()
        {
            foreach (XRInputSubsystem s in _inputSubsystems) s.trackingOriginUpdated -= OnRecentred;
            if (_portalAccount != null) _portalAccount.Changed -= OnAccountChanged;
            _cardinals?.Dispose();
        }

        private MemoryConnection CreateMemoryConnection(LaunchOptions launch)
        {
            string url = launch.MemoryUrl;
            if (string.IsNullOrEmpty(url) && settings != null && settings.endpoints != null)
            {
                EndpointCheck check = settings.endpoints.Resolve(CompanionService.Memory);
                if (check.IsUsable) url = check.Url.ToString();
            }
            return string.IsNullOrEmpty(url) ? null : new MemoryConnection(url, launch.MemoryApiKey);
        }

        private void AddSources(DeviceTraits traits, LaunchOptions launch)
        {
            switch (traits.Device)
            {
                case CompanionDevice.AndroidPhone:
                    _session.AddLocationSource(new AndroidLocationSource(useGnss: true));
                    _session.AddHeadingSource(new InputSystemMagnetometerSource());
                    break;
                case CompanionDevice.IPhone:
                    _session.AddLocationSource(new IosLocationSource());
                    _session.AddHeadingSource(new IosHeadingSource());
                    break;
                case CompanionDevice.Quest3:
                case CompanionDevice.Pico4Pro:
                case CompanionDevice.XrealAura:
                    // No GPS: whatever network location the OS has. A headset's magnetometer, where it has one, is not
                    // exposed, and the Aura's puck sits in a pocket, so north comes from an aim.
                    _session.AddLocationSource(new AndroidLocationSource(useGnss: true));
                    break;
                default:
                    // macOS and the Editor: stand at the set place, with north straight ahead (+z).
                    var simulated = new FixedLocationSource("Simulated position", FixKind.Gnss);
                    simulated.Set(new GeoPoint(settings != null ? settings.simulatedLatitude : 37.8047,
                        settings != null ? settings.simulatedLongitude : -122.443), 5);
                    _session.AddLocationSource(simulated);
                    _session.Registration.SetAim(0, 0.1, GeoSession.Now);
                    break;
            }

            if (_memory != null && traits.IsHeadset)
            {
                // The phone in the user's pocket records the trail; a phone has its own GPS and does not need it.
                _trail = new TrailLocationSource(_memory);
                _session.AddLocationSource(_trail);
            }

            if (FixedLocationSource.TryParse(launch.Position, out GeoPoint start, out double accuracy))
            {
                var given = new FixedLocationSource("Launch position", FixKind.Manual);
                given.Set(start, accuracy);
                _session.AddLocationSource(given);
            }
        }

        private void Update()
        {
            if (_session == null) return;
            _cardinals?.Refresh();
            GeoPoint? here = _session.DevicePosition;
            if (here.HasValue && _feed != null && _feed.NeedsRefresh(here.Value)) _ = _feed.RefreshAsync(here.Value);

            if (Time.unscaledTime >= _nextLayout && here.HasValue)
            {
                // Stacking depends on where the user stands, so it is worked out again as they move.
                _nextLayout = Time.unscaledTime + 5f;
                LayOutLabels();
            }
            if (Time.unscaledTime >= _nextStatus)
            {
                _nextStatus = Time.unscaledTime + 0.5f;
                if (_ui == null) return;
                _ui.SetStatus(StatusLine());
                foreach (PlaceLabel label in _labels.Values) label.gameObject.SetActive(_session.Estimate.IsPlaced);
                if (_mode == Mode.Home) _ui.SetBody(HomeBody());
                else if (_mode == Mode.Navigation) _ui.SetBody(NavigationBody());
            }
        }

        private string StatusLine()
        {
            RegistrationEstimate e = _session.Estimate;
            string position = e.HasPosition
                ? string.Format(CultureInfo.InvariantCulture, "Position ±{0:0} m ({1})", e.PositionSigmaM, KindName(e.PositionKind))
                : "No position yet";
            string north = e.HasYaw
                ? string.Format(CultureInfo.InvariantCulture, "north ±{0:0}° ({1})", e.YawSigmaDeg, YawName(e.YawSource))
                : "no north yet";
            string declination = _session.Declination.HasValue
                ? string.Format(CultureInfo.InvariantCulture, "declination {0:0.0}°{1}", Math.Abs(_session.Declination.DeclinationDeg),
                    _session.Declination.DeclinationDeg >= 0 ? "E" : "W")
                : string.Empty;
            string places = _labels.Count + " labels · " + _feed.Describe();
            // ODbL asks for the attribution wherever OpenStreetMap data is shown.
            return position + " · " + north + (declination.Length > 0 ? " · " + declination : string.Empty) + "\n" + places +
                   "\nPlaces from Wikipedia and © OpenStreetMap contributors";
        }

        private static string KindName(FixKind kind)
        {
            switch (kind)
            {
                case FixKind.Gnss: return "GPS";
                case FixKind.Network: return "network";
                case FixKind.Paired: return "your phone's trail";
                default: return "set by hand";
            }
        }

        private static string YawName(YawSource source)
        {
            switch (source)
            {
                case YawSource.Aim: return "aimed";
                case YawSource.Compass: return "compass";
                case YawSource.Trajectory: return "your walk";
                case YawSource.Combined: return "compass and more";
                default: return "none";
            }
        }

        // ---- Labels ----------------------------------------------------------------------------------------------

        private void LayOutLabels()
        {
            GeoPoint? here = _session.DevicePosition;
            if (!here.HasValue) return;
            var options = new SelectionOptions
            {
                MaxLabels = settings != null ? settings.maxLabels : 30,
                MaxDistanceM = settings != null ? settings.maxLabelDistanceM : 20000,
            };
            List<LabelledPlace> chosen = PlaceSelection.Select(_feed.Places(), here.Value, options);
            var keep = new HashSet<string>();
            foreach (LabelledPlace l in chosen)
            {
                keep.Add(l.Place.Id);
                if (_labels.TryGetValue(l.Place.Id, out PlaceLabel existing))
                {
                    existing.SetStack(l.Stack);
                    existing.Selected = IsSamePlace(existing.Place, _navigationTarget) ||
                                        (_mode == Mode.AimPlace && IsSamePlace(existing.Place, _aimPlace));
                    continue;
                }
                PlaceLabel label = PlaceLabel.Create(_session, l.Place, l.Stack, _theme, _rig.Camera, RenderDistance);
                label.Clicked += OnLabelClicked;
                label.Selected = IsSamePlace(label.Place, _navigationTarget) ||
                                 (_mode == Mode.AimPlace && IsSamePlace(label.Place, _aimPlace));
                _labels[l.Place.Id] = label;
            }
            foreach (string id in _labels.Keys.Where(id => !keep.Contains(id)).ToList())
            {
                Destroy(_labels[id].gameObject);
                _labels.Remove(id);
            }
        }

        private void OnLabelClicked(PlaceLabel label)
        {
            if (_mode == Mode.NavigationPicker || _mode == Mode.Navigation)
                StartNavigation(label.Place);
            else if (_mode == Mode.PickPlace || _mode == Mode.AimPlace || _mode == Mode.Home)
                StartAimAtPlace(label.Place);
        }

        // ---- Screens ---------------------------------------------------------------------------------------------

        private void ShowHome()
        {
            _mode = Mode.Home;
            _ui.ReticleVisible = false;
            var screen = new CompassUi.Screen { Title = "Companion Compass", Body = HomeBody() };

            if (!_isDesktop)
            {
                screen.Actions.Add(("Aim at the sun", StartAimAtSun));
                screen.Actions.Add(("Aim at a place", ShowPickPlace));
            }
            screen.Actions.Add(("Navigate", ShowNavigation));
            screen.Actions.Add(("Position", ShowPosition));
            screen.Actions.Add(("Refresh", () =>
            {
                GeoPoint? here = _session.DevicePosition;
                if (here.HasValue) _ = _feed.RefreshAsync(here.Value);
            }));
            screen.Actions.Add(("Account", ShowAccount));
            _ui.Show(screen);
        }

        private void ShowAccount()
        {
            _mode = Mode.Account;
            _ui.ReticleVisible = false;
            var screen = new CompassUi.Screen
            {
                Title = "Companion Account",
                Body = _portalAccount != null && _portalAccount.IsSignedIn
                    ? "Signed in as " + (_portalAccount.Email.Length > 0 ? _portalAccount.Email : "your account") + "."
                    : "Sign in with your Companion Intelligence account in the browser on this headset.",
            };

            if (_portalAccount != null && _portalAccount.IsSignedIn)
            {
                screen.Actions.Add(("Sign out", () =>
                {
                    _portalAccount.SignOut();
                    ShowAccount();
                }));
            }
            else if (_portalAccount != null && _portalAccount.IsWaiting)
            {
                screen.Body = _portalAccount.StatusMessage;
                screen.Actions.Add(("Cancel sign-in", () =>
                {
                    _portalAccount.CancelSignIn();
                    ShowAccount();
                }));
            }
            else
            {
                if (_portalAccount != null && !string.IsNullOrEmpty(_portalAccount.StatusMessage))
                    screen.Body += "\n\n" + _portalAccount.StatusMessage;
                screen.Actions.Add(("Sign in with Companion", () =>
                {
                    if (_portalAccount == null)
                    {
                        _message = "Companion sign-in is not available.";
                        ShowAccount();
                    }
                    else if (!_portalAccount.BeginSignIn(out string error))
                    {
                        _message = error;
                        ShowAccount();
                    }
                    else ShowAccount();
                }));
            }

            screen.Actions.Add(("Back", ShowHome));
            _ui.Show(screen);
        }

        private void OnAccountChanged()
        {
            if (_mode == Mode.Account) ShowAccount();
        }

        private string HomeBody()
        {
            RegistrationEstimate e = _session.Estimate;
            if (_navigationTarget != null)
                return "Navigation active to " + _navigationTarget.Name + ". Open Navigate to follow the direct bearing.";
            if (!e.HasPosition)
                return _isHeadset
                    ? "This headset has no GPS. Set your position: your phone's trail on your CI-Server, a place you are at, or a position given at launch."
                    : "Waiting for your position.";
            if (!e.HasYaw)
                return _isHeadset
                    ? "Now find north: aim at the sun, or at a place you can see."
                    : "Finding north. Hold the phone up and turn slowly, or aim at the sun or a place.";
            return _message ?? "Tap a label to aim at it if the labels sit off their places.";
        }

        private void ShowNavigation()
        {
            if (_navigationTarget == null)
            {
                ShowNavigationPicker();
                return;
            }

            _mode = Mode.Navigation;
            _ui.ReticleVisible = false;
            var screen = new CompassUi.Screen
            {
                Title = "Navigate to " + Short(_navigationTarget.Name),
                Body = NavigationBody(),
            };
            screen.Actions.Add(("Choose destination", ShowNavigationPicker));
            screen.Actions.Add(("Stop navigation", StopNavigation));
            screen.Actions.Add(("Back", ShowHome));
            _ui.Show(screen);
        }

        private void ShowNavigationPicker()
        {
            _mode = Mode.NavigationPicker;
            _ui.ReticleVisible = false;
            var screen = new CompassUi.Screen
            {
                Title = "Choose destination",
                Body = "Select a nearby place for a straight-line AR bearing. This does not route along streets.",
            };
            GeoPoint? here = _session.DevicePosition;
            if (here.HasValue)
            {
                foreach (LabelledPlace l in PlaceSelection.Select(_feed.Places(), here.Value)
                             .OrderBy(l => l.DistanceM).Take(12))
                {
                    Place place = l.Place;
                    screen.List.Add((Short(place.Name) + " · " + Geodesy.FormatDistance(l.DistanceM),
                                     () => StartNavigation(place)));
                }
            }
            if (screen.List.Count == 0)
                screen.Body = here.HasValue
                    ? "No nearby destinations are loaded yet. Refresh places, or wait for the place sources to respond."
                    : "Set your position first, then refresh nearby places to choose a destination.";
            Action back = _navigationTarget != null ? (Action)ShowNavigation : ShowHome;
            screen.Actions.Add(("Back", back));
            _ui.Show(screen);
        }

        private void StartNavigation(Place place)
        {
            if (place == null) return;
            _navigationTarget = place;
            _cardinals?.SetNavigationTarget(place);
            foreach (PlaceLabel label in _labels.Values) label.Selected = IsSamePlace(label.Place, place);
            ShowNavigation();
        }

        private void StopNavigation()
        {
            _navigationTarget = null;
            _cardinals?.ClearNavigationTarget();
            foreach (PlaceLabel label in _labels.Values) label.Selected = false;
            ShowHome();
        }

        private string NavigationBody()
        {
            if (_navigationTarget == null) return "Choose a destination to begin.";
            GeoPoint? here = _session.DevicePosition;
            if (!here.HasValue) return "Waiting for a position. Set your position to show the destination bearing.";

            GeoPoint destination = _navigationTarget.Point;
            double distanceM = Geodesy.HaversineDistanceM(here.Value, destination);
            double bearingDeg = Geodesy.BearingDeg(here.Value, destination);
            string body = "Distance  " + Geodesy.FormatDistance(distanceM) + "\n" +
                          "Bearing  " + bearingDeg.ToString("000", CultureInfo.InvariantCulture) + "° " +
                          Geodesy.BearingToCardinal(bearingDeg);

            double? viewerBearing = _session.ViewerBearingDeg;
            if (viewerBearing.HasValue)
            {
                double turn = Angles.Wrap180(bearingDeg - viewerBearing.Value);
                double magnitude = Math.Abs(turn);
                string cue = magnitude < 12 ? "Ahead" : magnitude > 168 ? "Behind" :
                    (turn > 0 ? "Turn right " : "Turn left ") + magnitude.ToString("0", CultureInfo.InvariantCulture) + "°";
                body += "\n" + cue;
            }
            else
            {
                body += "\nAim at the sun or a visible place to calibrate north.";
            }

            return body + "\nDirect bearing only · no streets or obstacle avoidance.";
        }

        private static bool IsSamePlace(Place a, Place b) =>
            a != null && b != null && string.Equals(a.Id, b.Id, StringComparison.Ordinal);

        private void StartAimAtSun()
        {
            AimTarget sun = _session.TargetSun();
            if (!sun.Ok)
            {
                _message = sun.Problem;
                ShowHome();
                return;
            }
            _mode = Mode.AimSun;
            _ui.ReticleVisible = true;
            var screen = new CompassUi.Screen
            {
                Title = "Aim at the sun",
                Body = "Turn until the sun is inside the ring, then press Set. Do not look at it directly for long.",
            };
            screen.Actions.Add(("Set", () => ConfirmAim(_session.TargetSun(), "the sun")));
            screen.Actions.Add(("Cancel", ShowHome));
            _ui.Show(screen);
        }

        private void ShowPickPlace()
        {
            _mode = Mode.PickPlace;
            GeoPoint? here = _session.DevicePosition;
            var screen = new CompassUi.Screen { Title = "Aim at a place", Body = "Pick a place you can see from here, or tap its label." };
            if (here.HasValue)
            {
                foreach (LabelledPlace l in PlaceSelection.Select(_feed.Places(), here.Value)
                             .Where(l => _session.TargetPlace(l.Place).Ok)
                             .OrderBy(l => l.Place.Source == PlaceSource.Memory ? 1 : 0)
                             .ThenBy(l => l.DistanceM)
                             .Take(6))
                {
                    Place place = l.Place;
                    screen.List.Add((Short(place.Name) + " · " + Geodesy.FormatDistance(l.DistanceM), () => StartAimAtPlace(place)));
                }
            }
            if (screen.List.Count == 0) screen.Body = "No place is far enough away to aim at yet. Wait for the places to load, or aim at the sun.";
            screen.Actions.Add(("I face north", () =>
            {
                // A rough north the user knows: better than none on a headset, and an aim can replace it.
                ConfirmAim(AimTarget.At(0, 20), "north");
            }));
            screen.Actions.Add(("Cancel", ShowHome));
            _ui.Show(screen);
        }

        private void StartAimAtPlace(Place place)
        {
            AimTarget target = _session.TargetPlace(place);
            if (!target.Ok)
            {
                _message = target.Problem;
                ShowHome();
                return;
            }
            _mode = Mode.AimPlace;
            _aimPlace = place;
            _ui.ReticleVisible = true;
            foreach (PlaceLabel label in _labels.Values) label.Selected = label.Place == place;
            var screen = new CompassUi.Screen
            {
                Title = "Aim at " + Short(place.Name),
                Body = "Turn until " + place.Name + " itself, not its label, is inside the ring, then press Set.",
            };
            screen.Actions.Add(("Set", () => ConfirmAim(_session.TargetPlace(_aimPlace), _aimPlace.Name)));
            screen.Actions.Add(("Cancel", () =>
            {
                foreach (PlaceLabel label in _labels.Values) label.Selected = false;
                ShowHome();
            }));
            _ui.Show(screen);
        }

        private void ConfirmAim(AimTarget target, string what)
        {
            _message = _session.ConfirmAim(target, out string problem)
                ? string.Format(CultureInfo.InvariantCulture, "North set from {0} (±{1:0.0}°).", what, target.SigmaDeg)
                : problem;
            foreach (PlaceLabel label in _labels.Values) label.Selected = false;
            ShowHome();
        }

        private void ShowPosition()
        {
            _mode = Mode.Position;
            _ui.ReticleVisible = false;
            var screen = new CompassUi.Screen
            {
                Title = "Your position",
                Body = _positionMessage ?? _session.Describe(),
                ShowPositionControls = true,
                AddressText = _addressQuery,
                PositionStepM = _positionStepM,
                PositionDepthM = _cardinals != null ? (float)_cardinals.RadiusM : 4.2f,
            };
            screen.SearchAddress = SearchAddress;
            screen.NudgePosition = (east, north) =>
            {
                if (_session.DevicePosition.HasValue)
                {
                    _session.NudgeManualPosition(east, north);
                    _positionMessage = null;
                }
                else _positionMessage = "Set an approximate position before moving the map.";
                ShowPosition();
            };
            GeoPoint? here = _session.DevicePosition;
            if (here.HasValue)
            {
                LabelledPlace nearest = PlaceSelection.Select(_feed.Places(), here.Value).OrderBy(l => l.DistanceM).FirstOrDefault();
                if (nearest.Place != null)
                {
                    Place place = nearest.Place;
                    screen.Actions.Add(("I am at " + Short(place.Name), () =>
                    {
                        _session.SetManualPosition(new GeoPoint(place.LatitudeDeg, place.LongitudeDeg), 15);
                        _positionMessage = null;
                        ShowPosition();
                    }));
                }
            }
            screen.Actions.Add(("Depth closer", () => { _cardinals?.SetRadiusM((_cardinals.RadiusM - 0.5)); ShowPosition(); }));
            screen.Actions.Add(("Depth farther", () => { _cardinals?.SetRadiusM((_cardinals.RadiusM + 0.5)); ShowPosition(); }));
            if (_trail != null) screen.Actions.Add(("Phone's trail", () => _trail.PollNow()));
            screen.Actions.Add(("Forget set position", () =>
            {
                _session.ForgetManualPosition();
                _positionMessage = null;
                ShowPosition();
            }));
            screen.Actions.Add(("Back", ShowHome));
            _ui.Show(screen);
        }

        private void SearchAddress(string address)
        {
            _addressQuery = (address ?? string.Empty).Trim();
            _positionMessage = string.IsNullOrEmpty(_addressQuery)
                ? "Enter an address to search."
                : "Address lookup will be available when the Companion GIS proxy is connected.";
            ShowPosition();
        }

        private static string Short(string name) => name.Length <= 24 ? name : name.Substring(0, 23) + "…";

        // ---- Tracking resets ------------------------------------------------------------------------------------

        private void WatchForRecentres()
        {
            SubsystemManager.GetSubsystems(_inputSubsystems);
            foreach (XRInputSubsystem s in _inputSubsystems) s.trackingOriginUpdated += OnRecentred;
        }

        /// <summary>A headset recentre turns the tracking frame: north from an aim is void, the position may stay.</summary>
        private void OnRecentred(XRInputSubsystem subsystem)
        {
            _session.OnTrackingReset(userStayedPut: true);
            _message = "The view was recentred: aim at the sun or a place again to find north.";
            ShowHome();
        }
    }
}

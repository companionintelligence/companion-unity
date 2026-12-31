using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Companion.Core.Auth;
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
    /// <item><b>Steam Frame:</b> controller entry, a launch position or a phone trail, with north set by the user.</item>
    /// <item><b>macOS and the Editor:</b> a set position, north straight ahead, mouse look, and the same labels: a map of
    /// what is around, without AR.</item>
    /// </list>
    /// </summary>
    [RequireComponent(typeof(CompanionRig))]
    public sealed class CompassApp : MonoBehaviour
    {
        public CompassSettings settings;

        /// <summary>What signing in does in Compass, on the sign-in page.</summary>
        internal const string AccountPurpose = "Signing in lets Compass read your history, places and photos from the Companion Memory " +
                                               "you pick, read only. Wikipedia and OpenStreetMap never get your sign-in.";

        /// <summary>
        /// Tests only: the CI Portal's transport (an in-memory Portal) instead of the network, set before the app starts.
        /// </summary>
        internal static IHttpTransport PortalTransportForTests;

        /// <summary>Tests only: the Portal sign-in's settings store (null: core's, the Keychain on an iPhone, the Android Keystore on Android and PlayerPrefs elsewhere) and clocks.</summary>
        internal static ISettingsStore PortalSettingsForTests;
        internal static Func<long> PortalClockForTests;

        /// <summary>The settings-store key a typed Memory address is kept under (read again at the next launch).</summary>
        public const string MemoryUrlPrefsKey = LaunchOptions.MemoryUrlPrefsKey;

        /// <summary>The settings-store key a typed Memory key is kept under without a keychain (<see cref="MemoryKeyStore"/>). The key is never logged or shown.</summary>
        public const string MemoryKeyPrefsKey = LaunchOptions.MemoryApiKeyPrefsKey;
        internal const string PausedMemoryPrefsKey = "Companion.Compass.ManualMemoryPaused";

        /// <summary>Whether the person allowed approximate location only (tests put their own in).</summary>
        internal static Func<bool> ApproximateLocationOnly = () => AndroidLocationSource.ApproximateOnly;

        /// <summary>Set once the person has answered <see cref="ShowPlacesNotice"/>.</summary>
        internal const string PlacesNoticePrefsKey = "Companion.Compass.PlacesNotice";

        /// <summary>Opens this app's page in the system settings (tests put their own in).</summary>
        internal static Func<bool> OpenLocationSettings = LocationSettings.Open;

        private enum Mode
        {
            Home,
            AimSun,
            PickPlace,
            AimPlace,
            Position,
            Settings,
            Account,
            History,
            Search,
            Filters,
            Diagnostics,
            PlacesNotice,
            Licences,
        }

        private CompassPortal _portal;
        private PortalAccountPage _accountPage;
        private CompanionRig _rig;
        private GeoSession _session;
        private PlaceFeed _feed;
        private uint _shownResultsVersion;
        private MemoryConnection _memory;
        private CompassUi _ui;
        private UiTheme _theme;
        private readonly Dictionary<string, PlaceLabel> _labels = new Dictionary<string, PlaceLabel>();
        private Mode _mode = Mode.Home;
        private Place _aimPlace;
        // What the last action came to ("North set from …", why an aim was refused, a recentre), shown on Home above what
        // to do next; cleared when another screen opens.
        private string _message;
        // The same for the Your position page: a position typed, moved, or forgotten, or why not.
        private string _positionNote;
        // The same for Settings: a Memory address or key typed, or why not.
        private string _settingsNote;
        private readonly SystemKeyboard _keyboard = new SystemKeyboard();
        private CompassMedia _media;
        private PhotoViewer _viewer;
        private TrailRibbon _ribbon;
        private HistoryPages _history;
        private CompassFilters _filters;
        private FiltersPages _filtersPages;
        private LayerController _layers;
        internal LayerController Layers => _layers;
        private SearchPages _search;
        private GuideArrow _arrow;
        internal WalkingPages Walks { get; private set; }
        private GroundModel _ground;
        private EnvironmentDepthSource _depthSource;
        private readonly DepthSwitch _depth = new DepthSwitch();
        private OffscreenArrow _offscreen;
        private float _nextDepthCheck;
        // The place picked from a pin, search or an event's card: its pin is highlighted and
        // the guide arrow points to it until it is cleared.
        private Place _selected;
        private string _memoryUrlSource;
        private string _memoryKeySource;
        // Once Portal sign-in begins, a saved manual key must not become an implicit fallback.
        private bool _manualPaused;
        private string _typedUrl;
        private string _typedKey;
        private float _nextStatus;
        private float _refreshNoticeUntil;
        private float _nextLayout;
        private bool _isHeadset;
        private enum HomeStep { Position, North, Explore, Guide }
        private HomeStep _shownStep;
        private LocationTrouble _shownTrouble;
        private bool _shownPlacesProblem;
        // The device's own location, until the person has answered the places notice (AddDeviceLocation).
        private ILocationSource _locationToStart;
        private readonly List<ILocationSource> _pausedLocations = new List<ILocationSource>();
        // The person knows where their position goes: until then neither public service is asked (ConfigureFeed).
        private bool _placesTold;
        private HomeStep Step => !_session.Estimate.HasPosition ? HomeStep.Position :
            !_session.Estimate.HasYaw ? HomeStep.North : _selected == null ? HomeStep.Explore : HomeStep.Guide;
        private bool IsSteamFrame => _rig.Traits.Device == CompanionDevice.SteamFrame;
        private bool _isDesktop;
        // What Home was last drawn for: whether the surroundings can be seen, and whether there is AR.
        private bool _shownSurroundings = true;

        /// <summary>
        /// Whether the person sees what is around them behind the labels. Aiming at a landmark or the sun and a guided walk
        /// need that. The PICO and Steam Frame builds draw on black; a phone needs its camera's picture.
        /// </summary>
        internal bool SeesSurroundings
        {
            get
            {
                if (_isHeadset) return !IsSteamFrame && _rig.Traits.Device != CompanionDevice.Pico4Pro;
                if (_isDesktop) return true;
                return PhoneSystem.CameraAllowed() && (!WithoutAr || _rig.Fallback.ShowsCamera);
            }
        }

        /// <summary>A phone that cannot track: the view turns with it and does not follow the person's steps.</summary>
        private bool WithoutAr => _rig.Fallback != null && _rig.Fallback.Current == PhoneTrackingFallback.Mode.ThreeDof;

        /// <summary>The headset builds that show no surroundings say so in one sentence.</summary>
        internal const string NoSurroundings =
            "This headset does not show your surroundings here, so Compass offers no aiming and no guided walk.";
        private TrailLocationSource _trail;
        private readonly List<XRInputSubsystem> _inputSubsystems = new List<XRInputSubsystem>();

        private float RenderDistance => settings != null ? settings.labelRenderDistanceM : 60f;

        /// <summary>How much farther than the render distance the rays reach: a stacked or raised card is a little farther away.</summary>
        private const float LabelReachMarginM = 10f;

        private void Start()
        {
            _rig = CompanionRig.Instance != null ? CompanionRig.Instance : GetComponent<CompanionRig>();
            DeviceTraits traits = _rig.Traits;
#if UNITY_ANDROID && !UNITY_EDITOR && COMPANION_DEVICE_QUEST3
            gameObject.AddComponent<QuestPassthroughPause>();
#endif
            _isHeadset = traits.IsHeadset;
            _isDesktop = traits.Stack == XrStack.None;
            _theme = UiTheme.For(traits.Display);
            // The rays reach the farthest label (drawn up to the render distance away), so a label can be pointed at and
            // pressed wherever it stands; the rig's 20 m stopped short of every far one.
            _rig.RayReach = Mathf.Max(_rig.RayReach, RenderDistance + LabelReachMarginM);
            LaunchOptions launch = LaunchOptions.Read();

            var sessionGo = new GameObject("Geo Session");
            sessionGo.transform.SetParent(transform, false);
            _session = sessionGo.AddComponent<GeoSession>();
            _session.trackingSpace = _rig.Origin != null ? _rig.Origin.transform : _rig.transform;
            _session.viewer = _rig.Head;
            _session.OriginMoved += () => { foreach (PlaceLabel label in _labels.Values) label.GetComponent<GeoAnchor>().Place(); };
            _session.Placed += LogPlaced;

            _memory = CreateMemoryConnection(launch);
            _placesTold = ConfigOverrides.GetOverride(PlacesNoticePrefsKey) != null;
            AddSources(traits, launch);
            EnsureTrailSource();

            _filters = new CompassFilters((settings != null ? settings.placeRadiusM : 5000) / 1000.0);
            _filters.Load();
            _feed = new PlaceFeed();
            _media = new CompassMedia();
            ConfigureFeed();
            _filters.Changed += OnFiltersChanged;
            _feed.Changed += RefreshPlaceViews;
            // Counts and failures only (no coordinates or addresses), so a device log says what each source answered.
            _feed.Changed += () => Debug.Log("[Compass] Places refreshed: " + _feed.Describe() + "; " + _labels.Count + " labels.");

            _ui = CompassUi.Create(traits.Display, _rig.Camera, _isHeadset);
            // On a headset the left menu button and palm-up pinch put the panel away and bring it back, as its minimise
            // button and Menu chip do anywhere.
            if (_isHeadset)
            {
                MenuToggle.Attach(gameObject, _ui, _rig);
                _ui.Chip.SearchRequested += () => { _ui.Minimised = false; OpenSearch(); };
                _ui.Chip.FiltersRequested += () => { _ui.Minimised = false; OpenFilters(); };
            }
            _viewer = new PhotoViewer(_ui);
            // The ground under the viewer: a headset's tracked floor, a phone's lowest AR plane, else eye height.
            _ground = new GroundModel(_session, _rig, _isHeadset, traits.UsesArFoundation ? GroundModel.AddPhonePlanes(_rig) : null);
            // Environment depth hides near pins behind real surfaces where the device and build give it: never on a
            // desktop, nor in the Editor, where no AR runtime gives depth (tests put their own in).
            if (!_isDesktop && !IsSteamFrame && !Application.isEditor)
            {
                _depthSource = EnvironmentDepthSource.Create(_rig.Camera, _session.trackingSpace);
                _depth.Source = _depthSource;
            }
            _ribbon = TrailRibbon.Create(_session, GroundY, _theme.Accent);
            _history = new HistoryPages(_ui, _memory, _session, _feed, _media, _viewer, _ribbon, () =>
            {
                _message = null;
                ShowHome();
            }, () =>
            {
                _settingsNote = null;
                ShowSettings();
            }, Select, (start, end) => _filters.SetCustomRange(start, end));
            _arrow = GuideArrow.Create(_session, _rig.Camera, _theme);
            _offscreen = OffscreenArrow.Create(_ui.Panel, _rig.Camera, _session, _theme, () => _selected);
            _arrow.transform.SetParent(transform, false);
            _layers = new LayerController(_ui, _keyboard, OpenFilters, _rig.Camera, _session);
            _filtersPages = new FiltersPages(_ui, _filters, _memory, ShowHome) { OpenLayers = _layers.Show };
            _search = new SearchPages(_ui, _memory, _session, _feed, _filters, _media, _viewer, _keyboard, ShowHome, Select,
                ClearSelection, StartAimAtPlace, _labels.Values) { CanAim = () => SeesSurroundings };
            if (_isHeadset && SeesSurroundings)
            {
                Walks = new WalkingPages(_ui, _session, _arrow, () =>
                {
                    ClearSelection();
                    ShowHome();
                    _ui.Minimised = true;
                });
                _search.Walks = Walks;
            }
            // The Companion Account: a CI Portal sign-in (Settings > Companion Account) whose token reads the Memory the person
            // picked, found through the Portal. A kept sign-in carries on, and its Memory is looked up, once the address is known.
            _portal = new CompassPortal(PortalTransportForTests ?? new UnityHttpTransport(), PortalSettingsForTests, SystemInfo.deviceModel,
                SystemInfo.operatingSystem, PortalClockForTests, PortalClockForTests);
            _portal.Changed += OnPortalChanged;
            _accountPage = new PortalAccountPage(_ui, _portal, AccountPurpose, !_isHeadset, () =>
            {
                _settingsNote = null;
                ShowSettings();
            }, TypePortalAddress);
            StartCoroutine(UsePortalOf(settings != null ? settings.endpoints : null, launch.PortalUrl));
            ShowHome();
            WatchForRecentres();
            Debug.Log("[Compass] Started on " + traits.DisplayName + " with " + SourceList() + ".");
        }

        /// <summary>The app's Companion Account (a CI Portal sign-in) and its page (tests read them).</summary>
        internal CompassPortal Portal => _portal;
        internal PortalAccountPage AccountPage => _accountPage;
        public CompassUi Ui => _ui;

        /// <summary>The geo session and the place feed (tests read the position and put places in).</summary>
        internal GeoSession Session => _session;
        internal PlaceFeed Feed => _feed;

        /// <summary>The Memory connection, the pictures, the History pages and the photo viewer (tests read them).</summary>
        internal MemoryConnection Memory => _memory;
        internal CompassMedia Media => _media;
        internal HistoryPages History => _history;
        internal PhotoViewer Viewer => _viewer;

        /// <summary>The filters, search, the guide arrow and the selected place (tests read them).</summary>
        internal CompassFilters Filters => _filters;
        internal SearchPages Search => _search;
        internal GuideArrow Arrow => _arrow;
        internal Place Selected => _selected;

        /// <summary>The ground model, the off-screen arrow, and the depth the labels read (tests put their own in).</summary>
        internal GroundModel Ground => _ground;
        internal OffscreenArrow Offscreen => _offscreen;
        internal IDepthSource DepthForTests
        {
            get => _depth.Source;
            set => _depth.Source = value;
        }

        /// <summary>Tests only: the system keyboard came back with <paramref name="text"/> for a search.</summary>
        internal void TypedSearchForTests(string text) => _search.Run(text);

        /// <summary>Tests only: the system keyboard came back with <paramref name="text"/> for the position.</summary>
        internal void TypedPositionForTests(string text) => OnTypedPosition(text);

        /// <summary>Tests only: the system keyboard came back with <paramref name="text"/> for the Memory key.</summary>
        internal void TypedMemoryKeyForTests(string text) => OnTypedMemoryKey(text);

        /// <summary>Tests only: the system keyboard came back with <paramref name="text"/> for the Memory address.</summary>
        internal void TypedMemoryAddressForTests(string text) => OnTypedMemoryAddress(text);

        /// <summary>Tests only: the system keyboard came back with <paramref name="text"/> for the CI Portal's address.</summary>
        internal void TypedPortalAddressForTests(string text) => OnTypedPortalAddress(text);

        /// <summary>Tests only: the headset was recentred.</summary>
        internal void RecentredForTests() => OnRecentred(null);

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

        private void OnApplicationPause(bool paused)
        {
            if (paused) { Walks?.Cancel(); _accountPage?.PauseScan(); }
            _layers?.Suspend(paused);
            if (_session != null) PauseLocation(paused);
        }

        /// <summary>While another app is in front, Android is not asked for positions; they start again on coming back.</summary>
        private void PauseLocation(bool paused)
        {
            foreach (ILocationSource s in _pausedLocations) s.Start();
            _pausedLocations.Clear();
            if (!paused) return;
            _pausedLocations.AddRange(_session.LocationSources.Where(s =>
                s is AndroidLocationSource && (s.State == SourceState.Running || s.State == SourceState.Starting)));
            foreach (ILocationSource s in _pausedLocations) s.Stop();
        }

        private void OnDestroy()
        {
            _accountPage?.StopScan();
            Walks?.Cancel();
            _search?.EndTyping();
            _layers?.Dispose();
            if (_portal != null) _portal.Changed -= OnPortalChanged;
            _viewer?.Clear();
            _media?.Clear();
            foreach (XRInputSubsystem s in _inputSubsystems) s.trackingOriginUpdated -= OnRecentred;
            // The copy of the addresses the Portal's was resolved from (WithPublicPortal), never the asset itself.
            if (_portalEndpoints != null) Destroy(_portalEndpoints);
        }

        /// <summary>
        /// The connection to the user's Memory: always made, so an address or key typed in Settings later, or a Portal
        /// sign-in, reaches every user of it (the place feed, the trail, History). Unconfigured until both an address and a
        /// key are known, or a Portal sign-in finds the person's Memory (<see cref="ApplyMemoryCredentials"/>).
        /// </summary>
        private MemoryConnection CreateMemoryConnection(LaunchOptions launch)
        {
            string url = launch.MemoryUrl;
            _memoryUrlSource = launch.MemoryUrlSource;
            if (string.IsNullOrEmpty(url) && settings != null && settings.endpoints != null)
            {
                EndpointCheck check = settings.endpoints.Resolve(CompanionService.Memory);
                if (check.IsUsable)
                {
                    url = check.Url.ToString();
                    _memoryUrlSource = "from the build";
                }
            }
            _memoryKeySource = launch.MemoryApiKeySource;
            _typedUrl = url;
            _typedKey = launch.MemoryApiKey;
            // The key typed in Settings comes after one given at launch and before the environment's, as the address does.
            string kept = MemoryKeyStore.Read();
            if (kept != null && _memoryKeySource != LaunchOptions.FromLaunch)
            {
                _typedKey = kept;
                _memoryKeySource = LaunchOptions.FromSettings;
            }
            _manualPaused = ConfigOverrides.GetOverride(PausedMemoryPrefsKey) != null;
            // Do not send a manual request while the Portal is still restoring its own account.
            // Mixing an override URL with a different source's key also needs fresh confirmation.
            if (_typedKey != null && (_typedUrl == null || _memoryKeySource != _memoryUrlSource))
                PauseManualMemory();
            return new MemoryConnection(url, null);
        }

        /// <summary>
        /// The CI Portal's address: the one given at launch (<c>portalUrl</c>), else core's order for a service (PlayerPrefs,
        /// where Settings keeps a typed one, the environment, the build's file, the asset), each through the transport policy,
        /// and the public Portal (<see cref="CompassPortal.PublicAddress"/>) when none of them names one.
        /// </summary>
        private IEnumerator UsePortalOf(ServiceEndpoints endpoints, string launchUrl)
        {
            ServiceEndpoints asset = WithPublicPortal(endpoints);
            // Kept before anything is waited for, so an address typed or cleared later falls back the same way after a launch one.
            _portalEndpoints = asset;
            if (!string.IsNullOrEmpty(launchUrl))
            {
                _portal.SetAddress(CleartextPolicy.Evaluate(launchUrl, CleartextPolicy.IsDevelopmentBuild, asset.devCleartextHosts, LaunchOptions.FromLaunch));
                yield break;
            }
            Dictionary<string, string> addresses = null;
            yield return BuildOverridesFile.Load((found, problem) =>
            {
                addresses = found;
                if (problem != null) Debug.LogWarning("[Compass] " + problem);
            });
            if (addresses != null && addresses.Count > 0)
            {
                _portalEndpoints = asset.WithBuildValues(addresses);
                Destroy(asset);
            }
            _portal.SetAddress(_portalEndpoints.Resolve(CompanionService.Portal));
        }

        // The service addresses the Portal's was resolved from (with the build's), for an address typed or cleared later.
        private ServiceEndpoints _portalEndpoints;

        /// <summary>
        /// A copy of the app's service addresses whose Portal is the public one when the asset names none. PlayerPrefs, the
        /// environment and the build's file still come before it (core's order), and the asset itself is not changed.
        /// </summary>
        internal static ServiceEndpoints WithPublicPortal(ServiceEndpoints endpoints)
        {
            ServiceEndpoints copy = endpoints != null ? Instantiate(endpoints) : ServiceEndpoints.CreateEmpty();
            copy.name = (endpoints != null ? endpoints.name : "ServiceEndpoints") + " (with the public Portal)";
            if (string.IsNullOrWhiteSpace(copy.AssetValue(CompanionService.Portal)))
                copy.SetAssetValue(CompanionService.Portal, CompassPortal.PublicAddress);
            return copy;
        }

        private bool PortalActive => _portal != null && (_portal.SignedIn ||
            _portal.SignIn?.SignIn.State == DeviceSignInState.Checking ||
            _portal.SignIn?.SignIn.State == DeviceSignInState.ShowingCode);

        // Keep the stored key until the owner removes it. Never use it after an account
        // boundary, including a cancelled code, a failed lookup or a later cold launch.
        private void PauseManualMemory()
        {
            if (_manualPaused) return;
            _manualPaused = true;
            ConfigOverrides.SetOverride(PausedMemoryPrefsKey, "1");
        }

        /// <summary>Changing credential ownership clears all private views before another read.</summary>
        private void ApplyMemoryCredentials()
        {
            int generation = _memory.Generation;
            if (PortalActive) PauseManualMemory();
            if (_portal != null && _portal.SignedIn && _portal.Memory != null)
                _memory.UseBearer(_portal.Memory.Url, _portal.SignIn);
            else
                _memory.Configure(_typedUrl, _manualPaused || _portal?.Address.Source == null ? null : _typedKey);
            if (generation != _memory.Generation) MemoryChanged();
        }

        /// <summary>The sign-in or its Memory changed: the connection follows, and the page or Settings says so.</summary>
        private void OnPortalChanged()
        {
            ApplyMemoryCredentials();
            if (_mode == Mode.Account) _accountPage.Refresh();
            else if (_mode == Mode.Settings) _ui.SetBody(SettingsBody());
        }

        /// <summary>
        /// A headset's position from the user's phone's trail on their Memory: added once Memory is configured (at launch
        /// or from Settings). A phone has its own GPS and does not need it.
        /// </summary>
        private void EnsureTrailSource()
        {
            if (_trail != null || _memory == null || !_memory.IsConfigured || !_isHeadset) return;
            _trail = new TrailLocationSource(_memory);
            _session.AddLocationSource(_trail);
        }

        private bool NoticeOwed => !_placesTold && (BuildUsesWikipedia || BuildUsesOpenStreetMap);

        /// <summary>
        /// The device's own location. The system asks for it when the source starts, so on the first start that waits until
        /// the person has read where their position goes: the question lay over that page, and could itself lie under
        /// another one.
        /// </summary>
        private void AddDeviceLocation(ILocationSource source)
        {
            if (NoticeOwed && !AndroidLocationSource.HasPermission) _locationToStart = source;
            else _session.AddLocationSource(source);
        }

        private void AddSources(DeviceTraits traits, LaunchOptions launch)
        {
            bool hasLaunchPosition = FixedLocationSource.TryParse(launch.Position, out GeoPoint start, out double accuracy);
            switch (traits.Device)
            {
                case CompanionDevice.AndroidPhone:
                    AddDeviceLocation(new AndroidLocationSource(useGnss: true));
                    _session.AddHeadingSource(new InputSystemMagnetometerSource());
                    break;
                case CompanionDevice.IPhone:
                    AddDeviceLocation(new IosLocationSource());
                    _session.AddHeadingSource(new IosHeadingSource());
                    break;
                case CompanionDevice.Quest3:
                case CompanionDevice.Pico4Pro:
                case CompanionDevice.XrealAura:
                    // No GPS: whatever network location the OS has. A headset's magnetometer, where it has one, is not
                    // exposed, and the Aura's puck sits in a pocket, so north comes from an aim.
                    // A valid sample can run without a location prompt. Keep previously granted fixes available.
                    if (!hasLaunchPosition || AndroidLocationSource.HasPermission)
                        AddDeviceLocation(new AndroidLocationSource(useGnss: true));
                    break;
                case CompanionDevice.SteamFrame:
                    // No location provider assumed under Lepton. The session restores manual positions, and
                    // EnsureTrailSource adds a configured phone trail. A launch position still applies below.
                    break;
                case CompanionDevice.MacOS:
                case CompanionDevice.Editor:
                    // macOS and the Editor: stand at the set place, with north straight ahead (+z).
                    var simulated = new FixedLocationSource("Simulated position", FixKind.Gnss);
                    simulated.Set(new GeoPoint(settings != null ? settings.simulatedLatitude : 37.8047,
                        settings != null ? settings.simulatedLongitude : -122.443), 5);
                    _session.AddLocationSource(simulated);
                    _session.Registration.SetAim(0, 0.1, GeoSession.Now);
                    break;
            }

            if (hasLaunchPosition)
            {
                var given = new FixedLocationSource("Launch position", FixKind.Manual);
                given.Set(start, accuracy);
                _session.AddLocationSource(given);
            }
        }

        // A map correction can move a destination without changing its OSM id. Never
        // reuse a route, including one hidden behind a preview, for the new endpoint.
        private static bool SameDestination(Place previous, Place current) =>
            current != null && previous.Source == current.Source && previous.Id == current.Id &&
            previous.Amenity == current.Amenity && previous.LatitudeDeg == current.LatitudeDeg &&
            previous.LongitudeDeg == current.LongitudeDeg;

        private void RefreshPlaceViews()
        {
            _shownResultsVersion = _feed.ResultsVersion;
            string destinationNotice = null;
            bool selectionChanged = false;
            if (_selected?.Source == PlaceSource.OpenStreetMap)
            {
                var latest = _feed.Places().FirstOrDefault(p => p.Id == _selected.Id && p.Source == _selected.Source);
                // Failed map requests keep their last good answer. A service that has actually
                // left the loaded map must not survive as a tappable pin or an active route.
                if ((latest != null || _selected.AmenityLabel != null) && !SameDestination(_selected, latest))
                {
                    ResetDestination();
                    if (!_search.EditingOrBrowsing)
                    {
                        destinationNotice = latest == null ? "The selected service is no longer on this map." :
                            "The mapped destination changed. Select it again to check the new location.";
                        _search.ForgetResults();
                    }
                }
                else if (latest != null && latest != _selected)
                {
                    _selected = latest;
                    _arrow.Point(latest);
                    selectionChanged = true;
                }
            }
            LayOutLabels();
            if (_selected != null) _search.RefreshSelection(_selected, selectionChanged);
            if (destinationNotice != null && (_mode == Mode.Search || _mode == Mode.Home))
            {
                _message = destinationNotice;
                ShowHome();
            }
            if (_mode == Mode.PickPlace) ShowPickPlace();
            if (_mode == Mode.Search) _search?.RefreshLocalResults();
        }

        /// <summary>
        /// Android's Back, by key or by gesture: what the page's own Back or Cancel does, so one step at a time to Home. A
        /// page that was put away comes back first. From Home, and from the page before it on the first start, it leaves
        /// the app.
        /// </summary>
        internal void GoBack()
        {
            bool firstPage = _mode == Mode.Home || _mode == Mode.PlacesNotice;
            if (firstPage) PhoneSystem.Leave();
            else if (_ui.Minimised) _ui.Minimised = false;
            else if (_ui.Back != null) _ui.Back();
            else ShowHome();
        }

        private float _keyboardSeenAt = float.NegativeInfinity;
        private bool _backHeld, _backPressed;

        // Unity hands Android's Back to scripts as the Escape key of a keyboard that it adds with the first key. Back goes
        // down and up at once, so in that first frame the key is already up again and wasPressedThisFrame says no. Hence
        // the events themselves are read.
        private void OnInputEvent(UnityEngine.InputSystem.LowLevel.InputEventPtr input, UnityEngine.InputSystem.InputDevice device)
        {
            if (!(device is UnityEngine.InputSystem.Keyboard keys)) return;
            if (!UnityEngine.InputSystem.InputControlExtensions.ReadValueFromEvent(keys.escapeKey, input, out float value)) return;
            bool held = value >= 0.5f;
            if (held && !_backHeld) _backPressed = true;
            _backHeld = held;
        }

        // The system keyboard takes the first Back, to close itself.
        private void ReadBackKey()
        {
            if (_keyboard.IsOpen) _keyboardSeenAt = Time.unscaledTime;
            bool pressed = _backPressed;
            _backPressed = false;
            if (pressed && _rig.Traits.Device == CompanionDevice.AndroidPhone && Time.unscaledTime - _keyboardSeenAt > 0.3f) GoBack();
        }

        private void OnEnable() => UnityEngine.InputSystem.InputSystem.onEvent += OnInputEvent;
        private void OnDisable() => UnityEngine.InputSystem.InputSystem.onEvent -= OnInputEvent;

        private void Update()
        {
            if (_session == null) return;
            ReadBackKey();
            _keyboard.Update();
            _search.TickTyping();
            _layers?.Update(_session.DevicePosition, _labels.Values);
            if (_isHeadset && _mode == Mode.Home && !_ui.Minimised) _ui.SetBearing(_session.ViewerBearingDeg);
            if (_mode != Mode.Account && _accountPage != null) _accountPage.StopScan();
            _portal?.Tick();
            if (_mode == Mode.Home && _isHeadset && _shownStep != Step) ShowHome();
            // Expanded cards and the guide label share the lower field of view. A desktop's wide window has room for both.
            _arrow.HiddenByPanel = (!_isDesktop || _mode == Mode.Position) && !_ui.Minimised;
            if (!_isHeadset && !_isDesktop) _ui.FitScreen(_rig.Camera, _keyboard.IsOpen);
            _search.UpdateGuideHint();
            GeoPoint? here = _session.DevicePosition;
            if (here.HasValue && (_feed.NeedsRefresh(here.Value) || RetryDue())) _ = _feed.RefreshAsync(here.Value);

            if (Time.unscaledTime >= _nextLayout && here.HasValue)
            {
                // Stacking depends on where the user stands, so it is worked out again as they move.
                _nextLayout = Time.unscaledTime + 5f;
                LayOutLabels();
            }
            if (Time.unscaledTime >= _nextStatus)
            {
                _nextStatus = Time.unscaledTime + 0.5f;
                // Coalesce partial answers on the status tick. One slow map layer must not hold up an open search.
                if (_feed.IsRefreshing && _shownResultsVersion != _feed.ResultsVersion) RefreshPlaceViews();
                ShowStatus();
                foreach (PlaceLabel label in _labels.Values) label.gameObject.SetActive(_session.Estimate.IsPlaced);
                // Depth runs only while a near pin shows: it costs the device power.
                if (_depthSource != null && Time.unscaledTime >= _nextDepthCheck)
                {
                    _nextDepthCheck = Time.unscaledTime + 1f;
                    _depthSource.Active = _session.Estimate.IsPlaced && _labels.Values.Any(l => l.Band == PinBand.Near);
                }
                // The camera's picture can go while somebody aims (no AR after all, the camera refused).
                if (_mode == Mode.AimSun || _mode == Mode.PickPlace || _mode == Mode.AimPlace) CanAimHere();
                if (_mode == Mode.Home && (_shownTrouble != WhyNoPosition() || _shownSurroundings != SeesSurroundings ||
                    (_isHeadset && !_ui.Minimised && Step == HomeStep.Explore && !_feed.IsRefreshing && _shownPlacesProblem != (PlacesProblem() != null)))) ShowHome();
                else if (_mode == Mode.Home) _ui.SetBody(HomeBody());
                else if (_mode == Mode.Diagnostics) _ui.SetBody(PositionDetails());
                else if (_mode == Mode.Account) _accountPage.Tick();
            }
        }

        /// <summary>The first wait before the place sources are asked again after one failed; it doubles up to the longest.</summary>
        internal const float FirstRetryS = 60f;
        private const float LongestRetryS = 900f;
        private const float AfterReturnRetryS = 5f;
        private float _retryWaitS = FirstRetryS;
        private bool _wasOnline = true;

        /// <summary>
        /// Whether to ask the place sources again because one failed: at once when the network is back, else after a wait
        /// that doubles. The feed counts a failed refresh as done, so a start without a network left the world empty for
        /// 15 minutes.
        /// </summary>
        private bool RetryDue()
        {
            bool online = PhoneSystem.Online();
            bool back = online && !_wasOnline;
            _wasOnline = online;
            if (_feed.IsRefreshing) return false;
            if (FailedSources(_feed.DescribeShort(SelectedFeedSource)).Count == 0)
            {
                _retryWaitS = FirstRetryS;
                return false;
            }
            if (back)
            {
                // The network is often back a little before addresses resolve, so the next try after this one is soon.
                _retryWaitS = AfterReturnRetryS;
                return true;
            }
            if (!online || (DateTime.UtcNow - _feed.LastRefreshUtc).TotalSeconds < _retryWaitS) return false;
            _retryWaitS = Mathf.Min(_retryWaitS * 2f, LongestRetryS);
            return true;
        }

        /// <summary>The place sources that failed, from the feed's short description ("Wikipedia failed (…) · Memories 54").</summary>
        internal static List<string> FailedSources(string described) =>
            new[] { PlaceFeed.MemoriesSource, "Wikipedia", "OpenStreetMap" }
                .Where(source => (described ?? string.Empty).Split(new[] { " · " }, StringSplitOptions.None)
                    .Any(part => part.StartsWith(source + " ", StringComparison.Ordinal) && part.Contains("failed ("))).ToList();

        /// <summary>With no label to show: why the places did not load, and that Compass tries again. Null when that is not it.</summary>
        private string PlacesProblem()
        {
            if (_labels.Count > 0 || _feed.IsRefreshing) return null;
            List<string> failed = FailedSources(_feed.DescribeShort(SelectedFeedSource));
            if (failed.Count == 0) return null;
            if (!PhoneSystem.Online()) return "No places: there is no internet connection. Compass tries again when it is back.";
            string names = failed.Count == 1 ? failed[0] : string.Join(", ", failed.Take(failed.Count - 1)) + " and " + failed[failed.Count - 1];
            return "No places: " + names + " did not answer. Compass tries again soon, or press Refresh.";
        }

        private void ShowStatus()
        {
            // Provider diagnostics live under Position on a headset.
            string status = _isHeadset ? null : Diagnostics();
            string conditions = _layers?.Conditions == null ? null : "Station · " + _layers.Conditions;
            // ODbL asks for the attribution wherever OpenStreetMap data is shown, and Wikipedia for its own: every source
            // that is on is credited, and so is every place on show that the filters would hide (the selected place's pin,
            // Search's results). The status shortens the rest when it is long, never this last line.
            _ui.SetStatus(string.Join("\n", new[] { conditions, status }.Where(line => !string.IsNullOrEmpty(line))), _filters.Attribution(ShownSources()));
        }

        private string Diagnostics()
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
            // Short: a source's count or why it failed, the OpenStreetMap layers as one, and not the selected place's own
            // entry. The full list ran to 346 characters with three failed layers, and the band showed 133 of them.
            string sources = _feed.DescribeShort(SelectedFeedSource);
            string places = _labels.Count + (_labels.Count == 1 ? " label" : " labels") + (sources.Length > 0 ? " · " + sources : string.Empty);
            return position + " · " + north + (declination.Length > 0 ? " · " + declination : string.Empty) + "\n" + places;
        }

        /// <summary>Where the places on show come from: the pins, the selected place, and Search's results on screen.</summary>
        private IEnumerable<PlaceSource> ShownSources()
        {
            foreach (PlaceLabel label in _labels.Values) yield return label.Place.Source;
            if (_selected != null) yield return _selected.Source;
            if (_search == null) yield break;
            foreach (SearchPages.Result result in _search.ShownResults) yield return result.Place.Source;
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
            int previousCount = _labels.Count;
            GeoPoint? here = _session.DevicePosition;
            if (!here.HasValue)
            {
                foreach (string id in _labels.Keys.ToList()) RemoveLabel(id);
                if (_mode == Mode.Home && previousCount != 0) _ui.SetBody(HomeBody());
                return;
            }
            var options = new SelectionOptions
            {
                MaxLabels = settings != null ? settings.maxLabels : 80,
                MaxDistanceM = Math.Min(_filters.RadiusM, settings != null ? settings.maxLabelDistanceM : 20000),
                // Labels closer in bearing than a card is wide would cover each other side by side: they stack instead.
                MinSeparationDeg = PlaceLabel.CardWidthDeg,
                // Crowded bearings keep the selected place, then memories, then Wikipedia, then OpenStreetMap.
                PreferredId = _selected != null ? _selected.Id : null,
            };
            List<LabelledPlace> chosen = PlaceSelection.Select(VisiblePlaces(), here.Value, options);
            if (_selected != null && chosen.All(l => l.Place.Id != _selected.Id))
            {
                // The selected place keeps its pin whatever the filters or the radius say, at the lowest level the labels
                // within a card's width leave free. At level 0 it sat on whatever label was there, or on the card of a
                // namesake that the selection kept in its place (code review of #27, 2026-12-02).
                double bearing = Geodesy.BearingDeg(here.Value.LatitudeDeg, here.Value.LongitudeDeg, _selected.LatitudeDeg, _selected.LongitudeDeg);
                chosen.Add(new LabelledPlace(_selected,
                    Geodesy.HaversineDistanceM(here.Value.LatitudeDeg, here.Value.LongitudeDeg, _selected.LatitudeDeg, _selected.LongitudeDeg),
                    bearing, PlaceSelection.LowestFreeStack(chosen, bearing, options.MinSeparationDeg)));
            }
            var keep = new HashSet<string>();
            foreach (LabelledPlace l in chosen)
            {
                keep.Add(l.Place.Id);
                if (_labels.TryGetValue(l.Place.Id, out PlaceLabel existing))
                {
                    if (existing.TryRefresh(l.Place, l.Stack)) continue;
                    RemoveLabel(l.Place.Id);
                }
                PlaceLabel label = PlaceLabel.Create(_session, l.Place, l.Stack, _theme, _rig.Camera, RenderDistance, GroundY, _depth);
                label.Clicked += OnLabelClicked;
                label.Selected = _selected != null && l.Place.Id == _selected.Id;
                _labels[l.Place.Id] = label;
            }
            foreach (string id in _labels.Keys.Where(id => !keep.Contains(id)).ToList()) RemoveLabel(id);
            // Keep the status text in the same rendered frame as the pins.
            if (_mode == Mode.Home && previousCount != _labels.Count) _ui.SetBody(HomeBody());
        }

        private void RemoveLabel(string id)
        {
            PlaceLabel label = _labels[id];
            label.Clicked -= OnLabelClicked;
            label.gameObject.SetActive(false);
            Destroy(label.gameObject);
            _labels.Remove(id);
        }

        /// <summary>The feed's places the filters let through.</summary>
        private IEnumerable<Place> VisiblePlaces()
        {
            DateTime now = DateTime.UtcNow;
            return _feed.Places().Where(p => _filters.Accepts(p, now));
        }

        // ---- Filters ------------------------------------------------------------------------------------------------

        private bool BuildUsesWikipedia => settings == null || settings.wikipedia;
        private bool BuildUsesOpenStreetMap => settings == null || settings.openStreetMap;

        /// <summary>The feed asks what the filters and the build's switches allow, as far as the filters' radius.</summary>
        private void ConfigureFeed()
        {
            DateTime now = DateTime.UtcNow;
            _feed.Memory = (settings == null || settings.memories) && _filters.Has(CompassFilters.Source.Memories) ? _memory : null;
            _feed.RadiusM = _filters.RadiusM;
            _media.UseWikipedia = _filters.Has(CompassFilters.Source.Wikipedia);
            _feed.UseWikipedia = _placesTold && BuildUsesWikipedia && _media.UseWikipedia;
            _feed.UseOverpass = _placesTold && BuildUsesOpenStreetMap;
            _feed.OverpassParts = _filters.OverpassParts;
            _feed.MemoriesSinceUtc = _filters.MemoriesSinceUtc(now);
            _feed.MemoriesUntilUtc = _filters.MemoriesUntilUtc;
            _feed.MemoryEventTypes = _filters.EventTypes != null ? _filters.EventTypes.ToList() : null;
        }

        /// <summary>
        /// A filter changed: the feed asks again what it now needs (once more after a refresh that is running, which started
        /// with the old filters), and the labels follow at once.
        /// </summary>
        private void OnFiltersChanged()
        {
            _search?.ForgetResults();
            ConfigureFeed();
            LayOutLabels();
            GeoPoint? here = _session.DevicePosition;
            if (here.HasValue) _feed.RefreshAfterChangeAsync(here.Value).Forget();
        }

        // ---- Selection ----------------------------------------------------------------------------------------------

        /// <summary>Selects a place: its pin (put in the world when it has none) is highlighted and the guide arrow points to it.</summary>
        private void Select(Place place)
        {
            if (place == null) return;
            if (_selected != null && _selected.Id != place.Id) _feed.Put(SelectedFeedSource, new List<Place>());
            _selected = place;
            if (_feed.Places().All(p => p.Id != place.Id)) _feed.Put(SelectedFeedSource, new List<Place> { place });
            else LayOutLabels();
            HighlightSelected();
            _arrow.Point(place);
            _ui.Chip.Guiding = !_isDesktop;
        }

        private void ResetDestination()
        {
            _selected = null;
            _arrow.Clear();
            Walks?.Cancel();
            _ui.Chip.Guiding = false;
        }

        private void ClearSelection()
        {
            ResetDestination();
            _feed.Put(SelectedFeedSource, new List<Place>());
            HighlightSelected();
        }

        private void HighlightSelected()
        {
            foreach (PlaceLabel label in _labels.Values) label.Selected = _selected != null && label.Place.Id == _selected.Id;
        }

        /// <summary>The place feed's source for a selected place that had no pin.</summary>
        public const string SelectedFeedSource = "Selected";

        private void OnLabelClicked(PlaceLabel label)
        {
            bool calibrating = _mode == Mode.PickPlace || _mode == Mode.AimPlace;
            if (calibrating)
            {
                _ui.Minimised = false;
                StartAimAtPlace(label.Place);
                return;
            }
            // Explore is reachable from a collapsed Filters, Search or transport panel too.
            if (_mode == Mode.AimSun || (!_ui.Minimised && _mode != Mode.Home && _mode != Mode.Search)) return;
            var previous = _selected;
            var previousRoute = _arrow.Route;
            bool exploring = _isHeadset && _ui.Minimised;
            _keyboard.Close();
            _search.EndTyping();
            _ui.Minimised = false;
            _message = null;
            _mode = Mode.Search;
            Select(label.Place);
            _search.ShowCard(label.Place, () =>
            {
                // Back from a preview returns to the same view. Clear explicitly ends guidance.
                if (exploring && _selected != null)
                {
                    if (previous != null && _labels.TryGetValue(previous.Id, out var original) &&
                        SameDestination(previous, original.Place))
                    {
                        Select(original.Place);
                        _arrow.Route = previousRoute;
                    }
                    else ClearSelection();
                }
                ShowHome();
                if (exploring && _session.Estimate.IsPlaced) _ui.Minimised = true;
            });
        }

        // ---- Screens ---------------------------------------------------------------------------------------------

        /// <summary>
        /// Once, in place of Home and before either is asked: the public services that Compass sends the position to, each
        /// with its switch, which is the one in Filters.
        /// </summary>
        private void ShowPlacesNotice()
        {
            _mode = Mode.PlacesNotice;
            _ui.ReticleVisible = false;
            var names = new List<string>();
            var screen = new CompassUi.Screen { Title = "Finding places near you", Primary = "Continue" };
            void Service(string name, string sentTo, params CompassFilters.Source[] sources)
            {
                bool on = sources.Any(_filters.Has);
                names.Add(sentTo);
                if (on) screen.Checked.Add(screen.List.Count);
                screen.List.Add((name, () =>
                {
                    _filters.Set(!on, sources);
                    ShowPlacesNotice();
                }));
            }
            if (BuildUsesWikipedia) Service("Wikipedia", "Wikipedia", CompassFilters.Source.Wikipedia);
            if (BuildUsesOpenStreetMap)
                Service("OpenStreetMap", "an OpenStreetMap service (overpass-api.de)", CompassFilters.Source.OsmNature,
                    CompassFilters.Source.OsmInfrastructure, CompassFilters.Source.OsmBuildings);
            screen.Body = "To find places, Compass sends your position, rounded to about 100 m, to " + string.Join(" and ", names) +
                          ". It sends it again after 500 m or 15 minutes. Turn off what you don't want here, or later in Filters > Sources.";
            screen.Actions.Add(("Continue", () =>
            {
                _placesTold = true;
                ConfigOverrides.SetOverride(PlacesNoticePrefsKey, "1");
                if (_locationToStart != null) _session.AddLocationSource(_locationToStart);
                _locationToStart = null;
                OnFiltersChanged();
                ShowHome();
            }));
            _ui.Show(screen);
        }

        private enum LocationTrouble { None, NotAllowed, SwitchedOff }

        /// <summary>
        /// Why there is no position, when the person can change it: a source waits for their permission, or location is
        /// switched off for the whole phone, which no permission helps.
        /// </summary>
        private LocationTrouble WhyNoPosition()
        {
            if (_session.Estimate.HasPosition) return LocationTrouble.None;
            if (!_isHeadset && !_isDesktop && _locationToStart == null && PhoneSystem.LocationSwitchedOff()) return LocationTrouble.SwitchedOff;
            return _session.LocationSources.Any(s => s.State == SourceState.NeedsPermission) ? LocationTrouble.NotAllowed : LocationTrouble.None;
        }

        private void OpenLocationPage()
        {
            if (_shownTrouble != LocationTrouble.SwitchedOff || !PhoneSystem.OpenLocationSwitch()) OpenSystemSettings();
        }

        private void OpenSystemSettings()
        {
            _message = OpenLocationSettings() ? null : "The system settings did not open. Open them yourself and look for Compass there.";
            ShowHome();
        }

        private void ShowHome()
        {
            if (NoticeOwed)
            {
                ShowPlacesNotice();
                return;
            }
            _mode = Mode.Home;
            _shownTrouble = WhyNoPosition();
            _shownSurroundings = SeesSurroundings;
            _ui.ReticleVisible = false;
            var screen = new CompassUi.Screen { Title = "Companion Compass", Body = HomeBody(), Home = _isHeadset };
            if (_isHeadset)
            {
                _shownStep = Step;
                screen.ListColumns = 1;
                (string label, Action action) next = _shownStep switch
                {
                    HomeStep.Position => ("Enter coordinates", () =>
                    {
                        _mode = Mode.Position;
                        _positionNote = null;
                        ShowCoordinatePad(fromHome: true);
                    }),
                    HomeStep.North => ("I face north", FaceNorth),
                    HomeStep.Guide when _arrow.Route != null => ("Walking steps", () => Walks.Open(_selected, ShowHome)),
                    HomeStep.Guide => ("Follow guide", () => _ui.Minimised = true),
                    _ => ("Show places", () => _ui.Minimised = true),
                };
                screen.List.Add(next);
                screen.Primary = next.label;
                // Memory can supply a position before a headset has a fix. Keep manual setup first.
                if (_shownStep == HomeStep.Position && _portal != null && !_portal.SignedIn)
                {
                    screen.ListColumns = 2;
                    screen.List.Add(("Companion Account", ShowAccount));
                }
                if (_shownTrouble != LocationTrouble.None)
                {
                    screen.ListColumns = 2;
                    screen.List.Add(("Location settings", OpenLocationPage));
                }
            }
            else
            {
                if (_shownTrouble != LocationTrouble.None) screen.Actions.Add(("Location settings", OpenLocationPage));
                if (_selected != null) screen.Actions.Add(("Clear destination", ClearDestination));
                if (!_isDesktop && _shownSurroundings)
                {
                    screen.Actions.Add(("Aim at the sun", StartAimAtSun));
                    screen.Actions.Add(("Aim at a place", ChooseLandmark));
                }
                else if (!_isDesktop)
                {
                    if (!PhoneSystem.CameraAllowed()) screen.Actions.Add(("Allow camera", AllowCamera));
                    screen.Actions.Add(("I face north", FaceNorth));
                }
            }
            if (_isHeadset)
            {
                screen.Actions.Add(("Search", OpenSearch));
                screen.Actions.Add(("Filters", OpenFilters));
                screen.Actions.Add(("History", OpenHistory));
                _shownPlacesProblem = _shownStep == HomeStep.Explore && PlacesProblem() != null;
                if (_shownPlacesProblem)
                {
                    screen.ListColumns = 2;
                    screen.List.Add(("Refresh", RefreshPlaces));
                }
            }
            screen.Actions.Add(("Position", () =>
            {
                _message = null;
                _positionNote = null;
                ShowPosition();
            }));
            if (!_isHeadset)
            {
                screen.Actions.Add(("History", OpenHistory));
                screen.Actions.Add(("Search", OpenSearch));
                screen.Actions.Add(("Filters", OpenFilters));
                screen.Actions.Add(("Refresh", RefreshPlaces));
            }
            else if (_shownSurroundings) screen.Actions.Add(("Aim at a place", ChooseLandmark));
            else if (Step == HomeStep.Explore || Step == HomeStep.Guide)
                screen.Actions.Add(("I face north", FaceNorth));
            else screen.Actions.Add(("Refresh", RefreshPlaces));
            screen.Actions.Add(("Settings", () =>
            {
                _message = null;
                _settingsNote = null;
                ShowSettings();
            }));
            if (_isHeadset && _selected != null)
            {
                screen.ListColumns = 2;
                screen.List.Add(("Clear destination", ClearDestination));
            }
            _ui.Show(screen);
            if (_isHeadset)
            {
                _ui.SetBearing(_session.ViewerBearingDeg);
                ShowStatus();
            }
        }

        private void ClearDestination()
        {
            ClearSelection();
            _message = null;
            ShowHome();
        }

        private float _cameraAskedAt = -1f;

        /// <summary>
        /// Asks for the camera. Android shows no question once the person has refused it for good, and answers at once: then,
        /// and when the button is pressed again after a refusal, the system settings open.
        /// </summary>
        private void AllowCamera()
        {
            if (_cameraAskedAt >= 0f)
            {
                OpenSystemSettings();
                return;
            }
            float asked = _cameraAskedAt = Time.realtimeSinceStartup;
            PhoneSystem.AskForCamera(allowed =>
            {
                if (allowed) _cameraAskedAt = -1f;
                else if (Time.realtimeSinceStartup - asked < 0.4f) OpenSystemSettings();
            });
        }

        private void FaceNorth() => ConfirmAim(AimTarget.At(0, 20), null);

        private void ChooseLandmark()
        {
            _message = null;
            ShowPickPlace();
        }

        private void OpenHistory()
        {
            _message = null;
            _mode = Mode.History;
            _ui.ReticleVisible = false;
            _history.ShowHistory();
        }

        private void OpenSearch()
        {
            _message = null;
            _mode = Mode.Search;
            _ui.ReticleVisible = false;
            _search.Open();
        }

        private void OpenFilters()
        {
            _message = null;
            _mode = Mode.Filters;
            _ui.ReticleVisible = false;
            _filtersPages.ShowFilters();
        }

        private void RefreshPlaces()
        {
            GeoPoint? here = _session.DevicePosition;
            if (here.HasValue) _ = _feed.RefreshAsync(here.Value);
            else _refreshNoticeUntil = Time.unscaledTime + 5f;
            if (_mode == Mode.Home) _ui.SetBody(HomeBody());
        }

        // ---- Settings and the Companion Account ---------------------------------------------------------------------

        private void ShowSettings()
        {
            _mode = Mode.Settings;
            _ui.ReticleVisible = false;
            var screen = new CompassUi.Screen { Title = "Settings", Body = SettingsBody(), Primary = "Companion Account" };
            if (_isHeadset)
            {
                screen.ListColumns = 1;
                screen.List.Add(("Companion Account", ShowAccount));
            }
            else
            {
                screen.ActionColumns = 3;
                screen.Actions.Add(("Companion Account", ShowAccount));
            }
            screen.Actions.Add(("Memory address", TypeMemoryAddress));
            screen.Actions.Add(("Memory key", TypeMemoryKey));
            screen.Actions.Add((LicencesPage.Title, ShowLicences));
            screen.Actions.Add(("Back", ShowHome));
            _ui.Show(screen);
        }

        /// <summary>The licence notices of the code and content by others in Compass; Back returns to Settings.</summary>
        private void ShowLicences()
        {
            _mode = Mode.Licences;
            _ui.ShowLicences(ShowSettings);
        }

        /// <summary>
        /// Settings' text: the Companion Account and the Memory it reads, then the Memory address and whether there is a key
        /// and where they came from (never the key itself), and how Memory last answered. Until 2026-12-01 it said "with its
        /// own key" whenever an address was set, key or no key (UI inventory F10).
        /// </summary>
        private string SettingsBody()
        {
            string account;
            if (_portal == null || !_portal.HasAddress) account = "needs a CI Portal address";
            else if (_portal.SignedIn) account = "signed in as " + _portal.SignIn.Account;
            else account = "not signed in";
            bool fromPortal = _memory.UsesPortalSignIn;
            string typedAddress = _typedUrl != null
                ? HostOf(_typedUrl) + (_memoryUrlSource != null ? " (" + _memoryUrlSource + ")" : "")
                : "none set";
            string key = _typedKey != null ? _memoryKeySource ?? "set" : "none set";
            string memories;
            if (fromPortal) memories = "Your Memory: " + HostOf(_memory.ServerUrl) + ", from your Companion Account: " + _memory.Status + ".";
            else if (_memory.IsConfigured) memories = "Your Memory: " + _memory.Status + ".";
            else memories = _isHeadset
                ? "Sign in to see your history, or use a read-only Memory key and address."
                : "History and your memories need your Companion Account, or a Memory address and a read-only key.";
            var lines = new List<string>();
            if (!string.IsNullOrEmpty(_settingsNote)) lines.Add(_settingsNote);
            lines.Add("Companion Account: " + account);
            if (_portal != null && _portal.SignedIn && !fromPortal && _accountPage != null)
            {
                string why = _accountPage.MemoryLine();
                if (!string.IsNullOrEmpty(why)) lines.Add(why);
            }
            if (_manualPaused && !fromPortal)
                memories = PortalActive ? "Public places only until your Memory connects."
                    : "Public places only. Enter a Memory key to reconnect.";
            lines.Add(memories);
            lines.Add("Memory address: " + typedAddress);
            lines.Add("Memory key: " + key + (_manualPaused && _typedKey != null ? " (paused)" : ""));
            return string.Join("\n", lines);
        }

        private static string HostOf(string url) =>
            Uri.TryCreate(url, UriKind.Absolute, out Uri uri) ? uri.Host + (uri.IsDefaultPort ? string.Empty : ":" + uri.Port) : url;

        /// <summary>
        /// A typed address without the "https://" the field starts with, when a whole address was pasted after it. Such a
        /// text was kept as an address whose host is "https".
        /// </summary>
        internal static string TypedAddress(string text)
        {
            string typed = text == null ? string.Empty : text.Trim();
            while (true)
            {
                int scheme = typed.IndexOf("://", StringComparison.Ordinal);
                if (scheme < 0) return typed;
                string rest = typed.Substring(scheme + 3).TrimStart();
                if (!rest.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !rest.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                    return typed;
                typed = rest;
            }
        }

        /// <summary>The system keyboard for the Memory's address, such as https://memory.example.org.</summary>
        private void TypeMemoryAddress()
        {
            if (!_keyboard.Open("memory address", _typedUrl ?? "https://", TouchScreenKeyboardType.URL, false, "Memory address",
                    OnTypedMemoryAddress))
            {
                _settingsNote = "This device has no system keyboard here: give the address at launch (memoryUrl).";
                ShowSettings();
            }
        }

        /// <summary>The system keyboard for a read-only Memory key, typed in its secure mode. Empty removes the key.</summary>
        private void TypeMemoryKey()
        {
            if (!_keyboard.Open("memory key", string.Empty, TouchScreenKeyboardType.Default, true, "Read-only Memory key", OnTypedMemoryKey))
            {
                _settingsNote = "This device has no system keyboard here: give the key at launch (memoryKey).";
                ShowSettings();
            }
        }

        /// <summary>
        /// Keeps a typed address in the settings store and uses it at once. An address that is not an absolute http(s)
        /// URL is refused with what to type; a blank one clears it.
        /// </summary>
        private void OnTypedMemoryAddress(string text)
        {
            string typed = TypedAddress(text);
            if (typed.Length == 0 || typed == "https://")
            {
                if (_typedKey != null) PauseManualMemory();
                ConfigOverrides.SetOverride(MemoryUrlPrefsKey, null);
                _typedUrl = null;
                _memoryUrlSource = null;
                _settingsNote = "The Memory address is cleared.";
                ApplyMemoryCredentials();
            }
            else
            {
                string url = Companion.Geo.Places.CiServerMemories.NormalizeServerUrl(typed);
                if (url == null)
                {
                    _settingsNote = "Not an address: type your Memory's, such as https://memory.example.org.";
                }
                else
                {
                    if (_typedKey != null && Companion.Geo.Places.CiServerMemories.NormalizeServerUrl(_typedUrl) != url)
                        PauseManualMemory();
                    ConfigOverrides.SetOverride(MemoryUrlPrefsKey, url);
                    _typedUrl = url;
                    _memoryUrlSource = LaunchOptions.FromSettings;
                    _settingsNote = _memory.UsesPortalSignIn
                        ? "Memory address saved. Compass reads the Memory of your Companion Account while you are signed in."
                        : "Memory address saved.";
                    ApplyMemoryCredentials();
                }
            }
            if (_mode == Mode.Settings) ShowSettings();
        }

        /// <summary>
        /// Keeps a typed key (<see cref="MemoryKeyStore"/>) and uses it at once. The key is never logged or shown; a blank
        /// one removes it.
        /// </summary>
        private void OnTypedMemoryKey(string text)
        {
            string key = text == null ? string.Empty : text.Trim();
            if (key.Length > 0 && (PortalActive || _portal?.Address.Source == null || string.IsNullOrEmpty(_typedUrl)))
            {
                _settingsNote = PortalActive ? "Sign out of Companion before connecting a key."
                    : "Wait for Settings to load and enter a Memory address first.";
                if (_mode == Mode.Settings) ShowSettings();
                return;
            }
            MemoryKeyStore.Write(key.Length > 0 ? key : null);
            if (key.Length == 0) PauseManualMemory();
            else
            {
                _manualPaused = false;
                ConfigOverrides.SetOverride(PausedMemoryPrefsKey, null);
            }
            _typedKey = key.Length > 0 ? key : null;
            _memoryKeySource = key.Length > 0 ? LaunchOptions.FromSettings : null;
            _settingsNote = key.Length > 0 ? "Memory key saved." : "The Memory key is removed.";
            ApplyMemoryCredentials();
            if (_mode == Mode.Settings) ShowSettings();
        }

        /// <summary>
        /// A new address, key or sign-in: the trail source where it applies, fresh history, the old credentials' memories
        /// gone, and the memories asked again.
        /// </summary>
        private void MemoryChanged()
        {
            _trail?.Reset();
            bool paired = _session.ForgetPairedPosition();
            EnsureTrailSource();
            _history.ForgetAnswers();
            _history.HideTrail();
            _search.ForgetResults();
            _filtersPages.ForgetKinds();
            _viewer.Clear();
            _media.Clear();
            if (_selected != null) ClearSelection();
            _message = null;
            _aimPlace = null;
            if (paired) _feed.ForgetPosition();
            else _feed.ForgetMemories();
            bool filtersChanged = _filters.ForgetMemory();

            // Dismiss cards, photos and rows with closures over the old account. The credential
            // pages refresh themselves so that a user can finish a sign-in or edit their settings.
            if (_mode != Mode.Settings && _mode != Mode.Account) ShowHome();
            ShowStatus();
            GeoPoint? here = _session.DevicePosition;
            // A change of filters already scheduled the refresh with the new credentials.
            if (!filtersChanged && here.HasValue && _feed.Memory != null && _memory.IsConfigured)
                _feed.RefreshAfterChangeAsync(here.Value).Forget();
        }

        /// <summary>The ground's height in the geo session's content frame (east-up-north): see <see cref="GroundModel"/>.</summary>
        private float GroundY() => _ground != null ? _ground.GroundY() : 0f;

        /// <summary>The CI Portal sign-in page; Cancel or Back returns to Settings.</summary>
        private void ShowAccount()
        {
            _mode = Mode.Account;
            _ui.ReticleVisible = false;
            PauseManualMemory();
            ApplyMemoryCredentials();
            _accountPage.Open();
        }

        /// <summary>The system keyboard for the CI Portal's address, such as https://hub.ci.computer.</summary>
        private void TypePortalAddress()
        {
            string current = _portal.HasAddress ? _portal.Origin : "https://";
            if (!_keyboard.Open("portal address", current, TouchScreenKeyboardType.URL, false, "CI Portal address", OnTypedPortalAddress))
            {
                _settingsNote = "This device has no system keyboard here: give the Portal's address at launch (portalUrl).";
                ShowSettings();
            }
        }

        /// <summary>
        /// Keeps a typed Portal address in the settings store (as core's <c>Companion.Url.Portal</c>) and signs in there. A
        /// blank one clears it, back to the build's address or the public Portal; one the transport policy refuses is shown
        /// with why.
        /// </summary>
        private void OnTypedPortalAddress(string text)
        {
            string typed = TypedAddress(text);
            if (typed == "https://") typed = string.Empty;
            if (typed.Length > 0 && !typed.Contains("://")) typed = "https://" + typed;
            ConfigOverrides.SetOverride(ServiceEndpoints.PrefsKey(CompanionService.Portal), typed.Length > 0 ? typed : null);
            if (_portalEndpoints == null) _portalEndpoints = WithPublicPortal(settings != null ? settings.endpoints : null);
            _portal.SetAddress(_portalEndpoints.Resolve(CompanionService.Portal));
            if (_mode == Mode.Account) _accountPage.Open();
        }

        /// <summary>
        /// Home's text: what the last action came to, then what to do next while the position or north is missing. Until
        /// 2026-12-01 the next step hid the message until north was known, so an aim at the sun refused at night, a place
        /// refused from its label and a recentre all said nothing.
        /// </summary>
        private string HomeBody()
        {
            if (_isHeadset)
            {
                if (_refreshNoticeUntil > Time.unscaledTime && !_session.Estimate.HasPosition)
                    return "Set your position before refreshing places. Choose Enter coordinates.";
                string hint = Step switch
                {
                    HomeStep.Position when _shownTrouble != LocationTrouble.None => "Location is off for Compass. Allow it in the system settings, or enter latitude and longitude with your controller.",
                    HomeStep.Position => "Set your position to see nearby places. Enter latitude and longitude with your controller.",
                    HomeStep.North => !SeesSurroundings
                        ? "Now find north. Turn to face north, then confirm below."
                        : "Now find north. Face north and confirm, or use Aim at a place to align with a landmark.",
                    HomeStep.Guide when _arrow.Route != null => "Walking to " + Short(_selected.Name) + ". " + _arrow.Route.Cue,
                    HomeStep.Guide => "Heading to " + Short(_selected.Name) + ". Follow guide shows the bearing and distance.",
                    _ => _labels.Count == 0
                        ? PlacesProblem() ?? "No nearby pins yet. Check Filters or open Position for source details."
                        : _labels.Count + (_labels.Count == 1 ? " place" : " places") + " within " +
                            CompassFilters.RadiusName(_filters.RadiusKm) + ". Point at a pin and press the trigger for details.",
                };
                if (!SeesSurroundings && Step != HomeStep.Position) hint += "\n" + NoSurroundings;
                return string.IsNullOrEmpty(_message) ? hint : _message + "\n" + hint;
            }
            string next = NextStep();
            if (_refreshNoticeUntil > Time.unscaledTime && !_session.Estimate.HasPosition)
                return "Set your position before refreshing places.\n" + next;
            if (next == null && ApproximateLocationOnly())
                next = "Only approximate location is allowed, so labels can sit off their places. Allow precise location in the system settings.";
            if (next == null) next = PlacesProblem();
            if (next == null && _selected != null && !_isDesktop)
                next = "Heading to " + Short(_selected.Name) + ". Put this card away to see the arrow.";
            if (next == null && string.IsNullOrEmpty(_message))
                next = _shownSurroundings ? "Tap a label to aim at it if the labels sit off their places." : "Tap a label to see what it is.";
            return string.Join("\n", new[] { _message, next, ViewNote() }.Where(line => !string.IsNullOrEmpty(line)));
        }

        /// <summary>On a phone: what its view cannot do, and what that takes away. Null with AR and the camera's picture.</summary>
        private string ViewNote()
        {
            if (_isHeadset || _isDesktop) return null;
            string ar = WithoutAr ? "No AR on this phone: labels turn with it, but do not follow your steps." : null;
            string camera = _shownSurroundings ? null
                : PhoneSystem.CameraAllowed() ? "There is no camera picture here, so you cannot aim at a place or the sun."
                : "Without the camera you cannot see your surroundings here, so aiming is not offered.";
            return ar == null ? camera : camera == null ? ar : ar + " " + camera;
        }

        /// <summary>What to do next while the position or north is missing; null once both are known.</summary>
        private string NextStep()
        {
            RegistrationEstimate e = _session.Estimate;
            if (!e.HasPosition && _shownTrouble == LocationTrouble.SwitchedOff)
                return "Location is switched off for the whole phone. Switch it on in the system settings, or set your position under Position.";
            if (!e.HasPosition && _shownTrouble == LocationTrouble.NotAllowed) return "Location is off for Compass. Allow it in the system settings, or set your position under Position.";
            if (!e.HasPosition)
                return ApproximateLocationOnly()
                    ? "Waiting for your position. Only approximate location is allowed, so this can take 10 minutes. Precise location is in the system settings."
                    : "Waiting for your position.";
            if (!e.HasYaw) return "Finding north. Hold the phone up and turn slowly, or " +
                                  (_shownSurroundings ? "aim at the sun or a place." : "turn to face north and press I face north.");
            return null;
        }

        /// <summary>Whether to go on aiming; when the surroundings are out of sight, Home opens and says why.</summary>
        private bool CanAimHere()
        {
            if (SeesSurroundings) return true;
            _message = null;
            ShowHome();
            return false;
        }

        private void StartAimAtSun()
        {
            if (!CanAimHere()) return;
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
            if (!CanAimHere()) return;
            _mode = Mode.PickPlace;
            GeoPoint? here = _session.DevicePosition;
            var screen = new CompassUi.Screen { Title = "Aim at a place", Body = "Choose a landmark you can see or select its pin." };
            bool tooRough = false; // there are places, but the position is not good enough to aim at any of them
            if (here.HasValue)
            {
                List<LabelledPlace> near = PlaceSelection.Select(VisiblePlaces(), here.Value, new SelectionOptions { MaxDistanceM = _filters.RadiusM });
                tooRough = near.Count > 0;
                foreach (LabelledPlace l in near.Where(l => _session.TargetPlace(l.Place).Ok)
                             .OrderBy(l => l.Place.Source == PlaceSource.Memory ? 1 : 0)
                             .ThenBy(l => l.DistanceM)
                             .Take(6))
                {
                    Place place = l.Place;
                    screen.List.Add((Short(place.Name) + " · " + Geodesy.FormatDistance(l.DistanceM), () => StartAimAtPlace(place)));
                }
            }
            if (!here.HasValue) screen.Body = "Set your position on Home to aim at a place, or face north and press I face north.";
            else if (screen.List.Count == 0 && ApproximateLocationOnly())
                screen.Body = "Aiming at a place needs your precise location, and only approximate location is allowed. Allow it in the system settings, or face north and press I face north.";
            else if (screen.List.Count == 0 && tooRough)
                screen.Body = string.Format(CultureInfo.InvariantCulture,
                    "Your position is only good to ±{0:0} m, too rough to aim at the places around you. Wait for a better one, or face north and press I face north.",
                    _session.Estimate.PositionSigmaM);
            else if (screen.List.Count == 0) screen.Body = "No suitable place in range yet. Wait for places to load, widen the radius in Filters, or face north and press I face north.";
            if (_isHeadset) screen.Actions.Add(("Aim at the sun", StartAimAtSun));
            else if (screen.List.Count == 0 && here.HasValue && ApproximateLocationOnly()) screen.Actions.Add(("Location settings", OpenSystemSettings));
            screen.Actions.Add(("I face north", () =>
            {
                // A rough north the user knows: better than none on a headset, and an aim can replace it.
                FaceNorth();
            }));
            screen.Actions.Add(("Cancel", ShowHome));
            _ui.Show(screen);
        }

        private void StartAimAtPlace(Place place)
        {
            if (!CanAimHere()) return;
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
                Body = _isHeadset ? "Centre the crosshair on the real landmark. Press Set to recalibrate north."
                    : "Turn until " + place.Name + " itself, not its label, is inside the ring, then press Set.",
                Primary = _isHeadset ? "Set" : null,
            };
            screen.Actions.Add(("Set", () => ConfirmAim(_session.TargetPlace(_aimPlace), _aimPlace.Name)));
            screen.Actions.Add(("Cancel", () =>
            {
                HighlightSelected();
                ShowHome();
            }));
            _ui.Show(screen);
        }

        private void ConfirmAim(AimTarget target, string what)
        {
            _message = _session.ConfirmAim(target, out string problem)
                ? what == null ? "North aligned by hand (±20°)." :
                    string.Format(CultureInfo.InvariantCulture, "North set from {0} (±{1:0.0}°).", what, target.SigmaDeg)
                : problem;
            HighlightSelected();
            ShowHome();
        }

        /// <summary>
        /// Your position: where the session puts the device, from what, and the ways to set it by hand. "I am at" a place
        /// and the moves need a position to start from; Type position does not, so a headset without GPS, a launch option
        /// or a phone's trail can still get one (before 2026-12-01 nothing in the app could set one there).
        /// </summary>
        private void ShowPosition()
        {
            _mode = Mode.Position;
            _ui.ReticleVisible = false;
            var screen = new CompassUi.Screen
            {
                Title = "Your position",
                Body = (string.IsNullOrEmpty(_positionNote) ? string.Empty : _positionNote + "\n") + _session.Describe() +
                       "\nGround: " + GroundSource() + " · depth: " + _depth.Describe(),
            };
            GeoPoint? here = _session.DevicePosition;
            if (_isHeadset)
            {
                string location = here.HasValue
                    ? string.Format(CultureInfo.InvariantCulture, "{0:0.00000}, {1:0.00000}  ·  ±{2:0} m", here.Value.LatitudeDeg,
                        here.Value.LongitudeDeg, _session.Estimate.PositionSigmaM)
                    : "Enter coordinates with the number pad to set your position.";
                screen.Body = string.IsNullOrEmpty(_positionNote) ? location : _positionNote + "\n" + location;
            }
            if (here.HasValue)
            {
                foreach (LabelledPlace l in PlaceSelection.Select(VisiblePlaces(), here.Value, new SelectionOptions { MaxDistanceM = _filters.RadiusM }).OrderBy(l => l.DistanceM).Take(4))
                {
                    Place place = l.Place;
                    screen.List.Add(("I am at " + Short(place.Name), () =>
                    {
                        _session.SetManualPosition(new GeoPoint(place.LatitudeDeg, place.LongitudeDeg), 15);
                        _positionNote = HandSetNote("Set at " + place.Name + ".");
                        ShowPosition();
                    }));
                }
                foreach (var (label, east, north) in new[] { ("10 m north", 0.0, 10.0), ("10 m south", 0.0, -10.0), ("10 m east", 10.0, 0.0), ("10 m west", -10.0, 0.0) })
                {
                    double e = east, n = north;
                    string moved = "Moved " + label + ".";
                    screen.List.Add(("Move " + label, () =>
                    {
                        _positionNote = _session.NudgeManualPosition(e, n) ? HandSetNote(moved) : "There is no position to move yet.";
                        ShowPosition();
                    }));
                }
            }
            if (_isHeadset)
            {
                screen.Actions.Add(("Enter coordinates", ShowCoordinatePad));
                screen.Actions.Add(("Details", ShowPositionDetails));
            }
            if (!IsSteamFrame && !_isDesktop) screen.Actions.Add(("Type position", TypePosition));
            if (_trail != null && _memory.IsConfigured) screen.Actions.Add(("Phone's trail", () => _trail.PollNow()));
            screen.Actions.Add(("Forget set position", () =>
            {
                _session.ForgetManualPosition();
                _positionNote = "The position set by hand is forgotten.";
                ShowPosition();
            }));
            screen.Actions.Add(("Back", ShowHome));
            // Leave space for "Enter coordinates" and "Forget set position" without splitting words.
            if (_isHeadset) screen.ActionColumns = screen.Actions.Count > 4 ? 3 : 2;
            _ui.Show(screen);
        }

        private string PositionDetails() => _session.Describe() + "\n" + _feed.DescribeShort(SelectedFeedSource) +
            "\nGround: " + GroundSource() + " · depth: " + _depth.Describe();

        private void ShowPositionDetails()
        {
            _mode = Mode.Diagnostics;
            var screen = new CompassUi.Screen
            {
                Title = "Position details", Body = PositionDetails(),
            };
            screen.Actions.Add(("Refresh", RefreshPlaces));
            screen.Actions.Add(("Back", ShowPosition));
            _ui.Show(screen);
        }

        // Steam Frame has controller rays even when Lepton has no Android soft keyboard. Keep both
        // fields local until Set, and use the same coordinate validation and storage as typed positions.
        private void ShowCoordinatePad() => ShowCoordinatePad(fromHome: false);

        private void ShowCoordinatePad(bool fromHome)
        {
            string[] values = { "", "" };
            int field = 0;

            void Refresh()
            {
                _ui.SetLead(values[field].Length == 0 ? "—" : values[field]);
                _ui.SetBody(field == 0 ? "Enter latitude from −90 to 90. South is negative."
                    : "Latitude " + values[0] + "°\nEnter longitude from −180 to 180. West is negative.");
            }

            void Key(string key)
            {
                string value = values[field];
                if (key == "+/−") value = value.StartsWith("-") ? value.Substring(1) : "-" + value;
                else if (key == "Delete") value = value.Length == 0 ? "" : value.Substring(0, value.Length - 1);
                else if (key == "Clear") value = "";
                else if (value.Length < 12 && (key != "." || !value.Contains("."))) value += key;
                values[field] = value;
                Refresh();
            }

            void Advance()
            {
                int limit = field == 0 ? 90 : 180;
                if (!double.TryParse(values[field], NumberStyles.Float, CultureInfo.InvariantCulture, out double n)
                    || !(Math.Abs(n) <= limit))
                {
                    _ui.SetBody("Enter a number between −" + limit + " and " + limit + ".");
                    return;
                }
                if (field == 0) { field = 1; Draw(); }
                else
                {
                    OnTypedPosition(string.Join(",", values));
                    if (fromHome && !_session.ManualPositionSetAside) ShowHome();
                }
            }

            void Draw()
            {
                var screen = new CompassUi.Screen { Title = field == 0 ? "Latitude" : "Longitude", ListColumns = 3, Primary = field == 0 ? "Next" : "Set" };
                foreach (string key in new[] { "1", "2", "3", "4", "5", "6", "7", "8", "9", "+/−", "0", "." })
                    screen.List.Add((key, () => Key(key)));
                screen.Actions.Add(("Delete", () => Key("Delete")));
                screen.Actions.Add(("Clear", () => Key("Clear")));
                if (field == 1) screen.Actions.Add(("Back", () => { field = 0; Draw(); }));
                screen.Actions.Add(("Cancel", () => { if (fromHome) ShowHome(); else ShowPosition(); }));
                screen.Actions.Add((field == 0 ? "Next" : "Set", Advance));
                _ui.Show(screen);
                Refresh();
            }
            Draw();
        }

        /// <summary>
        /// Opens the system keyboard for the position as "latitude, longitude", with an optional accuracy in metres: what a
        /// map app on a phone shows for a long press.
        /// </summary>
        private void TypePosition()
        {
            GeoPoint? here = _session.DevicePosition;
            string current = here.HasValue
                ? string.Format(CultureInfo.InvariantCulture, "{0:0.000000}, {1:0.000000}", here.Value.LatitudeDeg, here.Value.LongitudeDeg)
                : string.Empty;
            if (!_keyboard.Open("position", current, TouchScreenKeyboardType.NumbersAndPunctuation, false, "latitude, longitude", OnTypedPosition))
            {
                _positionNote = "There is no system keyboard here. Choose Enter coordinates to use the number pad.";
                ShowPosition();
            }
        }

        /// <summary>Sets the position typed as "latitude, longitude[, accuracy]"; anything else is refused with what to type.</summary>
        private void OnTypedPosition(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            if (FixedLocationSource.TryParse(text, out GeoPoint point, out double accuracy))
            {
                _session.SetManualPosition(point, accuracy);
                _positionNote = HandSetNote(string.Format(CultureInfo.InvariantCulture, "Set by hand at {0:0.00000}, {1:0.00000} (±{2:0} m).",
                    point.LatitudeDeg, point.LongitudeDeg, accuracy));
            }
            else
            {
                _positionNote = "Not a position: type the latitude and longitude in degrees, such as 37.8047, -122.443 " +
                                "(a third number is the accuracy in metres).";
            }
            if (_mode == Mode.Position) ShowPosition();
        }

        /// <summary>
        /// What a position set by hand came to: <paramref name="done"/>, and, when a better automatic fix (a phone's GPS)
        /// outweighs it, that the better one is used. A phone's "Move 10 m east" left the position as it was and said
        /// nothing (phone emulator, 2026-12-01).
        /// </summary>
        private string HandSetNote(string done)
        {
            if (!_session.ManualPositionSetAside) return done;
            string better;
            switch (_session.Estimate.PositionKind)
            {
                case FixKind.Gnss: better = "GPS"; break;
                case FixKind.Network: better = "The network location"; break;
                case FixKind.Paired: better = "Your phone's trail"; break;
                default: better = "Another fix"; break;
            }
            return done + " " + better + " is more accurate here, so it is used while it lasts.";
        }

        private string GroundSource()
        {
            if (_ground == null) return "unknown";
            _ground.GroundY();
            return _ground.Source;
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
            bool hadNorth = _session.Estimate.HasYaw;
            _session.OnTrackingReset(userStayedPut: true);
            // With no north yet a recentre loses nothing, so it says nothing. The XR start-up reports a new tracking origin
            // just after Compass starts, and every headset launch read "The view was recentred" before anything was done
            // (Meta XR Simulator, 2026-12-01).
            if (!hadNorth) return;
            // Said only where north comes from an aim alone (a headset). A phone's compass finds north again by itself, and
            // a phone's AR session reports a new tracking origin as it starts, so every phone launch said the view was
            // recentred (phone emulator, 2026-12-01).
            _message = _session.HeadingSources.Count == 0 ? "The view was recentred, so north has to be found again." : null;
            // Home says so above the next step. A page that does not aim (Position, Settings, the sign-in, History, Search,
            // Filters) stays open: a recentre took the person off the sign-in page while it went on unseen (simulator, 2026-12-01).
            // Back on Home, its next step asks for north again.
            if (_isHeadset && _ui.Minimised && (_mode == Mode.Home || (_mode == Mode.Search && _selected != null)))
            {
                _ui.Minimised = false;
                ShowHome();
            }
            else if (_mode == Mode.Home || _mode == Mode.AimSun || _mode == Mode.PickPlace || _mode == Mode.AimPlace) ShowHome();
        }
    }
}

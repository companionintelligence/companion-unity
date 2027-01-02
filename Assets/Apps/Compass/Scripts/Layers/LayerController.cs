using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Companion.Core.UI;
using Companion.Geo;
using Companion.Geo.Unity;
using UnityEngine;

namespace Companion.Apps.Compass
{
    /// Session-only layers. The public feed client has no reference to the account or location service.
    internal sealed class LayerController : IDisposable
    {
        private readonly CompassUi _ui;
        private readonly SystemKeyboard _keyboard;
        private readonly Action _back;
        private readonly HashSet<LayerKind> _enabled = new HashSet<LayerKind>();
        private readonly Dictionary<LayerKind, string> _notes = new Dictionary<LayerKind, string>();
        private readonly Dictionary<LayerKind, string> _addresses = new Dictionary<LayerKind, string>();
        private readonly Dictionary<LayerKind, double> _next = new Dictionary<LayerKind, double>();
        private readonly Dictionary<LayerKind, CancellationTokenSource> _requests = new Dictionary<LayerKind, CancellationTokenSource>();
        private readonly Dictionary<LayerKind, List<LayerData.Report>> _reports = new Dictionary<LayerKind, List<LayerData.Report>>();
        private readonly List<LayerTarget> _targets = new List<LayerTarget>();
        private readonly LayerLabels _labels;
        private List<LayerTarget> _satellites = new List<LayerTarget>();
        private double _satellitesAt, _motionUntil;
        private List<LayerTarget> _fixed = new List<LayerTarget>();
        private List<LayerSky.Orbit> _orbits;
        private double _skyAt, _redrawAt, _expires;
        private GeoPoint? _skySite;
        private int _shown = -1;
        private LayerKind? _editing;
        private int _bearingsPage = -1;
        private const int PerPage = 5;
        private bool _paused, _disposed;
        private string _notice;
        private bool _needsPosition;
        internal static string AgencyFeed(LayerKind kind) => kind switch
        {
            LayerKind.Buses => "https://api-v3.mbta.com/vehicles?filter[route_type]=3",
            LayerKind.Trains => "https://api-v3.mbta.com/vehicles?filter[route_type]=0,1,2",
            _ => null,
        };
        private string _selected;
        // Sleep clears the scene and all coordinates. Keep only a short-lived identity for the next response.
        private (LayerKind kind, string id, double observed, double expires)? _resume;
        private List<LayerTarget> _path;
        internal LayerTarget? Tracked { get; private set; }
        internal Func<DateTime> UtcNow = () => DateTime.UtcNow;
        internal Func<string, int, CancellationToken, Task<string>> Read = LayerData.Read;
        internal string Conditions { get; private set; }
        internal IReadOnlyList<LayerTarget> Targets => _targets;
        internal bool Enabled(LayerKind kind) => _enabled.Contains(kind);

        internal LayerController(CompassUi ui, SystemKeyboard keyboard, Action back, Camera camera, GeoSession session)
        {
            _ui = ui;
            _keyboard = keyboard;
            _back = back;
            _labels = new LayerLabels(camera, session, Select);
        }

        internal void Follow(string id)
        {
            if (id != _selected && _targets.Exists(t => t.Id == id && t.Trackable)) Select(id);
        }

        private void Select(string id)
        {
            var target = _targets.Find(t => t.Id == id && t.Trackable);
            if (target.Id == null) return;
            bool stop = target.Id == _selected;
            StopTracking();
            if (!stop) _selected = target.Id;
            _redrawAt = 0;
        }

        private void StopTracking()
        {
            _resume = null;
            _selected = null;
            Tracked = null;
            _path = null;
        }

        private static bool Custom(LayerKind k) => k >= LayerKind.Buses;

        internal void Show()
        {
            _editing = null;
            _bearingsPage = -1;
            var screen = new CompassUi.Screen { Title = "Sky and transport", Body = Summary() };
            foreach (LayerKind k in Enum.GetValues(typeof(LayerKind)))
            {
                if (Enabled(k)) screen.Checked.Add(screen.List.Count);
                screen.List.Add((k.ToString(), () =>
                {
                    if (Custom(k)) Edit(k);
                    else { Toggle(k); Show(); }
                }));
            }
            screen.List.Add(("Bearings", () => ShowBearings(0)));
            screen.Actions.Add(("Track", () => ShowTracks(0)));
            screen.Actions.Add(("Turn all off", () => { foreach (var k in _enabled.ToArray()) Toggle(k); Show(); }));
            screen.Actions.Add(("Back", _back));
            _ui.Show(screen);
            _shown = _ui.ScreenVersion;
            UpdateBadges();
        }

        internal string StateLabel(LayerKind kind)
        {
            if (kind == LayerKind.Stars || kind == LayerKind.Planets) return "Offline";
            if (!Enabled(kind)) return kind == LayerKind.Satellites ? "Predicted" : "Needs feed";
            if (_needsPosition) return "Set position";
            if (_requests.ContainsKey(kind)) return "Updating";
            if (_notes.TryGetValue(kind, out var note))
            {
                if (note.IndexOf("unavailable", StringComparison.OrdinalIgnoreCase) >= 0) return "Unavailable";
                if (note.Contains("expired")) return "Expired";
            }
            if (kind == LayerKind.Satellites) return _orbits == null ? "Updating" : "Predicted";
            if (kind == LayerKind.Weather) return Conditions == null ? "Updating" : "Connected";
            if (!_reports.TryGetValue(kind, out var rows)) return "Updating";
            return _targets.Any(t => t.Kind == kind) ? "Connected" : "None nearby";
        }

        private void UpdateBadges()
        {
            if (_ui.ScreenVersion != _shown || _editing.HasValue || _bearingsPage >= 0) return;
            foreach (var button in _ui.List.GetComponentsInChildren<IconButton>())
                if (Enum.TryParse(button.name, out LayerKind kind)) button.SetLabel(kind + " · " + StateLabel(kind));
        }

        private string EmptyTracks()
        {
            var modes = _enabled.Where(k => k >= LayerKind.Satellites && k <= LayerKind.Aircraft).ToList();
            if (modes.Count == 0) return "Enable satellites or connect a vehicle feed first.";
            return string.Join("\n", modes.Select(k => k + " · " +
                (StateLabel(k) == "Predicted" ? "None above horizon" : StateLabel(k))));
        }

        // Also reachable when several labels share a bearing or the object is behind the user.
        private void ShowTracks(int page)
        {
            var active = _targets.Where(t => t.Trackable).ToList();
            int last = Math.Max(0, (active.Count - 1) / PerPage);
            page = Math.Max(0, Math.Min(last, page));
            var screen = new CompassUi.Screen { Title = "Track a marker", Body = active.Count == 0
                ? EmptyTracks()
                : $"Page {page + 1} of {last + 1} · Choose a marker. Tap its card to stop." };
            foreach (var target in active.Skip(page * PerPage).Take(PerPage))
            {
                if (_selected == target.Id) screen.Checked.Add(screen.List.Count);
                screen.List.Add(($"{target.Name}  {Math.Round(target.Azimuth) % 360:0}°", () =>
                {
                    if (!_targets.Any(t => t.Id == target.Id)) { ShowTracks(page); return; }
                    Select(target.Id);
                    Show();
                    _ui.Minimised = true;
                }));
            }
            if (page > 0) screen.Actions.Add(("Previous", () => ShowTracks(page - 1)));
            if (page < last) screen.Actions.Add(("Next", () => ShowTracks(page + 1)));
            screen.Actions.Add(("Back", Show));
            _ui.Show(screen);
        }

        private void ShowBearings(int page)
        {
            _bearingsPage = Math.Max(0, Math.Min(page, (_targets.Count - 1) / PerPage));
            var screen = new CompassUi.Screen { Title = "Direction and elevation", Body = Bearings() };
            screen.Actions.Add(("Previous", () => ShowBearings(_bearingsPage - 1)));
            screen.Actions.Add(("Next", () => ShowBearings(_bearingsPage + 1)));
            screen.Actions.Add(("Back", Show));
            _ui.Show(screen);
            _shown = _ui.ScreenVersion;
        }

        private string Bearings()
        {
            if (_targets.Count == 0) return "No markers yet. Choose a layer and set your position.";
            int last = (_targets.Count - 1) / PerPage;
            _bearingsPage = Math.Min(last, _bearingsPage);
            string rows = string.Join("\n", _targets.Skip(_bearingsPage * PerPage).Take(PerPage)
                .Select(t => $"{t.Name}   {Math.Round(t.Azimuth) % 360:0}°   {t.Elevation:+0;-0;0}°"));
            return $"Page {_bearingsPage + 1} of {last + 1} · true north / elevation\n" + rows;
        }

        private string Summary()
        {
            string text = _enabled.Count == 0 ? "Stars and planets work offline." :
                string.Join(" · ", _enabled.Where(k => k != LayerKind.Weather)
                    .Select(k => k + " " + _targets.Count(t => t.Kind == k)));
            if (_enabled.Count > 0 && string.IsNullOrEmpty(text)) text = "Weather station";
            if (Enabled(LayerKind.Satellites) && _notes.TryGetValue(LayerKind.Satellites, out string note)) text += "\n" + note;
            else text += "\nSatellite orbits come from CelesTrak. Your location stays here.";
            return text + "\nChoose a feed to see its status. Minimise to look around.";
        }

        private void Edit(LayerKind kind, string notice = null)
        {
            _editing = kind;
            _notice = notice;
            var screen = new CompassUi.Screen { Title = kind + " feed", Body = FeedBody(kind) };
            if (Enabled(kind)) screen.List.Add(("Disconnect", () => { Toggle(kind); _addresses.Remove(kind); Edit(kind); }));
            else
            {
                string agency = AgencyFeed(kind);
                if (agency != null) screen.List.Add(("Boston · MBTA", () => Prepare(kind, agency)));
                screen.List.Add(("Type URL", () =>
                {
                    if (!_keyboard.Open("public feed", "https://", TouchScreenKeyboardType.URL, false, "Public HTTPS address",
                        value => { if (_ui.ScreenVersion == _shown && _editing == kind) Prepare(kind, value); }))
                        Edit(kind, "Keyboard unavailable. Copy the address, then use Paste.");
                }));
                screen.List.Add(("Paste URL", () =>
                {
                    Prepare(kind, GUIUtility.systemCopyBuffer);
                }));
                if (_addresses.ContainsKey(kind)) screen.List.Add(("Connect", () => Connect(kind, _addresses[kind])));
            }
            screen.Actions.Add(("Back", Show));
            _ui.Show(screen);
            _shown = _ui.ScreenVersion;
        }

        // Typing, pasting and choosing a regional service all stop at the same confirmation.
        internal void Prepare(LayerKind kind, string value)
        {
            if (Enabled(kind)) return;
            _addresses.Remove(kind);
            if (!LayerData.PublicAddress(value)) { Edit(kind, "Use a public HTTPS address without a key."); return; }
            _addresses[kind] = value.Trim();
            Edit(kind);
        }

        private string FeedBody(LayerKind kind)
        {
            string format = kind switch
            {
                LayerKind.Weather => "Fixed station JSON, °C and Unix timestamps",
                LayerKind.Aircraft => "readsb or ADS-B v2 JSON",
                _ => "Single mode GTFS Realtime JSON, MBTA or SIRI",
            };
            string note = _notice ?? (_notes.TryGetValue(kind, out string n) ? n : "Public HTTPS only. No keys or device location.");
            if (_addresses.TryGetValue(kind, out string url))
                note = (Enabled(kind) ? new Uri(url).IdnHost + " · " + note : "Connect to " + new Uri(url).IdnHost + "?");
            return format + "\n" + note + "\nThis session only. No location sent.";
        }

        internal void Connect(LayerKind kind, string input)
        {
            if (!LayerData.PublicAddress(input)) { Edit(kind, "Use a public HTTPS address without a key."); return; }
            string address = input.Trim();
            if (Enabled(kind) && _addresses.TryGetValue(kind, out var old) && address != old)
                Toggle(kind); // Cancel the old request and its selection before switching providers.
            _addresses[kind] = address;
            if (!Enabled(kind)) Toggle(kind);
            Edit(kind);
        }

        internal void Toggle(LayerKind k)
        {
            if (!_enabled.Remove(k))
            {
                if (Custom(k) && !_addresses.ContainsKey(k)) return;
                _enabled.Add(k);
                _notes[k] = "Waiting for position…";
            }
            else
            {
                if (_requests.TryGetValue(k, out var request))
                {
                    request.Cancel();
                    _next.Remove(k);
                }
                _requests.Remove(k);
                if (k != LayerKind.Satellites) _next.Remove(k);
                _reports.Remove(k);
                _notes.Remove(k);
                if (k == LayerKind.Weather) Conditions = null;
                if (k == LayerKind.Satellites) { _satellitesAt = 0; _satellites.Clear(); }
                if (_resume?.kind == k || (_selected != null && _targets.Any(t => t.Kind == k && t.Id == _selected)))
                    StopTracking();
                _targets.RemoveAll(t => t.Kind == k);
                _labels.Hide();
            }
            _redrawAt = _skyAt = 0;
        }

        internal void Suspend(bool pause)
        {
            _paused = pause;
            _redrawAt = _skyAt = 0;
            if (!pause) return;
            foreach (var pair in _requests.ToArray())
            {
                _next.Remove(pair.Key);
                pair.Value.Cancel();
            }
            _requests.Clear();
            foreach (var k in _enabled) if (k != LayerKind.Satellites) _next.Remove(k);
            var resume = _resume;
            if (Tracked is LayerTarget target && _reports.TryGetValue(target.Kind, out var reports))
            {
                var row = reports.Find(r => LayerTarget.Key(r.Kind, r.Id) == target.Id);
                if (row != null) resume = (target.Kind, target.Id, row.Observed, row.Expires);
            }
            StopTracking();
            if (!_disposed) _resume = resume;
            _satellitesAt = 0;
            _satellites.Clear();
            _reports.Clear();
            _targets.Clear();
            _labels.Hide();
            Conditions = null;
        }

        private async Task Get(LayerKind kind, double now)
        {
            using var source = new CancellationTokenSource();
            _requests[kind] = source;
            bool orbit = kind == LayerKind.Satellites, weather = kind == LayerKind.Weather;
            _next[kind] = now + (orbit ? 7200 : weather ? 300 : kind == LayerKind.Aircraft ? 15 : 30);
            _notes[kind] = "Checking feed…";
            try
            {
                string data = await Read(orbit ? LayerData.Catalogue : _addresses[kind],
                    weather ? 65536 : orbit ? 2097152 : 8388608, source.Token);
                if (source.IsCancellationRequested) return;
                var utc = UtcNow();
                double stamp = new DateTimeOffset(utc).ToUnixTimeMilliseconds() / 1000.0;
                if (orbit)
                {
                    var result = await Task.Run(() => LayerSky.Parse(data, utc), source.Token);
                    if (source.IsCancellationRequested) return;
                    _orbits = result;
                    _satellitesAt = 0;
                    _notes[kind] = "CelesTrak · predicted positions";
                }
                else if (weather)
                {
                    var result = LayerData.Weather(data, stamp);
                    Conditions = result.text;
                    _expires = result.expires;
                    _notes[kind] = result.text;
                }
                else
                {
                    var rows = await Task.Run(() => LayerData.Vehicles(kind, data, stamp), source.Token);
                    if (source.IsCancellationRequested) return;
                    if (_reports.TryGetValue(kind, out var previous))
                    {
                        var byId = previous.ToDictionary(r => r.Id);
                        _motionUntil = stamp + 4;
                        for (int i = 0; i < rows.Count; i++)
                        {
                            var row = rows[i];
                            if (!byId.TryGetValue(row.Id, out var older)) continue;
                            if (older.Observed > row.Observed) rows[i] = older;
                            else row.TransitionFrom(older, stamp);
                        }
                    }
                    if (_resume?.kind == kind)
                    {
                        var wanted = _resume.Value;
                        _resume = null;
                        // Restore before applying the display budget, only from the first new snapshot.
                        // The normal target pass below still enforces age, position and distance.
                        if (stamp <= wanted.expires && rows.Any(r => r.Observed >= wanted.observed &&
                            LayerTarget.Key(r.Kind, r.Id) == wanted.id))
                            _selected = wanted.id;
                    }
                    _reports[kind] = rows;
                    _notes[kind] = rows.Count + " current reports";
                }
                _redrawAt = 0;
            }
            catch (Exception)
            {
                if (source.IsCancellationRequested) return;
                if (weather) Conditions = null;
                if (_resume?.kind == kind) _resume = null;
                _reports.Remove(kind);
                _notes[kind] = orbit ? "CelesTrak unavailable. Retrying in two hours." : "Unavailable, expired or incompatible feed.";
            }
            finally
            {
                if (_requests.TryGetValue(kind, out var current) && current == source) _requests.Remove(kind);
            }
        }

        internal void Update(GeoPoint? here, IEnumerable<PlaceLabel> places)
        {
            if (_paused || _disposed || _enabled.Count == 0) return;
            _needsPosition = !here.HasValue || !here.Value.IsValid;
            if (_needsPosition)
            {
                UpdateBadges();
                StopTracking(); // Loss of position is a reset, even during wake-up.
                if (_requests.Count > 0 || _targets.Count > 0 || Conditions != null) { Suspend(true); Suspend(false); }
                return;
            }
            var site = here.Value;
            var utc = UtcNow();
            double now = new DateTimeOffset(utc).ToUnixTimeMilliseconds() / 1000.0;
            if (_resume.HasValue && now > _resume.Value.expires) _resume = null;
            if (now >= _redrawAt || now < _redrawAt - 2)
            {
                // Sub-second updates animate recent vehicle observations. Only propagate the full catalogue once a second.
                _redrawAt = now + (now < _motionUntil && _reports.Count > 0 ? .2 : 1);
                foreach (var kind in _enabled)
                {
                    if (kind == LayerKind.Stars || kind == LayerKind.Planets || _requests.ContainsKey(kind)) continue;
                    if (!_next.TryGetValue(kind, out double time) || now >= time) _ = Get(kind, now);
                    else if (kind == LayerKind.Satellites && _orbits != null && !_notes[kind].Contains("unavailable"))
                        _notes[kind] = "CelesTrak · predicted positions";
                }
                if (Conditions != null && now > _expires) { Conditions = null; _notes[LayerKind.Weather] = "Station reading expired."; }
                if (now >= _skyAt || now < _skyAt - 31 || !_skySite.HasValue || Math.Abs(site.LatitudeDeg - _skySite.Value.LatitudeDeg) > .01 ||
                    Math.Abs(site.LongitudeDeg - _skySite.Value.LongitudeDeg) > .01)
                {
                    _fixed = LayerSky.Fixed(site, utc, Enabled(LayerKind.Stars), Enabled(LayerKind.Planets));
                    _skyAt = now + 30;
                    _skySite = site;
                }
                _targets.Clear();
                if (Enabled(LayerKind.Satellites) && _orbits != null)
                {
                    if (now >= _satellitesAt || now < _satellitesAt - 1)
                    {
                        _satellites = LayerSky.Above(_orbits, site, utc, _selected);
                        _satellitesAt = now + 1;
                    }
                    _targets.AddRange(_satellites);
                }
                var nearby = new List<(double distance, LayerTarget target)>();
                foreach (var group in _reports)
                {
                    int count = 0;
                    foreach (var row in group.Value)
                    {
                        var target = row.Target(site, now, out double range);
                        if (!target.HasValue) continue;
                        nearby.Add((range, target.Value));
                        count++;
                    }
                    double latest = group.Value.Count == 0 ? 0 : group.Value.Max(row => row.Observed);
                    _notes[group.Key] = latest > 0 && group.Value.All(row => row.Expires < now)
                        ? "Reports expired." : count + " nearby" + (latest > 0 ? $" · newest report {Math.Max(0, now - latest):0}s ago" : "");
                }
                _targets.AddRange(VehicleWindow(nearby.OrderBy(p => p.distance).Select(p => p.target).ToList(), _selected));
                if (_selected != null)
                {
                    var match = _targets.Find(t => t.Id == _selected);
                    if (match.Id == null) StopTracking();
                    else
                    {
                        Tracked = match;
                        if (match.Kind == LayerKind.Satellites)
                        {
                            var orbit = _orbits.Find(o => "Satellites:" + o.Id == match.Id);
                            _path = orbit == null ? null : LayerSky.Path(orbit, site, utc);
                        }
                    }
                }
                _targets.AddRange(_fixed);
                UpdateBadges();
                if (_shown == _ui.ScreenVersion)
                    _ui.SetBody(_bearingsPage >= 0 ? Bearings() : _editing.HasValue ? FeedBody(_editing.Value) : Summary());
            }
            if (_ui.Minimised) _labels.Draw(_targets, places, Conditions, Tracked, _path);
            else _labels.Hide();
        }

        // Keep the nearest representative of each mode even when a dense ground network fills the list.
        internal static List<LayerTarget> VehicleWindow(List<LayerTarget> sorted, string selected)
        {
            if (sorted.Count <= 200) return sorted;
            var keep = new HashSet<string>(sorted.GroupBy(t => t.Kind).Select(g => g.First().Id));
            if (selected != null && sorted.Any(t => t.Id == selected)) keep.Add(selected);
            foreach (var t in sorted)
            {
                if (keep.Count == 200) break;
                keep.Add(t.Id);
            }
            return sorted.Where(t => keep.Contains(t.Id)).ToList();
        }

        public void Dispose()
        {
            _disposed = true;
            Suspend(true);
            _labels.Dispose();
        }
    }
}

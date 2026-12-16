using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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
        internal string Conditions { get; private set; }
        internal IReadOnlyList<LayerTarget> Targets => _targets;
        internal bool Enabled(LayerKind kind) => _enabled.Contains(kind);

        internal LayerController(CompassUi ui, SystemKeyboard keyboard, Action back, Camera camera, GeoSession session)
        {
            _ui = ui;
            _keyboard = keyboard;
            _back = back;
            _labels = new LayerLabels(camera, session);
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
            screen.Actions.Add(("Turn all off", () => { foreach (var k in _enabled.ToArray()) Toggle(k); Show(); }));
            screen.Actions.Add(("Back", _back));
            _ui.Show(screen);
            _shown = _ui.ScreenVersion;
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
                screen.List.Add(("Type URL", () =>
                {
                    if (!_keyboard.Open("public feed", "https://", TouchScreenKeyboardType.URL, false, "Public HTTPS address",
                        value => { if (_ui.ScreenVersion == _shown && _editing == kind) Connect(kind, value); }))
                        Edit(kind, "Keyboard unavailable. Copy the address, then use Paste.");
                }));
                screen.List.Add(("Paste URL", () =>
                {
                    string value = GUIUtility.systemCopyBuffer?.Trim();
                    if (!LayerData.PublicAddress(value)) { Edit(kind, "Copy a public HTTPS address without a key."); return; }
                    _addresses[kind] = value;
                    Edit(kind, "Ready to connect to " + new Uri(value).Host);
                }));
                if (_addresses.ContainsKey(kind)) screen.List.Add(("Connect", () => Connect(kind, _addresses[kind])));
            }
            screen.Actions.Add(("Back", Show));
            _ui.Show(screen);
            _shown = _ui.ScreenVersion;
        }

        private string FeedBody(LayerKind kind)
        {
            string format = kind switch
            {
                LayerKind.Weather => "Fixed station JSON, °C and Unix timestamps",
                LayerKind.Aircraft => "readsb aircraft.json",
                _ => "Single mode GTFS Realtime JSON, MBTA or SIRI",
            };
            string note = _notice ?? (_notes.TryGetValue(kind, out string n) ? n : "Public HTTPS only. No keys or device location.");
            return format + "\n" + note + "\nThis session only.";
        }

        private void Connect(LayerKind kind, string input)
        {
            if (!LayerData.PublicAddress(input)) { Edit(kind, "Use a public HTTPS address without a key."); return; }
            _addresses[kind] = input.Trim();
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
                string data = await LayerData.Read(orbit ? LayerData.Catalogue : _addresses[kind],
                    weather ? 65536 : orbit ? 2097152 : 8388608, source.Token);
                if (source.IsCancellationRequested) return;
                var utc = DateTime.UtcNow;
                double stamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                if (orbit)
                {
                    var result = await Task.Run(() => LayerSky.Parse(data, utc), source.Token);
                    if (source.IsCancellationRequested) return;
                    _orbits = result;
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
                    _reports[kind] = rows;
                    _notes[kind] = rows.Count + " current reports";
                }
                _redrawAt = 0;
            }
            catch (Exception)
            {
                if (source.IsCancellationRequested) return;
                if (weather) Conditions = null;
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
            if (!here.HasValue || !here.Value.IsValid)
            {
                if (_requests.Count > 0 || _targets.Count > 0 || Conditions != null) { Suspend(true); Suspend(false); }
                return;
            }
            var site = here.Value;
            double now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
            if (now >= _redrawAt || now < _redrawAt - 2)
            {
                _redrawAt = now + 1;
                foreach (var kind in _enabled)
                {
                    if (kind == LayerKind.Stars || kind == LayerKind.Planets || _requests.ContainsKey(kind)) continue;
                    if (!_next.TryGetValue(kind, out double time) || now >= time) _ = Get(kind, now);
                    else if (kind == LayerKind.Satellites) _notes[kind] = _orbits != null
                        ? "CelesTrak · predicted positions" : "Waiting for the next CelesTrak refresh.";
                }
                if (Conditions != null && now > _expires) { Conditions = null; _notes[LayerKind.Weather] = "Station reading expired."; }
                if (now >= _skyAt || now < _skyAt - 31 || !_skySite.HasValue || Math.Abs(site.LatitudeDeg - _skySite.Value.LatitudeDeg) > .01 ||
                    Math.Abs(site.LongitudeDeg - _skySite.Value.LongitudeDeg) > .01)
                {
                    _fixed = LayerSky.Fixed(site, DateTime.UtcNow, Enabled(LayerKind.Stars), Enabled(LayerKind.Planets));
                    _skyAt = now + 30;
                    _skySite = site;
                }
                _targets.Clear();
                if (Enabled(LayerKind.Satellites) && _orbits != null) _targets.AddRange(LayerSky.Above(_orbits, site, DateTime.UtcNow));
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
                    _notes[group.Key] = count + " nearby";
                }
                _targets.AddRange(nearby.OrderBy(p => p.distance).Take(200).Select(p => p.target));
                _targets.AddRange(_fixed);
                if (_shown == _ui.ScreenVersion)
                    _ui.SetBody(_bearingsPage >= 0 ? Bearings() : _editing.HasValue ? FeedBody(_editing.Value) : Summary());
            }
            if (_ui.Minimised) _labels.Draw(_targets, places, Conditions);
            else _labels.Hide();
        }

        public void Dispose()
        {
            _disposed = true;
            Suspend(true);
            _labels.Dispose();
        }
    }
}

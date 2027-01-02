using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Companion.Geo;
using Companion.Geo.Heading;
using Companion.Geo.Places;
using Companion.Geo.Registration;
using Companion.Geo.Unity;
using Newtonsoft.Json.Linq;

namespace Companion.Apps.Compass
{
    internal sealed class WalkingPages
    {
        private readonly CompassUi _ui;
        private readonly GeoSession _session;
        private readonly GuideArrow _arrow;
        private readonly Action _finish, _position;
        private CancellationTokenSource _pending;
        private int _itinerary = -1;
        private Action _return;
        private static readonly Lazy<HttpClient> Client = new Lazy<HttpClient>(() => new HttpClient(
            new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false, UseDefaultCredentials = false })
            { MaxResponseContentBufferSize = 2000000 });
        internal Func<GeoPoint, GeoPoint, CancellationToken, Task<string>> Fetch = Download;

        internal WalkingPages(CompassUi ui, GeoSession session, GuideArrow arrow, Action finish, Action position)
        {
            _ui = ui;
            _session = session;
            _arrow = arrow;
            _finish = finish;
            _position = position;
            ui.MinimisedChanged += hidden =>
            {
                if (hidden) Cancel();
                else if (_arrow.Route != null && _itinerary == ui.ScreenVersion)
                    Steps(_arrow.Target, _arrow.Route, _return);
            };
        }

        private static async Task<string> Download(GeoPoint from, GeoPoint to, CancellationToken token)
        {
            JObject Point(GeoPoint p) => new JObject { ["lat"] = p.LatitudeDeg, ["lon"] = p.LongitudeDeg };
            var body = new JObject
            {
                ["costing"] = "pedestrian", ["units"] = "kilometers", ["locations"] = new JArray(Point(from), Point(to))
            };
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://valhalla1.openstreetmap.de/route");
            request.Headers.Add("X-Client-Id", "xr.ci.computer");
            request.Content = new StringContent(body.ToString(), Encoding.UTF8, "application/json");
            using var response = await Client.Value.SendAsync(request, token).ConfigureAwait(false);
            // Valhalla answers 400 when no path joins the two points.
            if (response.StatusCode == System.Net.HttpStatusCode.BadRequest) throw new WalkingRoute.DoesNotFit(NoPath);
            if (!response.IsSuccessStatusCode) throw new Refused();
            return await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        }

        private const string NoPath = "The route service found no walking route to this place.";

        /// <summary>The route service answered, but with an error.</summary>
        internal sealed class Refused : Exception { }

        /// <summary>Why there is no route, for the person: only a request that got no answer blames the connection.</summary>
        internal static string Why(Exception problem)
        {
            switch (problem)
            {
                case WalkingRoute.DoesNotFit fit: return fit.Message;
                case Refused _: return "The route service is busy or not working. Try again later.";
                case HttpRequestException _:
                case OperationCanceledException _:
                case System.IO.IOException _:
                    return "The route service could not be reached. Check your connection.";
                default: return "The route service's answer could not be used. Try another place nearby.";
            }
        }

        internal static bool Public(Place p) => p.Source == PlaceSource.OpenStreetMap || p.Source == PlaceSource.Wikipedia;
        internal void Cancel() => _pending?.Cancel();

        internal void Open(Place place, Action back)
        {
            if (!Public(place)) return;
            if (_arrow.Route != null && place.Id == _arrow.Target?.Id) Steps(place, _arrow.Route, back);
            else Consent(place, back);
        }

        // North and position can change while consent is on screen or the network request is pending.
        private bool Ready(Place place, Action back)
        {
            if (_arrow.Target?.Id != place.Id) return false;
            bool precise = _session.DevicePosition.HasValue && _session.Estimate.PositionSigmaM <= 25;
            if (precise && _session.Estimate.IsPlaced) return true;
            var screen = new CompassUi.Screen
            {
                Title = "Before walking",
                Primary = precise ? "I face north" : "Position",
                Body = SearchPages.Short(place.Name, 34) + " stays selected. " + (precise
                    ? "Turn to face north, then confirm. You can review the route request next."
                    : "Set your position within 25 m, then return to this destination. No route has been requested.")
            };
            if (precise)
                screen.Actions.Add(("I face north", () =>
                {
                    if (_session.ConfirmAim(AimTarget.At(0, 20), out var problem)) Consent(place, back);
                    else _ui.SetBody(problem);
                }));
            else screen.Actions.Add(("Position", _position));
            screen.Actions.Add(("Back", back));
            _ui.Show(screen);
            return false;
        }

        private void Consent(Place place, Action back, string error = "")
        {
            if (!Ready(place, back)) return;
            string label = error == "" ? "Get route" : "Retry";
            var screen = new CompassUi.Screen
            {
                Title = "Walk to " + SearchPages.Short(place.Name, 26), Primary = label,
                Body = error + "Send your position and destination to Valhalla at openstreetmap.de for one walking route? " +
                       "Place names and account details stay here. While you walk, watch your surroundings."
            };
            screen.Actions.Add((label, () => Request(place, back).Forget()));
            screen.Actions.Add(("Back", back));
            _ui.Show(screen);
        }

        private async Task Request(Place place, Action back)
        {
            var from = _session.DevicePosition;
            if (!Ready(place, back)) return;
            Cancel();
            using var source = new CancellationTokenSource();
            _pending = source;
            source.CancelAfter(12000);
            var wait = new CompassUi.Screen { Title = "Finding a walking route", Body = SearchPages.Short(place.Name, 36) };
            wait.Actions.Add(("Cancel", () => { Cancel(); back(); }));
            _ui.Show(wait);
            int version = _ui.ScreenVersion;
            WalkingRoute result = null;
            string why = null;
            try
            {
                var json = await Fetch(from.Value, place.Point, source.Token);
                result = WalkingRoute.Parse(json, from.Value, place.Point);
            }
            catch (Exception e) { why = Why(e); /* A route or transport error must not log the response or coordinates. */ }
            if (_pending != source) return;
            _pending = null;
            if (_ui.ScreenVersion != version || !_session || !_arrow || _arrow.Target?.Id != place.Id) return;
            if (!Ready(place, back)) return;
            var now = _session.DevicePosition;
            if (result == null || source.IsCancellationRequested)
                Consent(place, back, (why ?? Why(new OperationCanceledException())) + "\n");
            else if (!now.HasValue || Geodesy.HaversineDistanceM(from.Value, now.Value) > 20)
                Consent(place, back, "Your position changed while the route was on its way. Try again.\n");
            else Steps(place, result, back);
        }

        private void Steps(Place place, WalkingRoute route, Action back, int page = -1)
        {
            bool live = _arrow.Route == route;
            bool arrived = live && route.State == WalkingRoute.Status.Arrived;
            if (page < 0) page = route.Step / 4;
            string label = arrived ? "Finish" : live ? "Resume" : "Start walk";
            var lines = new List<string>
            {
                arrived ? "Arrived near destination" :
                    live && route.State == WalkingRoute.Status.OffPath ? "Off route · Return to the path or reroute" :
                    live && route.State == WalkingRoute.Status.Weak ? "Waiting for better location · Progress paused" :
                    route.Summary + (live ? " left" : " on foot")
            };
            for (int i = page * 4; i < Math.Min(route.Steps.Count, page * 4 + 4); i++)
            {
                var step = route.Steps[i];
                string length = i + 1 < route.Steps.Count ? "  ·  " + Geodesy.FormatDistance(route.Steps[i + 1].Start - step.Start) : "";
                lines.Add((live && route.State == WalkingRoute.Status.Walking && route.Step == i ? "Now  " : "") + (i + 1) + ". " + SearchPages.Short(step.Text, 44) + length);
            }
            if (route.EndGapM > WalkingRoute.StartWithinM)
                lines.Add("The path ends " + Geodesy.FormatDistance(route.EndGapM) + " from the middle of this place.");
            if (_session.Estimate.PositionKind == FixKind.Manual) lines.Add("Manual origin · Check alignment as you move.");
            lines.Add("Valhalla · © OpenStreetMap contributors");
            var screen = new CompassUi.Screen
                { Title = SearchPages.Short(place.Name, 36), Body = string.Join("\n", lines), Primary = label };
            screen.Actions.Add((label, () =>
            {
                if (arrived) { _finish(); return; }
                if (!_session.Estimate.IsPlaced || _arrow.Target?.Id != place.Id) { back(); return; }
                _arrow.Route = route;
                _return = back;
                _itinerary = _ui.ScreenVersion;
                _ui.Minimised = true;
            }));
            if (live && !arrived && page != route.Step / 4)
                screen.Actions.Add(("Current step", () => Steps(place, route, back)));
            if (page > 0) screen.Actions.Add(("Previous", () => Steps(place, route, back, page - 1)));
            if ((page + 1) * 4 < route.Steps.Count) screen.Actions.Add(("More steps", () => Steps(place, route, back, page + 1)));
            if (live && !arrived)
            {
                screen.Actions.Add(("Reroute", () => Consent(place, () => Steps(place, route, back))));
                screen.Actions.Add(("End walk", _finish));
            }
            if (!live) screen.Actions.Add(("Back", back));
            _ui.Show(screen);
            if (live) _itinerary = _ui.ScreenVersion;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Companion.Geo;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Companion.Apps.Compass
{
    internal static class LayerData
    {
        public const string Catalogue = "https://celestrak.org/NORAD/elements/gp.php?GROUP=visual&FORMAT=json";

        public static bool PublicAddress(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw) || raw.Length > 2048 ||
                !Uri.TryCreate(raw, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
                uri.Host.Length == 0 || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0) return false;
            return !Regex.IsMatch(Uri.UnescapeDataString(uri.Query), @"[?&][^=&]*(key|token|auth|secret|pass|signature|credential)[^=&]*(=|&|$)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        private static readonly Lazy<HttpClient> Client = new Lazy<HttpClient>(() => new HttpClient(
            new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false, UseDefaultCredentials = false }));

        public static async Task<string> Read(string url, int limit, CancellationToken token)
        {
            if (!PublicAddress(url)) throw new FormatException();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(15000);
            using var response = await Client.Value.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if ((int)response.StatusCode != 200 || response.Content.Headers.ContentLength > limit) throw new IOException();
            using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var data = new MemoryStream();
            var buffer = new byte[16384];
            int read;
            while ((read = await stream.ReadAsync(buffer, 0, buffer.Length, timeout.Token).ConfigureAwait(false)) > 0)
            {
                if (data.Length + read > limit) throw new IOException();
                data.Write(buffer, 0, read);
            }
            return new System.Text.UTF8Encoding(false, true).GetString(data.GetBuffer(), 0, (int)data.Length);
        }

        public static string Label(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 128) return "";
            string plain = Regex.Replace(value, @"[\p{C}<>]", "").Trim();
            return plain.Length > 32 ? plain.Substring(0, 32) : plain;
        }

        private static JObject Decode(string text)
        {
            using var reader = new JsonTextReader(new StringReader(text)) { MaxDepth = 20, DateParseHandling = DateParseHandling.None };
            var obj = JObject.Load(reader);
            if (obj["error"] != null || obj["errors"]?.HasValues == true || reader.Read()) throw new FormatException();
            return obj;
        }

        private static string Field(JToken t) => t is JValue ? Label(t.ToString()) : "";
        internal static double Number(JToken t) => t is JValue v && double.TryParse(Convert.ToString(v.Value, CultureInfo.InvariantCulture),
            NumberStyles.Float, CultureInfo.InvariantCulture, out double n) && !double.IsInfinity(n) ? n : double.NaN;
        private static double Time(JToken t) => DateTimeOffset.TryParse(Field(t), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var d) ? d.ToUnixTimeSeconds() : double.NaN;
        private static bool Off(JToken flag) => Field(flag).Equals("false", StringComparison.OrdinalIgnoreCase);

        public static (string text, double expires) Weather(string text, double now)
        {
            var json = Decode(text);
            var units = json["current_units"] as JObject;
            var row = json["current"] as JObject;
            string unit = Field(units?["wind_speed_10m"]);
            double wind = Number(row?["wind_speed_10m"]) * (unit == "m/s" ? 3.6 : 1);
            double c = Number(row?["temperature_2m"]), h = Number(row?["relative_humidity_2m"]), time = Number(row?["time"]);
            if (Field(units?["temperature_2m"]) != "°C" || (unit != "m/s" && unit != "km/h") ||
                !(wind >= 0 && wind <= 500 && c >= -100 && c <= 70 && h >= 0 && h <= 100 && time >= now - 1800 && time <= now + 60))
                throw new FormatException();
            return ($"{c:0}°C · {wind:0} km/h · {h:0}%", time + 1800);
        }

        public sealed class Report
        {
            public string Id, Name;
            private GeoPoint? _from;
            private double _start;

            // Animate measured motion, stopping at the latest observation.
            public void TransitionFrom(Report previous, double received)
            {
                _from = null;
                if (previous == null || previous.Id != Id || previous.Kind != Kind ||
                    previous.Observed >= Observed || previous.Expires < received) return;
                _from = previous.Point;
                _start = received;
            }

            private GeoPoint Position(double now)
            {
                double t = (now - _start) / 4;
                if (!_from.HasValue || t < 0 || t >= 1) return Point;
                var a = _from.Value;
                double delta = (Point.LongitudeDeg - a.LongitudeDeg + 540) % 360 - 180;
                return new GeoPoint(a.LatitudeDeg + (Point.LatitudeDeg - a.LatitudeDeg) * t,
                    (a.LongitudeDeg + delta * t + 540) % 360 - 180, a.HeightM + (Point.HeightM - a.HeightM) * t);
            }

            public GeoPoint Point;
            public LayerKind Kind;
            public double Observed;
            public double Expires => Observed + (Kind == LayerKind.Aircraft ? 60 : 120);
            public LayerTarget? Target(GeoPoint site, double now, out double range)
            {
                var fix = Position(now);
                range = Geodesy.HaversineDistanceM(site.LatitudeDeg, site.LongitudeDeg, fix.LatitudeDeg, fix.LongitudeDeg);
                if (now > Expires || now < Observed - 15 || range < 1 || range > (Kind == LayerKind.Aircraft ? 200000 : 20000)) return null;
                double elevation = Kind == LayerKind.Aircraft
                    ? Math.Atan2(fix.HeightM - site.HeightM - range * range / 12742000, range) * 180 / Math.PI : 0;
                return new LayerTarget(Kind, Name, Geodesy.BearingDeg(site, fix), elevation, Id, range, fix.HeightM);
            }
        }

        public static List<Report> Vehicles(LayerKind kind, string text, double now)
        {
            var root = Decode(text);
            var unique = new Dictionary<string, Report>();
            int seen = 0;
            void Add(string id, string route, double lat, double lon, double stamp, double altitude = 0)
            {
                var point = new GeoPoint(lat, lon, altitude);
                if (id.Length == 0 || !point.IsValid || Math.Abs(lon) > 180 || !(stamp > 0 && stamp <= now + 15)) return;
                if (unique.TryGetValue(id, out Report previous) && previous.Observed >= stamp) return;
                string label = route.Length > 0 ? route : id;
                var fix = new Report { Id = id, Point = point, Kind = kind, Observed = stamp,
                    Name = kind == LayerKind.Aircraft ? label : (kind == LayerKind.Buses ? "Bus " : "Train ") + label };
                if (fix.Expires >= now) unique[id] = fix;
            }

            IEnumerable<JObject> Items(JToken input)
            {
                if (!(input is JArray rows) || (seen += rows.Count) > 10000) throw new FormatException();
                foreach (var row in rows) if (row is JObject obj) yield return obj;
            }
            if (kind == LayerKind.Aircraft)
            {
                double generated = Number(root["now"]);
                if (generated >= 1e12) generated /= 1000; // ADS-B v2 can report Unix milliseconds.
                if (!(generated > 0)) throw new FormatException();
                if (generated < now - 60 || generated > now + 15) return new List<Report>();
                foreach (var row in Items(root["aircraft"] ?? root["ac"]))
                {
                    string hex = Field(row["hex"]).ToLowerInvariant();
                    double age = Number(row["seen_pos"]), feet = Number(row["alt_geom"] ?? row["alt_baro"]);
                    if (!Regex.IsMatch(hex, "^~?[0-9a-f]{6}$") || Field(row["alt_baro"]) == "ground" ||
                        !(age >= 0 && feet >= -2000 && feet <= 100000)) continue;
                    Add(hex, Field(row["flight"] ?? row["r"]), Number(row["lat"]), Number(row["lon"]), generated - age, feet * .3048);
                }
            }
            else if (root["entity"] is JArray)
            {
                foreach (var row in Items(root["entity"]))
                {
                    if (!(row["vehicle"] is JObject v) || !(v["position"] is JObject pos) ||
                        Field(row["is_deleted"] ?? row["isDeleted"]).Equals("true", StringComparison.OrdinalIgnoreCase)) continue;
                    var trip = v["trip"] as JObject;
                    Add(Field((v["vehicle"] as JObject)?["id"] ?? row["id"]), Field(trip?["routeId"] ?? trip?["route_id"]),
                        Number(pos["latitude"]), Number(pos["longitude"]), Number(v["timestamp"] ?? (root["header"] as JObject)?["timestamp"]));
                }
            }
            else if (root["data"] is JArray)
            {
                foreach (var row in Items(root["data"]))
                {
                    if (!(row["attributes"] is JObject a)) continue;
                    Add(Field(row["id"]), Field(row.SelectToken("relationships.route.data.id")), Number(a["latitude"]),
                        Number(a["longitude"]), Time(a["updated_at"]));
                }
            }
            else
            {
                var service = (root["Siri"] as JObject ?? root)["ServiceDelivery"] as JObject;
                if (service == null || Off(service["Status"])) throw new FormatException();
                var d = service["VehicleMonitoringDelivery"];
                var batches = d is JObject single ? new[] { single } : Items(d);
                foreach (var batch in batches)
                {
                    if (Off(batch["Status"])) throw new FormatException();
                    foreach (var item in Items(batch["VehicleActivity"]))
                    {
                        if (!(item["MonitoredVehicleJourney"] is JObject j) || !(j["VehicleLocation"] is JObject pos) ||
                            Off(j["Monitored"]) || (item["ValidUntilTime"] != null && !(Time(item["ValidUntilTime"]) > now))) continue;
                        string id = Field(j["VehicleRef"] ?? item["VehicleMonitoringRef"]);
                        if (id.Length == 0) continue;
                        Add(Field(j["OperatorRef"]) + "/" + id, Field(j["PublishedLineName"] ?? j["LineRef"]),
                            Number(pos["Latitude"]), Number(pos["Longitude"]), Time(item["RecordedAtTime"]));
                    }
                }
            }
            return new List<Report>(unique.Values);
        }
    }
}

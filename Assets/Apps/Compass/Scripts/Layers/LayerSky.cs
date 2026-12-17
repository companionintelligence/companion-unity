using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using Companion.Geo;
using CosineKitty;
using sgp4;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Companion.Apps.Compass
{
    internal enum LayerKind { Stars, Planets, Satellites, Buses, Trains, Aircraft, Weather }

    internal readonly struct LayerTarget
    {
        public readonly LayerKind Kind;
        public readonly string Name, Id;
        public readonly double RangeM, AltitudeM;
        public bool Trackable => Kind >= LayerKind.Satellites && Kind <= LayerKind.Aircraft && Id != null;
        public readonly double Azimuth, Elevation;
        internal static string Key(LayerKind kind, string id) => id == null ? null : kind + ":" + id;
        public LayerTarget(LayerKind kind, string name, double azimuth, double elevation,
            string id = null, double rangeM = 0, double altitudeM = 0)
        {
            Id = Key(kind, id);
            RangeM = rangeM;
            AltitudeM = altitudeM;
            Kind = kind;
            Name = name;
            Azimuth = azimuth;
            Elevation = elevation;
        }
    }

    internal static class LayerSky
    {
        private static readonly Body[] Planets =
            { Body.Mercury, Body.Venus, Body.Mars, Body.Jupiter, Body.Saturn, Body.Uranus, Body.Neptune };

        // J2000 right ascension and declination, in degrees. Same IAU selection as Compass web.
        private static readonly (string name, double ra, double dec)[] Stars =
        {
            ("Sirius", 101.287155, -16.716116),
            ("Canopus", 95.987958, -52.695661),
            ("Arcturus", 213.915300, 19.182409),
            ("Rigil Kentaurus", 219.902066, -60.833975),
            ("Vega", 279.234735, 38.783689),
            ("Capella", 79.172328, 45.997991),
            ("Rigel", 78.634467, -8.201638),
            ("Procyon", 114.825493, 5.224993),
            ("Achernar", 24.428523, -57.236753),
            ("Betelgeuse", 88.792939, 7.407064),
            ("Hadar", 210.955856, -60.373035),
            ("Altair", 297.695827, 8.868321),
            ("Aldebaran", 68.980163, 16.509302),
            ("Spica", 201.298247, -11.161319),
            ("Antares", 247.351915, -26.432003),
            ("Pollux", 116.328958, 28.026199),
            ("Fomalhaut", 344.412693, -29.622237),
            ("Deneb", 310.357980, 45.280339),
            ("Mimosa", 191.930263, -59.688764),
            ("Acrux", 186.649563, -63.099093),
            ("Regulus", 152.092962, 11.967209),
            ("Adhara", 104.656453, -28.972086),
            ("Gacrux", 187.791498, -57.113213),
            ("Bellatrix", 81.282764, 6.349703),
            ("Alnilam", 84.053389, -1.201919),
            ("Alnitak", 85.189694, -1.942574),
            ("Alioth", 193.507290, 55.959823),
            ("Mirfak", 51.080709, 49.861179),
            ("Dubhe", 165.931965, 61.751035),
            ("Alkaid", 206.885157, 49.313267),
            ("Castor", 113.649428, 31.888276),
            ("Polaris", 37.954561, 89.264109),
            ("Mizar", 200.981429, 54.925362),
            ("Schedar", 10.126838, 56.537331),
            ("Mintaka", 83.001667, -0.299095),
            ("Merak", 165.460319, 56.382426),
            ("Phecda", 178.457679, 53.694758),
            ("Imai", 183.786320, -58.748927),
            ("Megrez", 183.856503, 57.032615),
        };

        public static List<LayerTarget> Fixed(GeoPoint point, DateTime utc, bool stars, bool planets)
        {
            var result = new List<LayerTarget>();
            if (!point.IsValid || (!stars && !planets)) return result;
            var time = new AstroTime(utc);
            var site = new Observer(point.LatitudeDeg, point.LongitudeDeg, point.HeightM);
            RotationMatrix rotation = Astronomy.Rotation_EQJ_HOR(time, site);
            void Place(LayerKind kind, string name, AstroVector vector)
            {
                Spherical angles = Astronomy.HorizonFromVector(Astronomy.RotateVector(rotation, vector), Refraction.None);
                if (angles.lat > 0) result.Add(new LayerTarget(kind, name, angles.lon, angles.lat));
            }
            if (planets)
                foreach (Body planet in Planets)
                    Place(LayerKind.Planets, planet.ToString(), Astronomy.Equator(planet, time, site, EquatorEpoch.J2000, Aberration.Corrected).vec);
            if (stars)
                foreach (var star in Stars)
                    Place(LayerKind.Stars, star.name, Astronomy.VectorFromSphere(new Spherical(star.dec, star.ra, 1), time));
            return result;
        }

        private static bool Checksum(string line)
        {
            if (line.Length != 69) return false;
            int sum = 0;
            for (int i = 0; i < 68; i++)
                sum += line[i] == '-' ? 1 : line[i] >= '0' && line[i] <= '9' ? line[i] - '0' : 0;
            return line[68] == '0' + sum % 10;
        }

        internal sealed class Orbit
        {
            public string Name, Id;
            public TLE Elements;
        }

        // Initialise SGP4 directly from general perturbations data. Formatting it as a
        // two-line element set would truncate precision and lose six-digit catalogue IDs.
        private sealed class GeneralPerturbations : TLE
        {
            internal GeneralPerturbations(JObject row, string id, DateTime time)
            {
                objectID = id;
                epoch = time;
                var jd = SGP4.jday(time.Year, time.Month, time.Day, time.Hour, time.Minute,
                    time.Second + (time.Ticks % TimeSpan.TicksPerSecond) / (double)TimeSpan.TicksPerSecond);
                rec = new ElsetRec { epochyr = time.Year % 100, epochdays = time.DayOfYear + time.TimeOfDay.TotalDays,
                    jdsatepoch = jd[0], jdsatepochF = jd[1] };
                double Field(string key, double low, double high)
                {
                    double value = LayerData.Number(row[key]);
                    if (!(value >= low && value < high)) throw new FormatException();
                    return value;
                }
                n = Field("MEAN_MOTION", .01, 18);
                ecc = Field("ECCENTRICITY", 0, 1);
                incDeg = Field("INCLINATION", 0, 181);
                if (incDeg > 180) throw new FormatException();
                raanDeg = Field("RA_OF_ASC_NODE", 0, 360);
                argpDeg = Field("ARG_OF_PERICENTER", 0, 360);
                maDeg = Field("MEAN_ANOMALY", 0, 360);
                bstar = Field("BSTAR", -1e6, 1e6);
                ndot = Field("MEAN_MOTION_DOT", -1e6, 1e6);
                nddot = Field("MEAN_MOTION_DDOT", -1e6, 1e6);
                setValsToRec();
                if (rec.error != 0) throw new FormatException();
            }
        }

        private static List<Orbit> ParseGp(string text, DateTime utc)
        {
            using var reader = new JsonTextReader(new System.IO.StringReader(text))
                { MaxDepth = 20, DateParseHandling = DateParseHandling.None };
            JArray rows;
            try { rows = JArray.Load(reader); if (reader.Read()) throw new FormatException(); }
            catch (JsonException e) { throw new FormatException("Invalid GP catalogue", e); }
            if (rows.Count > 2000) throw new FormatException();
            var list = new List<Orbit>();
            var ids = new HashSet<string>();
            foreach (var item in rows)
            {
                if (!(item is JObject row)) continue;
                string id = row["NORAD_CAT_ID"]?.ToString() ?? "";
                bool Matches(string key, string value) => row[key] == null || row[key].ToString() == value;
                if (!Regex.IsMatch(id, @"^[1-9][0-9]{0,8}\z") || ids.Contains(id) || !Matches("CENTER_NAME", "EARTH") ||
                    !Matches("REF_FRAME", "TEME") || !Matches("TIME_SYSTEM", "UTC") || !Matches("MEAN_ELEMENT_THEORY", "SGP4") ||
                    !Matches("EPHEMERIS_TYPE", "0")) continue;
                if (!DateTime.TryParseExact(row["EPOCH"]?.ToString()?.TrimEnd('Z'), "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF",
                    CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var epoch) ||
                    Math.Abs((epoch - utc).TotalDays) > 7) continue;
                try
                {
                    var elements = new GeneralPerturbations(row, id, epoch);
                    string name = LayerData.Label(row["OBJECT_NAME"]?.ToString());
                    list.Add(new Orbit { Id = id, Name = name.Length > 0 ? name : "NORAD " + id, Elements = elements });
                    ids.Add(id);
                }
                catch (FormatException) { } // A bad object must not discard other valid orbits.
            }
            if (list.Count == 0) throw new FormatException();
            return list;
        }

        internal static List<Orbit> Parse(string text, DateTime utc)
        {
            if (text.Length > 2 * 1024 * 1024) throw new FormatException();
            if (text.TrimStart().StartsWith("[", StringComparison.Ordinal)) return ParseGp(text, utc);
            var orbits = new List<Orbit>();
            var ids = new HashSet<string>();
            string name = "";
            int count = 0;
            using var reader = new System.IO.StringReader(text);
            while (reader.ReadLine() is string a)
            {
                if (!a.StartsWith("1 ", StringComparison.Ordinal))
                {
                    name = a.StartsWith("0 ", StringComparison.Ordinal) ? a.Substring(2).Trim() : a.Trim();
                    continue;
                }
                string b = reader.ReadLine();
                string title = name;
                name = "";
                if (++count > 2000) throw new FormatException();
                if (b == null || !b.StartsWith("2 ", StringComparison.Ordinal) || !Checksum(a) || !Checksum(b)) continue;
                string id = a.Substring(2, 5);
                if (id != b.Substring(2, 5) || !Regex.IsMatch(id, @"^[A-Z0-9][0-9]{4}$")) continue;
                // Validate before calling the propagator. A corrupt element must not reach its integrator.
                bool Number(int start, int length, double max) =>
                    double.TryParse(b.Substring(start, length), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite,
                        CultureInfo.InvariantCulture, out double value) && value >= 0 && value <= max;
                if (!Number(8, 8, 180) || !Number(17, 8, 360) || !Number(34, 8, 360) || !Number(43, 8, 360) ||
                    !Number(52, 11, 18) || !Regex.IsMatch(b.Substring(26, 7), @"^[0-9]{7}$") ||
                    !Regex.IsMatch(a.Substring(18, 14), @"^[0-9]{5}\.[0-9]{8}$")) continue;
                if (double.Parse(b.Substring(52, 11), CultureInfo.InvariantCulture) < 0.01) continue;
                try
                {
                    var tle = new TLE(a, b);
                    if (tle.getParseErrors() != null || Math.Abs((utc - tle.getEpoch()).TotalDays) > 7 || !ids.Add(id)) continue;
                    string safe = LayerData.Label(title);
                    orbits.Add(new Orbit { Id = id, Name = safe.Length > 0 ? safe : "NORAD " + id, Elements = tle });
                }
                catch (Exception e) when (e is ArgumentException || e is FormatException || e is OverflowException) { }
            }
            if (orbits.Count == 0) throw new FormatException();
            return orbits;
        }

        public static List<LayerTarget> Path(Orbit orbit, GeoPoint point, DateTime utc)
        {
            var samples = new List<LayerTarget>();
            var single = new List<Orbit> { orbit };
            for (int dt = -24; dt <= 24; dt += 2)
            {
                var position = Above(single, point, utc.AddSeconds(dt));
                if (position.Count == 0 && samples.Count > 0) break;
                samples.AddRange(position);
            }
            return samples;
        }

        public static List<LayerTarget> Above(List<Orbit> orbits, GeoPoint point, DateTime utc, string selected = null)
        {
            var targets = new List<LayerTarget>();
            var local = new EnuFrame(point);
            double angle = SGP4.gstime(2440587.5 + (utc - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalDays);
            double sin = Math.Sin(angle), cos = Math.Cos(angle);
            foreach (var orbit in orbits)
            {
                if (Math.Abs((utc - orbit.Elements.getEpoch()).TotalDays) > 7) continue;
                double[] p = orbit.Elements.getRV(utc)[0];
                if (orbit.Elements.getSgp4Error() != 0) continue;
                var enu = local.FromEcef(new Vec3d(1000 * (p[0] * cos + p[1] * sin),
                    1000 * (p[1] * cos - p[0] * sin), 1000 * p[2]));
                double elevation = Math.Atan2(enu.Up, enu.HorizontalDistance) * 180 / Math.PI;
                if (elevation > 0 && !double.IsNaN(enu.BearingDeg))
                    targets.Add(new LayerTarget(LayerKind.Satellites, orbit.Name, enu.BearingDeg, elevation,
                        orbit.Id, Math.Sqrt(enu.HorizontalDistance * enu.HorizontalDistance + enu.Up * enu.Up)));
            }
            targets.Sort((a, b) => b.Elevation.CompareTo(a.Elevation));
            if (targets.Count > 20)
            {
                int tracked = selected == null ? -1 : targets.FindIndex(t => t.Id == selected);
                if (tracked >= 20) targets[19] = targets[tracked];
                targets.RemoveRange(20, targets.Count - 20);
            }
            return targets;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;

namespace Companion.Geo.Places
{
    /// <summary>A place chosen for a label, with where it is from the user.</summary>
    public readonly struct LabelledPlace
    {
        public readonly Place Place;
        public readonly double DistanceM;
        public readonly double BearingDeg;
        /// <summary>0 for the first label in its direction, 1 for the next one stacked above it, and so on.</summary>
        public readonly int Stack;

        public LabelledPlace(Place place, double distanceM, double bearingDeg, int stack)
        {
            Place = place;
            DistanceM = distanceM;
            BearingDeg = bearingDeg;
            Stack = stack;
        }
    }

    /// <summary>How many labels to show and how far apart.</summary>
    public sealed class SelectionOptions
    {
        public int MaxLabels { get; set; } = 40;
        public double MaxDistanceM { get; set; } = 20000;
        /// <summary>Labels closer than this in bearing stack above each other.</summary>
        public double MinSeparationDeg { get; set; } = 6;
        /// <summary>At most this many labels stack in one direction; the rest are left out.</summary>
        public int MaxStack { get; set; } = 3;
        /// <summary>Categories to show; null shows all.</summary>
        public ISet<string> Categories { get; set; }

        /// <summary>A place that goes before every other (the selected one), by id; null for none.</summary>
        public string PreferredId { get; set; }
    }

    /// <summary>
    /// Which places get a label, without piling more than <see cref="SelectionOptions.MaxStack"/> onto one bearing: the
    /// preferred (selected) place first, then the user's own memories, then Wikipedia's articles, then OpenStreetMap,
    /// each nearest first. Duplicates across sources (the same name within 150 m) are merged first, keeping the richer
    /// source.
    /// </summary>
    public static class PlaceSelection
    {
        public const double DuplicateDistanceM = 150;

        public static List<Place> Deduplicate(IEnumerable<Place> places)
        {
            var kept = new List<Place>();
            var byId = new HashSet<string>(StringComparer.Ordinal);
            foreach (Place p in places.OrderBy(Rank))
            {
                if (!byId.Add(p.Id)) continue;
                string key = NameKey(p.Name);
                bool duplicate = false;
                foreach (Place k in kept)
                {
                    if (k.Source != p.Source && NameKey(k.Name) == key &&
                        Geodesy.HaversineDistanceM(k.LatitudeDeg, k.LongitudeDeg, p.LatitudeDeg, p.LongitudeDeg) < DuplicateDistanceM)
                    {
                        duplicate = true;
                        break;
                    }
                }
                if (!duplicate) kept.Add(p);
            }
            return kept;
        }

        public static List<LabelledPlace> Select(IEnumerable<Place> places, GeoPoint user, SelectionOptions options = null)
        {
            options = options ?? new SelectionOptions();
            var candidates = new List<(Place place, double distance, double bearing)>();
            foreach (Place p in Deduplicate(places))
            {
                if (options.Categories != null && !options.Categories.Contains(p.Category)) continue;
                double distance = Geodesy.HaversineDistanceM(user.LatitudeDeg, user.LongitudeDeg, p.LatitudeDeg, p.LongitudeDeg);
                if (distance > options.MaxDistanceM) continue;
                candidates.Add((p, distance, Geodesy.BearingDeg(user.LatitudeDeg, user.LongitudeDeg, p.LatitudeDeg, p.LongitudeDeg)));
            }

            var chosen = new List<LabelledPlace>();
            foreach (var c in candidates.OrderBy(c => c.place.Id == options.PreferredId ? -1 : Rank(c.place)).ThenBy(c => c.distance))
            {
                if (chosen.Count >= options.MaxLabels) break;
                int stack = LowestFreeStack(chosen, c.bearing, options.MinSeparationDeg);
                if (stack >= options.MaxStack) continue;
                chosen.Add(new LabelledPlace(c.place, c.distance, c.bearing, stack));
            }
            return chosen;
        }

        /// <summary>
        /// The lowest stack level that no label closer than <paramref name="minSeparationDeg"/> in bearing already holds:
        /// two labels 12° apart either side of a new one need not push it above both of them, as each only overlaps it. A
        /// label added after <see cref="Select"/>, such as Compass's selected place when the filters hide it, takes its
        /// level the same way; at level 0 it sat on whatever label was there.
        /// </summary>
        public static int LowestFreeStack(IEnumerable<LabelledPlace> chosen, double bearingDeg, double minSeparationDeg)
        {
            var taken = new HashSet<int>();
            foreach (LabelledPlace l in chosen)
            {
                if (Angles.Between(l.BearingDeg, bearingDeg) < minSeparationDeg) taken.Add(l.Stack);
            }
            int stack = 0;
            while (taken.Contains(stack)) stack++;
            return stack;
        }

        /// <summary>Memories first, then Wikipedia (it has an article), then OpenStreetMap.</summary>
        private static int Rank(Place p)
        {
            switch (p.Source)
            {
                case PlaceSource.Memory: return 0;
                case PlaceSource.Wikipedia: return 1;
                case PlaceSource.OpenStreetMap: return 2;
                default: return 3;
            }
        }

        private static string NameKey(string name)
        {
            var chars = new List<char>(name.Length);
            foreach (char c in name.ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(c)) chars.Add(c);
            }
            return new string(chars.ToArray());
        }
    }
}

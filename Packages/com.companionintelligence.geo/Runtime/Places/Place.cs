using System;
using System.Collections.Generic;

namespace Companion.Geo.Places
{
    /// <summary>Where a place came from.</summary>
    public enum PlaceSource
    {
        Wikipedia,
        OpenStreetMap,
        /// <summary>The user's own CI-Server (Companion Memory): a place they know or a memory with a location.</summary>
        Memory,
        /// <summary>Added by hand or by the app.</summary>
        Custom,
    }

    /// <summary>
    /// Category ids, the same as Compass's (src/core/poiStyle.ts), so settings and colours can be shared.
    /// </summary>
    public static class PlaceCategories
    {
        public const string Wikipedia = "wikipedia";
        public const string Mountains = "mountains";
        public const string Lakes = "lakes";
        public const string Cities = "cities";
        public const string Parks = "parks";
        public const string History = "history_poi";
        public const string Medical = "medical";
        public const string Airports = "airports";
        public const string Buildings = "buildings";
        public const string Memories = "memories";

        public static readonly IReadOnlyList<string> All = new[]
        {
            Memories, Wikipedia, Mountains, Lakes, Cities, Parks, History, Medical, Airports, Buildings,
        };
    }

    /// <summary>A place to label in the world.</summary>
    public sealed class Place
    {
        public Place(string id, string name, PlaceSource source, string category, double latitudeDeg, double longitudeDeg)
        {
            Id = id ?? throw new ArgumentNullException(nameof(id));
            Name = string.IsNullOrWhiteSpace(name) ? "Unnamed place" : name;
            Source = source;
            Category = category ?? PlaceCategories.Buildings;
            LatitudeDeg = latitudeDeg;
            LongitudeDeg = longitudeDeg;
        }

        /// <summary>Unique across sources: "wiki_123", "osm_node_456", "ciserver_event_789".</summary>
        public string Id { get; }
        public string Name { get; }
        public PlaceSource Source { get; }
        public string Category { get; }
        public double LatitudeDeg { get; }
        public double LongitudeDeg { get; }

        /// <summary>Height above sea level or the ellipsoid as the source gives it; null when the source has none.</summary>
        public double? AltitudeM { get; set; }

        /// <summary>A short line under the name: a place's kind, a memory's type and date.</summary>
        public string Description { get; set; }

        /// <summary>The mapped everyday service, e.g. "drinking_water". Other places have no service tag.</summary>
        public string Amenity { get; set; }
        public string AmenityLabel => AmenityInfo(Amenity).label;

        /// <summary>Extra terms for local prefix search, even when the mapped name does not mention the service.</summary>
        public string AmenitySearchTerms => AmenityInfo(Amenity).terms;

        internal static (string label, string terms) AmenityInfo(string amenity)
        {
            switch (amenity)
            {
                case "drinking_water": return ("Drinking water", "drinking water fountain refill");
                case "toilets": return ("Restroom", "toilets restrooms bathrooms washrooms wc loo");
                case "pharmacy": return ("Pharmacy", "pharmacy pharmacies chemist drugstore");
                default: return (null, null);
            }
        }

        /// <summary>OpenStreetMap access tag. An absent tag does not establish public access.</summary>
        public string Access { get; set; }
        /// <summary>Mapped indoor and floor information, if present, e.g. "Indoors · Level 1".</summary>
        public string FacilityLocation { get; set; }
        /// <summary>Mapped charge text for an explicitly paid service. Currency and conditions are left as mapped.</summary>
        public string Charge { get; set; }
        public string Address { get; set; }
        public string OpeningHours { get; set; }
        public string Wheelchair { get; set; }
        public string Fee { get; set; }
        public string Operator { get; set; }

        /// <summary>A memory's kind of event ("photo", "visited", …), as Memory's How filter names it; null for other places.</summary>
        public string Kind { get; set; }

        /// <summary>The place's own page: a Wikipedia article, an OSM element, a CI-Server record.</summary>
        public string Url { get; set; }

        /// <summary>A second link: for a memory, the map in Companion Memory around it.</summary>
        public string SecondaryUrl { get; set; }

        /// <summary>When a memory happened, UTC; null for places and for memories whose only date is the import's.</summary>
        public DateTime? WhenUtc { get; set; }

        /// <summary>A memory whose date is only the import's clock ('ingest'): shown, but marked as unsure.</summary>
        public bool LowConfidence { get; set; }

        public GeoPoint Point => new GeoPoint(LatitudeDeg, LongitudeDeg, AltitudeM ?? 0);

        public override string ToString() => Id + " " + Name;
    }

    /// <summary>A source's answer: the places, or why there are none.</summary>
    public sealed class PlaceResult
    {
        public PlaceResult(List<Place> places, string error = null)
        {
            Places = places ?? new List<Place>();
            Error = error;
        }

        public List<Place> Places { get; }

        /// <summary>Null on success.</summary>
        public string Error { get; }

        public bool Ok => Error == null;

        public static PlaceResult Failed(string error) => new PlaceResult(new List<Place>(), error);
    }
}

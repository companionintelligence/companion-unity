using System;
using System.Collections.Generic;
using System.Globalization;
using Companion.Geo.Places;

namespace Companion.Geo.History
{
    /// <summary>A local calendar day with activity in Companion Memory, and how many records it holds.</summary>
    public readonly struct ActivityDay
    {
        public ActivityDay(DateTime date, int count)
        {
            Date = date.Date;
            Count = count;
        }

        /// <summary>The day (no time of day), in the Memory profile's time zone as the server counts it.</summary>
        public DateTime Date { get; }

        public int Count { get; }
    }

    /// <summary>
    /// A signed link to a photo or video in Companion Memory's object store, and when it was handed out. A link lasts
    /// <see cref="MediaLinks.Lifetime"/> and is re-signed with <c>refreshMediaUrls</c> before it is used after that, so
    /// <see cref="Value"/> changes; <see cref="Key"/> (the stored file's own path) does not.
    /// </summary>
    public sealed class MediaLink
    {
        public MediaLink(string value, DateTime issuedUtc)
        {
            Value = value;
            IssuedUtc = issuedUtc;
            Key = MediaLinks.StorageKey(value);
        }

        /// <summary>The link as Memory gave it: an object-store path (<c>/bucket/key?signature</c>) or an absolute URL.</summary>
        public string Value { get; private set; }

        public DateTime IssuedUtc { get; private set; }

        /// <summary>The stored file's path without its signature: the same across re-signings, so a cache can key on it.</summary>
        public string Key { get; }

        /// <summary>A fresh signature for the same file.</summary>
        public void Resigned(string value, DateTime issuedUtc)
        {
            if (string.IsNullOrEmpty(value)) return;
            Value = value;
            IssuedUtc = issuedUtc;
        }

        public override string ToString() => Key ?? "(no link)";
    }

    /// <summary>
    /// One event from Companion Memory (<c>search</c> or <c>event(id)</c>): what happened, when, where and from which
    /// source, with its photo or video when it has one. Built against Memory's committed schema (<c>EventType</c>).
    /// </summary>
    public sealed class MemoryEvent
    {
        public MemoryEvent(string id) => Id = id ?? throw new ArgumentNullException(nameof(id));

        public string Id { get; }
        public string Title { get; set; }

        /// <summary>When it started, UTC; null when Memory has no real date for it (<see cref="TimeUnknown"/>).</summary>
        public DateTime? StartUtc { get; set; }
        public DateTime? EndUtc { get; set; }

        /// <summary>The date is only the import's wall clock (<c>timeSource = 'ingest'</c>): show "date unknown".</summary>
        public bool TimeUnknown { get; set; }

        /// <summary>"visited", "photo", "note", …: how it happened (Memory's How filter).</summary>
        public string EventType { get; set; }

        /// <summary>The data source it came from (<c>sourceSystem</c>, such as "google-photos").</summary>
        public string SourceSystem { get; set; }

        public string LocationName { get; set; }
        public double? LatitudeDeg { get; set; }
        public double? LongitudeDeg { get; set; }

        /// <summary>The thumbnail (<c>previewUrl</c>), or null.</summary>
        public MediaLink Preview { get; set; }

        /// <summary>The original (<c>mediaUrl</c>), or null.</summary>
        public MediaLink Media { get; set; }

        public string MediaContentType { get; set; }
        public int MediaWidth { get; set; }
        public int MediaHeight { get; set; }

        public bool HasLocation => LatitudeDeg.HasValue && LongitudeDeg.HasValue;

        /// <summary>A picture the app can show: a preview, or an original image it can decode.</summary>
        public bool HasPicture => ViewerLink != null;

        public bool IsVideo => MediaLinks.IsVideo(MediaContentType);

        /// <summary>The title, or the place's name, or the kind of event: never empty.</summary>
        public string DisplayName =>
            CiServerMemories.NonEmpty(Title) ?? CiServerMemories.NonEmpty(LocationName) ?? CiServerMemories.NonEmpty(EventType) ?? "Memory";

        /// <summary>
        /// The link the photo viewer shows: the original when it is an image the app can decode, else the preview (a
        /// video's poster, the JPEG of an iPhone's HEIC, a file of unknown type, an original too big to decode on the
        /// device). Null when there is neither.
        /// </summary>
        public MediaLink ViewerLink
        {
            get
            {
                bool originalDecodes = Media != null && MediaLinks.IsImage(MediaContentType) && !MediaLinks.NeedsJpegPreview(MediaContentType) &&
                                       !OriginalTooBig;
                return originalDecodes ? Media : Preview;
            }
        }

        /// <summary>An original Memory says is over <see cref="MediaLinks.MaxDecodePixels"/>: its preview is shown instead.</summary>
        public bool OriginalTooBig => MediaLinks.TooBigToDecode(MediaWidth, MediaHeight);

        /// <summary>The link a card's thumbnail shows: the preview, else the original image.</summary>
        public MediaLink ThumbnailLink => Preview ?? ViewerLink;

        /// <summary>
        /// A place to label in the world: the same id as <c>mapPins</c> gives the event (<c>ciserver_event_…</c>), so the
        /// two merge instead of showing twice. Null without a location.
        /// </summary>
        public Place ToPlace(string serverUrl)
        {
            if (!HasLocation) return null;
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(EventType)) parts.Add(EventType);
            if (TimeUnknown) parts.Add("date unknown");
            else if (StartUtc.HasValue) parts.Add(StartUtc.Value.ToLocalTime().ToString("d MMM yyyy", CultureInfo.InvariantCulture));
            string server = string.IsNullOrEmpty(serverUrl) ? null : serverUrl.TrimEnd('/');
            return new Place("ciserver_event_" + Id, DisplayName, PlaceSource.Memory, PlaceCategories.Memories, LatitudeDeg.Value, LongitudeDeg.Value)
            {
                Description = parts.Count > 0 ? string.Join(" · ", parts) : "Memory",
                Kind = EventType,
                WhenUtc = TimeUnknown ? null : StartUtc,
                LowConfidence = TimeUnknown,
                Url = server == null ? null : CiServerMemories.RecordHref(server, "events", Id),
                SecondaryUrl = server == null ? null : CiServerMemories.MemoryHref(server, LatitudeDeg.Value, LongitudeDeg.Value),
            };
        }

        public override string ToString() => Id + " " + DisplayName;
    }

    /// <summary>A page of events from <c>search</c>, with the cursor for the next one.</summary>
    public sealed class EventPage
    {
        public EventPage(List<MemoryEvent> events, string endCursor, bool hasNextPage, int totalCount)
        {
            Events = events ?? new List<MemoryEvent>();
            EndCursor = endCursor;
            HasNextPage = hasNextPage;
            TotalCount = totalCount;
        }

        public List<MemoryEvent> Events { get; }
        public string EndCursor { get; }
        public bool HasNextPage { get; }

        /// <summary>How many match in all (Memory's count, which may be an estimate for large sets).</summary>
        public int TotalCount { get; }
    }

    /// <summary>A place the user knows near a point (<c>placesNear</c>).</summary>
    public sealed class NearPlace
    {
        public NearPlace(string id, string name, double latitudeDeg, double longitudeDeg, string kind, double distanceM)
        {
            Id = id;
            Name = name;
            LatitudeDeg = latitudeDeg;
            LongitudeDeg = longitudeDeg;
            Kind = kind;
            DistanceM = distanceM;
        }

        public string Id { get; }
        public string Name { get; }
        public double LatitudeDeg { get; }
        public double LongitudeDeg { get; }
        public string Kind { get; }
        public double DistanceM { get; }
    }

    /// <summary>What "Here, before" found: events near the user, newest first, and the places they know there.</summary>
    public sealed class HereBefore
    {
        public HereBefore(EventPage events, List<NearPlace> places)
        {
            Events = events ?? new EventPage(null, null, false, 0);
            Places = places ?? new List<NearPlace>();
        }

        public EventPage Events { get; }
        public List<NearPlace> Places { get; }
    }

    /// <summary>One point of the user's position trail: where they were over a span of time.</summary>
    public readonly struct TrailPoint
    {
        public TrailPoint(double latitudeDeg, double longitudeDeg, DateTime startUtc, DateTime endUtc)
        {
            LatitudeDeg = latitudeDeg;
            LongitudeDeg = longitudeDeg;
            StartUtc = startUtc;
            EndUtc = endUtc;
        }

        public double LatitudeDeg { get; }
        public double LongitudeDeg { get; }
        public DateTime StartUtc { get; }
        public DateTime EndUtc { get; }
    }

    /// <summary>The user's trail over a time window (<c>positionTrack</c>), oldest first.</summary>
    public sealed class Trail
    {
        public Trail(List<TrailPoint> points, bool truncated, int totalCount, int bucketSeconds)
        {
            Points = points ?? new List<TrailPoint>();
            Truncated = truncated;
            TotalCount = totalCount;
            BucketSeconds = bucketSeconds;
        }

        public List<TrailPoint> Points { get; }

        /// <summary>More points were left on the server than one page holds: say so rather than pass it off as whole.</summary>
        public bool Truncated { get; }

        public int TotalCount { get; }

        /// <summary>How many seconds the server merged into each point to keep under the limit (0: none).</summary>
        public int BucketSeconds { get; }
    }

    /// <summary>What a Memory query answered: a value, or why there is none.</summary>
    public sealed class MemoryAnswer<T>
    {
        public MemoryAnswer(T value, string error = null, string errorCode = null)
        {
            Value = value;
            Error = error;
            ErrorCode = errorCode;
        }

        public T Value { get; }
        public string Error { get; }

        /// <summary>Memory's machine-readable code (UNAUTHENTICATED, FORBIDDEN, BAD_REQUEST), when it gave one.</summary>
        public string ErrorCode { get; }

        public bool Ok => Error == null;

        /// <summary>
        /// There is something to show: a whole answer, or a partial one (data with errors beside it, where
        /// <see cref="Ok"/> is false).
        /// </summary>
        public bool HasValue => Value != null;

        /// <summary>The key is wrong or has gone: set another in Settings rather than show an empty history.</summary>
        public bool IsUnauthenticated => ErrorCode == "UNAUTHENTICATED";

        /// <summary>
        /// Memory refused the question as outside what these credentials may read (FORBIDDEN), such as the kinds of event
        /// under a read-only CI Portal sign-in's <c>history</c> scope: not a broken key, so not a reason to set another.
        /// </summary>
        public bool IsForbidden => ErrorCode == "FORBIDDEN";

        public static MemoryAnswer<T> Failed(string error, string code = null) => new MemoryAnswer<T>(default, error ?? "Memory refused the request", code);
    }
}

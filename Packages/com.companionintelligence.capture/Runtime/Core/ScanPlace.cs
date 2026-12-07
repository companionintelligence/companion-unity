using System;

namespace Companion.Capture
{
    /// <summary>
    /// A Place on the Scan server: one of `GET /projects`'s records (Companion-Scan's Project, a Place in the web scanner's
    /// list). Its <see cref="ProjectId"/> goes in a scan's sidecar (the Scan contract's `projectId`), and the server files
    /// the uploaded scan in that Place's world (<see cref="ScanServer.WorldSlug"/>).
    /// </summary>
    public sealed class ScanPlace
    {
        public ScanPlace(string projectId, string name)
        {
            if (string.IsNullOrEmpty(projectId)) throw new ArgumentException("a Place has an id", nameof(projectId));
            ProjectId = projectId;
            Name = string.IsNullOrWhiteSpace(name) ? projectId : name.Trim();
        }

        public string ProjectId { get; }

        /// <summary>The Place's name, or its id when it has none.</summary>
        public string Name { get; }
    }

    /// <summary>
    /// Where a scan is on Earth, as `GET /worlds/:slug/scans/:scanId/geo-pose` answers it (Companion-Scan's ScanGeoPoseReply,
    /// src/world/scan-geo.ts): the scan's origin and its heading, or no pose and why.
    /// </summary>
    public sealed class ScanGeoPose
    {
        private ScanGeoPose()
        {
        }

        /// <summary>A pose on Earth: false when the reply gave none, and <see cref="Problem"/> says why.</summary>
        public bool Placed { get; private set; }

        /// <summary>The scan origin's latitude and longitude, degrees, WGS84.</summary>
        public double Lat { get; private set; }
        public double Lng { get; private set; }

        /// <summary>
        /// The TRUE bearing of the scan's forward axis, degrees clockwise from true north, 0 to under 360 (the route's
        /// `headingDeg`); null when the scan points straight up or down.
        /// </summary>
        public double? HeadingDeg { get; private set; }

        /// <summary>The position's horizontal accuracy, metres, or null when nothing says.</summary>
        public double? AccuracyM { get; private set; }

        /// <summary>What the pose is read from: `earth-anchor`, `georeference`, `gps-compass` or `hand-placed`; "" when not said.</summary>
        public string Source { get; private set; } = "";

        /// <summary>Whether the Place's georeference registers the scene: false, the origin is a phone's fix, and the position approximate.</summary>
        public bool Registered { get; private set; }

        /// <summary>Why there is no pose (the route's `poseProblem.message`); "" when there is one.</summary>
        public string Problem { get; private set; } = "";

        public static ScanGeoPose At(double lat, double lng, double? headingDeg, double? accuracyM, string source, bool registered)
        {
            return new ScanGeoPose
            {
                Placed = true,
                Lat = lat,
                Lng = lng,
                HeadingDeg = headingDeg,
                AccuracyM = accuracyM,
                Source = source ?? "",
                Registered = registered,
            };
        }

        public static ScanGeoPose NotPlaced(string problem)
        {
            return new ScanGeoPose { Placed = false, Problem = problem ?? "" };
        }
    }
}

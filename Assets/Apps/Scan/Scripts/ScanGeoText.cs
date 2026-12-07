using System;
using System.Globalization;
using System.Text;
using Companion.Capture;

namespace Companion.Apps.Scan
{
    /// How the Place page words a scan's pose on Earth (G30 of the Unity Scan review, ScanApp.Place.cs). No engine types,
    /// so its words are tested outside Unity too.
    internal static class ScanGeoText
    {
        /// <summary>
        /// A scan's pose on Earth in the panel's words: its origin in degrees to five places (about a metre), the heading of
        /// its forward axis from TRUE north, as the route gives it (Companion-Scan's ScanEarthPose.headingDeg), its accuracy
        /// in whole metres (1 at the least: "± 0 m" would claim too much), and "approximate" when the Place's georeference
        /// does not register the scene (the origin is a phone's fix). With no pose: not placed on the map yet.
        /// </summary>
        internal static string Line(ScanGeoPose pose)
        {
            if (pose == null || !pose.Placed) return "Your last scan is not placed on the map yet.";
            var sb = new StringBuilder("Your last scan is at ");
            sb.Append(Degrees(pose.Lat, "N", "S")).Append(", ").Append(Degrees(pose.Lng, "E", "W"));
            if (pose.HeadingDeg.HasValue)
            {
                // 359.6 rounds to 360, which is north again.
                int heading = (int)Math.Round(pose.HeadingDeg.Value, MidpointRounding.AwayFromZero) % 360;
                sb.Append(", facing ").Append(heading.ToString(CultureInfo.InvariantCulture)).Append("° from true north");
            }
            else
            {
                sb.Append(", facing straight up or down");
            }
            if (pose.AccuracyM.HasValue)
            {
                double metres = Math.Max(1.0, Math.Round(pose.AccuracyM.Value, MidpointRounding.AwayFromZero));
                sb.Append(", ± ").Append(metres.ToString("0", CultureInfo.InvariantCulture)).Append(" m");
            }
            if (!pose.Registered) sb.Append(" (approximate)");
            return sb.Append('.').ToString();
        }

        private static string Degrees(double value, string positive, string negative) =>
            Math.Abs(value).ToString("0.00000", CultureInfo.InvariantCulture) + "° " + (value < 0 ? negative : positive);
    }
}

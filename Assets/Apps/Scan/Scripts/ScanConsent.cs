using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Companion.Capture;
using Companion.Core.Settings;

namespace Companion.Apps.Scan
{
    /// The person's yes to sending camera frames and the room's layout, asked before the first scan and kept per Scan
    /// server, as the web client keeps it (Companion-Scan src/capture/keyframe-consent.ts): the answer, when, the version
    /// of the words, and the server it named. A yes for one server is not a yes for another, and a yes to older words is
    /// not a yes to these.
    /// Apart from that one answer, the servers the person withdrew from are kept (<see cref="IsHeld"/>): what waits on the
    /// device for one of them is held until scanning is allowed for it again. Calling off a start undoes an Allow that
    /// ended a hold, until a scan records there (<see cref="Recorded"/>). Changing the server holds nothing.
    ///
    /// Each device has its own words (<see cref="For(CaptureProfile, bool, bool)"/>), and they say only what a scan does
    /// there: the frames and the depth its capture profile sends (CaptureProfile), the room's layout the app records
    /// (Space Setup and its room mesh on Quest, ARKit's room mesh on an iPhone with LiDAR, the flat surfaces the AR runtime
    /// finds elsewhere), and the device details DeviceStatus reads. On /detect they also say that the photos go to the
    /// detection service. ScanConsentTests hold each device's words to the profile's UploadsKeyframes, Pose,
    /// ScenePermissions, RoomMesh, EnvironmentDepth, SendsArDepth and ThermalState.
    public static class ScanConsent
    {
        /// The version of the words below. Bump it when they change, so everyone is asked again. Version 2 added the
        /// room's layout (Space Setup and the room mesh), the device details that go with a scan, and depth. Version 3
        /// gives each device its own words: version 2 asked every device about the headset, Space Setup and its depth
        /// sensing, and said no depth images were sent, though the Quest 3 and the Aura send one with each keyframe.
        /// Version 4 tells an iPhone what it sends now: its temperature with every keyframe, and on one with LiDAR the
        /// depth images and the room mesh.
        public const int CopyVersion = 4;

        public const string Allow = "Allow";
        public const string Decline = "Not now";

        /// What the consent page says on one device: the question, the line under it, and the details (none where nothing
        /// is sent).
        public sealed class Words
        {
            public string Title { get; }
            public string Line { get; }
            public IReadOnlyList<string> Details { get; }

            internal Words(string title, string line, params string[] details)
            {
                Title = title;
                Line = line;
                Details = Array.AsReadOnly(details);
            }
        }

        private const string SendQuestion = "Send camera frames and the room?";
        private const string Photos = "Photos can show people, screens and papers in the room.";
        private const string NoDepth = "No depth images are sent.";
        private const string DetailsWithTemperature = "Device details go with each scan: the model, software versions, battery and temperature. Nothing names you.";
        private const string OnlyToYourServer = "It all goes only to your Scan server. Withdrawing stops sending at once and deletes this scan's frames and model there.";
        /// OnlyToYourServer's place on /detect (DetectionPinner.Backend.Detect): the keyframe photos the detector looks at
        /// go to the detection service, a server of its own (Settings > Detection address), in place of the Scan server's
        /// /infer. A withdrawal sends the detection service nothing.
        private const string AlsoToDetection = "Photos also go to the detection service below, to find things in them; the rest goes only to your Scan server. Withdrawing stops sending at once and deletes this scan's frames and model on your Scan server, but nothing at the detection service.";
        private const string EarlierScans = "Earlier scans stay on your server until deleted.";

        /// Quest 3: the left passthrough camera and the head pose; Space Setup's planes and volumes, and its room mesh
        /// (CaptureProfile.RoomMesh); the headset's environment depth with each keyframe (EnvironmentDepth).
        private static readonly Words Quest3 = Sends("where the headset was",
            "The room's layout is Space Setup's walls, floor and furniture, and the headset's room mesh.",
            "Depth images from the headset's depth sensing go with the photos.",
            DetailsWithTemperature);

        /// XREAL Aura: camera 0 and the head pose; the planes Android XR finds; its environment depth with each keyframe,
        /// when the runtime gives it (EnvironmentDepth).
        private static readonly Words Aura = Sends("where the glasses were",
            "The room's layout is the flat surfaces the glasses find: floor, walls and tables.",
            "Depth images from the glasses' depth sensing go with the photos.",
            DetailsWithTemperature);

        /// An Android phone or tablet: ARCore's image and camera pose, and its planes. No depth goes with a keyframe.
        private static readonly Words AndroidPhone = Sends("where the phone was",
            "The room's layout is the flat surfaces the phone finds: floor, walls and tables.",
            NoDepth,
            DetailsWithTemperature);

        private const string PhoneSurfaces = "The room's layout is the flat surfaces the phone finds: floor, walls and tables.";
        private const string PhoneSurfacesAndMesh =
            "The room's layout is the flat surfaces the phone finds (floor, walls and tables) and the room mesh its LiDAR scanner builds.";
        private const string LidarDepth = "Depth images from the phone's LiDAR scanner go with the photos.";

        /// An iPhone without LiDAR: ARKit's image and camera pose, and its planes. No depth goes with a keyframe and no room
        /// mesh is recorded (its profile has no RoomMesh, so the app adds no mesh manager). Its temperature goes with the
        /// device details: its profile has ThermalState, so DeviceStatus reads iOS's thermal state.
        private static readonly Words IPhone = Sends("where the phone was", PhoneSurfaces, NoDepth, DetailsWithTemperature);

        /// An iPhone or iPad, as its profile has it: with LiDAR, ARKit's scene depth with each keyframe
        /// (CaptureProfile.SendsArDepth) and ARKit's room mesh in the scan (CaptureProfile.RoomMesh), each said only when
        /// it is sent; without either, the words above.
        private static Words IPhoneWith(bool depth, bool mesh) =>
            !depth && !mesh ? IPhone
            : Sends("where the phone was", mesh ? PhoneSurfacesAndMesh : PhoneSurfaces, depth ? LidarDepth : NoDepth, DetailsWithTemperature);

        /// Any other device that sends frames (the Editor's generated ones): all that a device may send, so none is told
        /// less than it sends.
        private static readonly Words AnyDevice = Sends("where the device was",
            "The room's layout is the walls, floor and furniture the device finds.",
            "Where the device senses depth, depth images go with the photos.",
            DetailsWithTemperature);

        /// A device that gives apps no camera frames (the PICO 4 Pro): only where it was is kept, on the device.
        private static readonly Words PosesOnly = new Words("Record where the headset goes?",
            "This headset gives apps no camera frames, so a scan records only where the headset was, and keeps it on the headset. Nothing is sent.");

        private const string Key = "Companion.Scan.Consent";
        /// The held servers: a <see cref="HeldHeader"/> line, then one address a line. Never written, the record of a
        /// Withdraw an earlier version kept ("withdrawn" at Key) holds the server it names.
        private const string HeldKey = "Companion.Scan.Consent.Held";
        /// The servers whose hold an Allow ended with no scan recorded there since, listed as the held ones are.
        private const string ReleasedKey = "Companion.Scan.Consent.Released";
        private const string HeldHeader = "v1";

        /// The words for the device a scan runs on, as its capture profile (null: the Editor's) says what the scan sends:
        /// on an iPhone or iPad with LiDAR, its depth images and room mesh too. Without <paramref name="sendsFrames"/> (a
        /// device that gives no camera frames) a scan sends nothing, and the words say so. With <paramref name="detect"/>
        /// (Tagging is /detect) the photos also go to the detection service, and the words say that in place of "It all
        /// goes only to your Scan server"; the rest is as on /infer.
        public static Words For(CaptureProfile profile, bool sendsFrames, bool detect = false)
        {
            if (!sendsFrames) return PosesOnly;
            Words words;
            switch (profile != null ? profile.DeviceId : "editor")
            {
                case "quest3": words = Quest3; break;
                case "aura": words = Aura; break;
                case "android": words = AndroidPhone; break;
                case "ios": words = IPhoneWith(profile.SendsArDepth, profile.RoomMesh); break;
                default: words = AnyDevice; break;
            }
            return detect ? new Words(words.Title, words.Line, words.Details.Select(d => d == OnlyToYourServer ? AlsoToDetection : d).ToArray()) : words;
        }

        /// The words for the device a scan runs on, by its Companion Core id (CaptureProfile.DeviceId: quest3, aura,
        /// android, ios, ...), as its profile is where the AR runtime measures nothing besides the camera (an iPhone
        /// without LiDAR): For(CaptureProfile.ForDeviceId(deviceId), ...).
        public static Words For(string deviceId, bool sendsFrames, bool detect = false) =>
            For(CaptureProfile.ForDeviceId(deviceId), sendsFrames, detect);

        /// The version a scan's extras record with the yes (DetectionPinner.SetConsent; consent.notice_version, a string in
        /// scan-extras.v2.schema.json): CopyVersion, followed by "+detect" for a scan on /detect, whose words name the
        /// detection service. The /detect sentence is part of these words: changing it needs a new CopyVersion, like any
        /// other change.
        public static string RecordVersion(bool detect)
        {
            string version = CopyVersion.ToString(CultureInfo.InvariantCulture);
            return detect ? version + "+detect" : version;
        }

        /// The words of a device that sends its frames: where it was, the room's layout it records, whether depth images
        /// go too, and its device details.
        private static Words Sends(string where, string layout, string depth, string details)
        {
            return new Words(SendQuestion,
                "While you scan, sends camera photos, " + where + " and the room's layout to your Scan server, to build a 3D model and a map of the room. Turn it off any time.",
                Photos, layout, depth, details, OnlyToYourServer, EarlierScans);
        }

        /// Whether the person said yes to these words for this server.
        public static bool IsGranted(string server)
        {
            return TryGetGrant(server, out _);
        }

        /// Whether the person said yes to these words for this server, and when (ISO 8601 UTC).
        public static bool TryGetGrant(string server, out string agreedAtUtc)
        {
            agreedAtUtc = null;
            string stored = ConfigOverrides.Store.GetString(Key) ?? "";
            string[] parts = stored.Split('|');
            if (parts.Length < 4 || parts[0] != "granted") return false;
            if (!int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int version) || version != CopyVersion) return false;
            if (!string.Equals(parts[3], server ?? "", StringComparison.Ordinal)) return false;
            agreedAtUtc = parts[1];
            return true;
        }

        /// Whether the person withdrew from this server and has not allowed scanning for it since.
        public static bool IsHeld(string server)
        {
            return !string.IsNullOrEmpty(server) && Held().Contains(server);
        }

        public static void Grant(string server)
        {
            List<string> held = Held();
            if (held.Remove(server))
            {
                List<string> released = Released();
                if (!released.Contains(server)) released.Add(server);
                Keep(ReleasedKey, released);
            }
            Keep(HeldKey, held);
            Store("granted", server);
        }

        /// A scan records on <paramref name="server"/> (none: nothing): an Allow that ended its hold stands.
        public static void Recorded(string server)
        {
            List<string> released = Released();
            if (string.IsNullOrEmpty(server) || !released.Remove(server)) return;
            Keep(ReleasedKey, released);
            ConfigOverrides.Store.Save();
        }

        /// The next scan asks again, and what waits on the device for this server is held.
        public static void Withdraw(string server)
        {
            // Before the record is written over: it may be all that says what an earlier Withdraw holds.
            Keep(HeldKey, Held());
            Hold(server);
            Store("withdrawn", server);
        }

        /// A Withdraw that only calls off a scan still starting: the next scan asks again. It holds nothing more, so what an
        /// earlier scan has waiting is still sent, unless an Allow ended the server's hold and no scan has recorded there
        /// since: then the server is held again.
        public static void WithdrawNewScan(string server)
        {
            Keep(HeldKey, Held());
            if (Released().Contains(server)) Hold(server);
            Store("withdrawn", server);
        }

        /// Holds what waits on the device for <paramref name="server"/> (none: nothing).
        public static void Hold(string server)
        {
            if (string.IsNullOrEmpty(server)) return;
            List<string> held = Held();
            if (!held.Contains(server)) held.Add(server);
            Keep(HeldKey, held);
            List<string> released = Released();
            if (released.Remove(server)) Keep(ReleasedKey, released);
            ConfigOverrides.Store.Save();
        }

        private static List<string> Held()
        {
            ISettingsStore store = ConfigOverrides.Store;
            if (!string.IsNullOrEmpty(store.GetString(HeldKey))) return Listed(HeldKey);
            string[] parts = (store.GetString(Key) ?? "").Split('|');
            bool withdrawn = parts.Length >= 4 && parts[0] == "withdrawn" && parts[3].Length > 0;
            return withdrawn ? new List<string> { parts[3] } : new List<string>();
        }

        private static List<string> Released() => Listed(ReleasedKey);

        /// The addresses listed at <paramref name="key"/>, as Keep writes them.
        private static List<string> Listed(string key) =>
            (ConfigOverrides.Store.GetString(key) ?? "").Split('\n').Skip(1).Where(a => a.Length > 0).ToList();

        private static void Keep(string key, IEnumerable<string> servers)
        {
            ConfigOverrides.Store.SetString(key, string.Join("\n", new[] { HeldHeader }.Concat(servers)));
        }

        /// Kept in the settings store (PlayerPrefs on a device; memory in tests, so a test's yes or withdrawal never
        /// reaches the Editor's own PlayerPrefs).
        private static void Store(string state, string server)
        {
            string at = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            ISettingsStore store = ConfigOverrides.Store;
            store.SetString(Key, state + "|" + at + "|" + CopyVersion.ToString(CultureInfo.InvariantCulture) + "|" + (server ?? ""));
            store.Save();
        }
    }
}

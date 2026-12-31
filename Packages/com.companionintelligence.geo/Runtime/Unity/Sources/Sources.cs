using System;
using Companion.Geo.Registration;
using UnityEngine;

namespace Companion.Geo.Unity
{
    /// <summary>A position from a source, as it came.</summary>
    public readonly struct LocationReading
    {
        public readonly GeoPoint Position;
        public readonly double HorizontalAccuracyM;
        /// <summary>NaN when the source gives no height or no vertical accuracy.</summary>
        public readonly double VerticalAccuracyM;
        public readonly DateTime TimeUtc;
        public readonly FixKind Kind;
        /// <summary>The platform's provider name ("gps", "network", "fused", "corelocation", "ci-server trail").</summary>
        public readonly string Provider;

        public LocationReading(GeoPoint position, double horizontalAccuracyM, double verticalAccuracyM, DateTime timeUtc, FixKind kind, string provider)
        {
            Position = position;
            HorizontalAccuracyM = horizontalAccuracyM;
            VerticalAccuracyM = verticalAccuracyM;
            TimeUtc = timeUtc;
            Kind = kind;
            Provider = provider;
        }
    }

    /// <summary>Where a source is: not there on this device, waiting for the user's permission, running, or failed.</summary>
    public enum SourceState
    {
        Unavailable,
        NeedsPermission,
        Starting,
        Running,
        Failed,
    }

    /// <summary>Something that gives positions: a GPS, a network location, the user's own CI-Server trail.</summary>
    public interface ILocationSource
    {
        string Name { get; }
        SourceState State { get; }
        /// <summary>A line for diagnostics: why it is unavailable, or what it last gave.</summary>
        string Status { get; }
        /// <summary>Called again when the app comes back to the front while <see cref="SourceState.NeedsPermission"/>: it must not ask twice.</summary>
        void Start();
        void Stop();
        /// <summary>The readings that arrived since the last call, oldest first; called on Unity's main thread.</summary>
        bool TryDequeue(out LocationReading reading);
    }

    /// <summary>
    /// Something that says where north is: a compass. It turns a raw reading into a yaw for the tracking frame, given
    /// the camera's rotation in that frame (see <see cref="Heading.HeadingMath"/>).
    /// </summary>
    public interface IHeadingSource
    {
        string Name { get; }
        SourceState State { get; }
        string Status { get; }
        void Start();
        void Stop();
        /// <summary>A yaw (bearing = tracking azimuth + yaw) and its 1-sigma error, or false when there is no reading worth using.</summary>
        bool TryGetYaw(in HeadingContext context, out double yawDeg, out double sigmaDeg);
    }

    /// <summary>What a compass needs to know to turn its reading into a yaw.</summary>
    public readonly struct HeadingContext
    {
        /// <summary>The camera's rotation in the tracking frame.</summary>
        public readonly Quatd CameraInTracking;
        public readonly ScreenOrientation Screen;
        /// <summary>The declination at the user, east positive (WMM2025).</summary>
        public readonly double DeclinationDeg;
        /// <summary>The field strength the model expects at the user, microtesla: a reading far from it is a disturbance.</summary>
        public readonly double ExpectedFieldMicroTesla;

        public HeadingContext(Quatd cameraInTracking, ScreenOrientation screen, double declinationDeg, double expectedFieldMicroTesla)
        {
            CameraInTracking = cameraInTracking;
            Screen = screen;
            DeclinationDeg = declinationDeg;
            ExpectedFieldMicroTesla = expectedFieldMicroTesla;
        }
    }

    /// <summary>This app's page in the system settings, where a person gives back a location permission they refused.</summary>
    public static class LocationSettings
    {
        /// <summary>Opens the page; false where there is none (the Editor, a desktop) or the system would not open it.</summary>
        public static bool Open()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (AndroidJavaObject activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var uris = new AndroidJavaClass("android.net.Uri"))
                using (AndroidJavaObject app = uris.CallStatic<AndroidJavaObject>("parse", "package:" + Application.identifier))
                using (var page = new AndroidJavaObject("android.content.Intent", "android.settings.APPLICATION_DETAILS_SETTINGS", app))
                {
                    activity.Call("startActivity", page);
                }
                return true;
            }
            catch (AndroidJavaException e)
            {
                Debug.LogWarning("[Geo] The system settings did not open: " + e.Message);
                return false;
            }
#elif UNITY_IOS && !UNITY_EDITOR
            Application.OpenURL("app-settings:");
            return true;
#else
            return false;
#endif
        }
    }

    /// <summary>Unity's types to the package's double-precision ones and back.</summary>
    public static class GeoUnityMath
    {
        public static Vec3d ToVec3d(this Vector3 v) => new Vec3d(v.x, v.y, v.z);

        public static Vector3 ToVector3(this Vec3d v) => new Vector3((float)v.X, (float)v.Y, (float)v.Z);

        public static Quatd ToQuatd(this Quaternion q) => new Quatd(q.x, q.y, q.z, q.w);

        public static Quaternion ToQuaternion(this Quatd q) => new Quaternion((float)q.X, (float)q.Y, (float)q.Z, (float)q.W);

        public static Heading.ScreenRotation ToScreenRotation(this ScreenOrientation orientation)
        {
            switch (orientation)
            {
                case ScreenOrientation.LandscapeLeft: return Heading.ScreenRotation.LandscapeLeft;
                case ScreenOrientation.LandscapeRight: return Heading.ScreenRotation.LandscapeRight;
                case ScreenOrientation.PortraitUpsideDown: return Heading.ScreenRotation.PortraitUpsideDown;
                default: return Heading.ScreenRotation.Portrait;
            }
        }
    }
}

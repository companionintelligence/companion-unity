#if UNITY_ANDROID && !UNITY_EDITOR
#define COMPANION_GEO_ANDROID
#endif
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Companion.Geo.Registration;
using UnityEngine;
#if COMPANION_GEO_ANDROID
using UnityEngine.Android;
#endif

namespace Companion.Geo.Unity
{
    /// <summary>
    /// Positions from Android's LocationManager, through JNI: double precision (Unity's own location service gives
    /// float), the accuracy and vertical accuracy, and every provider the device has, not only GPS. That last part is
    /// what a headset needs: none of the kit's headsets has GPS, so "network" (Wi-Fi or cell) and "fused" are the only
    /// automatic positions they can have, where the OS offers them. Which providers a device lists is in
    /// <see cref="Status"/>, so a first run on each headset says what it has.
    ///
    /// The app's manifest must carry ACCESS_FINE_LOCATION and ACCESS_COARSE_LOCATION; Compass's build step adds them
    /// to Compass builds only (Assets/Apps/Compass/Editor). Unity adds them by itself only for its own location
    /// service, which this does not use.
    ///
    /// The permission is asked for once per start. A person who refuses it and allows it later in the system settings gets
    /// their position on coming back: <see cref="GeoSession"/> calls <see cref="Start"/> again, which asks nothing twice.
    /// </summary>
    public sealed class AndroidLocationSource : ILocationSource
    {
        private readonly ConcurrentQueue<LocationReading> _queue = new ConcurrentQueue<LocationReading>();
        private readonly bool _useGnss;
        private readonly long _minTimeMs;
        private readonly List<string> _requested = new List<string>();
        // The permission, its request and the listening: Android's, or a test's. None off Android.
        private readonly Func<bool> _allowed;
        private readonly Action<Action> _ask;
        private readonly Action _begin;
        private bool _asked;
        private string _status = "not started";
        private volatile SourceState _state = SourceState.Unavailable;
#if COMPANION_GEO_ANDROID
        private volatile string _lastProvider;
        private AndroidJavaObject _manager;
        private Listener _listener;
        private int _sdk;
#endif

        /// <param name="useGnss">Ask the GPS provider too (phones). A headset has none, and asking costs nothing.</param>
        /// <param name="minTimeMs">The fastest update the providers are asked for.</param>
        public AndroidLocationSource(bool useGnss = true, long minTimeMs = 1000)
        {
            _useGnss = useGnss;
            _minTimeMs = minTimeMs;
#if COMPANION_GEO_ANDROID
            _allowed = () => HasPermission;
            _ask = AskForPermission;
            _begin = Begin;
#endif
        }

        /// <summary>Tests only: Android's permission, its dialog (which calls back once per permission) and the listening.</summary>
        internal AndroidLocationSource(Func<bool> allowed, Action<Action> ask, Action begin)
        {
            _allowed = allowed;
            _ask = ask;
            _begin = begin;
        }

        public string Name => "Android location";
        /// <summary>True if the app already has access. Checking this never opens a system dialog.</summary>
        public static bool HasPermission
        {
            get
            {
#if COMPANION_GEO_ANDROID
                return Permission.HasUserAuthorizedPermission(Permission.FineLocation) ||
                       Permission.HasUserAuthorizedPermission(Permission.CoarseLocation);
#else
                return false;
#endif
            }
        }

        public SourceState State => _state;
#if COMPANION_GEO_ANDROID
        public string Status => _status + (_lastProvider != null ? "; last fix from " + _lastProvider : "");
#else
        public string Status => _status;
#endif

        public void Start()
        {
            if (_allowed == null)
            {
                _state = SourceState.Unavailable;
                _status = "Android only";
                return;
            }
            if (_state == SourceState.Running || _state == SourceState.Starting) return;
            if (_allowed())
            {
                BeginOnce();
                return;
            }
            _state = SourceState.NeedsPermission;
            if (_asked) return;
            _asked = true;
            _status = "waiting for the location permission";
            _ask(Answered);
        }

        /// <summary>One of the two permissions was answered. Either is enough: precise, or approximate alone.</summary>
        private void Answered()
        {
            if (!_asked) return; // stopped meanwhile
            if (_allowed())
            {
                BeginOnce();
                return;
            }
            _state = SourceState.NeedsPermission;
            _status = "location permission refused";
        }

        private void BeginOnce()
        {
            if (_state == SourceState.Running || _state == SourceState.Starting) return;
            _state = SourceState.Starting;
            _begin();
        }

        /// <summary>The person allowed approximate location but not precise: a new position every 10 minutes, good to a few
        /// kilometres. False off Android.</summary>
        public static bool ApproximateOnly
        {
            get
            {
#if COMPANION_GEO_ANDROID
                return Permission.HasUserAuthorizedPermission(Permission.CoarseLocation) &&
                       !Permission.HasUserAuthorizedPermission(Permission.FineLocation);
#else
                return false;
#endif
            }
        }

        public void Stop()
        {
#if COMPANION_GEO_ANDROID
            try
            {
                if (_manager != null && _listener != null) _manager.Call("removeUpdates", _listener);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Geo] removeUpdates failed: " + e.Message);
            }
            _requested.Clear();
#endif
            _asked = false;
            _state = SourceState.Unavailable;
            _status = "stopped";
        }

        public bool TryDequeue(out LocationReading reading) => _queue.TryDequeue(out reading);

#if COMPANION_GEO_ANDROID
        private static void AskForPermission(Action answered)
        {
            var callbacks = new PermissionCallbacks();
            callbacks.PermissionGranted += _ => answered();
            callbacks.PermissionDenied += _ => answered();
            Permission.RequestUserPermissions(new[] { Permission.FineLocation, Permission.CoarseLocation }, callbacks);
        }

        private void Begin()
        {
            try
            {
                using (var version = new AndroidJavaClass("android.os.Build$VERSION")) _sdk = version.GetStatic<int>("SDK_INT");
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (AndroidJavaObject activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                {
                    _manager = activity.Call<AndroidJavaObject>("getSystemService", "location");
                }
                if (_manager == null)
                {
                    _state = SourceState.Unavailable;
                    _status = "this device has no LocationManager";
                    return;
                }

                var all = new List<string>();
                using (AndroidJavaObject providers = _manager.Call<AndroidJavaObject>("getAllProviders"))
                {
                    int n = providers.Call<int>("size");
                    for (int i = 0; i < n; i++) all.Add(providers.Call<string>("get", i));
                }

                _listener = new Listener(this);
                AndroidJavaObject looper;
                using (var looperClass = new AndroidJavaClass("android.os.Looper")) looper = looperClass.CallStatic<AndroidJavaObject>("getMainLooper");
                var wanted = new List<string>();
                if (_useGnss) wanted.Add("gps");
                wanted.Add("network");
                if (_sdk >= 31) wanted.Add("fused");
                foreach (string provider in wanted)
                {
                    if (!all.Contains(provider)) continue;
                    try
                    {
                        _manager.Call("requestLocationUpdates", provider, _minTimeMs, 0f, _listener, looper);
                        _requested.Add(provider);
                        using (AndroidJavaObject last = _manager.Call<AndroidJavaObject>("getLastKnownLocation", provider))
                        {
                            if (last != null) Enqueue(last, maxAgeS: 120);
                        }
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning("[Geo] " + provider + " updates refused: " + e.Message);
                    }
                }

                _status = "providers on this device: " + (all.Count > 0 ? string.Join(", ", all) : "none") +
                          "; listening to: " + (_requested.Count > 0 ? string.Join(", ", _requested) : "none");
                _state = _requested.Count > 0 ? SourceState.Running : SourceState.Unavailable;
                Debug.Log("[Geo] Android location: " + _status + " (API " + _sdk + ")");
            }
            catch (Exception e)
            {
                _state = SourceState.Failed;
                _status = "failed to start: " + e.Message;
                Debug.LogWarning("[Geo] Android location failed: " + e);
            }
        }

        /// <summary>Called on Android's main looper thread, not Unity's: only reads the object and queues.</summary>
        private void Enqueue(AndroidJavaObject location, double maxAgeS = double.PositiveInfinity)
        {
            double lat = location.Call<double>("getLatitude");
            double lon = location.Call<double>("getLongitude");
            bool hasAltitude = location.Call<bool>("hasAltitude");
            double altitude = hasAltitude ? location.Call<double>("getAltitude") : 0;
            double accuracy = location.Call<bool>("hasAccuracy") ? location.Call<float>("getAccuracy") : double.NaN;
            double vertical = double.NaN;
            if (hasAltitude && _sdk >= 26 && location.Call<bool>("hasVerticalAccuracy"))
                vertical = location.Call<float>("getVerticalAccuracyMeters");
            long timeMs = location.Call<long>("getTime");
            string provider = location.Call<string>("getProvider") ?? "unknown";
            DateTime time = DateTimeOffset.FromUnixTimeMilliseconds(timeMs).UtcDateTime;
            if ((DateTime.UtcNow - time).TotalSeconds > maxAgeS) return;
            if (double.IsNaN(accuracy)) accuracy = provider == "gps" ? 10 : 100;

            // "fused" mixes GPS and the network; a tight accuracy means satellites took part.
            FixKind kind = provider == "gps" || (provider == "fused" && accuracy <= 25) ? FixKind.Gnss : FixKind.Network;
            _lastProvider = provider;
            _queue.Enqueue(new LocationReading(new GeoPoint(lat, lon, altitude), accuracy, vertical, time, kind, provider));
        }

        private void OnLocation(AndroidJavaObject locationOrList)
        {
            try
            {
                // Android 12 calls onLocationChanged(List<Location>), a default method a Java proxy does not unfold.
                string type;
                using (AndroidJavaObject cls = locationOrList.Call<AndroidJavaObject>("getClass")) type = cls.Call<string>("getName");
                if (type == "android.location.Location")
                {
                    Enqueue(locationOrList);
                    return;
                }
                int n = locationOrList.Call<int>("size");
                for (int i = 0; i < n; i++)
                {
                    using (AndroidJavaObject one = locationOrList.Call<AndroidJavaObject>("get", i)) Enqueue(one);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Geo] A location update could not be read: " + e.Message);
            }
        }

        private sealed class Listener : AndroidJavaProxy
        {
            private readonly AndroidLocationSource _owner;

            public Listener(AndroidLocationSource owner) : base("android.location.LocationListener")
            {
                _owner = owner;
            }

            // The names are Java's: AndroidJavaProxy calls them by name.
            public void onLocationChanged(AndroidJavaObject location) => _owner.OnLocation(location);
            public void onProviderEnabled(string provider) { }
            public void onProviderDisabled(string provider) { }
            public void onStatusChanged(string provider, int status, AndroidJavaObject extras) { }
            public void onFlushComplete(int requestCode) { }
        }
#endif
    }
}

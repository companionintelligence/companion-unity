using System;
using UnityEngine;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.Android;
#endif

namespace Companion.Apps.Compass
{
    /// <summary>
    /// What Compass asks of a phone's system: whether the camera is allowed, whether location is switched on at all, whether
    /// there is a network, and how to leave the app. Tests put their own answers in and call <see cref="Reset"/> after.
    /// </summary>
    internal static class PhoneSystem
    {
        /// <summary>Whether the app may use the camera. True where this cannot be asked without a dialog.</summary>
        internal static Func<bool> CameraAllowed;

        /// <summary>Asks for the camera; the answer says whether it is allowed now.</summary>
        internal static Action<Action<bool>> AskForCamera;

        /// <summary>Whether location is switched off for the whole phone, whatever this app is allowed.</summary>
        internal static Func<bool> LocationSwitchedOff;

        /// <summary>Opens the system page with the phone's own location switch; false if it did not open.</summary>
        internal static Func<bool> OpenLocationSwitch;

        /// <summary>Whether the device has a network to reach the place services with.</summary>
        internal static Func<bool> Online;

        /// <summary>Puts the app away, as Android's Back does on an app's first page. It stays as it was.</summary>
        internal static Action Leave;

        static PhoneSystem() => Reset();

        internal static void Reset()
        {
            Online = () => Application.internetReachability != NetworkReachability.NotReachable;
#if UNITY_ANDROID && !UNITY_EDITOR
            CameraAllowed = () => Permission.HasUserAuthorizedPermission(Permission.Camera);
            AskForCamera = answered =>
            {
                var callbacks = new PermissionCallbacks();
                callbacks.PermissionGranted += _ => answered(true);
                callbacks.PermissionDenied += _ => answered(false);
                Permission.RequestUserPermission(Permission.Camera, callbacks);
            };
            LocationSwitchedOff = IsLocationSwitchedOff;
            OpenLocationSwitch = () => WithActivity(activity =>
            {
                using (var page = new AndroidJavaObject("android.content.Intent", "android.settings.LOCATION_SOURCE_SETTINGS"))
                    activity.Call("startActivity", page);
                return true;
            });
            Leave = () => WithActivity(activity => activity.Call<bool>("moveTaskToBack", true));
#else
            CameraAllowed = () => true;
            AskForCamera = answered => answered(true);
            LocationSwitchedOff = () => false;
            OpenLocationSwitch = () => false;
            Leave = () => { };
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private static bool IsLocationSwitchedOff() => WithActivity(activity =>
        {
            using (var version = new AndroidJavaClass("android.os.Build$VERSION"))
            {
                // Android 9 and later have one answer for it; before that, a switched-off phone has neither provider on.
                bool one = version.GetStatic<int>("SDK_INT") >= 28;
                using (AndroidJavaObject manager = activity.Call<AndroidJavaObject>("getSystemService", "location"))
                {
                    if (manager == null) return false;
                    return one ? !manager.Call<bool>("isLocationEnabled")
                        : !manager.Call<bool>("isProviderEnabled", "gps") && !manager.Call<bool>("isProviderEnabled", "network");
                }
            }
        });

        private static bool WithActivity(Func<AndroidJavaObject, bool> what)
        {
            try
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (AndroidJavaObject activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                    return what(activity);
            }
            catch (AndroidJavaException e)
            {
                Debug.LogWarning("[Compass] Android refused a request: " + e.Message);
                return false;
            }
        }
#endif
    }
}

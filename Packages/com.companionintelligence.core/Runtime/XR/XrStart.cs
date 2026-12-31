using Companion.Core.Devices;
using UnityEngine;
using UnityEngine.XR.Management;

namespace Companion.Core.XR
{
    /// <summary>
    /// Whether a headset's XR system (OpenXR) started. Without it nothing the app draws reaches the displays and the
    /// headset goes on showing its loading picture, so the app says what is wrong in an ordinary Android dialog, which
    /// needs no XR.
    /// </summary>
    internal static class XrStart
    {
        /// <summary>Tests only: whether XR started, in place of XR Management's answer; null again after the test.</summary>
        internal static bool? StartedForTests;

        /// <summary>XR Management starts its loader before the first scene. The Editor runs headset scenes without one.</summary>
        private static bool Started
        {
            get
            {
                if (StartedForTests.HasValue) return StartedForTests.Value;
                if (Application.isEditor) return true;
                XRGeneralSettings settings = XRGeneralSettings.Instance;
                return settings != null && settings.Manager != null && settings.Manager.activeLoader != null;
            }
        }

        /// <summary>Whether this is a headset whose XR system did not start.</summary>
        internal static bool Failed(DeviceTraits traits) => traits.IsHeadset && !Started;

        internal static string Title(string app) => app + " cannot start";

        internal const string Message =
            "The headset's XR system (OpenXR) did not start, so the app has nothing to show you.\n\n" +
            "Close the app, restart the headset and open the app again. If that does not help, check the headset's settings for a system update.";

        internal const string Close = "Close";

        /// <summary>Logs the failure and tells the person. Closing the dialog closes the app.</summary>
        internal static void Tell(DeviceTraits traits)
        {
            Debug.LogError("[CompanionRig] OpenXR did not start on this " + traits.DisplayName + ", so the app cannot be seen. OpenXR's own lines above say why.");
#if UNITY_ANDROID && !UNITY_EDITOR
            AndroidJavaObject activity = UnityEngine.Android.AndroidApplication.currentActivity;
            string title = Title(Application.productName);
            activity.Call("runOnUiThread", new AndroidJavaRunnable(() =>
            {
                try
                {
                    using (var builder = new AndroidJavaObject("android.app.AlertDialog$Builder", activity))
                    {
                        builder.Call<AndroidJavaObject>("setTitle", title).Dispose();
                        builder.Call<AndroidJavaObject>("setMessage", Message).Dispose();
                        builder.Call<AndroidJavaObject>("setCancelable", false).Dispose();
                        builder.Call<AndroidJavaObject>("setPositiveButton", Close, new CloseApp(activity)).Dispose();
                        builder.Call<AndroidJavaObject>("show").Dispose();
                    }
                }
                catch (AndroidJavaException problem)
                {
                    Debug.LogError("[CompanionRig] The message about OpenXR could not be shown: " + problem.Message);
                }
            }));
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private sealed class CloseApp : AndroidJavaProxy
        {
            private readonly AndroidJavaObject _activity;

            public CloseApp(AndroidJavaObject activity) : base("android.content.DialogInterface$OnClickListener") => _activity = activity;

            // Called by Android, by this name.
            public void onClick(AndroidJavaObject dialog, int which) => _activity.Call("finishAndRemoveTask");
        }
#endif
    }
}

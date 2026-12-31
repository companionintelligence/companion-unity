using System;
using System.Collections;
using System.Collections.Generic;
using Companion.Core.Devices;
using UnityEngine;
using UnityEngine.XR.Hands.OpenXR;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features;
using UnityEngine.XR.OpenXR.Features.Interactions;

namespace Companion.Core.XR
{
    /// <summary>
    /// The headset's question whether an app may read the hands' joints, the same in every product. A person is asked
    /// until they answer, and a no stands: the app goes on without the joints until they are allowed in the headset's settings.
    /// <list type="bullet">
    /// <item><b>XREAL Aura:</b> the app asks (<see cref="AskOnce"/>, which <see cref="CompanionRig"/> runs). Rays and
    /// pinches need no permission there; the hands' outlines and the palm-up menu pinch do.</item>
    /// <item><b>PICO:</b> the headset asks by itself, at each start of an app that turns on OpenXR's hands without the
    /// permission, and holds the app until it is answered. After a no the app therefore starts without them
    /// (<see cref="BeforeOpenXrStarts"/>) and is used with the controllers.</item>
    /// </list>
    /// Meta grants its hand permission at install, and phones have none.
    /// </summary>
    public static class HandTrackingPermission
    {
        public const string AndroidXr = "android.permission.HAND_TRACKING";
        public const string Pico = "com.picovr.permission.HAND_TRACKING";

        /// <summary>
        /// PlayerPrefs: 1 once a person said no. Android reports a refusal only until it stops asking, and answers after
        /// that as if nobody had been asked.
        /// </summary>
        internal const string RefusedKey = "Companion.HandTracking.Refused";

        /// <summary>
        /// The app is in front for this long before it asks, so the question comes after those the app asks at its start
        /// (location, the room's layout) and not on top of them.
        /// </summary>
        internal const double QuietSeconds = 2;

        /// <summary>It asks after this long in any case.</summary>
        internal const double LongestWaitSeconds = 60;

        /// <summary>The system's side of a permission.</summary>
        internal interface ISystem
        {
            bool IsGranted(string permission);

            /// <summary>Whether Android remembers a refusal.</summary>
            bool WasRefused(string permission);

            /// <summary>
            /// Asks. <paramref name="answered"/> gets true for allowed, false for refused, or null when the question was closed
            /// without an answer, on whatever thread the system answers.
            /// </summary>
            void Ask(string permission, Action<bool?> answered);

            bool InFront { get; }
            double Now { get; }
        }

        /// <summary>Tests only: a system in place of the device's; null again after the test.</summary>
        internal static ISystem SystemForTests;

#if UNITY_ANDROID && !UNITY_EDITOR
        private static readonly ISystem Device = new AndroidSystem();
#else
        private static readonly ISystem Device = null;
#endif

        private static ISystem Current => SystemForTests ?? Device;

        /// <summary>The permission a device asks for the hands' joints, or null when it asks for none.</summary>
        public static string For(CompanionDevice device)
        {
            switch (device)
            {
                case CompanionDevice.XrealAura: return AndroidXr;
                case CompanionDevice.Pico4Pro: return Pico;
                default: return null;
            }
        }

        /// <summary>Whether a person said no, at this start or an earlier one, and has not allowed it since.</summary>
        public static bool IsRefused(CompanionDevice device)
        {
            string permission = For(device);
            ISystem system = Current;
            if (permission == null || system == null) return false;
            if (system.IsGranted(permission))
            {
                PlayerPrefs.DeleteKey(RefusedKey); // allowed in the headset's settings
                return false;
            }
            if (system.WasRefused(permission)) RememberRefusal();
            return PlayerPrefs.GetInt(RefusedKey, 0) != 0;
        }

        /// <summary>Asks on a device where the app does the asking, unless it is granted or was refused.</summary>
        public static IEnumerator AskOnce(CompanionDevice device)
        {
            // Hands are no use without XR, and the question would cover the message about it.
            if (XrStart.Failed(DeviceCatalog.Traits(device))) yield break;
            ISystem system = Current;
            if (device != CompanionDevice.XrealAura || system == null || system.IsGranted(AndroidXr) || IsRefused(device)) yield break;
            double start = system.Now, quietSince = start;
            while (system.Now - quietSince < QuietSeconds && system.Now - start < LongestWaitSeconds)
            {
                if (!system.InFront) quietSince = system.Now;
                yield return null;
            }
            bool closed = false;
            bool? granted = null;
            system.Ask(AndroidXr, answer =>
            {
                granted = answer;
                closed = true;
            });
            while (!closed) yield return null;
            if (granted == false) RememberRefusal();
            Debug.Log("[CompanionRig] Hand tracking was " + (granted == true ? "allowed." : granted == false
                ? "refused: pointing and pinching still work, without the hands' outlines." : "not answered: the next start asks again."));
        }

        private static void RememberRefusal()
        {
            PlayerPrefs.SetInt(RefusedKey, 1);
            PlayerPrefs.Save();
        }

        /// <summary>Turns off what makes the runtime read the hands' joints. Only before OpenXR starts.</summary>
        internal static void TurnHandsOff(IEnumerable<OpenXRFeature> features)
        {
            foreach (OpenXRFeature feature in features)
                if (feature is HandTracking || feature is HandInteractionProfile) feature.enabled = false;
        }

        /// <summary>XR Management starts OpenXR in the step after this one (AfterAssembliesLoaded).</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void BeforeOpenXrStarts()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (BuildIdentity.Device != CompanionDevice.Pico4Pro || !IsRefused(CompanionDevice.Pico4Pro)) return;
            OpenXRSettings settings = OpenXRSettings.Instance;
            if (settings == null)
            {
                Debug.LogWarning("[CompanionRig] Hand tracking was refused, but OpenXR's settings are not loaded yet: the headset may ask again.");
                return;
            }
            TurnHandsOff(settings.GetFeatures());
            Debug.Log("[CompanionRig] Hand tracking was refused, so the app uses the controllers. The headset's settings can allow it.");
#endif
        }

#if UNITY_ANDROID
        private sealed class AndroidSystem : ISystem
        {
            public bool IsGranted(string permission) => UnityEngine.Android.Permission.HasUserAuthorizedPermission(permission);
            public bool WasRefused(string permission) => UnityEngine.Android.Permission.ShouldShowRequestPermissionRationale(permission);
            public bool InFront => Application.isFocused;
            public double Now => Time.realtimeSinceStartupAsDouble;

            public void Ask(string permission, Action<bool?> answered)
            {
                var callbacks = new UnityEngine.Android.PermissionCallbacks();
                callbacks.PermissionGranted += _ => answered(true);
                callbacks.PermissionDenied += _ => answered(false);
                // With no handler Unity reports a question closed without an answer as denied.
                callbacks.PermissionRequestDismissed += _ => answered(null);
                UnityEngine.Android.Permission.RequestUserPermission(permission, callbacks);
            }
        }
#endif
    }
}

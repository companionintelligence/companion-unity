#if UNITY_IOS && !UNITY_EDITOR
#define COMPANION_CAPTURE_IOS
#endif
using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace Companion.Capture
{
    /// The device's battery and heat, as a keyframe record and the device snapshot carry them. The battery comes from
    /// Unity (SystemInfo). The thermal state is read only while ReadsThermalState is set (the capture profile says so:
    /// the Android devices and the iPhone). On Android the thermal status and headroom come from PowerManager over JNI
    /// (API 29 and 30; a Quest 3 runs API 32 or later). On iOS the thermal state comes from the capture package's plug-in
    /// (Plugins/iOS/CompanionCapture.mm), put on Android's scale (ThermalScale.FromIos); iOS gives no headroom. Each value
    /// is read at most every RefreshSeconds, so a keyframe costs no call to the system.
    ///
    /// Elsewhere (the Editor, a desktop player) a stand-in answers for the plug-in. It reads nothing unless a test sets
    /// ThermalStateForTests.
    public static class DeviceStatus
    {
        /// How long a reading stays fresh.
        public const float RefreshSeconds = 10f;

#if COMPANION_CAPTURE_IOS
        [DllImport("__Internal")] private static extern int CompanionCapture_ThermalState();
#else
        /// Tests only: the thermal state the stand-in gives, as iOS numbers it (0 nominal to 3 critical). -1 gives none.
        internal static int ThermalStateForTests = -1;
        private static int CompanionCapture_ThermalState() => ThermalStateForTests;
#endif

        private static float _readAt = float.NegativeInfinity;
        private static bool _readsThermalState;
        private static double? _batteryLevel;
        private static string _batteryStatus;
        private static int? _thermalStatus;
        private static double? _thermalHeadroom;

        /// True when the thermal state is read, on Android and on iOS alike: ScanCapture.Configure sets it from the capture
        /// profile (CaptureProfile.ThermalState), and until then it is false. Reading the thermal state on another device
        /// means setting ThermalState in that device's profile, which changes the Scan app's consent words for it and so
        /// needs a new ScanConsent.CopyVersion (the iPhone's came with CopyVersion 4).
        public static bool ReadsThermalState
        {
            get => _readsThermalState;
            set
            {
                if (_readsThermalState == value) return;
                _readsThermalState = value;
                _readAt = float.NegativeInfinity;
            }
        }

        /// Battery charge 0..1; null where the device reports none.
        public static double? BatteryLevel
        {
            get
            {
                Refresh();
                return _batteryLevel;
            }
        }

        /// "charging", "discharging", "full", "not-charging"; null when unknown.
        public static string BatteryStatusName
        {
            get
            {
                Refresh();
                return _batteryStatus;
            }
        }

        /// The thermal status on Android's scale (ThermalScale): 0 none, 1 light, 2 moderate, 3 severe, 4 critical,
        /// 5 emergency, 6 shutdown. Android's PowerManager.getCurrentThermalStatus(), or iOS's thermal state put on that
        /// scale. Null where the device does not say.
        public static int? ThermalStatus
        {
            get
            {
                Refresh();
                return _thermalStatus;
            }
        }

        /// PowerManager.getThermalHeadroom(10 s ahead): 1.0 is where throttling starts; null when the device does not say
        /// (always on iOS).
        public static double? ThermalHeadroom
        {
            get
            {
                Refresh();
                return _thermalHeadroom;
            }
        }

        /// The name a record uses for a thermal status (ThermalScale.Name).
        public static string ThermalStatusName(int status) => ThermalScale.Name(status);

        /// Fills a keyframe context's battery and thermal fields.
        public static KeyframeContext Apply(KeyframeContext context)
        {
            context.BatteryLevel = BatteryLevel;
            context.BatteryStatus = BatteryStatusName;
            context.ThermalStatus = ThermalStatus;
            context.ThermalHeadroom = ThermalHeadroom;
            return context;
        }

        private static void Refresh()
        {
            float now = Time.realtimeSinceStartup;
            if (now - _readAt < RefreshSeconds) return;
            _readAt = now;

            float level = SystemInfo.batteryLevel;
            _batteryLevel = level >= 0f && level <= 1f ? level : (double?)null;
            switch (SystemInfo.batteryStatus)
            {
                case UnityEngine.BatteryStatus.Charging: _batteryStatus = "charging"; break;
                case UnityEngine.BatteryStatus.Discharging: _batteryStatus = "discharging"; break;
                case UnityEngine.BatteryStatus.Full: _batteryStatus = "full"; break;
                case UnityEngine.BatteryStatus.NotCharging: _batteryStatus = "not-charging"; break;
                default: _batteryStatus = null; break;
            }

            if (!_readsThermalState)
            {
                _thermalStatus = null;
                _thermalHeadroom = null;
                return;
            }
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var power = activity.Call<AndroidJavaObject>("getSystemService", "power"))
                {
                    if (power != null)
                    {
                        _thermalStatus = power.Call<int>("getCurrentThermalStatus");
                        float headroom = power.Call<float>("getThermalHeadroom", 10);
                        _thermalHeadroom = float.IsNaN(headroom) || float.IsInfinity(headroom) ? (double?)null : headroom;
                    }
                }
            }
            catch (Exception e)
            {
                _thermalStatus = null;
                _thermalHeadroom = null;
                Debug.LogWarning("[scan] the thermal status could not be read: " + e.Message);
            }
#else
            // iOS's thermal state through the plug-in, or the stand-in's elsewhere.
            _thermalStatus = ThermalScale.FromIos(CompanionCapture_ThermalState());
            _thermalHeadroom = null;
#endif
        }

        /// Tests only: the next read asks the system (or the stand-in) again, whenever the last one was.
        internal static void RefreshNowForTests()
        {
            _readAt = float.NegativeInfinity;
        }
    }
}

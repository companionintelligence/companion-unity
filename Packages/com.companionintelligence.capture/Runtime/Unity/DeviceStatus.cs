using System;
using UnityEngine;

namespace Companion.Capture
{
    /// The device's battery and heat, as a keyframe record and the device snapshot carry them. The battery comes from
    /// Unity (SystemInfo); the thermal status and headroom from Android's PowerManager over JNI (API 29 and 30; a Quest
    /// 3 runs API 32 or later). Each value is read at most every RefreshSeconds, so a keyframe costs no JNI call.
    public static class DeviceStatus
    {
        /// How long a reading stays fresh.
        public const float RefreshSeconds = 10f;

        private static float _readAt = float.NegativeInfinity;
        private static double? _batteryLevel;
        private static string _batteryStatus;
        private static int? _thermalStatus;
        private static double? _thermalHeadroom;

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

        /// Android's PowerManager.getCurrentThermalStatus(): 0 none, 1 light, 2 moderate, 3 severe, 4 critical, 5 emergency, 6 shutdown.
        public static int? ThermalStatus
        {
            get
            {
                Refresh();
                return _thermalStatus;
            }
        }

        /// PowerManager.getThermalHeadroom(10 s ahead): 1.0 is where throttling starts; null when the device does not say.
        public static double? ThermalHeadroom
        {
            get
            {
                Refresh();
                return _thermalHeadroom;
            }
        }

        /// The name a record uses for a thermal status.
        public static string ThermalStatusName(int status)
        {
            switch (status)
            {
                case 0: return "none";
                case 1: return "light";
                case 2: return "moderate";
                case 3: return "severe";
                case 4: return "critical";
                case 5: return "emergency";
                case 6: return "shutdown";
                default: return "unknown";
            }
        }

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
#endif
        }
    }
}

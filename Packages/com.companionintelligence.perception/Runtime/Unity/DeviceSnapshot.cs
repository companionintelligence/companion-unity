using System;
using System.Collections.Generic;
using System.Globalization;
using Companion.Capture;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.XR;
using UnityEngine.XR.Management;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features.Extensions.PerformanceSettings;

namespace Companion.Perception
{
    /// <summary>
    /// What the scan was made on, for the upload sidecar's <c>device</c> and the session's extras: the model and OS
    /// build, the app and Unity versions, the XR loader and the OpenXR runtime with the extensions it enabled, the
    /// display's refresh rate, the battery and heat, the permissions, and the runtime's performance notifications.
    /// Nothing that names the person: no device name, no serial number.
    /// </summary>
    public static class DeviceSnapshot
    {
        /// <summary>Takes the snapshot now. <paramref name="permissions"/> are the Android permissions to report as granted or not.</summary>
        public static JObject Capture(IEnumerable<string> permissions)
        {
            var json = new JObject
            {
                ["model"] = SystemInfo.deviceModel,
                ["os"] = SystemInfo.operatingSystem,
                ["processorCount"] = SystemInfo.processorCount,
                ["systemMemoryMb"] = SystemInfo.systemMemorySize,
                ["graphicsDevice"] = SystemInfo.graphicsDeviceName,
                ["app"] = new JObject
                {
                    ["id"] = Application.identifier,
                    ["version"] = Application.version,
                    ["unity"] = Application.unityVersion,
                    ["build"] = Debug.isDebugBuild ? "development" : "release",
                },
                ["capturedAtUtc"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
            };
            JObject android = AndroidBuild();
            if (android != null) json["android"] = android;
            json["xr"] = Xr();

            var battery = new JObject();
            if (DeviceStatus.BatteryLevel.HasValue) battery["level"] = Math.Round(DeviceStatus.BatteryLevel.Value, 3);
            if (DeviceStatus.BatteryStatusName != null) battery["status"] = DeviceStatus.BatteryStatusName;
            if (battery.Count > 0) json["battery"] = battery;
            var thermal = new JObject();
            if (DeviceStatus.ThermalStatus.HasValue)
            {
                thermal["status"] = DeviceStatus.ThermalStatus.Value;
                thermal["statusName"] = DeviceStatus.ThermalStatusName(DeviceStatus.ThermalStatus.Value);
            }
            if (DeviceStatus.ThermalHeadroom.HasValue) thermal["headroom"] = Math.Round(DeviceStatus.ThermalHeadroom.Value, 3);
            if (thermal.Count > 0) json["thermal"] = thermal;

            var granted = new JObject();
            if (permissions != null)
            {
                foreach (string permission in permissions)
                {
                    if (!string.IsNullOrEmpty(permission) && granted[permission] == null)
                    {
                        granted[permission] = RuntimePermissions.IsGranted(permission) ? "granted" : "not granted";
                    }
                }
            }
            json["permissions"] = granted;
            json["performance"] = XrPerformanceLog.ToJson();
            return json;
        }

        private static JObject Xr()
        {
            var xr = new JObject();
            try
            {
                XRManagerSettings manager = XRGeneralSettings.Instance != null ? XRGeneralSettings.Instance.Manager : null;
                XRLoader loader = manager != null ? manager.activeLoader : null;
                xr["loader"] = loader != null ? loader.name : "none";
            }
            catch (Exception)
            {
                xr["loader"] = "unknown";
            }
            try
            {
                string runtime = OpenXRRuntime.name;
                if (!string.IsNullOrEmpty(runtime))
                {
                    xr["openxr"] = new JObject
                    {
                        ["runtime"] = runtime,
                        ["runtimeVersion"] = OpenXRRuntime.version,
                        ["apiVersion"] = OpenXRRuntime.apiVersion,
                        ["pluginVersion"] = OpenXRRuntime.pluginVersion,
                        ["extensions"] = new JArray(EnabledExtensions()),
                    };
                }
            }
            catch (Exception)
            {
                // OpenXR is not part of this build or not running.
            }

            var displays = new List<XRDisplaySubsystem>();
            SubsystemManager.GetSubsystems(displays);
            foreach (XRDisplaySubsystem display in displays)
            {
                if (display.running && display.TryGetDisplayRefreshRate(out float rate) && rate > 0)
                {
                    xr["refreshRateHz"] = Math.Round(rate, 2);
                    break;
                }
            }
            IXrPlatformExtras extras = XrPlatform.Extras;
            if (extras != null)
            {
                xr["vendor"] = extras.Name;
                float[] rates = extras.SupportedRefreshRates();
                if (rates != null && rates.Length > 0)
                {
                    var list = new JArray();
                    foreach (float r in rates) list.Add(Math.Round(r, 2));
                    xr["supportedRefreshRatesHz"] = list;
                }
            }
            return xr;
        }

        /// <summary>The OpenXR extensions the runtime enabled for this session (empty when OpenXR is not running).</summary>
        public static string[] EnabledExtensions()
        {
            try
            {
                string[] extensions = OpenXRRuntime.GetEnabledExtensions();
                return extensions ?? new string[0];
            }
            catch (Exception)
            {
                return new string[0];
            }
        }

        private static JObject AndroidBuild()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                var build = new JObject();
                using (var buildClass = new AndroidJavaClass("android.os.Build"))
                using (var version = new AndroidJavaClass("android.os.Build$VERSION"))
                {
                    build["manufacturer"] = buildClass.GetStatic<string>("MANUFACTURER");
                    build["model"] = buildClass.GetStatic<string>("MODEL");
                    build["product"] = buildClass.GetStatic<string>("PRODUCT");
                    build["display"] = buildClass.GetStatic<string>("DISPLAY");
                    build["incremental"] = version.GetStatic<string>("INCREMENTAL");
                    build["release"] = version.GetStatic<string>("RELEASE");
                    build["sdkInt"] = version.GetStatic<int>("SDK_INT");
                }
                return build;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[scan] the Android build facts could not be read: " + e.Message);
                return null;
            }
#else
            return null;
#endif
        }
    }

    /// <summary>
    /// The OpenXR runtime's performance notifications (<c>XR_EXT_performance_settings</c>: a CPU or GPU domain moving
    /// between normal, warning and impaired, for compositing, rendering or heat), the latest 32 with their time. They go
    /// into the device snapshot. Nothing arrives where the runtime does not support the extension.
    /// </summary>
    public static class XrPerformanceLog
    {
        private const int Keep = 32;
        private static readonly List<JObject> Entries = new List<JObject>();
        private static bool _listening;

        /// <summary>Starts listening (once).</summary>
        public static void Start()
        {
            if (_listening) return;
            _listening = true;
            XrPerformanceSettingsFeature.OnXrPerformanceChangeNotification += OnNotification;
        }

        /// <summary>How many notifications arrived since the app started (the latest are kept).</summary>
        public static int Count { get; private set; }

        /// <summary>The latest notification's words ("gpu thermal warning"), or null.</summary>
        public static string Latest { get; private set; }

        private static void OnNotification(PerformanceChangeNotification notification)
        {
            Count++;
            string domain = notification.domain.ToString().ToLowerInvariant();
            string sub = notification.subDomain.ToString().ToLowerInvariant();
            string level = notification.toLevel.ToString().ToLowerInvariant();
            Latest = domain + " " + sub + " " + level;
            lock (Entries)
            {
                Entries.Add(new JObject
                {
                    ["domain"] = domain,
                    ["subDomain"] = sub,
                    ["from"] = notification.fromLevel.ToString().ToLowerInvariant(),
                    ["to"] = level,
                    ["atUtc"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                });
                if (Entries.Count > Keep) Entries.RemoveAt(0);
            }
            Debug.Log("[scan] performance: " + Latest);
        }

        public static JArray ToJson()
        {
            lock (Entries)
            {
                var list = new JArray();
                foreach (JObject entry in Entries) list.Add(entry.DeepClone());
                return list;
            }
        }
    }
}

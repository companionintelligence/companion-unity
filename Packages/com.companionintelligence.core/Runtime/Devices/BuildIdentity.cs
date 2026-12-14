using System;
using UnityEngine;

namespace Companion.Core.Devices
{
    /// <summary>
    /// Which product and device this player was built for. Player builds read the defines the builder set;
    /// the Editor, and a build made without the builder, fall back to <see cref="DetectDevice"/>.
    /// </summary>
    public static class BuildIdentity
    {
        public static CompanionProduct Product
        {
            get
            {
#if COMPANION_PRODUCT_SCAN
                return CompanionProduct.Scan;
#elif COMPANION_PRODUCT_AVATAR
                return CompanionProduct.Avatar;
#elif COMPANION_PRODUCT_COMPASS
                return CompanionProduct.Compass;
#else
                return CompanionProduct.Unknown;
#endif
            }
        }

        /// <summary>The device the builder targeted, or the detected one.</summary>
        public static CompanionDevice Device
        {
            get
            {
#if UNITY_EDITOR
                return ResolveEditorDevice(Environment.GetEnvironmentVariable("COMPANION_XR_SIMULATOR_DEVICE"));
#elif COMPANION_DEVICE_QUEST3
                return CompanionDevice.Quest3;
#elif COMPANION_DEVICE_PICO4PRO
                return CompanionDevice.Pico4Pro;
#elif COMPANION_DEVICE_AURA
                return CompanionDevice.XrealAura;
#elif COMPANION_DEVICE_STEAMFRAME
                return CompanionDevice.SteamFrame;
#elif COMPANION_DEVICE_ANDROID
                return CompanionDevice.AndroidPhone;
#elif COMPANION_DEVICE_IOS
                return CompanionDevice.IPhone;
#elif COMPANION_DEVICE_MACOS
                return CompanionDevice.MacOS;
#else
                return DetectDevice(Application.platform, SystemInfo.deviceModel);
#endif
            }
        }

        /// <summary>
        /// The Unity Editor normally builds a flat desktop rig. Set COMPANION_XR_SIMULATOR_DEVICE=quest3 when launching
        /// the Editor against Meta XR Simulator so the same scene builds the world-space Quest rig and controls.
        /// </summary>
        public static CompanionDevice ResolveEditorDevice(string simulatorDevice) =>
            string.Equals(simulatorDevice?.Trim(), "quest3", StringComparison.OrdinalIgnoreCase)
                ? CompanionDevice.Quest3
                : CompanionDevice.Editor;

        public static DeviceTraits Traits => DeviceCatalog.Traits(Device);

        /// <summary>A best guess from the platform and the device model, for builds made without the builder.</summary>
        public static CompanionDevice DetectDevice(RuntimePlatform platform, string deviceModel)
        {
            string model = (deviceModel ?? string.Empty).ToLowerInvariant();
            switch (platform)
            {
                case RuntimePlatform.OSXEditor:
                case RuntimePlatform.WindowsEditor:
                case RuntimePlatform.LinuxEditor:
                    return CompanionDevice.Editor;
                case RuntimePlatform.OSXPlayer:
                    return CompanionDevice.MacOS;
                case RuntimePlatform.IPhonePlayer:
                    return CompanionDevice.IPhone;
                case RuntimePlatform.Android:
                    if (model.Contains("quest") || model.Contains("oculus")) return CompanionDevice.Quest3;
                    if (model.Contains("pico")) return CompanionDevice.Pico4Pro;
                    if (model.Contains("xreal") || model.Contains("aura")) return CompanionDevice.XrealAura;
                    // [VERIFY] Steam Frame's model string is not in Valve's docs, so a build made without the builder reads as a phone.
                    return CompanionDevice.AndroidPhone;
                default:
                    return CompanionDevice.Unknown;
            }
        }

        /// <summary>One line for logs and the info panel: product, device, version and the Unity version.</summary>
        public static string Describe() =>
            DeviceCatalog.ProductName(Product) + " " + Application.version + " on " + Traits.DisplayName +
            " (" + SystemInfo.deviceModel + ", Unity " + Application.unityVersion + ")";
    }
}

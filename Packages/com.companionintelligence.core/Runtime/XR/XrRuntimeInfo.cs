using System.Text;
using Companion.Core.Devices;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.Management;
using UnityEngine.XR.OpenXR;

namespace Companion.Core.XR
{
    /// <summary>What the XR runtime reports at the moment: the loader, the OpenXR runtime, AR tracking and passthrough.</summary>
    public static class XrRuntimeInfo
    {
        /// <summary>The XR loader XR Management started, or "none".</summary>
        public static string ActiveLoader
        {
            get
            {
                var manager = XRGeneralSettings.Instance != null ? XRGeneralSettings.Instance.Manager : null;
                var loader = manager != null ? manager.activeLoader : null;
                return loader != null ? loader.name : "none";
            }
        }

        /// <summary>The OpenXR runtime's name and version, or empty when OpenXR is not running.</summary>
        public static string OpenXrRuntime
        {
            get
            {
                string name = OpenXRRuntime.name;
                return string.IsNullOrEmpty(name) ? string.Empty : name + " " + OpenXRRuntime.version + " (OpenXR " + OpenXRRuntime.apiVersion + ")";
            }
        }

        public static ARSessionState ArSessionState => ARSession.state;

        /// <summary>Passthrough or the camera feed, as far as AR Foundation's camera subsystem says.</summary>
        public static string CameraState(CompanionRig rig)
        {
            if (rig == null || rig.Traits.Stack == XrStack.None) return "no camera feed (desktop)";
            if (rig.Traits.Display == DisplayKind.OpticalSeeThrough) return "see-through display";
            var manager = rig.CameraManager;
            if (manager == null) return "no AR camera";
            var subsystem = manager.subsystem;
            if (subsystem == null) return rig.Traits.IsHeadset ? "passthrough unavailable (no camera provider)" : "camera unavailable";
            return subsystem.running ? (rig.Traits.IsHeadset ? "passthrough on" : "camera feed on") : "camera starting";
        }

        /// <summary>The lines the info panel shows.</summary>
        public static string Describe(CompanionRig rig)
        {
            var traits = rig != null ? rig.Traits : BuildIdentity.Traits;
            var sb = new StringBuilder();
            sb.Append("Device: ").Append(traits.DisplayName).Append("  (").Append(SystemInfo.deviceModel).Append(")\n");
            sb.Append("OS: ").Append(SystemInfo.operatingSystem).Append('\n');
            sb.Append("App: ").Append(Application.identifier).Append(' ').Append(Application.version)
              .Append("  Unity ").Append(Application.unityVersion).Append('\n');
            sb.Append("XR: ").Append(traits.Stack).Append(", loader ").Append(ActiveLoader);
            string runtime = OpenXrRuntime;
            if (runtime.Length > 0) sb.Append('\n').Append("OpenXR runtime: ").Append(runtime);
            sb.Append('\n');
            if (traits.Stack != XrStack.None) sb.Append("AR session: ").Append(ArSessionState).Append('\n');
            sb.Append("Display: ").Append(traits.Display).Append(", ").Append(CameraState(rig)).Append('\n');
            sb.Append("Input: ").Append(traits.Inputs);
            return sb.ToString();
        }
    }
}

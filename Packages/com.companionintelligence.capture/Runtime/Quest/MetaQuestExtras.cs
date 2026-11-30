using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.XR;
using UnityEngine.XR.ARSubsystems;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features.Meta;

namespace Companion.Capture
{
    /// Meta OpenXR's extras for the Quest build (XrPlatform): Space Setup through MetaOpenXRSessionSubsystem's scene
    /// capture, and the display refresh rates Meta's display utilities report. This assembly compiles only for Android
    /// and the Editor and only into Quest Scan builds, so the rest of the app never references Meta's assembly.
    public sealed class MetaQuestExtras : IXrPlatformExtras
    {
        private const string SceneCaptureExtension = "XR_FB_scene_capture";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Register()
        {
            if (XrPlatform.Extras == null) XrPlatform.Extras = new MetaQuestExtras();
        }

        public string Name => "Meta OpenXR";

        public bool CanRequestSceneCapture
        {
            get
            {
                try
                {
                    return Session() != null && OpenXRRuntime.IsExtensionEnabled(SceneCaptureExtension);
                }
                catch (Exception)
                {
                    return false; // OpenXR is not running (the Editor without a headset)
                }
            }
        }

        public bool RequestSceneCapture()
        {
            try
            {
                MetaOpenXRSessionSubsystem session = Session();
                if (session == null)
                {
                    Debug.LogWarning("[scan] Space Setup: no Meta OpenXR session is running");
                    return false;
                }
                bool asked = session.TryRequestSceneCapture();
                Debug.Log("[scan] Space Setup " + (asked ? "requested" : "could not be requested"));
                return asked;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[scan] Space Setup could not be requested: " + e.Message);
                return false;
            }
        }

        public float[] SupportedRefreshRates()
        {
            try
            {
                var feature = OpenXRSettings.Instance != null ? OpenXRSettings.Instance.GetFeature<DisplayUtilitiesFeature>() : null;
                if (feature == null || !feature.enabled) return new float[0];
                var displays = new List<XRDisplaySubsystem>();
                SubsystemManager.GetSubsystems(displays);
                foreach (XRDisplaySubsystem display in displays)
                {
                    if (!display.running) continue;
                    if (!display.TryGetSupportedDisplayRefreshRates(Allocator.Temp, out NativeArray<float> rates)) continue;
                    try
                    {
                        return rates.ToArray();
                    }
                    finally
                    {
                        rates.Dispose();
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[scan] the display refresh rates could not be read: " + e.Message);
            }
            return new float[0];
        }

        private static MetaOpenXRSessionSubsystem Session()
        {
            var sessions = new List<XRSessionSubsystem>();
            SubsystemManager.GetSubsystems(sessions);
            foreach (XRSessionSubsystem session in sessions)
            {
                if (session is MetaOpenXRSessionSubsystem meta && meta.running) return meta;
            }
            return null;
        }
    }
}

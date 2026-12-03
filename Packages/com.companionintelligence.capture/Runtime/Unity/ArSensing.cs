#if UNITY_IOS && !UNITY_EDITOR
#define COMPANION_CAPTURE_IOS
#endif
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.XR.ARSubsystems;

namespace Companion.Capture
{
    /// What the device's AR runtime says it measures besides the camera (DeviceSensing), read from AR Foundation's
    /// subsystem descriptors when the app starts, so a scan asks only for what the device has (CaptureProfile.ForDeviceId).
    ///
    /// Read on an iPhone or iPad only. Scene depth is there when ARKit's occlusion descriptor says it gives an environment
    /// depth image, which ARKit does with the LiDAR scanner. Meshing is there when one of the session's configurations can
    /// mesh the room (ARKit's scene reconstruction, also LiDAR only). The meshing subsystem itself is registered on every
    /// iPhone, so its presence says nothing. Where the session gives no configurations (it is not made yet), scene depth
    /// stands for meshing: both need the LiDAR scanner.
    ///
    /// Everywhere else, the Editor included, it reads nothing (DeviceSensing.None) and the profile is as before.
    public static class ArSensing
    {
        /// What this device measures besides the camera.
        public static DeviceSensing Read()
        {
#if COMPANION_CAPTURE_IOS
            bool sceneDepth = SceneDepth();
            bool? meshing = Meshing();
            var sensing = new DeviceSensing(sceneDepth, meshing ?? sceneDepth);
            Debug.Log("[scan] the AR runtime measures: " + sensing + (meshing.HasValue ? "" : " (meshing taken from scene depth: the session gave no configurations)"));
            return sensing;
#else
            return DeviceSensing.None;
#endif
        }

        /// Whether an occlusion descriptor says the runtime gives an environment depth image.
        private static bool SceneDepth()
        {
            var descriptors = new List<XROcclusionSubsystemDescriptor>();
            SubsystemManager.GetSubsystemDescriptors(descriptors);
            foreach (XROcclusionSubsystemDescriptor descriptor in descriptors)
            {
                if (descriptor.environmentDepthImageSupported == Supported.Supported) return true;
            }
            return false;
        }

        /// Whether one of the session's configurations meshes the room; null when no session gives any configurations.
        private static bool? Meshing()
        {
            var sessions = new List<XRSessionSubsystem>();
            SubsystemManager.GetSubsystems(sessions);
            bool any = false;
            foreach (XRSessionSubsystem session in sessions)
            {
                NativeArray<ConfigurationDescriptor> configurations = default;
                try
                {
                    configurations = session.GetConfigurationDescriptors(Allocator.Temp);
                    if (!configurations.IsCreated) continue;
                    foreach (ConfigurationDescriptor configuration in configurations)
                    {
                        any = true;
                        if ((configuration.capabilities & Feature.Meshing) != 0) return true;
                    }
                }
                catch (System.Exception e)
                {
                    Debug.LogWarning("[scan] the AR session's configurations could not be read: " + e.Message);
                }
                finally
                {
                    if (configurations.IsCreated) configurations.Dispose();
                }
            }
            return any ? false : (bool?)null;
        }
    }
}

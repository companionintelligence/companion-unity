using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine.XR.OpenXR;

namespace Companion.Build.XrSimulator
{
    /// <summary>
    /// Fails a build whose target group has <see cref="SimulatorRoomFeature"/> switched on. The feature is for the
    /// Editor's Play mode against Meta XR Simulator: it must not be in a device build or a release build, so a project
    /// that was set up for the simulator (the settings are tracked, see tools/quest/README.md) cannot be built as it is.
    /// The Quest, Aura and phone builds list OpenXR features of their own and never this one.
    /// </summary>
    public sealed class SimulatorRoomBuildGuard : IPreprocessBuildWithReport
    {
        public int callbackOrder => -1000;

        public void OnPreprocessBuild(BuildReport report)
        {
            var group = report.summary.platformGroup;
            Require(group, IsEnabledFor(group));
        }

        /// <summary>True when the OpenXR settings of <paramref name="group"/> have the feature, and it is switched on.</summary>
        public static bool IsEnabledFor(BuildTargetGroup group)
        {
            var feature = OpenXRSettings.GetSettingsForBuildTargetGroup(group)?.GetFeature<SimulatorRoomFeature>();
            return feature != null && feature.enabled;
        }

        /// <summary>Throws <see cref="BuildFailedException"/> when <paramref name="enabled"/>.</summary>
        internal static void Require(BuildTargetGroup group, bool enabled)
        {
            if (enabled)
                throw new BuildFailedException("The Meta XR Simulator room feature (" + SimulatorRoomFeature.FeatureId + ") is " +
                                               "switched on for " + group + ". It is for the Editor's Play mode only: switch it " +
                                               "off (Project Settings > XR Plug-in Management > OpenXR), or put the tracked XR " +
                                               "settings back as they were committed, then build again.");
        }
    }
}

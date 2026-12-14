using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.XR.OpenXR;

namespace Companion.Build.XrSimulator
{
    /// <summary>
    /// Keeps <see cref="SimulatorRoomFeature"/>'s entry out of a player. The committed OpenXR settings list the feature,
    /// switched off (Unity adds an entry for every feature the project offers each time it opens, so a checkout would
    /// otherwise change the tracked file), and a Standalone player is built from those settings. The feature's script
    /// exists only in the Editor, so a player that carried the entry would log at every start that a script is missing and
    /// that a serialized object has another layout. For the length of a build the entry is marked
    /// <see cref="HideFlags.DontSaveInBuild"/>, which leaves it out of the player's data and changes no file: the mark is on
    /// the object in memory, put back when the build ends, and gone at the next domain reload in any case.
    /// </summary>
    public sealed class SimulatorRoomPlayerExclusion : IPreprocessBuildWithReport, IPostprocessBuildWithReport
    {
        static Object s_Marked;
        static HideFlags s_Before;

        /// <summary>After <see cref="SimulatorRoomBuildGuard"/>, and before the OpenXR package (order 0) puts its settings into the player.</summary>
        public int callbackOrder => -900;

        public void OnPreprocessBuild(BuildReport report) =>
            Exclude(OpenXRSettings.GetSettingsForBuildTargetGroup(report.summary.platformGroup)?.GetFeature<SimulatorRoomFeature>());

        public void OnPostprocessBuild(BuildReport report) => Restore();

        internal static void Exclude(Object feature)
        {
            Restore();
            if (feature == null) return;
            s_Marked = feature;
            s_Before = feature.hideFlags;
            feature.hideFlags = s_Before | HideFlags.DontSaveInBuild;
        }

        /// <summary>Puts the flags back as they were before <see cref="Exclude"/>, if it marked anything.</summary>
        internal static void Restore()
        {
            if (s_Marked != null) s_Marked.hideFlags = s_Before;
            s_Marked = null;
        }
    }
}

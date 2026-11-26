using Companion.Build;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;

namespace Companion.Avatar.EditorTools
{
    /// <summary>
    /// A macOS player that uses the Microphone class does not build without a microphone usage description: Unity's
    /// feature check fails the build ("Microphone class is used but Microphone Usage Description is empty"). The core
    /// builder writes that text for iOS only, and the field is the one both platforms read, so a macOS build of any
    /// product (the ai package is in every player) fails. Until core's <c>PlayerConfigurator.ApplyMac</c> sets it too, this
    /// fills it for a macOS build in the wording the builder uses for iOS. The builder's settings snapshot puts Player
    /// Settings back after the build, so nothing is left changed.
    /// </summary>
    public sealed class MacMicrophoneUsage : IPreprocessBuildWithReport
    {
        public int callbackOrder => 0;

        public void OnPreprocessBuild(BuildReport report)
        {
            if (report.summary.platform != BuildTarget.StandaloneOSX) return;
            if (!string.IsNullOrWhiteSpace(PlayerSettings.iOS.microphoneUsageDescription)) return;
            string name = BuildContext.Current != null ? BuildContext.Current.ProductName : PlayerSettings.productName;
            PlayerSettings.iOS.microphoneUsageDescription = name + " uses the microphone when you talk to it.";
        }
    }
}

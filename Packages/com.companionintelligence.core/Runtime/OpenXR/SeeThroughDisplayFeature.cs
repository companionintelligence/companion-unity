using UnityEngine;
using UnityEngine.Scripting;
using UnityEngine.XR.OpenXR.Features;
using UnityEngine.XR.OpenXR.NativeTypes;
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.XR.OpenXR.Features;
#endif

namespace Companion.Core.OpenXR
{
    /// <summary>
    /// Keeps see-through glasses see-through. The XREAL Aura's runtime offers opaque, additive and alpha blend, in that
    /// order, and Unity OpenXR takes the first. In opaque the Aura runs the app as VR: it dims its lenses and the room goes
    /// dark, so nobody can walk a room with the scanner. This feature asks for additive when the session begins, and again
    /// when the runtime's set-up reports opaque. Black then draws as clear, which the Aura's display does anyway.
    /// <para>
    /// It leaves alpha blend alone, because that mode is see-through too. Android XR's camera (passthrough) feature
    /// switches between opaque and alpha blend, and the Aura build does not turn it on. A runtime that does not offer
    /// additive keeps its own choice: Unity OpenXR falls back to the runtime's preference.
    /// </para>
    /// <para>
    /// Only the Aura build enables it (Companion.Build's <c>BuildMatrix</c>). Its log lines start with <c>[see-through]</c>.
    /// The runtime's blend-mode order and the dark lenses were reported for an Aura in November 2026 by the
    /// fasaiph/xreal-aura-unity-skill notes (Unity 6000.6, Android XR 1.5.1). Nobody has checked them on the owner's Aura.
    /// </para>
    /// </summary>
#if UNITY_EDITOR
    [OpenXRFeature(UiName = "Companion: See-through display",
        BuildTargetGroups = new[] { BuildTargetGroup.Android },
        Company = "Companion Intelligence",
        Desc = "Asks the OpenXR runtime for the additive blend mode, so optical see-through glasses (XREAL Aura) stay see-through.",
        OpenxrExtensionStrings = "",
        Version = "1.0.0",
        Category = FeatureCategory.Feature,
        FeatureId = FeatureId)]
#endif
    [Preserve]
    public sealed class SeeThroughDisplayFeature : OpenXRFeature
    {
        /// <summary>The feature's id, which the Aura's build profile lists.</summary>
        public const string FeatureId = "com.companionintelligence.openxr.feature.see-through";

        /// <summary>The blend mode the feature asks for.</summary>
        public const XrEnvironmentBlendMode Wanted = XrEnvironmentBlendMode.Additive;

        /// <summary>
        /// True when the feature should ask for <see cref="Wanted"/>: only from opaque. Alpha blend is a see-through choice
        /// already, and asking from it would fight a feature that set it.
        /// </summary>
        public static bool ShouldAsk(XrEnvironmentBlendMode current) => current == XrEnvironmentBlendMode.Opaque;

        protected override void OnEnvironmentBlendModeChange(XrEnvironmentBlendMode xrEnvironmentBlendMode)
        {
            if (ShouldAsk(xrEnvironmentBlendMode)) Ask("the runtime's set-up chose " + xrEnvironmentBlendMode);
        }

        protected override void OnSessionBegin(ulong xrSession)
        {
            XrEnvironmentBlendMode mode = GetEnvironmentBlendMode();
            if (ShouldAsk(mode)) Ask("the session began in " + mode);
            else Debug.Log("[see-through] the session began in " + mode + "; left as it is");
        }

        private static void Ask(string why)
        {
            SetEnvironmentBlendMode(Wanted);
            Debug.Log("[see-through] " + why + "; asked for " + Wanted + ", the runtime now reports " + GetEnvironmentBlendMode());
        }
    }
}

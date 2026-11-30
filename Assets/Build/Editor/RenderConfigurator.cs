using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Companion.Build
{
    /// <summary>
    /// Sets the eye buffers' render scale and MSAA for one build, on the URP assets the build target's quality levels
    /// use. URP hands both to the XR display every frame (<c>XRSystem.SetRenderScale</c>, <c>SetDisplayMSAASamples</c>),
    /// so they are what decide a headset's resolution; <c>XRSettings.eyeTextureResolutionScale</c> set in code would be
    /// overwritten. The assets are shared with the phones (whose 0.8 and no MSAA stay), so the change is made for the
    /// build only: <see cref="SettingsSnapshot"/> puts <c>Assets/Settings</c> back afterwards.
    /// </summary>
    public static class RenderConfigurator
    {
        /// <summary>Applies the profile's render settings. Returns what it did, for the build log.</summary>
        public static string Apply(BuildProfile profile)
        {
            if (!profile.Render.HasValue) return "render: the URP asset's own scale and MSAA";
            RenderQuality quality = profile.Render.Value;
            List<UniversalRenderPipelineAsset> assets = AssetsFor(profile.NamedTarget.TargetName);
            if (assets.Count == 0)
                throw new InvalidOperationException("No URP asset is used by " + profile.NamedTarget.TargetName + "'s quality levels; cannot set the render scale.");
            foreach (UniversalRenderPipelineAsset asset in assets)
            {
                asset.renderScale = quality.RenderScale;
                asset.msaaSampleCount = quality.MsaaSamples;
                EditorUtility.SetDirty(asset);
            }
            AssetDatabase.SaveAssets();
            return "render: " + string.Join(", ", assets.Select(a => a.name)) + " at scale " +
                   quality.RenderScale.ToString("0.00", CultureInfo.InvariantCulture) + ", MSAA " + quality.MsaaSamples + "x; ";
        }

        /// <summary>The URP assets of the quality levels that <paramref name="platform"/> includes (or the default one).</summary>
        public static List<UniversalRenderPipelineAsset> AssetsFor(string platform)
        {
            var assets = new List<UniversalRenderPipelineAsset>();
            for (int i = 0; i < QualitySettings.names.Length; i++)
            {
                if (!QualitySettings.IsPlatformIncluded(platform, i)) continue;
                RenderPipelineAsset asset = QualitySettings.GetRenderPipelineAssetAt(i) ?? GraphicsSettings.defaultRenderPipeline;
                if (asset is UniversalRenderPipelineAsset urp && !assets.Contains(urp)) assets.Add(urp);
            }
            return assets;
        }
    }
}

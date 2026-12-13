using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Companion.Core.Devices;
using UnityEditor;
using UnityEditor.Build;

namespace Companion.Build
{
    /// <summary>How a device gets its XR runtime.</summary>
    public enum XrRoute
    {
        /// <summary>No XR: the desktop camera.</summary>
        None,
        /// <summary>AR Foundation with ARCore (XR Management's ARCore loader).</summary>
        ARCore,
        /// <summary>AR Foundation with ARKit.</summary>
        ARKit,
        /// <summary>OpenXR with Unity's Meta OpenXR (the Meta Quest feature group).</summary>
        MetaOpenXR,
        /// <summary>OpenXR with Unity's Android XR package (the Android XR feature group).</summary>
        AndroidXR,
        /// <summary>OpenXR with no vendor plug-in: the Khronos loader Unity OpenXR ships, and standard profiles.</summary>
        KhronosOpenXR,
        /// <summary>PICO's Integration SDK and its own loader, installed for that build only.</summary>
        PicoIntegration,
    }

    /// <summary>A package that one device's build adds to the project for the length of that build.</summary>
    public readonly struct VendorPackage
    {
        public string Name { get; }
        public string Source { get; }

        public VendorPackage(string name, string source)
        {
            Name = name;
            Source = source;
        }

        public override string ToString() => Name + " (" + Source + ")";
    }

    /// <summary>
    /// A setting on an OpenXR feature: a bool, such as Meta's Camera (Passthrough) "Camera Image Support", or an enum by
    /// the name of its value, such as Meta's Planes "Plane Provider Type" (<see cref="Enum"/>).
    /// </summary>
    public readonly struct FeatureSetting
    {
        public string FeatureId { get; }
        public string Member { get; }
        /// <summary>A bool setting's value (false for an enum setting).</summary>
        public bool Value { get; }
        /// <summary>An enum setting's value, by name; null for a bool setting.</summary>
        public string EnumValue { get; }
        public bool IsEnum => EnumValue != null;

        public FeatureSetting(string featureId, string member, bool value)
            : this(featureId, member, value, null)
        {
        }

        private FeatureSetting(string featureId, string member, bool value, string enumValue)
        {
            FeatureId = featureId;
            Member = member;
            Value = value;
            EnumValue = enumValue;
        }

        /// <summary>An enum setting: the member is set to the value of its enum type named <paramref name="valueName"/>.</summary>
        public static FeatureSetting Enum(string featureId, string member, string valueName)
        {
            if (string.IsNullOrEmpty(valueName)) throw new ArgumentException("an enum setting needs a value name", nameof(valueName));
            return new FeatureSetting(featureId, member, false, valueName);
        }

        public override string ToString() => FeatureId + "." + Member + " = " + (IsEnum ? EnumValue : Value.ToString());
    }

    /// <summary>The eye buffers a headset build renders: the render scale (1.0 is the runtime's default size) and MSAA samples.</summary>
    public readonly struct RenderQuality
    {
        public float RenderScale { get; }
        public int MsaaSamples { get; }

        public RenderQuality(float renderScale, int msaaSamples)
        {
            if (renderScale < 0.1f || renderScale > 2f) throw new ArgumentOutOfRangeException(nameof(renderScale), "URP takes 0.1 to 2");
            if (msaaSamples != 1 && msaaSamples != 2 && msaaSamples != 4 && msaaSamples != 8)
                throw new ArgumentOutOfRangeException(nameof(msaaSamples), "1, 2, 4 or 8");
            RenderScale = renderScale;
            MsaaSamples = msaaSamples;
        }

        public override string ToString() => "scale " + RenderScale.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + ", MSAA " + MsaaSamples + "x";
    }

    /// <summary>Everything one of the 18 builds needs: target, XR route, loader, features, scenes, ids and icon.</summary>
    public sealed class BuildProfile
    {
        public CompanionProduct Product { get; }
        public CompanionDevice Device { get; }
        public XrRoute Route { get; }
        public IReadOnlyList<string> Loaders { get; }
        public IReadOnlyList<string> FeatureSets { get; }
        public IReadOnlyList<string> Features { get; }
        public IReadOnlyList<VendorPackage> Packages { get; }
        public IReadOnlyList<FeatureSetting> FeatureSettings { get; }
        public string Notes { get; }
        /// <summary>The eye buffers this build sets on the URP asset for the build (RenderConfigurator), or null for the asset's own.</summary>
        public RenderQuality? Render { get; }

        public BuildProfile(CompanionProduct product, CompanionDevice device, XrRoute route, IEnumerable<string> loaders,
                            IEnumerable<string> featureSets, IEnumerable<string> features, IEnumerable<VendorPackage> packages,
                            string notes, IEnumerable<FeatureSetting> featureSettings = null, RenderQuality? render = null)
        {
            Render = render;
            Product = product;
            Device = device;
            Route = route;
            Loaders = (loaders ?? Enumerable.Empty<string>()).ToArray();
            FeatureSets = (featureSets ?? Enumerable.Empty<string>()).ToArray();
            Features = (features ?? Enumerable.Empty<string>()).ToArray();
            Packages = (packages ?? Enumerable.Empty<VendorPackage>()).ToArray();
            FeatureSettings = (featureSettings ?? Enumerable.Empty<FeatureSetting>()).ToArray();
            Notes = notes ?? string.Empty;
        }

        public string ProductId => DeviceCatalog.ProductId(Product);
        public string DeviceId => DeviceCatalog.DeviceId(Device);
        public string Id => ProductId + "/" + DeviceId;
        public DeviceTraits Traits => DeviceCatalog.Traits(Device);
        public bool UsesOpenXR => Route == XrRoute.MetaOpenXR || Route == XrRoute.AndroidXR || Route == XrRoute.KhronosOpenXR;

        /// <summary>Provisional app id, one per product, so a Unity build installs beside today's apps.</summary>
        public string ApplicationId => "com.companionintelligence." + ProductId + ".unity";

        /// <summary>
        /// The name under the icon. Each product's builds are "Scan Unity", "Avatar Unity" or "Compass Unity", so they
        /// can be told from that product's other apps on a device, and Scan's macOS build, which only shows the server's
        /// sessions, is "Scan Sessions".
        /// </summary>
        public string ProductName =>
            IsSessionViewer ? "Scan Sessions"
            : Product == CompanionProduct.Scan ? "Scan Unity"
            : Product == CompanionProduct.Avatar ? "Avatar Unity"
            : Product == CompanionProduct.Compass ? "Compass Unity"
            : DeviceCatalog.ProductName(Product);

        bool IsSessionViewer => Product == CompanionProduct.Scan && Device == CompanionDevice.MacOS;

        public BuildTarget Target
        {
            get
            {
                switch (Device)
                {
                    case CompanionDevice.IPhone: return BuildTarget.iOS;
                    case CompanionDevice.MacOS: return BuildTarget.StandaloneOSX;
                    default: return BuildTarget.Android;
                }
            }
        }

        public BuildTargetGroup Group => BuildPipeline.GetBuildTargetGroup(Target);
        public NamedBuildTarget NamedTarget => NamedBuildTarget.FromBuildTargetGroup(Group);

        /// <summary>The command-line name of the build target, as <c>-buildTarget</c> takes it.</summary>
        public string BuildTargetArgument => Target == BuildTarget.iOS ? "iOS" : Target == BuildTarget.StandaloneOSX ? "StandaloneOSX" : "Android";

        public string[] Defines => new[] { DeviceCatalog.ProductDefine(Product), DeviceCatalog.DeviceDefine(Device) };

        public string IconPath => "Assets/Build/Icons/" + (IsSessionViewer ? "scan-sessions" : ProductId) + ".png";

        /// <summary>companion-scan-quest3.apk, companion-avatar-ios (an Xcode project), companion-compass-macos.app.</summary>
        public string ArtifactName
        {
            get
            {
                string stem = "companion-" + ProductId + "-" + DeviceId;
                switch (Target)
                {
                    case BuildTarget.Android: return stem + ".apk";
                    case BuildTarget.StandaloneOSX: return stem + ".app";
                    default: return stem;
                }
            }
        }

        /// <summary>The product's own scenes when its app folder lists them, else the core session's minimal scene.</summary>
        public string[] Scenes(string projectRoot)
        {
            string list = Path.Combine(projectRoot, BuildMatrix.ProductSceneListPath(Product));
            if (File.Exists(list))
            {
                var scenes = File.ReadAllLines(list)
                    .Select(l => l.Trim())
                    .Where(l => l.Length > 0 && !l.StartsWith("#", StringComparison.Ordinal))
                    .ToArray();
                if (scenes.Length > 0) return scenes;
            }
            return new[] { BuildMatrix.MinimalScenePath(Product) };
        }

        public override string ToString() => Id + " (" + Route + ")";
    }
}

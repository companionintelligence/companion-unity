using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEditor.XR.OpenXR;
using UnityEditor.XR.OpenXR.Features;
using UnityEngine;
using UnityEngine.XR.Management;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features;

namespace Companion.Build
{
    /// <summary>
    /// Sets XR Plug-in Management and OpenXR up for one build: the profile's loader (and no other) for its build
    /// target, its OpenXR feature groups, and exactly its OpenXR features. Hidden OpenXR features (the vendor
    /// packages' life-cycle helpers) manage their own state and are left alone.
    /// </summary>
    public static class XrConfigurator
    {
        const string GeneralSettingsPath = "Assets/XR/XRGeneralSettingsPerBuildTarget.asset";
        const string LoadersFolder = "Assets/XR/Loaders";
        internal const string PicoSettingsKey = "Unity.XR.PXR.Settings";

        // AssignLoader creates the vendor asset, but batch mode can leave it unregistered.
        // PXR's build processor reads the config object before it adds the runtime settings.
        internal static bool RegisterPicoSettings()
        {
            if (EditorBuildSettings.TryGetConfigObject(PicoSettingsKey, out ScriptableObject current) && current != null)
                return false;
            const string path = "Assets/XR/Settings/PXR_Settings.asset";
            var settings = AssetDatabase.LoadAssetAtPath<ScriptableObject>(path);
            if (settings == null)
            {
                var type = TypeCache.GetTypesDerivedFrom<ScriptableObject>()
                    .Single(t => t.FullName == "Unity.XR.PXR.PXR_Settings");
                settings = ScriptableObject.CreateInstance(type);
                AssetDatabase.CreateAsset(settings, path);
            }
            EditorBuildSettings.AddConfigObject(PicoSettingsKey, settings, true);
            return true;
        }

        public static XRGeneralSettingsPerBuildTarget EnsureGeneralSettings()
        {
            if (EditorBuildSettings.TryGetConfigObject(XRGeneralSettings.settingsKey, out XRGeneralSettingsPerBuildTarget existing) && existing != null)
                return existing;
            var guid = AssetDatabase.FindAssets("t:XRGeneralSettingsPerBuildTarget").FirstOrDefault();
            XRGeneralSettingsPerBuildTarget perTarget = guid != null
                ? AssetDatabase.LoadAssetAtPath<XRGeneralSettingsPerBuildTarget>(AssetDatabase.GUIDToAssetPath(guid))
                : null;
            if (perTarget == null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(GeneralSettingsPath));
                perTarget = ScriptableObject.CreateInstance<XRGeneralSettingsPerBuildTarget>();
                AssetDatabase.CreateAsset(perTarget, GeneralSettingsPath);
            }
            EditorBuildSettings.AddConfigObject(XRGeneralSettings.settingsKey, perTarget, true);
            return perTarget;
        }

        public static XRManagerSettings EnsureManager(BuildTargetGroup group)
        {
            var perTarget = EnsureGeneralSettings();
            if (!perTarget.HasSettingsForBuildTarget(group)) perTarget.CreateDefaultSettingsForBuildTarget(group);
            if (!perTarget.HasManagerSettingsForBuildTarget(group)) perTarget.CreateDefaultManagerSettingsForBuildTarget(group);
            return perTarget.ManagerSettingsForBuildTarget(group);
        }

        /// <summary>Applies the profile's XR set-up. Returns what it did, for the build log.</summary>
        public static string Apply(BuildProfile profile)
        {
            var log = new StringBuilder();
            var group = profile.Group;
            var manager = EnsureManager(group);
            var general = EnsureGeneralSettings().SettingsForBuildTarget(group);
            general.InitManagerOnStart = profile.Loaders.Count > 0;
            EditorUtility.SetDirty(general);

            SetLoaders(manager, group, profile.Loaders, log);
            if (profile.Route == XrRoute.ARKit) SetArkitRequirement(profile, log);

            if (profile.UsesOpenXR) ConfigureOpenXR(profile, group, log);
            AssetDatabase.SaveAssets();
            return log.ToString();
        }

        /// <summary>Configures Standalone OpenXR for Meta XR Simulator Play Mode without changing Android device builds.</summary>
        public static string ApplyMetaXrSimulator() =>
            ApplySimulatorProfile(BuildMatrix.MetaXrSimulator(Companion.Core.Devices.CompanionProduct.Avatar));

        /// <summary>
        /// <see cref="ApplyMetaXrSimulator"/> and the features that read the simulator's room for Scan: Meta's session, planes,
        /// bounding boxes, mesh and raycasts, and the Editor-only room feature that Unity's Meta providers need there
        /// (<see cref="BuildMatrix.SimulatorRoomFeatureId"/>). When the Meta XR Core SDK is installed it also switches on
        /// Meta's own OpenXR feature, which XR Operator's tools need (see <see cref="SimulatorRoomProfile"/>). Safe to run
        /// again, and after <see cref="ApplyMetaXrSimulator"/>, which switches them off. Like it, this changes tracked
        /// settings: do it in a scratch worktree (tools/quest/README.md).
        /// </summary>
        public static string ApplyMetaXrSimulatorRoom() => ApplySimulatorProfile(SimulatorRoomProfile(IsFeatureInstalled));

        /// <summary>
        /// The room profile, with Meta's own OpenXR feature (<see cref="BuildMatrix.MetaXrFeature"/>) when
        /// <paramref name="featureInstalled"/> says the Core SDK offers it: XR Operator registers no tool while it is off.
        /// Without the SDK the profile is the same without it, and nothing stops.
        /// </summary>
        internal static BuildProfile SimulatorRoomProfile(Func<string, bool> featureInstalled) =>
            BuildMatrix.MetaXrSimulatorRoom(Companion.Core.Devices.CompanionProduct.Scan, featureInstalled(BuildMatrix.MetaXrFeature));

        static bool IsFeatureInstalled(string featureId)
        {
            FeatureHelpers.RefreshFeatures(BuildTargetGroup.Standalone);
            return FeatureHelpers.GetFeatureWithIdForBuildTarget(BuildTargetGroup.Standalone, featureId) != null;
        }

        static string ApplySimulatorProfile(BuildProfile profile)
        {
            var log = Apply(profile);
            var issues = ValidationIssues(profile.Group, applyAutomaticFixes: true, out int errors);
            if (errors > 0) throw new InvalidOperationException("Meta XR Simulator OpenXR validation failed: " + string.Join("; ", issues));
            return log + string.Join("; ", issues);
        }

        /// <summary>
        /// ARKit required for the products that cannot work without it, optional for the rest
        /// (<see cref="IosProject.RequiresArkit"/>). The ARKit package's own post-build step writes "arkit" into Info.plist's
        /// UIRequiredDeviceCapabilities from this, so the App Store offers Scan only to devices with ARKit. Until 2026-12-02 the
        /// project's one setting (Required) stood for all three apps, and that step never ran (see
        /// <see cref="IosProject.ArkitStepsCompiled"/>). The setting is in Assets/XR, which the builder puts back after the build
        /// (<see cref="SettingsSnapshot.Covers"/>).
        /// </summary>
        internal static void SetArkitRequirement(BuildProfile profile, StringBuilder log)
        {
            var arkit = UnityEditor.XR.ARKit.ARKitSettings.GetOrCreateSettings();
            var wanted = IosProject.RequiresArkit(profile.Product)
                ? UnityEditor.XR.ARKit.ARKitSettings.Requirement.Required
                : UnityEditor.XR.ARKit.ARKitSettings.Requirement.Optional;
            if (arkit.requirement != wanted)
            {
                arkit.requirement = wanted;
                EditorUtility.SetDirty(arkit);
            }
            log.Append("ARKit ").Append(wanted).Append("; ");
        }

        /// <summary>Makes <paramref name="loaderTypes"/>, in order, the only loaders of the group.</summary>
        static void SetLoaders(XRManagerSettings manager, BuildTargetGroup group, IReadOnlyList<string> loaderTypes, StringBuilder log)
        {
            foreach (var loader in manager.activeLoaders.ToList())
            {
                if (loader == null) continue;
                string typeName = loader.GetType().FullName;
                if (loaderTypes.Contains(typeName)) continue;
                if (!XRPackageMetadataStore.RemoveLoader(manager, typeName, group)) manager.TryRemoveLoader(loader);
                log.Append("removed loader ").Append(typeName).Append("; ");
            }

            foreach (var typeName in loaderTypes)
            {
                if (manager.activeLoaders.Any(l => l != null && l.GetType().FullName == typeName)) continue;
                bool assigned = XRPackageMetadataStore.AssignLoader(manager, typeName, group);
                if (!assigned || !manager.activeLoaders.Any(l => l != null && l.GetType().FullName == typeName))
                {
                    // The package metadata is not always ready in batch mode: add the loader asset directly.
                    var loader = FindOrCreateLoader(typeName);
                    if (loader == null || !manager.TryAddLoader(loader))
                        throw new InvalidOperationException("Could not assign the XR loader " + typeName + " for " + group + ".");
                }
                log.Append("loader ").Append(typeName).Append("; ");
            }
            EditorUtility.SetDirty(manager);

            var active = manager.activeLoaders.Where(l => l != null).Select(l => l.GetType().FullName).ToArray();
            if (!active.SequenceEqual(loaderTypes))
                throw new InvalidOperationException("XR loaders for " + group + " are [" + string.Join(", ", active) +
                                                    "], expected [" + string.Join(", ", loaderTypes) + "].");
        }

        static XRLoader FindOrCreateLoader(string typeName)
        {
            var type = TypeCache.GetTypesDerivedFrom<XRLoader>().FirstOrDefault(t => t.FullName == typeName);
            if (type == null) throw new InvalidOperationException("The XR loader type " + typeName + " is not in the project. Is its package installed?");
            foreach (var guid in AssetDatabase.FindAssets("t:" + type.Name))
            {
                var asset = AssetDatabase.LoadAssetAtPath(AssetDatabase.GUIDToAssetPath(guid), type) as XRLoader;
                if (asset != null) return asset;
            }
            Directory.CreateDirectory(LoadersFolder);
            var loader = (XRLoader)ScriptableObject.CreateInstance(type);
            AssetDatabase.CreateAsset(loader, LoadersFolder + "/" + type.Name + ".asset");
            return loader;
        }

        /// <summary>
        /// The stereo mode of a group's OpenXR settings: single pass instanced, except for Standalone, which only the
        /// editor's Meta XR Simulator uses (no standalone build has XR). There, on macOS, single pass instanced does not
        /// draw what uses a built-in-pipeline shader, so no panels (UI/Default) and no hand rays (Sprites/Default) show,
        /// while URP materials such as the avatar's draw. Multi pass draws both.
        /// </summary>
        internal static OpenXRSettings.RenderMode RenderModeFor(BuildTargetGroup group) =>
            group == BuildTargetGroup.Standalone ? OpenXRSettings.RenderMode.MultiPass : OpenXRSettings.RenderMode.SinglePassInstanced;

        static void ConfigureOpenXR(BuildProfile profile, BuildTargetGroup group, StringBuilder log)
        {
            FeatureHelpers.RefreshFeatures(group);
            var settings = OpenXRSettings.GetSettingsForBuildTargetGroup(group);
            if (settings == null) throw new InvalidOperationException("No OpenXR settings for " + group + ".");
            settings.renderMode = RenderModeFor(group);

            // Feature groups first: they switch on their required features (and hidden helpers).
            OpenXRFeatureSetManager.InitializeFeatureSets();
            var sets = OpenXRFeatureSetManager.FeatureSetsForBuildTarget(group) ?? new List<OpenXRFeatureSetManager.FeatureSet>();
            foreach (var set in sets)
            {
                bool wanted = profile.FeatureSets.Contains(set.featureSetId);
                if (set.isEnabled != wanted)
                {
                    set.isEnabled = wanted;
                    log.Append(wanted ? "feature group on: " : "feature group off: ").Append(set.featureSetId).Append("; ");
                }
            }
            foreach (var id in profile.FeatureSets)
            {
                if (!sets.Any(s => s.featureSetId == id))
                    throw new InvalidOperationException("OpenXR feature group " + id + " is not installed for " + group + ".");
            }
            OpenXRFeatureSetManager.SetFeaturesFromEnabledFeatureSets(group);

            // Then exactly the profile's visible features.
            int on = 0, off = 0;
            var found = new HashSet<string>();
            foreach (var feature in settings.GetFeatures())
            {
                if (feature == null) continue;
                var attribute = FeatureAttribute(feature);
                if (attribute == null || attribute.Hidden) continue;
                string id = attribute.FeatureId;
                bool wanted = profile.Features.Contains(id);
                if (wanted) found.Add(id);
                if (feature.enabled == wanted) continue;
                feature.enabled = wanted;
                EditorUtility.SetDirty(feature);
                if (wanted) on++; else off++;
            }
            var missing = profile.Features.Where(id => !found.Contains(id)).ToArray();
            if (missing.Length > 0)
                throw new InvalidOperationException("OpenXR features not installed for " + group + ": " + string.Join(", ", missing));

            ConfigureMetaQuest(settings, profile, log);
            foreach (var setting in profile.FeatureSettings)
            {
                var feature = settings.GetFeatures().FirstOrDefault(f => f != null && FeatureAttribute(f)?.FeatureId == setting.FeatureId);
                if (feature == null) throw new InvalidOperationException("OpenXR feature " + setting.FeatureId + " is not installed for " + group + ".");
                if (setting.IsEnum) SetEnum(feature, setting.Member, setting.EnumValue);
                else SetBool(feature, setting.Member, setting.Value);
                log.Append(setting).Append("; ");
            }
            EditorUtility.SetDirty(settings);
            log.Append("OpenXR features: ").Append(string.Join(", ", profile.Features)).Append(" (").Append(on).Append(" switched on, ")
               .Append(off).Append(" off); ");
        }

        /// <summary>Quest build: target Quest 3 and 3S, keep the INTERNET permission the apps need.</summary>
        static void ConfigureMetaQuest(OpenXRSettings settings, BuildProfile profile, StringBuilder log)
        {
            var quest = settings.GetFeature<UnityEngine.XR.OpenXR.Features.MetaQuestSupport.MetaQuestFeature>();
            if (quest == null || !quest.enabled) return;
            quest.ForceRemoveInternetPermission = false;
            EditorUtility.SetDirty(quest);
        }

        /// <summary>Sets a bool property (or field) of a feature by name; reflection keeps vendor assemblies optional.</summary>
        static void SetBool(OpenXRFeature feature, string member, bool value)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            var property = feature.GetType().GetProperty(member, flags);
            if (property != null && property.CanWrite && property.PropertyType == typeof(bool)) property.SetValue(feature, value);
            else
            {
                var field = feature.GetType().GetField(member, flags);
                if (field == null || field.FieldType != typeof(bool))
                    throw new InvalidOperationException(feature.GetType().Name + " has no bool " + member + ".");
                field.SetValue(feature, value);
            }
            EditorUtility.SetDirty(feature);
        }

        /// <summary>
        /// Sets an enum property (or field) of a feature to the value named <paramref name="valueName"/> of its enum type,
        /// by reflection, as <see cref="SetBool"/> does. A private serialized field is written directly, which a public
        /// setter that refuses changes while OpenXR runs (Meta's planeProviderType) would block.
        /// </summary>
        static void SetEnum(OpenXRFeature feature, string member, string valueName)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            Type type = feature.GetType();
            FieldInfo field = null;
            for (Type t = type; t != null && field == null; t = t.BaseType) field = t.GetField(member, flags);
            if (field != null && field.FieldType.IsEnum)
            {
                field.SetValue(feature, EnumValue(field.FieldType, valueName, feature, member));
            }
            else
            {
                var property = type.GetProperty(member, flags);
                if (property == null || !property.CanWrite || !property.PropertyType.IsEnum)
                    throw new InvalidOperationException(type.Name + " has no enum " + member + ".");
                property.SetValue(feature, EnumValue(property.PropertyType, valueName, feature, member));
            }
            EditorUtility.SetDirty(feature);
        }

        /// <summary>The value of <paramref name="enumType"/> named <paramref name="valueName"/>; throws, naming the choices, for an unknown name.</summary>
        internal static object EnumValue(Type enumType, string valueName, UnityEngine.Object owner = null, string member = null)
        {
            if (!Enum.GetNames(enumType).Contains(valueName))
                throw new InvalidOperationException((owner != null ? owner.GetType().Name + "." + member + ": " : "") + valueName + " is not a " +
                                                    enumType.Name + " (one of " + string.Join(", ", Enum.GetNames(enumType)) + ").");
            return Enum.Parse(enumType, valueName);
        }

        static OpenXRFeatureAttribute FeatureAttribute(OpenXRFeature feature) =>
            feature.GetType().GetCustomAttribute<OpenXRFeatureAttribute>(true);

        /// <summary>The OpenXR project-validation issues for the group, as "error:" or "warning:" lines.</summary>
        public static List<string> ValidationIssues(BuildTargetGroup group, bool applyAutomaticFixes, out int errors)
        {
            var lines = new List<string>();
            errors = 0;
            var issues = new List<OpenXRFeature.ValidationRule>();
            OpenXRProjectValidation.GetCurrentValidationIssues(issues, group);
            if (applyAutomaticFixes && issues.Any(i => i.fixIt != null && i.fixItAutomatic))
            {
                foreach (var issue in issues.Where(i => i.fixIt != null && i.fixItAutomatic))
                {
                    try
                    {
                        issue.fixIt();
                        lines.Add("fixed: " + issue.message);
                    }
                    catch (Exception e)
                    {
                        lines.Add("fix failed: " + issue.message + " (" + e.Message + ")");
                    }
                }
                AssetDatabase.SaveAssets();
                issues.Clear();
                OpenXRProjectValidation.GetCurrentValidationIssues(issues, group);
            }
            foreach (var issue in issues)
            {
                if (issue.error) errors++;
                lines.Add((issue.error ? "error: " : "warning: ") + issue.message);
            }
            return lines;
        }
    }
}

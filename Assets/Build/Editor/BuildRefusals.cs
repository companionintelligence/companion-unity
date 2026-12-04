using System;
using System.Linq;

namespace Companion.Build
{
    /// <summary>Builds the builder will not start, because they cannot succeed.</summary>
    internal static class BuildRefusals
    {
        /// <summary>
        /// The PICO Integration SDK commit that Unity 6000.6 cannot compile: it calls Object.GetInstanceID, an error
        /// there. A later pin of <see cref="BuildMatrix.PicoIntegrationSdk"/> lifts the refusal.
        /// </summary>
        public const string PicoSdkWithoutUnity66 = "e0740bf309b26a0b9adae33c506514569bfe5d38";

        /// <summary>Why <paramref name="profile"/> cannot be built on <paramref name="unityVersion"/>; null when it can.</summary>
        public static string For(BuildProfile profile, string unityVersion)
        {
            bool brokenPico = profile.Packages.Any(p => p.Name == BuildMatrix.PicoIntegrationSdk.Name &&
                                                        p.Source.EndsWith("#" + PicoSdkWithoutUnity66, StringComparison.Ordinal));
            if (!brokenPico || !UnityAtLeast(unityVersion, 6000, 6)) return null;
            return profile.Id + " cannot be built on Unity " + unityVersion + ": PICO's Integration SDK 3.4.0 (commit " +
                   PicoSdkWithoutUnity66.Substring(0, 7) + ") calls Object.GetInstanceID, a compile error since Unity 6000.6, " +
                   "and its licence forbids patching it. Unset " + BuildMatrix.PicoRouteVariable + " to build with the Khronos loader.";
        }

        public static bool UnityAtLeast(string version, int major, int minor)
        {
            var parts = (version ?? string.Empty).Split('.');
            return parts.Length >= 2 && int.TryParse(parts[0], out int a) && int.TryParse(parts[1], out int b) &&
                   (a > major || (a == major && b >= minor));
        }
    }
}

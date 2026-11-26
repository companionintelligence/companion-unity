using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Companion.Core.Devices;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Compilation;
using UnityEngine;

namespace Companion.Build
{
    /// <summary>
    /// Keeps a package that only one product uses out of the other products' players. Today that is uLipSync, the
    /// avatar's lip sync: its runtime uses Unity's Microphone class, and an app whose binary references the microphone
    /// must carry a microphone purpose string on iOS and macOS. The avatar's own assemblies that use uLipSync or the
    /// microphone are constrained to avatar builds (<c>UNITY_EDITOR || COMPANION_PRODUCT_AVATAR</c>), so in Scan and
    /// Compass players nothing references uLipSync any more, and this filter leaves it out.
    /// <para>An assembly still referenced by another assembly in the same player is kept, with a warning: dropping it
    /// would leave the player unable to load the one that uses it.</para>
    /// </summary>
    public sealed class ProductAssemblyFilter : IFilterBuildAssemblies
    {
        /// <summary>Player assemblies that ship only in one product's builds.</summary>
        public static readonly IReadOnlyDictionary<string, CompanionProduct> ProductOnly = new Dictionary<string, CompanionProduct>
        {
            { "uLipSync.Runtime", CompanionProduct.Avatar },
        };

        public int callbackOrder => 100;

        public string[] OnFilterAssemblies(BuildOptions buildOptions, string[] assemblies)
        {
            var profile = BuildContext.Current;
            if (profile == null) return assemblies;
            var references = ReferenceMap();
            var kept = Filter(assemblies, profile.Product, name => references.TryGetValue(name, out var refs) ? refs : Enumerable.Empty<string>(),
                              out var removed, out var warnings);
            foreach (var warning in warnings) Debug.LogWarning("[Companion.Build] " + warning);
            if (removed.Count > 0)
                Debug.Log("[Companion.Build] Left out of the " + profile.ProductName + " player: " + string.Join(", ", removed));
            return kept;
        }

        /// <summary>
        /// The assemblies to keep for <paramref name="product"/>. <paramref name="referencesOf"/> gives the assemblies an
        /// assembly references, by name.
        /// </summary>
        public static string[] Filter(string[] assemblies, CompanionProduct product, Func<string, IEnumerable<string>> referencesOf,
                                      out List<string> removed, out List<string> warnings)
        {
            removed = new List<string>();
            warnings = new List<string>();
            var names = new HashSet<string>(assemblies.Select(Path.GetFileNameWithoutExtension), StringComparer.Ordinal);
            var drop = new HashSet<string>(ProductOnly.Where(p => p.Value != product && names.Contains(p.Key)).Select(p => p.Key), StringComparer.Ordinal);
            foreach (var user in names.Where(n => !drop.Contains(n)).ToList())
            {
                foreach (var used in referencesOf(user) ?? Enumerable.Empty<string>())
                {
                    if (!drop.Remove(used)) continue;
                    warnings.Add(used + " stays in the " + DeviceCatalog.ProductName(product) + " player: " + user + " references it. " +
                                 "Constrain " + user + " to its product's builds to keep " + used + " out.");
                }
            }
            removed.AddRange(drop.OrderBy(n => n, StringComparer.Ordinal));
            return assemblies.Where(a => !drop.Contains(Path.GetFileNameWithoutExtension(a))).ToArray();
        }

        /// <summary>Every compiled assembly's references, from the Editor's set, which includes every product's code.</summary>
        static Dictionary<string, string[]> ReferenceMap()
        {
            var map = new Dictionary<string, string[]>(StringComparer.Ordinal);
            foreach (var type in new[] { AssembliesType.Editor, AssembliesType.PlayerWithoutTestAssemblies })
            {
                foreach (var assembly in CompilationPipeline.GetAssemblies(type))
                {
                    var refs = assembly.assemblyReferences.Select(r => r.name).ToArray();
                    map[assembly.name] = map.TryGetValue(assembly.name, out var known) ? known.Union(refs).ToArray() : refs;
                }
            }
            return map;
        }
    }
}

using System;
using System.Collections.Generic;

namespace Companion.AI
{
    /// <summary>
    /// The face blend shapes the avatar rig drives: the 15 Oculus visemes (the Ready Player Me and Meta naming that the
    /// CI Companion model carries), the amplitude fallback's mouth shape, and the blink shapes. Engine-free, so a test can
    /// check a model file against it without importing the model.
    /// </summary>
    public static class Visemes
    {
        public const string MouthOpen = "mouthOpen";
        public const string JawOpen = "jawOpen";
        public const string BlinkLeft = "eyeBlinkLeft";
        public const string BlinkRight = "eyeBlinkRight";

        /// <summary>The 15 Oculus visemes, in Meta's order.</summary>
        public static readonly IReadOnlyList<string> Oculus = new[]
        {
            "viseme_sil", "viseme_PP", "viseme_FF", "viseme_TH", "viseme_DD", "viseme_kk", "viseme_CH", "viseme_SS",
            "viseme_nn", "viseme_RR", "viseme_aa", "viseme_E", "viseme_I", "viseme_O", "viseme_U",
        };

        /// <summary>
        /// uLipSync's default profile phonemes (A, I, U, E, O, S) and the viseme each drives. uLipSync applies weight =
        /// ratio * maxWeight * volume * 100, so the rig keeps maxWeight at or below 1 to stay within the shapes' 0 to 100%.
        /// </summary>
        public static readonly IReadOnlyList<KeyValuePair<string, string>> PhonemeMap = new[]
        {
            new KeyValuePair<string, string>("A", "viseme_aa"),
            new KeyValuePair<string, string>("I", "viseme_I"),
            new KeyValuePair<string, string>("U", "viseme_U"),
            new KeyValuePair<string, string>("E", "viseme_E"),
            new KeyValuePair<string, string>("O", "viseme_O"),
            new KeyValuePair<string, string>("S", "viseme_SS"),
        };

        private static readonly Dictionary<string, string[]> ShapeNames = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["viseme_aa"] = new[] { "viseme_aa", "A", "aa", "vrc.v_aa", "vrc.v_a" },
            ["viseme_I"] = new[] { "viseme_I", "I", "ih", "vrc.v_ih" },
            ["viseme_U"] = new[] { "viseme_U", "U", "ou", "vrc.v_ou" },
            ["viseme_E"] = new[] { "viseme_E", "E", "eh", "vrc.v_e" },
            ["viseme_O"] = new[] { "viseme_O", "O", "oh", "vrc.v_oh" },
            ["viseme_SS"] = new[] { "viseme_SS", "SS", "S", "vrc.v_ss", "vrc.v_s" },
            [MouthOpen] = new[] { MouthOpen, JawOpen, "A", "aa", "viseme_aa", "vrc.v_aa", "vrc.v_a" },
            [JawOpen] = new[] { JawOpen, MouthOpen, "A", "aa", "viseme_aa", "vrc.v_aa", "vrc.v_a" },
            [BlinkLeft] = new[] { BlinkLeft, "BlinkLeft", "Blink_L", "EyeBlinkLeft", "Fcl_EYE_Close_L", "Blink", "Fcl_EYE_Close" },
            [BlinkRight] = new[] { BlinkRight, "BlinkRight", "Blink_R", "EyeBlinkRight", "Fcl_EYE_Close_R", "Blink", "Fcl_EYE_Close" },
        };

        /// <summary>Resolves canonical face channels against Oculus, Ready Player Me, VRM and common VRChat names.</summary>
        public static int FindShapeIndex(IReadOnlyList<string> shapeNames, string channel)
        {
            if (shapeNames == null || string.IsNullOrEmpty(channel)) return -1;
            if (!ShapeNames.TryGetValue(channel, out var aliases)) aliases = new[] { channel };
            foreach (var alias in aliases)
                for (int i = 0; i < shapeNames.Count; i++)
                    if (string.Equals(shapeNames[i], alias, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        /// <summary>The blend shapes lip sync binds to; a face mesh should carry all of them.</summary>
        public static IEnumerable<string> LipSyncShapes
        {
            get { foreach (var pair in PhonemeMap) yield return pair.Value; }
        }

        /// <summary>
        /// The mesh lip sync should drive, by name and shape count: one whose name contains "head" or "face" (not "eye"),
        /// else the one with the most blend shapes. Rigs that split eyes or teeth into meshes of their own often give them
        /// the same shapes, and driving those would not move the mouth.
        /// </summary>
        public static int PickFaceMesh(IReadOnlyList<KeyValuePair<string, int>> meshes)
        {
            if (meshes == null) return -1;
            int best = -1, bestCount = 0, named = -1;
            for (int i = 0; i < meshes.Count; i++)
            {
                int count = meshes[i].Value;
                if (count <= 0) continue;
                string name = (meshes[i].Key ?? string.Empty).ToLowerInvariant();
                if (named < 0 && (name.Contains("head") || name.Contains("face")) && !name.Contains("eye")) named = i;
                if (count > bestCount) { bestCount = count; best = i; }
            }
            return named >= 0 ? named : best;
        }
    }
}

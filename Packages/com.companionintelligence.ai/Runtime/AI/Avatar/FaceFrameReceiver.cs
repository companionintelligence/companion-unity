using System;
using System.Collections.Generic;
using Companion.AI.Json;

namespace Companion.AI
{
    /// <summary>
    /// One ci.face.v1 stream per actor. The host delivers poses when their audio samples play.
    /// Each pose replaces the previous set, including an empty pose. Rejecting a frame changes nothing.
    /// </summary>
    public sealed class FaceFrameReceiver
    {
        public const int SampleRate = 24000;
        public static readonly IReadOnlyList<string> Channels = Array.AsReadOnly(new[] {
            "jawForward", "jawLeft", "jawRight", "jawOpen",
            "mouthClose", "mouthFunnel", "mouthPucker", "mouthLeft", "mouthRight",
            "mouthSmileLeft", "mouthSmileRight", "mouthFrownLeft", "mouthFrownRight",
            "mouthDimpleLeft", "mouthDimpleRight", "mouthStretchLeft", "mouthStretchRight",
            "mouthRollLower", "mouthRollUpper", "mouthShrugLower", "mouthShrugUpper",
            "mouthPressLeft", "mouthPressRight", "mouthLowerDownLeft", "mouthLowerDownRight",
            "mouthUpperUpLeft", "mouthUpperUpRight", "tongueOut",
            "eyeBlinkLeft", "eyeBlinkRight", "eyeSquintLeft", "eyeSquintRight", "eyeWideLeft", "eyeWideRight",
            "eyeLookDownLeft", "eyeLookDownRight", "eyeLookInLeft", "eyeLookInRight",
            "eyeLookOutLeft", "eyeLookOutRight", "eyeLookUpLeft", "eyeLookUpRight",
            "browDownLeft", "browDownRight", "browInnerUp", "browOuterUpLeft", "browOuterUpRight",
            "cheekPuff", "cheekSquintLeft", "cheekSquintRight", "noseSneerLeft", "noseSneerRight"
        });
        private static readonly HashSet<string> Known = new HashSet<string>(Channels, StringComparer.Ordinal);
        private readonly Dictionary<string, float> _weights = new Dictionary<string, float>(StringComparer.Ordinal);

        public int Generation { get; private set; }
        public int Sample { get; private set; }
        public bool Posing { get; private set; }
        public IReadOnlyDictionary<string, float> Weights => _weights;

        public bool TryAccept(string json) => TryAcceptFrame(JsonNode.TryParse(json, out _));

        public bool TryAcceptFrame(JsonNode root)
        {
            if (root == null || !root.IsObject || root.Count != 5 || root["schema"]?.AsString != "ci.face.v1")
                return false;
            long generation = root["generation"]?.AsLong ?? -1;
            long sample = root["sample"]?.AsLong ?? -1;
            string state = root["state"]?.AsString;
            var weights = root["weights"];
            if (generation < 1 || generation > int.MaxValue || sample < 0 || sample > int.MaxValue ||
                (state != "pose" && state != "stop") || weights == null || !weights.IsObject ||
                (state == "stop" && weights.Count != 0)) return false;

            if (generation < Generation || (generation == Generation &&
                (!Posing || sample < Sample || (sample == Sample && state == "pose")))) return false;

            foreach (var pair in weights.Members)
            {
                var number = pair.Value.AsNumber;
                if (!Known.Contains(pair.Key) || !(number >= 0 && number <= 1)) return false;
            }

            Generation = (int)generation;
            Sample = (int)sample;
            Posing = state == "pose";
            _weights.Clear();
            foreach (var pair in weights.Members) _weights[pair.Key] = (float)pair.Value.AsNumber.Value;
            return true;
        }

        /// <summary>Interrupt locally, keeping late samples from reviving this generation.</summary>
        public void Retire()
        {
            Posing = false;
            _weights.Clear();
        }

        public void ResetSession()
        {
            Retire();
            Generation = Sample = 0;
        }
    }
}

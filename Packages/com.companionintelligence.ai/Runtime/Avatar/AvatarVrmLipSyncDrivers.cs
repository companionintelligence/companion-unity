using System;
using System.Collections.Generic;
using Companion.AI;
using UnityEngine;

#if COMPANION_ULIPSYNC && COMPANION_VRM0
using VRM;
#endif

#if COMPANION_ULIPSYNC && COMPANION_VRM1
using UniVRM10;
#endif

namespace Companion.AI.Avatar
{
    /// <summary>Registers supported VRM expression proxies so body and blink controllers can bind before speech starts.</summary>
    public static class AvatarVrmLipSyncDrivers
    {
        public static void BindBlink(Transform root)
        {
            if (root == null) return;
#if COMPANION_ULIPSYNC && COMPANION_VRM0
            foreach (var proxy in root.GetComponentsInChildren<VRM.VRMBlendShapeProxy>(true))
            {
                if (proxy == null || proxy.BlendShapeAvatar == null) continue;
                var driver = proxy.GetComponent<AvatarVrm0LipSyncDriver>();
                if (driver == null) driver = proxy.gameObject.AddComponent<AvatarVrm0LipSyncDriver>();
                driver.Configure(proxy, null, 1f, 0.08f);
            }
#endif
#if COMPANION_ULIPSYNC && COMPANION_VRM1
            foreach (var instance in root.GetComponentsInChildren<UniVRM10.Vrm10Instance>(true))
            {
                if (instance == null || instance.Vrm == null || instance.Vrm.Expression == null) continue;
                var driver = instance.GetComponent<AvatarVrm1LipSyncDriver>();
                if (driver == null) driver = instance.gameObject.AddComponent<AvatarVrm1LipSyncDriver>();
                driver.Configure(instance, null, 1f, 0.08f);
            }
#endif
        }
    }

#if COMPANION_ULIPSYNC && COMPANION_VRM0
    /// <summary>Routes uLipSync phonemes through the VRM 0.x expression proxy instead of raw mesh indices.</summary>
    [DisallowMultipleComponent]
    public sealed class AvatarVrm0LipSyncDriver : uLipSync.uLipSyncBlendShape, IAvatarBlinkDriver
    {
        private VRMBlendShapeProxy _proxy;
        private BlendShapeKey _blinkKey;
        private bool _hasBlink;
        private float _blinkWeight;

        public bool HasBlink => _hasBlink;

        public bool Configure(VRMBlendShapeProxy proxy, uLipSync.Profile profile, float maxWeight, float smoothness)
        {
            _proxy = proxy;
            blendShapes.Clear();
            _hasBlink = false;
            _blinkWeight = 0f;
            if (_proxy == null || _proxy.BlendShapeAvatar == null) return false;

            var clips = _proxy.BlendShapeAvatar.Clips;
            if (profile != null)
            {
                foreach (var pair in Visemes.PhonemeMap)
                {
                    if (!profile.mfccs.Exists(data => data.name == pair.Key)) continue;
                    int index = FindVrm0Clip(clips, pair.Key);
                    if (index < 0) continue;
                    blendShapes.Add(new BlendShapeInfo { phoneme = pair.Key, index = index - 1, maxWeight = Mathf.Clamp01(maxWeight) });
                }
            }

            int blink = FindVrm0Clip(clips, "Blink");
            if (blink >= 0)
            {
                _blinkKey = clips[blink].Key;
                _hasBlink = true;
            }
            updateMethod = uLipSync.UpdateMethod.LateUpdate;
            usePhonemeBlend = true;
            smoothness = Mathf.Clamp(smoothness, 0f, 0.3f);
            return blendShapes.Count > 0;
        }

        public void SetBlink(float normalizedWeight) => _blinkWeight = Mathf.Clamp01(normalizedWeight);

        protected override void OnApplyBlendShapes()
        {
            if (_proxy == null || _proxy.BlendShapeAvatar == null) return;
            var clips = _proxy.BlendShapeAvatar.Clips;
            foreach (var shape in blendShapes)
            {
                int index = shape.index + 1;
                if (index < 0 || index >= clips.Count) continue;
                _proxy.AccumulateValue(clips[index].Key, shape.weight * shape.maxWeight * volume);
            }
            if (_hasBlink) _proxy.AccumulateValue(_blinkKey, _blinkWeight);
            _proxy.Apply();
        }

        private static int FindVrm0Clip(IList<BlendShapeClip> clips, string channel)
        {
            if (clips == null) return -1;
            string preset = channel.ToUpperInvariant() switch
            {
                "A" => "A", "I" => "I", "U" => "U", "E" => "E", "O" => "O", "BLINK" => "Blink", _ => channel
            };
            foreach (var alias in ClipAliases(channel))
                for (int i = 0; i < clips.Count; i++)
                    if (string.Equals(clips[i].Preset.ToString(), preset, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(clips[i].BlendShapeName, alias, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        private static IEnumerable<string> ClipAliases(string channel)
        {
            switch (channel.ToUpperInvariant())
            {
                case "A": yield return "A"; yield return "aa"; yield return "viseme_aa"; break;
                case "I": yield return "I"; yield return "ih"; yield return "viseme_I"; break;
                case "U": yield return "U"; yield return "ou"; yield return "viseme_U"; break;
                case "E": yield return "E"; yield return "ee"; yield return "viseme_E"; break;
                case "O": yield return "O"; yield return "oh"; yield return "viseme_O"; break;
                case "S": yield return "S"; yield return "SS"; yield return "viseme_SS"; break;
                case "BLINK": yield return "Blink"; yield return "Blink_L"; yield return "Blink_R"; yield return "eyeBlinkLeft"; break;
            }
        }
    }
#endif

#if COMPANION_ULIPSYNC && COMPANION_VRM1
    /// <summary>Routes uLipSync phonemes through the VRM 1.0 expression system.</summary>
    [DisallowMultipleComponent]
    public sealed class AvatarVrm1LipSyncDriver : uLipSync.uLipSyncBlendShape, IAvatarBlinkDriver
    {
        private Vrm10Instance _instance;
        private readonly Dictionary<string, ExpressionKey> _phonemeKeys = new Dictionary<string, ExpressionKey>(StringComparer.OrdinalIgnoreCase);
        private ExpressionKey _blinkKey;
        private bool _hasBlink;
        private float _blinkWeight;

        public bool HasBlink => _hasBlink;

        public bool Configure(Vrm10Instance instance, uLipSync.Profile profile, float maxWeight, float smoothness)
        {
            _instance = instance;
            _phonemeKeys.Clear();
            blendShapes.Clear();
            _hasBlink = false;
            _blinkWeight = 0f;
            if (_instance == null || _instance.Vrm == null || _instance.Vrm.Expression == null) return false;

            var clips = _instance.Vrm.Expression.Clips;
            if (profile != null)
            {
                foreach (var pair in Visemes.PhonemeMap)
                {
                    if (!profile.mfccs.Exists(data => data.name == pair.Key)) continue;
                    string preset = pair.Key.ToUpperInvariant() switch
                    {
                        "A" => "aa", "I" => "ih", "U" => "ou", "E" => "ee", "O" => "oh", _ => pair.Key
                    };
                    foreach (var clip in clips)
                    {
                        if (!string.Equals(clip.Preset.ToString(), preset, StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(clip.Clip.name, pair.Value, StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(clip.Clip.name, pair.Key, StringComparison.OrdinalIgnoreCase)) continue;
                        _phonemeKeys[pair.Key] = new ExpressionKey(clip.Preset, clip.Clip.name);
                        blendShapes.Add(new BlendShapeInfo { phoneme = pair.Key, maxWeight = Mathf.Clamp01(maxWeight) });
                        break;
                    }
                }
            }

            foreach (var clip in clips)
            {
                if (!string.Equals(clip.Preset.ToString(), "blink", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(clip.Clip.name, "Blink", StringComparison.OrdinalIgnoreCase)) continue;
                _blinkKey = new ExpressionKey(clip.Preset, clip.Clip.name);
                _hasBlink = true;
                break;
            }

            updateMethod = uLipSync.UpdateMethod.LateUpdate;
            usePhonemeBlend = true;
            smoothness = Mathf.Clamp(smoothness, 0f, 0.3f);
            return blendShapes.Count > 0;
        }

        public void SetBlink(float normalizedWeight) => _blinkWeight = Mathf.Clamp01(normalizedWeight);

        protected override void OnApplyBlendShapes()
        {
            if (_instance == null || _instance.Vrm == null || _instance.Vrm.Expression == null) return;
            foreach (var shape in blendShapes)
                if (_phonemeKeys.TryGetValue(shape.phoneme, out var key))
                    _instance.Runtime.Expression.SetWeight(key, shape.weight * shape.maxWeight * volume);
            if (_hasBlink) _instance.Runtime.Expression.SetWeight(_blinkKey, _blinkWeight);
        }
    }
#endif
}

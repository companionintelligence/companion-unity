using System;
using System.Collections.Generic;
using UnityEngine;

namespace Companion.AI.Avatar
{
    /// <summary>Named facial controls for one AvatarRig. Deliver due frames on Unity's main thread.</summary>
    public sealed class AvatarFacePlayer
    {
        private sealed class Channel
        {
            public string Name;
            public int Index;
            public float Full, Baseline, Written;
            public bool Held, Blink, Mouth;
        }

        private readonly FaceFrameReceiver _stream = new FaceFrameReceiver();
        private readonly List<Channel> _bound = new List<Channel>();
        private SkinnedMeshRenderer _face;
        private Mesh _mesh;
        private AvatarLipSync _lips;
        private bool _local;
        public int BoundChannels => _bound.Count;

        internal void Bind(SkinnedMeshRenderer face, AvatarLipSync lips)
        {
            _lips = lips;
            Mesh mesh = face ? face.sharedMesh : null;
            if (_face == face && _mesh == mesh) return;
            Stop();
            _face = face;
            _mesh = mesh;
            _bound.Clear();
            if (!_mesh) return;

            var names = new string[mesh.blendShapeCount];
            for (int i = 0; i < names.Length; ++i) names[i] = mesh.GetBlendShapeName(i);
            foreach (var name in FaceFrameReceiver.Channels)
            {
                int index = Match(names, name);
                if (index < 0) continue;
                _bound.Add(new Channel {
                    Name = name, Index = index, Full = 100f * AvatarLipSync.PercentScale(mesh, index),
                    Blink = name == "eyeBlinkLeft" || name == "eyeBlinkRight",
                    Mouth = name.StartsWith("jaw", StringComparison.Ordinal) ||
                            name.StartsWith("mouth", StringComparison.Ordinal) || name == "tongueOut"
                });
            }
        }

        // Imported FBX and GLB names may be qualified. Never match an arbitrary substring or a viseme alias.
        private static int Match(string[] names, string name)
        {
            int prefixed = -1;
            for (int i = 0; i < names.Length; ++i)
            {
                if (!names[i].EndsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
                int prefix = names[i].Length - name.Length;
                if (prefix == 0) return i;
                if (prefixed < 0 && "._:/| -".IndexOf(names[i][prefix - 1]) >= 0) prefixed = i;
            }
            return prefixed;
        }

        public bool TryApply(string json)
        {
            if (!_stream.TryAccept(json)) return false;
            _local = false;
            Write(_stream.Weights);
            return true;
        }

        /// <summary>Use an audio-clocked local pose only until a stream takes over.</summary>
        public void SampleLocal(IReadOnlyDictionary<string, float> weights)
        {
            if (_stream.Posing) return;
            if (!_local && weights == null) return;
            _local = weights != null;
            Write(weights);
        }

        internal void LateUpdate()
        {
            if (_stream.Posing) Write(_stream.Weights);
        }

        private void Write(IReadOnlyDictionary<string, float> pose)
        {
            if (!_face || !_mesh || _face.sharedMesh != _mesh) return;
            bool speaking = _lips && _lips.OwnsMouth;
            foreach (var c in _bound)
            {
                float value = 0f;
                bool active = pose != null && !(speaking && c.Mouth) && pose.TryGetValue(c.Name, out value);
                if (!c.Held && !active) continue;
                float now = _face.GetBlendShapeWeight(c.Index);
                // Observe a more recent blink, Animator or lip-sync write before taking ownership again.
                if (!c.Held || now != c.Written) c.Baseline = now;
                if (active)
                {
                    float weight = float.IsNaN(value) ? 0f : Mathf.Clamp01(value) * c.Full;
                    c.Written = c.Blink ? Mathf.Max(weight, c.Baseline) : weight;
                    _face.SetBlendShapeWeight(c.Index, c.Written);
                }
                else if (now == c.Written)
                    _face.SetBlendShapeWeight(c.Index, c.Baseline);
                c.Held = active;
            }
        }

        /// <summary>Release the layer now and reject any delayed poses from the interrupted utterance.</summary>
        public void Stop()
        {
            _stream.Retire();
            _local = false;
            Write(null);
        }

        public void ResetSession()
        {
            Stop();
            _stream.ResetSession();
        }
    }
}

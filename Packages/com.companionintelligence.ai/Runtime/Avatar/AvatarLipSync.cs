using UnityEngine;

namespace Companion.AI.Avatar
{
    /// <summary>
    /// Moves the avatar's mouth with the speech it plays. With uLipSync installed (<c>COMPANION_ULIPSYNC</c>), it analyses
    /// the speech AudioSource and drives the Oculus visemes by phoneme (A, I, U, E, O, S onto <c>viseme_aa</c> ...
    /// <c>viseme_SS</c>; <see cref="Visemes.PhonemeMap"/>), blended and smoothed. Without it, it opens the mouth with the
    /// loudness of the audio (<c>mouthOpen</c>, and a little <c>viseme_aa</c>). Either way it reads the same AudioSource
    /// the <see cref="Companion.AI.Unity.SpeechPlayer"/> plays through, so it needs no extra wiring. Ported from
    /// companion-agent-unity's <c>AvatarLipSync</c> and <c>VisemeController</c>.
    /// </summary>
    [DefaultExecutionOrder(500)] // Apply timing after the acoustic driver writes its LateUpdate weights.
    public sealed class AvatarLipSync : MonoBehaviour
    {
        [SerializeField] private AudioSource audioSource;
        [SerializeField] private SkinnedMeshRenderer faceRenderer;

        // Normalized gain. The imported frame weight supplies each shape’s authored range.
        [SerializeField, Range(0f, 1f)] private float maxWeight = 1.0f;
#pragma warning disable CS0414 // read only with uLipSync; kept serialized so a scene keeps its values either way
        [SerializeField] private bool blendVisemes = true;
        [SerializeField, Range(0f, 0.3f)] private float smoothness = 0.08f;
#pragma warning restore CS0414

#if COMPANION_ULIPSYNC
        [Tooltip("uLipSync profile (the package's sample profile works). Without one, the mouth follows audio amplitude.")]
        [SerializeField] private uLipSync.Profile profile;
#endif

        [Header("Amplitude fallback")]
        [SerializeField] private float gain = 300f;
        [SerializeField] private float response = 12f;

        private readonly float[] _samples = new float[256];
        private int _mouthOpen = -1;
        private int _aa = -1;
        private float _current;
        private float _jawScale, _vowelScale;
        private bool _directShapes;
        private float _lastPhoneme = float.NegativeInfinity;

        private Companion.AI.Unity.SpeechPlayer _player;
        private readonly float[] _weights = new float[Visemes.Oculus.Count];
        private readonly int[] _shapes = new int[Visemes.Oculus.Count];
        private readonly float[] _scales = new float[Visemes.Oculus.Count];
        private bool _wasTimed;
        private bool _canTime;

        // glTFast writes a full morph at 1. Unity FBX and other importers often use 100.
        // Cache per channel when binding, including when the user changes avatars.
        internal static float FullWeight(Mesh mesh, int index)
        {
            if (mesh == null || index < 0 || index >= mesh.blendShapeCount) return 0f;
            int count = mesh.GetBlendShapeFrameCount(index);
            if (count == 0) return 0f;
            float full = mesh.GetBlendShapeFrameWeight(index, count - 1);
            return full > 0f && !float.IsInfinity(full) ? full : 0f;
        }

        /// <summary>True when the phoneme lip sync (uLipSync) drives the mouth.</summary>
        public bool UsesPhonemes { get; private set; }

        public void Configure(AudioSource source, SkinnedMeshRenderer face)
        {
            audioSource = source;
            faceRenderer = face;
            Bind();
        }

        private void Start() => Bind();

        private void Bind()
        {
            maxWeight = Mathf.Clamp01(maxWeight);
            _mouthOpen = _aa = -1;
            UsesPhonemes = false;
            _directShapes = false;
            _lastPhoneme = float.NegativeInfinity;
            if (faceRenderer == null || faceRenderer.sharedMesh == null)
            {
                Debug.LogWarning("[AvatarLipSync] No face mesh; the mouth does not move.");
                return;
            }
            var mesh = faceRenderer.sharedMesh;
            _mouthOpen = FindShapeIndex(mesh, Visemes.MouthOpen);
            if (_mouthOpen < 0) _mouthOpen = FindShapeIndex(mesh, Visemes.JawOpen);
            _aa = FindShapeIndex(mesh, "viseme_aa");
            _player = audioSource != null ? audioSource.GetComponent<Companion.AI.Unity.SpeechPlayer>() : null;
            _canTime = _player != null;
            for (int i = 1; i < _shapes.Length; i++)
            {
                _shapes[i] = FindShapeIndex(mesh, Visemes.Oculus[i]);
                _scales[i] = FullWeight(mesh, _shapes[i]);
                _canTime &= _scales[i] > 0f;
            }
            _jawScale = FullWeight(mesh, _mouthOpen) / 100f;
            _vowelScale = FullWeight(mesh, _aa) / 100f;
            _current = 0f;
            if (_mouthOpen < 0 && _aa < 0 && mesh.blendShapeCount == 0)
                Debug.LogWarning("[AvatarLipSync] This avatar has no facial blend shapes; mouth movement is unavailable.");

#if COMPANION_ULIPSYNC
            if (audioSource != null) UsesPhonemes = BindPhonemes(mesh);
#endif
        }

#if COMPANION_ULIPSYNC
        private void ObservePhonemes(uLipSync.LipSyncInfo info)
        {
            if (info.rawVolume > 0.001f && info.phonemeRatios != null && info.phonemeRatios.Count > 0)
                _lastPhoneme = Time.unscaledTime;
        }

        private bool BindPhonemes(Mesh mesh)
        {
            // uLipSync reads the AudioSource on its own GameObject (OnAudioFilterRead).
            var host = audioSource.gameObject;
            var analyzer = host.GetComponent<uLipSync.uLipSync>();
            var activeProfile = profile;
            if (activeProfile == null && analyzer != null) activeProfile = analyzer.profile;
            if (activeProfile == null)
            {
                Debug.LogWarning("[AvatarLipSync] No uLipSync profile. Using amplitude fallback.");
                return false;
            }

#if COMPANION_VRM0
            var vrm0Proxy = faceRenderer.GetComponentInParent<VRM.VRMBlendShapeProxy>();
            if (vrm0Proxy != null)
            {
                var vrm0Driver = vrm0Proxy.GetComponent<AvatarVrm0LipSyncDriver>();
                if (vrm0Driver == null) vrm0Driver = vrm0Proxy.gameObject.AddComponent<AvatarVrm0LipSyncDriver>();
                if (vrm0Driver.Configure(vrm0Proxy, activeProfile, maxWeight, smoothness))
                {
                    analyzer.profile = activeProfile;
                    analyzer.onLipSyncUpdate.RemoveListener(vrm0Driver.OnLipSyncUpdate);
                    analyzer.onLipSyncUpdate.AddListener(vrm0Driver.OnLipSyncUpdate);
                    return true;
                }
            }
#endif

#if COMPANION_VRM1
            var vrm1Instance = faceRenderer.GetComponentInParent<UniVRM10.Vrm10Instance>();
            if (vrm1Instance != null)
            {
                var vrm1Driver = vrm1Instance.GetComponent<AvatarVrm1LipSyncDriver>();
                if (vrm1Driver == null) vrm1Driver = vrm1Instance.gameObject.AddComponent<AvatarVrm1LipSyncDriver>();
                if (vrm1Driver.Configure(vrm1Instance, activeProfile, maxWeight, smoothness))
                {
                    analyzer.profile = activeProfile;
                    analyzer.onLipSyncUpdate.RemoveListener(vrm1Driver.OnLipSyncUpdate);
                    analyzer.onLipSyncUpdate.AddListener(vrm1Driver.OnLipSyncUpdate);
                    return true;
                }
            }
#endif

            var mappedShapes = new System.Collections.Generic.List<uLipSync.uLipSyncBlendShape.BlendShapeInfo>();
            foreach (var pair in Visemes.PhonemeMap)
            {
                int index = FindShapeIndex(mesh, pair.Value);
                if (index < 0 || !activeProfile.mfccs.Exists(data => data.name == pair.Key)) continue;
                mappedShapes.Add(new uLipSync.uLipSyncBlendShape.BlendShapeInfo { phoneme = pair.Key, index = index, maxWeight = maxWeight * FullWeight(mesh, index) / 100f });
            }
            if (mappedShapes.Count == 0)
            {
                Debug.LogWarning("[AvatarLipSync] No blend shapes match the uLipSync profile. Using amplitude fallback.");
                return false;
            }

            if (analyzer == null) analyzer = host.AddComponent<uLipSync.uLipSync>();
            analyzer.profile = activeProfile;
            var shapes = faceRenderer.GetComponent<uLipSync.uLipSyncBlendShape>();
            if (shapes == null) shapes = faceRenderer.gameObject.AddComponent<uLipSync.uLipSyncBlendShape>();
            shapes.skinnedMeshRenderer = faceRenderer;
            shapes.maxBlendShapeValue = 100f;
            shapes.usePhonemeBlend = blendVisemes;
            shapes.smoothness = smoothness;
            shapes.blendShapes.Clear();
            shapes.blendShapes.AddRange(mappedShapes);
            analyzer.onLipSyncUpdate.RemoveListener(shapes.OnLipSyncUpdate);
            analyzer.onLipSyncUpdate.AddListener(shapes.OnLipSyncUpdate);
            analyzer.onLipSyncUpdate.RemoveListener(ObservePhonemes);
            analyzer.onLipSyncUpdate.AddListener(ObservePhonemes);
            _directShapes = true;
            return true;
        }
#endif

        private static int FindShapeIndex(Mesh mesh, string channel)
        {
            if (mesh == null) return -1;
            var names = new string[mesh.blendShapeCount];
            for (int i = 0; i < names.Length; i++) names[i] = mesh.GetBlendShapeName(i);
            return Visemes.FindShapeIndex(names, channel);
        }

        private void LateUpdate()
        {
            if (faceRenderer == null || (_mouthOpen < 0 && _aa < 0)) return;
            var track = _canTime && _player != null ? _player.Timings : null;
            if (track != null || _wasTimed)
            {
                _wasTimed = track != null;
                var clip = audioSource.clip;
                if (track != null && clip != null && audioSource.isPlaying)
                    track.Sample((double)audioSource.timeSamples / clip.frequency, _weights);
                else System.Array.Clear(_weights, 0, _weights.Length);
                if (_mouthOpen >= 0) faceRenderer.SetBlendShapeWeight(_mouthOpen, 0f);
                for (int i = 1; i < _shapes.Length; i++)
                    if (_shapes[i] >= 0)
                        faceRenderer.SetBlendShapeWeight(_shapes[i], _weights[i] * _scales[i] * maxWeight);
                _current = 0f;
                return;
            }
            // A valid profile does not guarantee that the audio mixer is delivering samples.
            // VRM drivers own their expressions. Only a direct rig can use this fallback.
            if (UsesPhonemes && (!_directShapes || Time.unscaledTime - _lastPhoneme < 0.14f))
            {
                if (_current > 0f && _mouthOpen >= 0 && _mouthOpen != _aa)
                    faceRenderer.SetBlendShapeWeight(_mouthOpen, 0f);
                _current = 0f;
                return;
            }

            float target = 0f;
            if (audioSource != null && audioSource.isPlaying)
            {
                // Read a decoded speech clip at the playhead even when the mixer is silent.
                var clip = audioSource.clip;
                if (clip == null || clip.loadType != AudioClipLoadType.DecompressOnLoad ||
                    clip.channels != 1 || clip.samples < _samples.Length ||
                    !clip.GetData(_samples, Mathf.Clamp(audioSource.timeSamples, 0, clip.samples - _samples.Length)))
                    audioSource.GetOutputData(_samples, 0);
                float sum = 0f;
                for (int i = 0; i < _samples.Length; i++) sum += _samples[i] * _samples[i];
                target = Mathf.Clamp(Mathf.Sqrt(sum / _samples.Length) * gain * 2f, 0f, 72f);
            }
            _current = Mathf.Lerp(_current, target, Time.deltaTime * response);
            if (_mouthOpen >= 0) faceRenderer.SetBlendShapeWeight(_mouthOpen, _current * _jawScale * maxWeight);
            if (_aa >= 0 && _aa != _mouthOpen) faceRenderer.SetBlendShapeWeight(_aa, _current * 0.4f * _vowelScale * maxWeight);
        }
    }
}

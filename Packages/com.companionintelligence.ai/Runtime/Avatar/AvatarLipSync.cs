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
    public sealed class AvatarLipSync : MonoBehaviour
    {
        [SerializeField] private AudioSource audioSource;
        [SerializeField] private SkinnedMeshRenderer faceRenderer;

        // Oculus visemes are authored for 0 to 100%. uLipSync applies weight = ratio * maxWeight * volume * 100, so a
        // value above 1 over-extrudes the mesh.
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
        private float _openScale, _aaScale;

        // glTFast imports a full morph at weight 1. Conventional Unity/FBX rigs reach it at 100.
        // Keep the animation drivers in percent and convert each blend shape at its output.
        public static float PercentScale(Mesh mesh, int index)
        {
            if (mesh == null || index < 0 || index >= mesh.blendShapeCount) return 1f;
            var last = mesh.GetBlendShapeFrameCount(index) - 1;
            if (last < 0) return 1f;
            var full = mesh.GetBlendShapeFrameWeight(index, last);
            return full > 0f && full <= 1f ? full / 100f : 1f;
        }

        /// <summary>True when the phoneme lip sync (uLipSync) drives the mouth.</summary>
        public bool UsesPhonemes { get; private set; }
        internal bool OwnsMouth => isActiveAndEnabled && audioSource && audioSource.isPlaying;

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
            if (faceRenderer == null || faceRenderer.sharedMesh == null)
            {
                Debug.LogWarning("[AvatarLipSync] No face mesh; the mouth does not move.");
                return;
            }
            var mesh = faceRenderer.sharedMesh;
            _mouthOpen = FindShapeIndex(mesh, Visemes.MouthOpen);
            if (_mouthOpen < 0) _mouthOpen = FindShapeIndex(mesh, Visemes.JawOpen);
            _aa = FindShapeIndex(mesh, "viseme_aa");
            if (_mouthOpen < 0 && _aa < 0 && mesh.blendShapeCount == 0)
                Debug.LogWarning("[AvatarLipSync] This avatar has no facial blend shapes; mouth movement is unavailable.");

            _openScale = PercentScale(mesh, _mouthOpen);
            _aaScale = PercentScale(mesh, _aa);
#if COMPANION_ULIPSYNC
            if (audioSource != null) UsesPhonemes = BindPhonemes(mesh);
#endif
        }

#if COMPANION_ULIPSYNC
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
                mappedShapes.Add(new uLipSync.uLipSyncBlendShape.BlendShapeInfo { phoneme = pair.Key, index = index, maxWeight = maxWeight * PercentScale(mesh, index) });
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

        private void Update()
        {
            if (UsesPhonemes || faceRenderer == null || (_mouthOpen < 0 && _aa < 0)) return;

            float target = 0f;
            if (audioSource != null && audioSource.isPlaying)
            {
                audioSource.GetOutputData(_samples, 0);
                float sum = 0f;
                for (int i = 0; i < _samples.Length; i++) sum += _samples[i] * _samples[i];
                target = Mathf.Clamp(Mathf.Sqrt(sum / _samples.Length) * gain, 0f, 100f);
            }
            _current = Mathf.Lerp(_current, target, Time.deltaTime * response);
            if (_mouthOpen >= 0) faceRenderer.SetBlendShapeWeight(_mouthOpen, _current * maxWeight * _openScale);
            if (_aa >= 0 && _aa != _mouthOpen) faceRenderer.SetBlendShapeWeight(_aa, _current * 0.4f * maxWeight * _aaScale);
        }
    }
}

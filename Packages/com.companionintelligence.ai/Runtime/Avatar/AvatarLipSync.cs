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
        [Tooltip("uLipSync profile (the package's sample profile works); without one, phoneme detection is weak.")]
        [SerializeField] private uLipSync.Profile profile;
        private uLipSync.uLipSync _lipSync;
#endif

        [Header("Amplitude fallback")]
        [SerializeField] private float gain = 300f;
        [SerializeField] private float response = 12f;

        private readonly float[] _samples = new float[256];
        private int _mouthOpen = -1;
        private int _aa = -1;
        private float _current;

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
            if (faceRenderer == null || faceRenderer.sharedMesh == null)
            {
                Debug.LogWarning("[AvatarLipSync] No face mesh; the mouth does not move.");
                return;
            }
            var mesh = faceRenderer.sharedMesh;
            _mouthOpen = mesh.GetBlendShapeIndex(Visemes.MouthOpen);
            if (_mouthOpen < 0) _mouthOpen = mesh.GetBlendShapeIndex(Visemes.JawOpen);
            _aa = mesh.GetBlendShapeIndex("viseme_aa");

#if COMPANION_ULIPSYNC
            if (audioSource != null) UsesPhonemes = BindPhonemes(mesh);
#endif
        }

#if COMPANION_ULIPSYNC
        private bool BindPhonemes(Mesh mesh)
        {
            // uLipSync reads the AudioSource on its own GameObject (OnAudioFilterRead).
            var host = audioSource.gameObject;
            _lipSync = host.GetComponent<uLipSync.uLipSync>();
            if (_lipSync == null) _lipSync = host.AddComponent<uLipSync.uLipSync>();
            if (profile != null) _lipSync.profile = profile;
            if (_lipSync.profile == null) Debug.LogWarning("[AvatarLipSync] No uLipSync profile; phoneme detection will be weak.");

            var shapes = faceRenderer.GetComponent<uLipSync.uLipSyncBlendShape>();
            if (shapes == null) shapes = faceRenderer.gameObject.AddComponent<uLipSync.uLipSyncBlendShape>();
            shapes.skinnedMeshRenderer = faceRenderer;
            shapes.maxBlendShapeValue = 100f;
            shapes.usePhonemeBlend = blendVisemes;
            shapes.smoothness = smoothness;
            shapes.blendShapes.Clear();
            foreach (var pair in Visemes.PhonemeMap)
            {
                int index = mesh.GetBlendShapeIndex(pair.Value);
                if (index < 0) continue;
                shapes.blendShapes.Add(new uLipSync.uLipSyncBlendShape.BlendShapeInfo { phoneme = pair.Key, index = index, maxWeight = maxWeight });
            }
            _lipSync.onLipSyncUpdate.RemoveListener(shapes.OnLipSyncUpdate);
            _lipSync.onLipSyncUpdate.AddListener(shapes.OnLipSyncUpdate);
            return shapes.blendShapes.Count > 0;
        }
#endif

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
            if (_mouthOpen >= 0) faceRenderer.SetBlendShapeWeight(_mouthOpen, _current * maxWeight);
            if (_aa >= 0) faceRenderer.SetBlendShapeWeight(_aa, _current * 0.4f * maxWeight);
        }
    }
}

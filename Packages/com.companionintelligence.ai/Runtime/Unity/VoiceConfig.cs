using UnityEngine;

namespace Companion.AI.Unity
{
    /// <summary>Speech settings as an asset (<see cref="SpeechSettings"/>): self-hosted by default, cloud only after the opt-in.</summary>
    [CreateAssetMenu(fileName = "VoiceConfig", menuName = "Companion/AI/Voice Config")]
    public sealed class VoiceConfig : ScriptableObject
    {
        [Tooltip("The OpenAI-compatible speech server (/v1/audio/transcriptions and /v1/audio/speech). Audio goes to a " +
                 "third-party cloud only when the provider is Cloud and the cloud opt-in is on.")]
        public SpeechSettings settings = new SpeechSettings();
    }
}

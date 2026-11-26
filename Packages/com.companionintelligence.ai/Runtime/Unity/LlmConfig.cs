using UnityEngine;

namespace Companion.AI.Unity
{
    /// <summary>
    /// The language model's settings as an asset (<see cref="LlmSettings"/>). The settings panel, PlayerPrefs and the
    /// environment override it: see <see cref="AiKeys"/>.
    /// </summary>
    [CreateAssetMenu(fileName = "LlmConfig", menuName = "Companion/AI/LLM Config")]
    public sealed class LlmConfig : ScriptableObject
    {
        [Tooltip("LLM endpoint (Ollama) and generation settings. Every request sends the fixed safety prompt first; the " +
                 "persona follows it. contextLength and safetyContextLength are options.num_ctx (4096 keeps the language " +
                 "model and the reply check's model loaded together on a 10 GB GPU).")]
        public LlmSettings settings = new LlmSettings();
    }
}

using System;

namespace Companion.AI.Diagnostics
{
    /// <summary>
    /// The log for engine-free code. It writes nowhere until the Unity layer (or a test) sets the sinks; the Unity layer
    /// sends them to <c>Debug.Log</c> and <c>Debug.LogWarning</c>. Messages never carry keys, tokens or model text.
    /// </summary>
    public static class Log
    {
        /// <summary>Receives information lines. Null discards them.</summary>
        public static Action<string> InfoSink { get; set; }

        /// <summary>Receives warnings. Null discards them.</summary>
        public static Action<string> WarningSink { get; set; }

        public static void Info(string message)
        {
            if (!string.IsNullOrEmpty(message)) InfoSink?.Invoke(message);
        }

        public static void Warning(string message)
        {
            if (!string.IsNullOrEmpty(message)) WarningSink?.Invoke(message);
        }
    }
}

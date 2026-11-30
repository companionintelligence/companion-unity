using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;

namespace Companion.Core.Settings
{
    /// <summary>
    /// Reads the build's <see cref="BuildOverrides.FileName"/> from the player's streaming assets. On Android those are
    /// inside the APK (a <c>jar:</c> URL), which only UnityWebRequest can read, so this is a coroutine everywhere. A build
    /// made without addresses has no file: that is not an error, and the committed asset applies.
    /// </summary>
    public static class BuildOverridesFile
    {
        /// <summary>How long the read may take before the app goes on with the committed values.</summary>
        public const int TimeoutSeconds = 5;

        /// <summary>
        /// Reads the file and calls <paramref name="done"/> once with its addresses by service name (empty when there is
        /// no file) and a problem (null when it read cleanly or was absent).
        /// </summary>
        public static IEnumerator Load(Action<Dictionary<string, string>, string> done)
        {
            string path = Path.Combine(Application.streamingAssetsPath, BuildOverrides.FileName);
            string text = null;
            string problem = null;
            if (path.Contains("://") || path.StartsWith("jar:", StringComparison.Ordinal))
            {
                using (UnityWebRequest request = UnityWebRequest.Get(path))
                {
                    request.timeout = TimeoutSeconds;
                    yield return request.SendWebRequest();
                    // A missing entry in the APK is a 404 or a connection error, depending on the Unity version: either way, no file.
                    if (request.result == UnityWebRequest.Result.Success) text = request.downloadHandler.text;
                }
            }
            else if (File.Exists(path))
            {
                try
                {
                    text = File.ReadAllText(path);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    problem = "the build's addresses could not be read: " + e.Message;
                }
            }

            var addresses = new Dictionary<string, string>(StringComparer.Ordinal);
            if (text != null)
            {
                if (BuildOverrides.TryParse(text, out Dictionary<string, string> parsed, out string error)) addresses = parsed;
                else problem = BuildOverrides.FileName + " is not usable (" + error + "); the committed addresses apply";
            }
            done(addresses, problem);
        }
    }
}

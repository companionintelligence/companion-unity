using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;

namespace Companion.Core.Settings
{
    /// <summary>
    /// The licence notices of the code and content by others in this app. The builder writes them into the package, one text
    /// for each product and device (<c>ThirdPartyNoticesWriter</c>), and Settings shows them (<c>LicencesPage</c>).
    /// </summary>
    public static class ThirdPartyNotices
    {
        /// <summary>The file in the player's streaming assets.</summary>
        public const string FileName = "third-party-notices.txt";

        /// <summary>How the line above each notice starts; its name follows.</summary>
        public const string Heading = "==== ";

        /// <summary>Tests only: the file's text, since the Editor has no package to read it from.</summary>
        internal static string TextForTests;

        /// <summary>
        /// Reads the file and calls <paramref name="done"/> once: the notices by name, in their order, or none in an app that
        /// has no such file (one run in the Editor). On Android the file is inside the APK, which only UnityWebRequest reads.
        /// </summary>
        public static IEnumerator Load(Action<IReadOnlyList<KeyValuePair<string, string>>> done)
        {
            string path = Path.Combine(Application.streamingAssetsPath, FileName);
            string text = TextForTests;
            if (text == null && path.Contains("://"))
            {
                using (UnityWebRequest request = UnityWebRequest.Get(path))
                {
                    request.timeout = BuildOverridesFile.TimeoutSeconds;
                    yield return request.SendWebRequest();
                    if (request.result == UnityWebRequest.Result.Success) text = request.downloadHandler.text;
                }
            }
            else if (text == null && File.Exists(path))
            {
                try
                {
                    text = File.ReadAllText(path);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    Debug.LogWarning("[Companion.Core] The licence notices could not be read: " + e.Message);
                }
            }
            done(Parse(text));
        }

        /// <summary>The file's notices by name; text above the first heading belongs to none.</summary>
        public static IReadOnlyList<KeyValuePair<string, string>> Parse(string text)
        {
            var notices = new List<KeyValuePair<string, string>>();
            foreach (string part in ("\n" + (text ?? string.Empty).Replace("\r\n", "\n")).Split(new[] { "\n" + Heading }, StringSplitOptions.None))
            {
                int line = part.IndexOf('\n');
                if (line > 0) notices.Add(new KeyValuePair<string, string>(part.Substring(0, line).Trim(), part.Substring(line).Trim('\n')));
            }
            return notices;
        }
    }
}

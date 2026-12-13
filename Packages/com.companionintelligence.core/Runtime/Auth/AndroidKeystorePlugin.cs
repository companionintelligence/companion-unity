#if UNITY_ANDROID && !UNITY_EDITOR
#define COMPANION_KEYSTORE_ANDROID
#endif
#if COMPANION_KEYSTORE_ANDROID
using System;
using UnityEngine;
using UnityEngine.Android;
#endif

namespace Companion.Core.Auth
{
    /// <summary>
    /// The JNI side of <see cref="AndroidKeystore"/>: a call to a static method of the core package's Android plug-in
    /// (<c>Plugins/Android/CompanionKeystore.java</c>, <see cref="AndroidKeystore.PluginClass"/>), with the app's context
    /// first. A Java exception, such as a build that lacks the class, comes back as a refusal that names it. Outside an
    /// Android player, the Editor included, nothing is called and every call is refused with
    /// <see cref="AndroidKeystore.Unavailable"/>. Call it from the main thread.
    /// </summary>
    public static class AndroidKeystorePlugin
    {
        public static string Call(string method, params string[] arguments)
        {
#if COMPANION_KEYSTORE_ANDROID
            try
            {
                AndroidJavaObject context = AndroidApplication.currentContext;
                if (context == null) return AndroidKeystore.Refused + "no Android context";
                var all = new object[(arguments?.Length ?? 0) + 1];
                all[0] = context;
                arguments?.CopyTo(all, 1);
                using (var plugin = new AndroidJavaClass(AndroidKeystore.PluginClass))
                    return plugin.CallStatic<string>(method, all);
            }
            catch (Exception e)
            {
                return AndroidKeystore.Refused + e.GetType().Name + ": " + FirstLine(e.Message);
            }
#else
            return AndroidKeystore.Refused + AndroidKeystore.Unavailable;
#endif
        }

#if COMPANION_KEYSTORE_ANDROID
        // An AndroidJavaException's message is the Java exception and its stack: the first line names it.
        private static string FirstLine(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            int end = text.IndexOfAny(new[] { '\r', '\n' });
            return (end < 0 ? text : text.Substring(0, end)).Trim();
        }
#endif
    }
}

#if UNITY_IOS && !UNITY_EDITOR
#define COMPANION_CAPTURE_IOS
#endif
using System.Runtime.InteropServices;

namespace Companion.Capture
{
    /// Background time on iOS for the requests in flight when the app leaves the foreground: a UIKit background task, from
    /// the native side in Plugins/iOS/CompanionCapture.mm. iOS suspends an app seconds after it leaves the foreground, and
    /// Unity's player loop stops with it; a request already sent (a keyframe, the scan's model, a finalize) is an
    /// NSURLSession task, which goes on while the app holds the task. The player loop stays stopped either way, so what
    /// comes after the request waits until the app is back. iOS ends the task when its time runs out (about 30 s).
    ///
    /// Elsewhere nothing is asked of the system; IsHeld still follows Begin and End, so tests can check the calls.
    public static class BackgroundTask
    {
#if COMPANION_CAPTURE_IOS
        [DllImport("__Internal")] private static extern int CompanionCapture_BeginBackgroundTask(string name);
        [DllImport("__Internal")] private static extern void CompanionCapture_EndBackgroundTask();
        [DllImport("__Internal")] private static extern int CompanionCapture_BackgroundTaskHeld();
#else
        private static bool s_held;
        private static int CompanionCapture_BeginBackgroundTask(string name)
        {
            s_held = true;
            return 1;
        }
        private static void CompanionCapture_EndBackgroundTask() => s_held = false;
        private static int CompanionCapture_BackgroundTaskHeld() => s_held ? 1 : 0;
#endif

        /// True while a task is held. iOS may end it first, when the time it gives runs out.
        public static bool IsHeld => CompanionCapture_BackgroundTaskHeld() != 0;

        /// Asks for background time; false when iOS gives none. Asked again while one is held, it keeps that one.
        public static bool Begin(string name) => CompanionCapture_BeginBackgroundTask(name ?? "") != 0;

        /// Gives the time back. Nothing happens when none is held.
        public static void End() => CompanionCapture_EndBackgroundTask();
    }
}

using System;
using System.IO;
using Companion.Core.Devices;
using UnityEngine;

namespace Companion.Capture
{
    /// Where the scans' files are on the device: the keyframes that wait for their server (KeyframeQueue), and the sessions'
    /// folders with each scan's model, tags and room (the perception package's DetectionPinner) or a PICO's recording
    /// (LocalSessionRecorder).
    ///
    /// They are under Application.persistentDataPath, but not on an Android phone or tablet: there it is the external app
    /// folder (/sdcard/Android/data/<app id>/files). On Android 9 and older, which the phone's build runs on, any app that
    /// holds the storage permission can read that folder. The files are in the app's internal storage instead, in the part
    /// Android leaves out of backups. What an earlier version left in the external folder is moved the first time either
    /// folder is asked for, before anything in it is counted or sent (FolderMove). A headset's build needs a newer Android,
    /// and a PICO's recordings are made to be copied off it, so theirs stay where `adb pull` reads them.
    /// Main thread only.
    public static class ScanFolders
    {
        /// The name of the sessions' folder, beside KeyframeQueue.FolderName.
        public const string SessionsFolderName = "scan-sessions";

        private static string _queue;
        private static string _sessions;

        /// The folder of the keyframes that wait for their server.
        public static string Queue
        {
            get
            {
                Find();
                return _queue;
            }
        }

        /// The folder that holds the sessions' folders.
        public static string Sessions
        {
            get
            {
                Find();
                return _sessions;
            }
        }

        /// Tests only: a phone's external app folder and internal storage, in place of this device's folders, found anew as
        /// when the app starts. Nulls: this device's again.
        internal static void PhoneForTests(string external, string inside)
        {
            _externalForTests = external;
            _insideForTests = inside;
            _queue = null;
            _sessions = null;
        }

        private static string _externalForTests;
        private static string _insideForTests;

        private static void Find()
        {
            if (_queue != null) return;
            string data = _externalForTests ?? Application.persistentDataPath;
            string inside = _insideForTests ?? InternalStorage();
            _sessions = Place(data, inside, SessionsFolderName);
            _queue = Place(data, inside, KeyframeQueue.FolderName);
        }

        private static string Place(string data, string inside, string name)
        {
            string folder = Path.Combine(data, name);
            if (inside == null) return folder;
            string place = FolderMove.Run(folder, Path.Combine(inside, name), out string problem);
            if (problem != null)
            {
                Debug.LogWarning("[scan] " + folder + " could not be moved to the app's internal storage: " + problem + ". The files are in " +
                                 place + ", and the next start tries again");
            }
            return place;
        }

        /// An Android phone's internal storage for files that no backup takes (Context.getNoBackupFilesDir), where Core keeps
        /// the sign-in too (CompanionKeystore.java); null on every other device.
        private static string InternalStorage()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (BuildIdentity.Device != CompanionDevice.AndroidPhone) return null;
            try
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (AndroidJavaObject activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                using (AndroidJavaObject folder = activity.Call<AndroidJavaObject>("getNoBackupFilesDir"))
                    return folder.Call<string>("getAbsolutePath");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[scan] the app's internal storage could not be found: " + e.Message);
            }
#endif
            return null;
        }
    }
}

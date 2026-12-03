using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
#if UNITY_ANDROID
using UnityEngine.Android;
#endif
#if UNITY_IOS && !UNITY_EDITOR
using System.Runtime.InteropServices;
#endif

namespace Companion.Capture
{
    /// Asks for the Android runtime permissions a capture profile lists, and waits for the answers. Each one must also be
    /// declared in the manifest (the XR packages add theirs: Meta OpenXR the headset camera and USE_SCENE, Android XR scene
    /// understanding), or Android refuses it without asking. On an iPhone it asks for the camera (CaptureProfile.IosCamera)
    /// from AVFoundation, through the capture package's plug-in (Plugins/iOS/CompanionCapture.mm), so a refusal is known
    /// before a session opens: iOS would otherwise ask on the camera's first use, and a refused camera recorded a session
    /// that sent nothing. Unity's Application.HasUserAuthorization is not used: it answers for the camera only in a player
    /// that uses WebCamTexture (UNITY_USES_WEBCAM), and is "no" in any other. Elsewhere it does nothing.
    ///
    /// Meta's providers check their permission once, when they start: a camera or scene manager that started before the
    /// grant stays without data until it is started again. Callers compare IsGranted before and after the request and
    /// restart what was waiting (ScanCapture restarts the camera; the Scan app enables its scene managers after the grant).
    public static class RuntimePermissions
    {
        /// How long the prompt may take before the capture goes on without the permission.
        public const float WaitSeconds = 60f;

#if UNITY_IOS && !UNITY_EDITOR
        // Plugins/iOS/CompanionCapture.mm: 1 granted, 0 not asked yet, -1 refused (denied or restricted).
        [DllImport("__Internal")] private static extern int CompanionCapture_CameraAuthorization();
        [DllImport("__Internal")] private static extern void CompanionCapture_RequestCameraAccess();
#endif

        /// Whether the person has granted `permission`. True outside an Android or iOS player, where nothing is asked, and on
        /// iOS for anything but the camera.
        public static bool IsGranted(string permission)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return !string.IsNullOrEmpty(permission) && Permission.HasUserAuthorizedPermission(permission);
#elif UNITY_IOS && !UNITY_EDITOR
            return permission != CaptureProfile.IosCamera || CompanionCapture_CameraAuthorization() > 0;
#else
            return true;
#endif
        }

        /// Asks for every permission not yet granted; `done` gets the ones that were refused (empty when all were granted).
        public static IEnumerator Request(IEnumerable<string> permissions, Action<List<string>> done)
        {
            var refused = new List<string>();
#if UNITY_ANDROID && !UNITY_EDITOR
            foreach (string permission in permissions)
            {
                if (string.IsNullOrEmpty(permission) || Permission.HasUserAuthorizedPermission(permission)) continue;
                bool answered = false;
                bool granted = false;
                var callbacks = new PermissionCallbacks();
                callbacks.PermissionGranted += _ => { answered = true; granted = true; };
                callbacks.PermissionDenied += _ => { answered = true; };
                Permission.RequestUserPermission(permission, callbacks);
                float deadline = Time.realtimeSinceStartup + WaitSeconds;
                while (!answered && Time.realtimeSinceStartup < deadline) yield return null;
                if (!granted && !Permission.HasUserAuthorizedPermission(permission)) refused.Add(permission);
            }
#elif UNITY_IOS && !UNITY_EDITOR
            foreach (string permission in permissions)
            {
                // The camera is the one thing a profile asks for on iOS. Not asked yet, the system's alert shows now (ARKit
                // shows the same one when its session starts, so it is often answered already); refused before, only the
                // Settings app can change the answer, so nothing is shown.
                if (permission != CaptureProfile.IosCamera || CompanionCapture_CameraAuthorization() > 0) continue;
                if (CompanionCapture_CameraAuthorization() == 0)
                {
                    CompanionCapture_RequestCameraAccess();
                    float deadline = Time.realtimeSinceStartup + WaitSeconds;
                    while (CompanionCapture_CameraAuthorization() == 0 && Time.realtimeSinceStartup < deadline) yield return null;
                }
                if (CompanionCapture_CameraAuthorization() <= 0) refused.Add(permission);
            }
#else
            foreach (string permission in permissions)
            {
                if (!string.IsNullOrEmpty(permission) && RefusedForTests.Contains(permission)) refused.Add(permission);
            }
#endif
            done(refused);
            yield break;
        }

        /// Tests only: outside an Android or iOS player these are refused when asked for, as a person tapping "Don't allow"
        /// would.
        internal static readonly HashSet<string> RefusedForTests = new HashSet<string>();
    }
}

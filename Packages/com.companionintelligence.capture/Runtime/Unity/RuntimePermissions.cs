using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
#if UNITY_ANDROID
using UnityEngine.Android;
#endif

namespace Companion.Capture
{
    /// Asks for the Android runtime permissions a capture profile lists, and waits for the answers. Each one must also be
    /// declared in the manifest (the XR packages add theirs: Meta OpenXR the headset camera, Android XR scene
    /// understanding), or Android refuses it without asking. Elsewhere it does nothing: iOS asks on the camera's first use.
    public static class RuntimePermissions
    {
        /// How long the prompt may take before the capture goes on without the permission.
        public const float WaitSeconds = 60f;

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
#endif
            done(refused);
            yield break;
        }
    }
}

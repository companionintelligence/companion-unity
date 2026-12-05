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
    /// Asks for the Android runtime permissions a capture profile lists, and waits for the answers (PermissionAsker). Each
    /// one must also be declared in the manifest (the XR packages add theirs: Meta OpenXR the headset camera and USE_SCENE,
    /// Android XR scene understanding), or Android refuses it without asking. On an iPhone it asks for the camera
    /// (CaptureProfile.IosCamera) from AVFoundation, through the capture package's plug-in
    /// (Plugins/iOS/CompanionCapture.mm), so a refusal is known before a session opens: iOS would otherwise ask on the
    /// camera's first use, and a refused camera recorded a session that sent nothing. Unity's
    /// Application.HasUserAuthorization is not used: it answers for the camera only in a player that uses WebCamTexture
    /// (UNITY_USES_WEBCAM), and is "no" in any other. Elsewhere it does nothing.
    ///
    /// A permission it does not get is refused (the person said no, or the system refuses without asking) or unanswered:
    /// nobody answered the prompt within WaitSeconds, or the system closed it. Unanswered is not refused: the next request
    /// asks again, or waits for the prompt still open. The prompt may not be where the person looks
    /// (CaptureProfile.PromptElsewhere).
    ///
    /// Meta's providers check their permission once, when they start: a camera or scene manager that started before the
    /// grant stays without data until it is started again. Callers compare IsGranted before and after the request and
    /// restart what was waiting (ScanCapture restarts the camera; the Scan app enables its scene managers after the grant).
    public static class RuntimePermissions
    {
        /// How long a prompt may take before the capture goes on without the permission, as unanswered.
        public const float WaitSeconds = (float)PermissionAsker.WaitSeconds;

#if UNITY_IOS && !UNITY_EDITOR
        // Plugins/iOS/CompanionCapture.mm: 1 granted, 0 not asked yet, -1 refused (denied or restricted).
        [DllImport("__Internal")] private static extern int CompanionCapture_CameraAuthorization();
        [DllImport("__Internal")] private static extern void CompanionCapture_RequestCameraAccess();
#endif

        /// The device's permissions, in an Android or iPhone player; null in the Editor and on desktops, where nothing is
        /// asked. One for the app's lifetime: it keeps the prompts still open.
        private static readonly PermissionAsker Device =
#if UNITY_ANDROID && !UNITY_EDITOR
            new PermissionAsker(new AndroidPermissions(), Now);
#elif UNITY_IOS && !UNITY_EDITOR
            new PermissionAsker(new IosPermissions(), Now);
#else
            null;
#endif

        /// Tests only: permissions in place of the device's; null again after the test.
        internal static PermissionAsker AskerForTests;

        private static PermissionAsker Asker => AskerForTests ?? Device;

        /// Whether the person has granted `permission`. True outside an Android or iOS player, where nothing is asked, and on
        /// iOS for anything but the camera.
        public static bool IsGranted(string permission)
        {
            PermissionAsker asker = Asker;
            return asker == null || asker.IsGranted(permission);
        }

        /// Asks for every permission not yet granted; `done` gets what each came to: granted, refused or unanswered.
        /// `waiting` is told each permission whose prompt it waits for, as that wait begins.
        public static IEnumerator Request(IEnumerable<string> permissions, Action<PermissionOutcome> done, Action<string> waiting = null)
        {
            PermissionAsker asker = Asker;
            return asker != null ? asker.Request(permissions, done, waiting) : AskNothing(permissions, done);
        }

        /// The Editor and desktops: everything is granted but what a test refuses.
        private static IEnumerator AskNothing(IEnumerable<string> permissions, Action<PermissionOutcome> done)
        {
            var outcome = new PermissionOutcome();
            foreach (string permission in permissions)
            {
                if (string.IsNullOrEmpty(permission)) continue;
                if (RefusedForTests.Contains(permission)) outcome.Refused.Add(permission);
                else outcome.Granted.Add(permission);
            }
            done(outcome);
            yield break;
        }

        /// Tests only: outside an Android or iOS player these are refused when asked for, as a person tapping "Don't allow"
        /// would.
        internal static readonly HashSet<string> RefusedForTests = new HashSet<string>();

        private static double Now() => Time.realtimeSinceStartupAsDouble;

#if UNITY_ANDROID
        private sealed class AndroidPermissions : IPermissionSystem
        {
            public bool IsGranted(string permission) =>
                !string.IsNullOrEmpty(permission) && Permission.HasUserAuthorizedPermission(permission);

            public IPermissionPrompt Ask(string permission)
            {
                var prompt = new PermissionPrompt();
                var callbacks = new PermissionCallbacks();
                callbacks.PermissionGranted += _ => prompt.Settle(PromptAnswer.Allowed);
                callbacks.PermissionDenied += _ => prompt.Settle(PromptAnswer.Refused);
                // Android answers a request it cancelled, as when the prompt's activity is ended before anyone chose, with
                // an empty result. Without this handler Unity reports that as denied.
                callbacks.PermissionRequestDismissed += _ => prompt.Settle(PromptAnswer.Closed);
                Permission.RequestUserPermission(permission, callbacks);
                return prompt;
            }
        }
#endif

#if UNITY_IOS && !UNITY_EDITOR
        /// The camera is the one thing a profile asks for on iOS; anything else is granted.
        private sealed class IosPermissions : IPermissionSystem
        {
            public bool IsGranted(string permission) =>
                permission != CaptureProfile.IosCamera || CompanionCapture_CameraAuthorization() > 0;

            public IPermissionPrompt Ask(string permission)
            {
                // Not asked yet, the system's alert shows now (ARKit shows the same one when its session starts, so it is
                // often answered already); refused before, only the Settings app can change the answer, so nothing is shown.
                if (CompanionCapture_CameraAuthorization() == 0) CompanionCapture_RequestCameraAccess();
                return new IosCameraPrompt();
            }
        }

        private sealed class IosCameraPrompt : IPermissionPrompt
        {
            public PromptAnswer Answer
            {
                get
                {
                    int status = CompanionCapture_CameraAuthorization();
                    return status > 0 ? PromptAnswer.Allowed : status < 0 ? PromptAnswer.Refused : PromptAnswer.None;
                }
            }
        }
#endif
    }
}

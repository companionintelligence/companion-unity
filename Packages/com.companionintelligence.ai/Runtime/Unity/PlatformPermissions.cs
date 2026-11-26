using System;
using System.Collections.Concurrent;
using System.Threading;
using Companion.AI.Permissions;
using UnityEngine;

namespace Companion.AI.Unity
{
    /// <summary>
    /// The microphone permission on each platform, behind <see cref="IPermissionService"/>: Android's runtime permissions
    /// (Quest, PICO, the Aura and phones), iOS's and macOS's authorization prompt, and none elsewhere. Answers that the
    /// platform delivers on another thread are queued and handed over on the main thread by <see cref="Pump"/>.
    /// </summary>
    public sealed class PlatformPermissions : IPermissionService
    {
        private readonly ConcurrentQueue<Action> _results = new ConcurrentQueue<Action>();

        public static PlatformPermissions Create() => new PlatformPermissions();

        public bool UsesRuntimePermissions
        {
            get
            {
#if UNITY_EDITOR
                return false;
#elif UNITY_ANDROID || UNITY_IOS || UNITY_STANDALONE_OSX
                return true;
#else
                return false;
#endif
            }
        }

        public bool IsGranted(string permission)
        {
#if UNITY_EDITOR
            return true;
#elif UNITY_ANDROID
            return UnityEngine.Android.Permission.HasUserAuthorizedPermission(permission);
#elif UNITY_IOS || UNITY_STANDALONE_OSX
            return permission != AppPermissions.Microphone || Application.HasUserAuthorization(UserAuthorization.Microphone);
#else
            return true;
#endif
        }

        public void Request(string permission, Action<PermissionState> onResult)
        {
            int delivered = 0;
            void Deliver(Func<PermissionState> state)
            {
                if (Interlocked.Exchange(ref delivered, 1) == 1) return; // one answer per prompt
                _results.Enqueue(() => onResult?.Invoke(state()));
            }

#if UNITY_ANDROID && !UNITY_EDITOR
            var callbacks = new UnityEngine.Android.PermissionCallbacks();
            callbacks.PermissionGranted += _ => Deliver(() => PermissionState.Granted);
            // After a denial Android stops offering a rationale once the user has blocked the permission; read on the
            // main thread, in Pump.
            callbacks.PermissionDenied += denied => Deliver(() =>
                UnityEngine.Android.Permission.ShouldShowRequestPermissionRationale(denied)
                    ? PermissionState.Denied
                    : PermissionState.DeniedPermanently);
            callbacks.PermissionRequestDismissed += _ => Deliver(() => PermissionState.Denied);
            UnityEngine.Android.Permission.RequestUserPermission(permission, callbacks);
#elif (UNITY_IOS || UNITY_STANDALONE_OSX) && !UNITY_EDITOR
            if (permission != AppPermissions.Microphone)
            {
                Deliver(() => PermissionState.Granted);
                return;
            }
            var operation = Application.RequestUserAuthorization(UserAuthorization.Microphone);
            operation.completed += _ => Deliver(() =>
                Application.HasUserAuthorization(UserAuthorization.Microphone) ? PermissionState.Granted : PermissionState.DeniedPermanently);
#else
            Deliver(() => PermissionState.Granted);
#endif
        }

        /// <summary>Delivers queued answers on the calling (main) thread. Call it every frame.</summary>
        public void Pump()
        {
            while (_results.TryDequeue(out var deliver)) deliver();
        }
    }
}

using System;
using UnityEngine;

namespace Companion.Avatar
{
    // The caller owns capture and permission. Construct on Unity's main thread,
    // then call from a single attached Android worker, including Dispose().
    public sealed class PocketEar : IDisposable
    {
#if UNITY_ANDROID && !UNITY_EDITOR && COMPANION_POCKET_DEVICE
        AndroidJavaObject _ear;
        public PocketEar()
        {
            using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                _ear = new AndroidJavaObject("computer.ci.avatar.OfflineEar", activity);
        }

        AndroidJavaObject Ear => _ear ?? throw new ObjectDisposedException(nameof(PocketEar));
        public void Warm() => Ear.Call("warm");
        public void Start() => Ear.Call("start");
        // Signed 16-bit little-endian mono PCM at 16 kHz.
        public void Feed(byte[] pcm)
        {
            if (pcm == null || pcm.Length == 0 || pcm.Length > 98304 || (pcm.Length & 1) != 0)
                throw new ArgumentException("Invalid offline speech packet", nameof(pcm));
            var bytes = new sbyte[pcm.Length];
            Buffer.BlockCopy(pcm, 0, bytes, 0, pcm.Length);
            Ear.Call("feed", bytes);
        }
        public string Finish() => Ear.Call<string>("finish");
        public void Cancel() => Ear.Call("cancel");
        public void Dispose()
        {
            if (_ear == null) return;
            try { _ear.Call("close"); }
            finally { _ear.Dispose(); _ear = null; }
        }
#else
        public PocketEar() => throw new PlatformNotSupportedException();
        public void Warm() => throw new PlatformNotSupportedException();
        public void Start() => throw new PlatformNotSupportedException();
        public void Feed(byte[] pcm) => throw new PlatformNotSupportedException();
        public string Finish() => throw new PlatformNotSupportedException();
        public void Cancel() { }
        public void Dispose() { }
#endif
    }
}

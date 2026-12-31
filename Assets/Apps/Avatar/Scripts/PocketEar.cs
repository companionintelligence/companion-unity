using System;
using System.Threading.Tasks;
using UnityEngine;

namespace Companion.Avatar
{
    // The caller owns capture and permission. Construct on Unity's main thread,
    // then call from a single attached Android worker, including Dispose().
    public sealed class PocketEar : IDisposable
    {
#if UNITY_ANDROID && !UNITY_EDITOR && COMPANION_POCKET_EARS
        AndroidJavaObject _ear;
        readonly object _gate = new object();
        // A visitor can opt into warming the recognizer without capture. Serialize
        // this with transcription and disposal on the same attached-worker gate.
        public Task WarmAsync() => Task.Run(() =>
        {
            lock (_gate)
            {
                if (AndroidJNI.AttachCurrentThread() != 0)
                    throw new InvalidOperationException("Offline speech worker failed to attach");
                try { Warm(); }
                finally { AndroidJNI.DetachCurrentThread(); }
            }
        });

        public Task<string> Transcribe(byte[] pcm)
        {
            if (pcm == null || pcm.Length == 0 || (pcm.Length & 1) != 0 || pcm.Length > 60 * 32000)
                throw new ArgumentException("Invalid offline speech input", nameof(pcm));
            var snapshot = (byte[])pcm.Clone();
            return Task.Run(() =>
            {
                lock (_gate)
                {
                    if (AndroidJNI.AttachCurrentThread() != 0)
                        throw new InvalidOperationException("Offline speech worker failed to attach");
                    try
                    {
                        Start();
                        for (int offset = 0; offset < snapshot.Length; offset += 65536)
                        {
                            var packet = new byte[Math.Min(65536, snapshot.Length - offset)];
                            Buffer.BlockCopy(snapshot, offset, packet, 0, packet.Length);
                            Feed(packet);
                        }
                        return Finish();
                    }
                    finally { AndroidJNI.DetachCurrentThread(); }
                }
            });
        }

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
            lock (_gate)
            {
                if (_ear == null) return;
                try { _ear.Call("close"); }
                finally { _ear.Dispose(); _ear = null; }
            }
        }
#else
        public Task<string> Transcribe(byte[] pcm) => throw new PlatformNotSupportedException();
        public PocketEar() => throw new PlatformNotSupportedException();
        public Task WarmAsync() => Task.FromException(new PlatformNotSupportedException());
        public void Warm() => throw new PlatformNotSupportedException();
        public void Start() => throw new PlatformNotSupportedException();
        public void Feed(byte[] pcm) => throw new PlatformNotSupportedException();
        public string Finish() => throw new PlatformNotSupportedException();
        public void Cancel() { }
        public void Dispose() { }
#endif
    }
}

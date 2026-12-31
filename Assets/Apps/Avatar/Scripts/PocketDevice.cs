using System;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;

namespace Companion.Avatar
{
    // Optional pack installed by tools/pocket/stage.py. It has no URL configuration,
    // and an unavailable OS voice never falls back to the connected speech client.
    internal sealed class PocketDevice : IDisposable
    {
        public const string Digest = "1093f1331319199bbcacdbd7ecc9aa6e5678db6b55073948d0f508be90c8ab68";
        public const long ModelSize = 229313568;
        public const string Data = "PocketData/";
        public static bool Available
        {
            get
            {
#if (UNITY_ANDROID || UNITY_IOS || UNITY_VISIONOS) && !UNITY_EDITOR && COMPANION_POCKET_DEVICE
                return Resources.Load<TextAsset>(Data + "catalog") != null;
#else
                return false;
#endif
            }
        }

        public PocketDeviceBrain Brain { get; private set; }
        public PocketSpeech Speech { get; private set; }
#if UNITY_ANDROID && !UNITY_EDITOR && COMPANION_POCKET_DEVICE
        string _name;
        int _threads;
#endif
        public Exception Failure { get; private set; }
#if UNITY_ANDROID && !UNITY_EDITOR && COMPANION_POCKET_DEVICE
        AndroidJavaObject _device;
#elif (UNITY_IOS || UNITY_VISIONOS) && !UNITY_EDITOR && COMPANION_POCKET_DEVICE
        IntPtr _voice;
        [DllImport("__Internal")] static extern IntPtr PocketVoiceCreate();
        [DllImport("__Internal")] static extern int PocketVoiceSpeak(IntPtr voice,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string line, int index);
        [DllImport("__Internal")] static extern void PocketVoiceStop(IntPtr voice);
        [DllImport("__Internal")] static extern void PocketVoiceClose(IntPtr voice);
#endif
#if UNITY_ANDROID && !UNITY_EDITOR && COMPANION_POCKET_DEVICE
        // Called only after the visitor opts into preparing future museum visits.
        internal static void PrepareAndroid()
        {
            int threads = PocketDeviceBrain.ThreadBudget(SystemInfo.processorCount, SystemInfo.deviceModel);
            try
            {
                using var loader = new AndroidJavaClass("computer.ci.avatar.PocketDevice");
                loader.CallStatic("prepare", UnityEngine.Android.AndroidApplication.currentContext, threads);
            }
            catch (AndroidJavaException) { } // An older pack can still open on demand.
        }
#endif
        public void Open(string name)
        {
            try
            {
#if UNITY_ANDROID && !UNITY_EDITOR && COMPANION_POCKET_DEVICE
                _name = name;
                _threads = PocketDeviceBrain.ThreadBudget(SystemInfo.processorCount, SystemInfo.deviceModel);
                Speech = new PocketSpeech();
                _device = new AndroidJavaObject("computer.ci.avatar.PocketDevice",
                    UnityEngine.Android.AndroidApplication.currentContext, Digest, ModelSize);
                Poll();
#elif (UNITY_IOS || UNITY_VISIONOS) && !UNITY_EDITOR && COMPANION_POCKET_DEVICE
                string path = Path.Combine(Application.streamingAssetsPath, "Pocket", "model.gguf");
                if (new FileInfo(path).Length != ModelSize) throw new IOException();
                _voice = PocketVoiceCreate();
                Brain = new PocketDeviceBrain(path, 1, name);
#else
                throw new PlatformNotSupportedException();
#endif
            }
            catch (Exception ex) { Failure = ex; }
        }

        public void Poll()
        {
#if UNITY_ANDROID && !UNITY_EDITOR && COMPANION_POCKET_DEVICE
            if (_device == null || Brain != null || Failure != null) return;
            try
            {
                string path = _device.Call<string>("modelPath");
                if (path == null) return;
                if (path.Length == 0) throw new IOException();
                Brain = new PocketDeviceBrain(path, _threads, _name);
            }
            catch (Exception ex) { Failure = ex; }
#endif
        }

        public bool Speak(string line, int index)
        {
            try
            {
#if UNITY_ANDROID && !UNITY_EDITOR && COMPANION_POCKET_DEVICE
                if (Speech == null) return false;
                Speech.Speak(line, index % 2);
                return true;
#elif (UNITY_IOS || UNITY_VISIONOS) && !UNITY_EDITOR && COMPANION_POCKET_DEVICE
                return _voice != IntPtr.Zero && PocketVoiceSpeak(_voice, line, index) == 1;
#else
                return false;
#endif
            }
            catch (Exception) { return false; }
        }

        public void Stop()
        {
#if UNITY_ANDROID && !UNITY_EDITOR && COMPANION_POCKET_DEVICE
            Speech?.Stop();
#elif (UNITY_IOS || UNITY_VISIONOS) && !UNITY_EDITOR && COMPANION_POCKET_DEVICE
            if (_voice != IntPtr.Zero) PocketVoiceStop(_voice);
#endif
        }

        public void Dispose()
        {
            Brain?.Dispose();
            Speech?.Dispose();
#if UNITY_ANDROID && !UNITY_EDITOR && COMPANION_POCKET_DEVICE
            try { _device?.Call("close"); } catch (AndroidJavaException) { }
            _device?.Dispose();
            _device = null;
#elif (UNITY_IOS || UNITY_VISIONOS) && !UNITY_EDITOR && COMPANION_POCKET_DEVICE
            if (_voice != IntPtr.Zero) PocketVoiceClose(_voice);
            _voice = IntPtr.Zero;
#endif
        }
    }
}

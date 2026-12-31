using System;
using System.Collections.Concurrent;
using System.Threading;
using UnityEngine;

namespace Companion.Avatar
{
    // User-initiated local dictation. Audio is never written to disk or sent to the network.
    // Unity records on the main thread. A single background thread owns all recognizer calls.
    internal sealed class PocketDictation : IDisposable
    {
        internal static byte[] Pcm(float[] mono)
        {
            var bytes = new byte[mono.Length * 2];
            for (int i = 0; i < mono.Length; i++)
            {
                int sample = (int)(Math.Max(-1f, Math.Min(1f, mono[i])) * 32768f);
                if (sample > short.MaxValue) sample = short.MaxValue;
                bytes[i * 2] = (byte)sample;
                bytes[i * 2 + 1] = (byte)(sample >> 8);
            }
            return bytes;
        }

#if UNITY_ANDROID && !UNITY_EDITOR && COMPANION_POCKET_EARS
        const int Rate = 16000;
        enum Action { Begin, Audio, End, Cancel }
        readonly PocketEar _ear = new PocketEar();
        readonly BlockingCollection<(int version, Action action, byte[] pcm)> _work =
            new BlockingCollection<(int, Action, byte[])>();
        readonly ConcurrentQueue<(int version, string text)> _results =
            new ConcurrentQueue<(int, string)>();
        int _version, _position;
        float _deadline;
        AudioClip _clip;
        string _mic;
        volatile bool _failed;
        internal bool Listening => _clip != null;
        internal bool Waiting { get; private set; }
        internal bool Busy => Listening || Waiting;

        internal PocketDictation() =>
            new Thread(Run) { Name = "Pocket transcription", IsBackground = true }.Start();

        void Run()
        {
            if (AndroidJNI.AttachCurrentThread() != 0) { _failed = true; return; }
            try
            {
                try { _ear.Warm(); }
                catch (Exception) { _failed = true; return; }
                foreach (var item in _work.GetConsumingEnumerable())
                {
                    try
                    {
                        if (item.version != Volatile.Read(ref _version)) continue;
                        switch (item.action)
                        {
                            case Action.Begin: _ear.Start(); break;
                            case Action.Audio: _ear.Feed(item.pcm); break;
                            case Action.Cancel: _ear.Cancel(); break;
                            case Action.End: _results.Enqueue((item.version, _ear.Finish())); break;
                        }
                    }
                    catch (Exception) { _failed = true; return; }
                    finally { if (item.pcm != null) Array.Clear(item.pcm, 0, item.pcm.Length); }
                }
            }
            finally
            {
                try { _ear.Dispose(); } catch (Exception) { }
                AndroidJNI.DetachCurrentThread();
            }
        }

        internal string Toggle()
        {
            if (Waiting) return "Finishing dictation…";
            if (_failed) return "Offline dictation unavailable. Type a question.";
            if (Listening) return Finish();
            const string mic = UnityEngine.Android.Permission.Microphone;
            if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission(mic))
            {
                UnityEngine.Android.Permission.RequestUserPermission(mic);
                return "If you allow the mic, tap Dictate again to start.";
            }
            var devices = Microphone.devices;
            if (devices.Length == 0) return "No microphone found. Type a question.";
            _mic = devices[0];
            if (Microphone.IsRecording(_mic)) { _mic = null; return "Microphone in use."; }
            _clip = Microphone.Start(_mic, false, 15, Rate);
            if (!_clip || _clip.frequency != Rate || _clip.channels != 1)
            {
                StopCapture();
                return "This mic format is unavailable. Type a question.";
            }
            ++_version;
            _position = 0;
            _deadline = Time.realtimeSinceStartup + 12f;
            _work.Add((_version, Action.Begin, null));
            return "Listening on this device. Tap Finish to review.";
        }

        void Push(int end)
        {
            while (end > _position)
            {
                var data = new float[Math.Min(3200, end - _position)];
                if (!_clip.GetData(data, _position)) { _failed = true; return; }
                _work.Add((_version, Action.Audio, Pcm(data)));
                _position += data.Length;
            }
        }

        string Finish()
        {
            Push(Microphone.GetPosition(_mic));
            StopCapture();
            Waiting = true;
            _work.Add((_version, Action.End, null));
            return "Mic off. Finishing dictation…";
        }

        internal string Tick(out string text)
        {
            text = null;
            if (_failed && Busy)
            {
                Cancel();
                return "Offline dictation unavailable. Type a question.";
            }
            if (Listening)
            {
                if (Time.realtimeSinceStartup >= _deadline) return Finish();
                int end = Microphone.GetPosition(_mic);
                if (end - _position >= 1600) Push(end);
            }
            while (_results.TryDequeue(out var result))
            {
                if (result.version != _version || !Waiting) continue;
                Waiting = false;
                text = result.text;
                return string.IsNullOrWhiteSpace(text) ? "No speech recognized. Try again." :
                    "Mic off. Review the draft, then choose Ask local.";
            }
            return null;
        }

        void StopCapture()
        {
            if (_mic != null) Microphone.End(_mic);
            _mic = null;
            if (_clip) UnityEngine.Object.Destroy(_clip);
            _clip = null;
        }

        internal void Cancel()
        {
            if (!Busy) return;
            StopCapture();
            Waiting = false;
            _work.Add((Interlocked.Increment(ref _version), Action.Cancel, null));
        }

        public void Dispose()
        {
            Cancel();
            _work.CompleteAdding();
        }
#else
        public void Dispose() { }
#endif
    }
}

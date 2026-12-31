using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;

namespace Companion.Avatar
{
    // Flite owns no Unity resources. Cancellation suppresses both pending and in-flight speech.
    internal sealed class PocketSpeech : IDisposable
    {
        [DllImport("pocket_speech", CallingConvention = CallingConvention.Cdecl)]
        static extern int pocket_unity_speak([MarshalAs(UnmanagedType.LPUTF8Str)] string text, int voice,
            out IntPtr pcm, out int count, out int rate);
        [DllImport("pocket_speech", CallingConvention = CallingConvention.Cdecl)]
        static extern void pocket_unity_free(IntPtr pcm);

        internal readonly struct Chunk
        {
            public readonly int version;
            public readonly float[] samples;
            public readonly int rate;
            public Chunk(int version, float[] samples = null, int rate = 0)
            {
                this.version = version;
                this.samples = samples;
                this.rate = rate;
            }
        }

        readonly BlockingCollection<(string text, int voice, int version)> _requests =
            new BlockingCollection<(string, int, int)>();
        readonly ConcurrentQueue<Chunk> _results = new ConcurrentQueue<Chunk>();
        int _version, _pending;
        bool _closed;

        internal PocketSpeech() =>
            new Thread(Run) { IsBackground = true, Name = "Offline voice" }.Start();

        internal bool Pending => _pending > 0;

        internal void Speak(string line, int voice)
        {
            if (_closed) return;
            _pending++;
            _requests.Add((line, voice, _version));
        }

        internal void Stop()
        {
            Interlocked.Increment(ref _version);
            _pending = 0;
            while (_results.TryDequeue(out _)) { }
        }

        internal bool Read(out Chunk result)
        {
            while (_results.TryDequeue(out result))
            {
                if (_closed || result.version != _version) continue;
                --_pending;
                return true;
            }
            return false;
        }

        public void Dispose()
        {
            if (_closed) return;
            _closed = true;
            Stop();
            _requests.CompleteAdding();
        }

        void Run()
        {
            foreach (var request in _requests.GetConsumingEnumerable())
            {
                if (Volatile.Read(ref _version) != request.version) continue;
                Chunk clip;
                try { clip = Render(request.text, request.voice, request.version); }
                catch (Exception) { clip = new Chunk(request.version); }
                if (Volatile.Read(ref _version) == request.version) _results.Enqueue(clip);
            }
        }

        static Chunk Render(string text, int voice, int version)
        {
            IntPtr pcm = IntPtr.Zero;
            try
            {
                if (pocket_unity_speak(text, voice, out pcm, out int count, out int rate) != 0 ||
                    pcm == IntPtr.Zero || rate < 8000 || rate > 48000 || count < 1 || count > rate * 60)
                    return new Chunk(version);
                var source = new short[count];
                Marshal.Copy(pcm, source, 0, count);
                // Shorten gaps between clauses without cutting final consonants.
                int end = count;
                while (end > 0 && Math.Abs((int)source[end - 1]) < 128) --end;
                var samples = new float[Math.Min(count, end + rate / 16)];
                for (int i = 0; i < samples.Length; i++) samples[i] = source[i] / 32768f;
                return new Chunk(version, samples, rate);
            }
            finally { if (pcm != IntPtr.Zero) pocket_unity_free(pcm); }
        }
    }
}

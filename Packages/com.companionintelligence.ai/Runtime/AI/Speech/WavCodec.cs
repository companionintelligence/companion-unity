using System;
using System.IO;
using System.Text;

namespace Companion.AI
{
    /// <summary>Decoded PCM audio: interleaved samples in -1..1.</summary>
    public sealed class PcmAudio
    {
        public PcmAudio(float[] samples, int channels, int sampleRate)
        {
            Samples = samples ?? new float[0];
            Channels = channels;
            SampleRate = sampleRate;
        }

        public float[] Samples { get; }
        public int Channels { get; }
        public int SampleRate { get; }

        /// <summary>Samples per channel.</summary>
        public int Frames => Channels > 0 ? Samples.Length / Channels : 0;

        public double DurationSeconds => SampleRate > 0 ? (double)Frames / SampleRate : 0;
    }

    /// <summary>
    /// WAV in and out, engine-free: the microphone's samples become a 16-bit PCM WAV for <c>/v1/audio/transcriptions</c>,
    /// and a WAV reply from <c>/v1/audio/speech</c> becomes samples for an AudioClip, with no temporary file. Reads PCM 8,
    /// 16, 24 and 32 bit and IEEE float 32, skips chunks it does not need, and accepts the streaming size
    /// (0xFFFFFFFF or 0) some servers write for the data chunk.
    /// </summary>
    public static class WavCodec
    {
        /// <summary>A 16-bit PCM WAV of interleaved samples (clamped to -1..1).</summary>
        public static byte[] Encode(float[] samples, int channels, int sampleRate)
        {
            if (channels < 1) throw new ArgumentOutOfRangeException(nameof(channels));
            if (sampleRate < 1) throw new ArgumentOutOfRangeException(nameof(sampleRate));
            samples = samples ?? new float[0];

            int dataBytes = samples.Length * 2;
            using (var stream = new MemoryStream(44 + dataBytes))
            using (var w = new BinaryWriter(stream))
            {
                w.Write(Encoding.ASCII.GetBytes("RIFF"));
                w.Write(36 + dataBytes);
                w.Write(Encoding.ASCII.GetBytes("WAVE"));
                w.Write(Encoding.ASCII.GetBytes("fmt "));
                w.Write(16);
                w.Write((short)1); // PCM
                w.Write((short)channels);
                w.Write(sampleRate);
                w.Write(sampleRate * channels * 2);
                w.Write((short)(channels * 2));
                w.Write((short)16);
                w.Write(Encoding.ASCII.GetBytes("data"));
                w.Write(dataBytes);
                foreach (float s in samples)
                {
                    float v = float.IsNaN(s) ? 0f : s < -1f ? -1f : s > 1f ? 1f : s;
                    w.Write((short)Math.Round(v * 32767f));
                }
                w.Flush();
                return stream.ToArray();
            }
        }

        /// <summary>Decodes a WAV file, or gives null with the reason.</summary>
        public static PcmAudio Decode(byte[] wav, out string error)
        {
            error = null;
            if (wav == null || wav.Length < 12 || Tag(wav, 0) != "RIFF" || Tag(wav, 8) != "WAVE")
            {
                error = "not a WAV file";
                return null;
            }

            int format = 0, channels = 0, rate = 0, bits = 0;
            int pos = 12;
            while (pos + 8 <= wav.Length)
            {
                string id = Tag(wav, pos);
                long size = BitConverter.ToUInt32(wav, pos + 4);
                int body = pos + 8;

                if (id == "fmt ")
                {
                    if (size < 16 || body + 16 > wav.Length) { error = "short fmt chunk"; return null; }
                    format = BitConverter.ToUInt16(wav, body);
                    channels = BitConverter.ToUInt16(wav, body + 2);
                    rate = (int)BitConverter.ToUInt32(wav, body + 4);
                    bits = BitConverter.ToUInt16(wav, body + 14);
                    if (format == 0xFFFE && size >= 26 && body + 26 <= wav.Length)
                        format = BitConverter.ToUInt16(wav, body + 24); // WAVE_FORMAT_EXTENSIBLE: the sub-format's first two bytes
                }
                else if (id == "data")
                {
                    if (channels < 1 || rate < 1) { error = "data before the fmt chunk"; return null; }
                    long available = wav.Length - body;
                    long length = size == 0 || size == 0xFFFFFFFF || size > available ? available : size;
                    return Convert(wav, body, (int)length, format, channels, rate, bits, out error);
                }

                pos = body + (int)Math.Min(size, int.MaxValue - body) + (int)(size & 1); // chunks are word-aligned
                if (pos < body) break;
            }

            error = "no data chunk";
            return null;
        }

        private static PcmAudio Convert(byte[] wav, int offset, int length, int format, int channels, int rate, int bits, out string error)
        {
            error = null;
            int bytesPerSample = bits / 8;
            if (bytesPerSample < 1 || bits % 8 != 0) { error = "unsupported sample size " + bits; return null; }
            bool isFloat = format == 3;
            if (!(format == 1 || (isFloat && bits == 32))) { error = "unsupported WAV format " + format; return null; }

            int count = length / bytesPerSample;
            count -= count % channels;
            var samples = new float[count];
            for (int i = 0; i < count; i++)
            {
                int p = offset + i * bytesPerSample;
                switch (bits)
                {
                    case 8: samples[i] = (wav[p] - 128) / 128f; break;
                    case 16: samples[i] = BitConverter.ToInt16(wav, p) / 32768f; break;
                    case 24:
                        int v24 = wav[p] | (wav[p + 1] << 8) | ((sbyte)wav[p + 2] << 16);
                        samples[i] = v24 / 8388608f;
                        break;
                    case 32:
                        samples[i] = isFloat ? BitConverter.ToSingle(wav, p) : BitConverter.ToInt32(wav, p) / 2147483648f;
                        break;
                    default:
                        error = "unsupported sample size " + bits;
                        return null;
                }
            }
            return new PcmAudio(samples, channels, rate);
        }

        private static string Tag(byte[] data, int offset) =>
            offset + 4 <= data.Length ? Encoding.ASCII.GetString(data, offset, 4) : string.Empty;
    }
}

using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Companion.Avatar
{
    // No browser, hostnames, redirects, proxy, cookies or ambient credentials. This client
    // accepts only an explicitly configured local port. It never discovers a service.
    internal sealed class PocketProtocol : IDisposable
    {
        internal const int StillLimit = 350 * 1024;
        internal const int WaveLimit = 8 * 1024 * 1024;
        readonly HttpClient _client;
        internal static bool ValidOrigin(string origin)
        {
            const string prefix = "http://127.0.0.1:";
            if (origin == null || !origin.StartsWith(prefix, StringComparison.Ordinal)) return false;
            string value = origin.Substring(prefix.Length);
            if (value.EndsWith("/", StringComparison.Ordinal)) value = value.Substring(0, value.Length - 1);
            if (value.Length == 0 || value.Length > 5 || value[0] == '0') return false;
            int port = 0;
            foreach (char c in value)
            {
                if (c < '0' || c > '9') return false;
                port = port * 10 + c - '0';
            }
            return port <= 65535;
        }

        internal PocketProtocol(string origin)
        {
            if (!ValidOrigin(origin)) throw new ArgumentException("Choose an explicit local HTTP port.");
            _client = new HttpClient(new HttpClientHandler {
                AllowAutoRedirect = false, UseCookies = false, UseProxy = false, UseDefaultCredentials = false
            }) { BaseAddress = new Uri(origin.TrimEnd('/') + "/v1/") };
        }

        internal struct Reply
        {
            public int status;
            public long sequence;
            public byte[] bytes;
            public string Text => Encoding.UTF8.GetString(bytes);
        }

        internal async Task<Reply> Request(string path, CancellationToken token, int limit = 65536, string body = null)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, path);
            if (body != null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                timeout.Token).ConfigureAwait(false);
            var reply = new Reply { status = (int)response.StatusCode };
            if (reply.status != 200) return reply;
            if (response.Headers.TryGetValues("X-Sequence", out var values))
                foreach (var value in values) long.TryParse(value, out reply.sequence);
            if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException();
            using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var data = new MemoryStream();
            var buffer = new byte[16384];
            int count;
            while ((count = await stream.ReadAsync(buffer, 0, buffer.Length, timeout.Token).ConfigureAwait(false)) > 0)
            {
                if (data.Length + count > limit) throw new InvalidDataException();
                data.Write(buffer, 0, count);
            }
            reply.bytes = data.ToArray();
            return reply;
        }

        // Check the encoded dimensions before asking Unity to allocate the decoded texture.
        internal static bool Portrait(byte[] b)
        {
            if (b == null || b.Length < 12 || b[0] != 255 || b[1] != 216) return false;
            int pos = 2;
            while (pos + 9 < b.Length && b[pos] == 255)
            {
                int type = b[pos + 1], length = (b[pos + 2] << 8) + b[pos + 3];
                if (length < 2 || pos + 2 + length > b.Length || type == 218) return false;
                if (type == 192 || type == 193 || type == 194)
                    return length >= 8 && b[pos + 5] == 2 && b[pos + 6] == 0 && b[pos + 7] == 2 && b[pos + 8] == 0;
                pos += 2 + length;
            }
            return false;
        }

        // Only signed PCM mono, little endian, 24 kHz. Accept padded metadata chunks.
        internal static float[] DecodeWave(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 44 || bytes.Length > WaveLimit) return null;
            using var r = new BinaryReader(new MemoryStream(bytes));
            if (r.ReadUInt32() != 0x46464952 || r.ReadUInt32() != bytes.Length - 8 ||
                r.ReadUInt32() != 0x45564157) return null;
            bool format = false;
            while (r.BaseStream.Position + 8 <= bytes.Length)
            {
                uint id = r.ReadUInt32();
                int n = r.ReadInt32();
                long next = r.BaseStream.Position + n;
                if (n < 0 || next > bytes.Length) return null;
                if (id == 0x20746d66)
                {
                    if (n < 16 || r.ReadUInt16() != 1 || r.ReadUInt16() != 1 || r.ReadInt32() != 24000 ||
                        r.ReadInt32() != 48000 || r.ReadUInt16() != 2 || r.ReadUInt16() != 16) return null;
                    format = true;
                }
                if (id == 0x61746164)
                {
                    if (!format || n == 0 || (n & 1) != 0) return null;
                    var samples = new float[n / 2];
                    for (int i = 0; i < samples.Length; ++i) samples[i] = r.ReadInt16() / 32768f;
                    return samples;
                }
                r.BaseStream.Position = next + (n & 1);
            }
            return null;
        }

        public void Dispose() => _client.Dispose();
    }
}

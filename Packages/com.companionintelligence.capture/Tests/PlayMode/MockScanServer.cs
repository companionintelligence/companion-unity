// The Scan server's session routes on a loopback port, for PlayMode tests of ScanCapture: POST /sessions,
// POST /sessions/:id/keyframes (multipart image and meta), POST /sessions/:id/finalize and DELETE /sessions/:id, with
// the replies Companion-Scan's server/main.ts gives. It records what it receives; nothing leaves this Mac.

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace Companion.Capture.Tests.PlayMode
{
    internal sealed class MockScanServer : IDisposable
    {
        internal sealed class Keyframe
        {
            public string SessionId;
            public string Meta;
            public int ImageBytes;
            public string ImageName;
            public string ImageType;
        }

        private readonly HttpListener _listener = new HttpListener();
        private readonly Thread _thread;
        private readonly object _lock = new object();
        private readonly List<string> _sessions = new List<string>();
        private readonly List<Keyframe> _keyframes = new List<Keyframe>();
        private readonly List<string> _finalized = new List<string>();
        private readonly List<string> _deleted = new List<string>();
        private int _failKeyframes;
        private volatile bool _running = true;

        public MockScanServer()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            Port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            BaseUrl = "http://127.0.0.1:" + Port;
            _listener.Prefixes.Add(BaseUrl + "/");
            _listener.Start();
            _thread = new Thread(Serve) { IsBackground = true, Name = "MockScanServer" };
            _thread.Start();
        }

        public int Port { get; }
        public string BaseUrl { get; }

        public string[] Sessions { get { lock (_lock) return _sessions.ToArray(); } }
        public Keyframe[] Keyframes { get { lock (_lock) return _keyframes.ToArray(); } }
        public string[] Finalized { get { lock (_lock) return _finalized.ToArray(); } }
        public string[] Deleted { get { lock (_lock) return _deleted.ToArray(); } }

        /// The next `count` keyframe uploads answer 503, as a server that is down for a moment would.
        public void FailNextKeyframes(int count)
        {
            lock (_lock) _failKeyframes = count;
        }

        private void Serve()
        {
            while (_running)
            {
                HttpListenerContext context;
                try
                {
                    context = _listener.GetContext();
                }
                catch (Exception)
                {
                    return; // stopped
                }
                try
                {
                    Handle(context);
                }
                catch (Exception e)
                {
                    Reply(context, 500, "{\"error\":" + JsonText.Quote(e.Message) + "}");
                }
            }
        }

        private void Handle(HttpListenerContext context)
        {
            HttpListenerRequest request = context.Request;
            string[] parts = request.Url.AbsolutePath.Trim('/').Split('/');
            string method = request.HttpMethod;

            if (method == "POST" && parts.Length == 1 && parts[0] == "sessions")
            {
                string id;
                lock (_lock)
                {
                    id = "sess-test-" + (_sessions.Count + 1);
                    _sessions.Add(id);
                }
                Reply(context, 201, "{\"sessionId\":\"" + id + "\",\"startedAt\":\"2026-11-25T00:00:00.000Z\",\"keyframeCount\":0}");
                return;
            }
            if (parts.Length >= 2 && parts[0] == "sessions")
            {
                string id = Uri.UnescapeDataString(parts[1]);
                bool known;
                lock (_lock) known = _sessions.Contains(id) && !_deleted.Contains(id);
                if (method == "DELETE" && parts.Length == 2)
                {
                    lock (_lock)
                    {
                        if (known) _deleted.Add(id);
                    }
                    Reply(context, known ? 200 : 404, known ? "{\"deleted\":true}" : "{\"error\":\"Session not found\"}");
                    return;
                }
                if (!known)
                {
                    Reply(context, 404, "{\"error\":\"Session not found\"}");
                    return;
                }
                if (method == "POST" && parts.Length == 3 && parts[2] == "keyframes")
                {
                    lock (_lock)
                    {
                        if (_failKeyframes > 0)
                        {
                            _failKeyframes--;
                            Reply(context, 503, "{\"error\":\"down for a moment\"}");
                            return;
                        }
                    }
                    byte[] body = ReadAll(request.InputStream);
                    Dictionary<string, Part> form = Multipart(body, request.ContentType);
                    if (!form.TryGetValue("image", out Part image) || image.FileName == null) { Reply(context, 400, "{\"error\":\"Missing image field\"}"); return; }
                    if (!form.TryGetValue("meta", out Part meta)) { Reply(context, 400, "{\"error\":\"Missing meta field\"}"); return; }
                    string metaText = Encoding.UTF8.GetString(meta.Data);
                    int index = JsonText.TryParse(metaText, out object parsed, out _) && parsed is Dictionary<string, object> m &&
                                m.TryGetValue("index", out object i) && i is double d ? (int)d : -1;
                    if (index < 0 || index >= ScanServer.MaxKeyframesPerSession) { Reply(context, 400, "{\"error\":\"index must be 0…1999\"}"); return; }
                    lock (_lock)
                    {
                        _keyframes.Add(new Keyframe { SessionId = id, Meta = metaText, ImageBytes = image.Data.Length, ImageName = image.FileName, ImageType = image.ContentType });
                    }
                    Reply(context, 200, "{\"ok\":true,\"index\":" + index + "}");
                    return;
                }
                if (method == "POST" && parts.Length == 3 && parts[2] == "finalize")
                {
                    int count;
                    lock (_lock)
                    {
                        _finalized.Add(id);
                        count = _keyframes.FindAll(k => k.SessionId == id).Count;
                    }
                    Reply(context, 200, "{\"sessionId\":\"" + id + "\",\"keyframeCount\":" + count + ",\"finalizedAt\":\"2026-11-25T00:00:01.000Z\"}");
                    return;
                }
            }
            Reply(context, 404, "{\"error\":\"not found\"}");
        }

        private sealed class Part
        {
            public string FileName;
            public string ContentType;
            public byte[] Data;
        }

        /// The fields of a multipart/form-data body, by name.
        private static Dictionary<string, Part> Multipart(byte[] body, string contentType)
        {
            var result = new Dictionary<string, Part>();
            int at = (contentType ?? "").IndexOf("boundary=", StringComparison.OrdinalIgnoreCase);
            if (at < 0) return result;
            string boundary = contentType.Substring(at + 9).Trim().Trim('"');
            int semicolon = boundary.IndexOf(';');
            if (semicolon >= 0) boundary = boundary.Substring(0, semicolon);
            byte[] marker = Encoding.ASCII.GetBytes("--" + boundary);
            int position = IndexOf(body, marker, 0);
            while (position >= 0)
            {
                int start = position + marker.Length;
                if (start + 2 <= body.Length && body[start] == '-' && body[start + 1] == '-') break; // the closing marker
                start += 2; // CRLF after the marker
                int headersEnd = IndexOf(body, Encoding.ASCII.GetBytes("\r\n\r\n"), start);
                if (headersEnd < 0) break;
                string headers = Encoding.UTF8.GetString(body, start, headersEnd - start);
                int next = IndexOf(body, marker, headersEnd + 4);
                if (next < 0) break;
                int dataEnd = next - 2; // the CRLF before the next marker
                var part = new Part
                {
                    FileName = Attribute(headers, "filename"),
                    ContentType = Header(headers, "Content-Type"),
                    Data = new byte[Math.Max(0, dataEnd - (headersEnd + 4))],
                };
                Array.Copy(body, headersEnd + 4, part.Data, 0, part.Data.Length);
                string name = Attribute(headers, "name");
                if (name != null) result[name] = part;
                position = next;
            }
            return result;
        }

        private static string Attribute(string headers, string name)
        {
            string key = " " + name + "=\"";
            int at = headers.IndexOf(key, StringComparison.OrdinalIgnoreCase);
            if (at < 0) key = ";" + name + "=\"";
            at = at >= 0 ? at : headers.IndexOf(key, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return null;
            int start = at + key.Length;
            int end = headers.IndexOf('"', start);
            return end < 0 ? null : headers.Substring(start, end - start);
        }

        private static string Header(string headers, string name)
        {
            foreach (string line in headers.Split(new[] { "\r\n" }, StringSplitOptions.None))
            {
                if (line.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase)) return line.Substring(name.Length + 1).Trim();
            }
            return null;
        }

        private static int IndexOf(byte[] haystack, byte[] needle, int from)
        {
            for (int i = Math.Max(0, from); i <= haystack.Length - needle.Length; i++)
            {
                int j = 0;
                while (j < needle.Length && haystack[i + j] == needle[j]) j++;
                if (j == needle.Length) return i;
            }
            return -1;
        }

        private static byte[] ReadAll(Stream stream)
        {
            using (var memory = new MemoryStream())
            {
                stream.CopyTo(memory);
                return memory.ToArray();
            }
        }

        private static void Reply(HttpListenerContext context, int status, string json)
        {
            byte[] data = Encoding.UTF8.GetBytes(json);
            context.Response.StatusCode = status;
            context.Response.ContentType = "application/json";
            context.Response.ContentLength64 = data.Length;
            context.Response.OutputStream.Write(data, 0, data.Length);
            context.Response.OutputStream.Close();
        }

        public void Dispose()
        {
            _running = false;
            try
            {
                _listener.Stop();
                _listener.Close();
            }
            catch (Exception)
            {
                // already stopped
            }
        }
    }
}

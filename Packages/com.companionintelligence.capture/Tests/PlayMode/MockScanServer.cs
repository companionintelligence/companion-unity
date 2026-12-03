// The Scan server's session routes on a loopback port, for PlayMode tests of ScanCapture: POST /sessions,
// POST /sessions/:id/keyframes (multipart image and meta), POST /sessions/:id/finalize and DELETE /sessions/:id (with
// ?withScans=1, the scans whose sidecar names the session too), and the scan's POST /upload-scan and DELETE /scans/:name,
// with the replies Companion-Scan's server/main.ts gives. It records what it receives; nothing leaves this Mac.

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

        internal sealed class Upload
        {
            public string StoredName;
            public string FileName;
            public string FileType;
            public byte[] Bytes;
            public string Metadata;
        }

        private readonly HttpListener _listener = new HttpListener();
        private readonly Thread _thread;
        private readonly object _lock = new object();
        private readonly List<string> _sessions = new List<string>();
        private readonly List<Keyframe> _keyframes = new List<Keyframe>();
        private readonly List<string> _finalized = new List<string>();
        private readonly List<string> _finalizeBodies = new List<string>();
        private readonly List<string> _deleted = new List<string>();
        private readonly List<Upload> _uploads = new List<Upload>();
        private readonly List<string> _deletedScans = new List<string>();
        private int _failKeyframes;
        private int _failFinalizes;
        private bool _holdJobs;
        private readonly List<string> _scanDeletesWaiting = new List<string>();
        private readonly List<string> _sessionDeletesWaiting = new List<string>();
        private int _refuseDeletes;
        /// The relay's listener when the server can go offline (Offline), else null.
        private readonly TcpListener _front;
        /// The port the HttpListener itself listens on.
        private readonly int _listenerPort;
        /// The relay's open connections, both ends of each: Offline closes them.
        private readonly List<TcpClient> _piped = new List<TcpClient>();
        private bool _offline;
        private int _unanswered;
        private int _failScanDeletes;
        private readonly List<KeyValuePair<string, string>> _authorizations = new List<KeyValuePair<string, string>>();
        private string _requiredToken;
        private bool _holdKeyframes;
        private int _heldKeyframes;
        private bool _holdUploadReplies;
        private int _heldUploadReplies;
        private volatile bool _running = true;

        /// A server that can go offline (<paramref name="canGoOffline"/>, see Offline) is reached through a relay on a port
        /// of its own, which passes each connection on to the listener byte for byte.
        public MockScanServer(bool canGoOffline = false)
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            _listenerPort = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            _listener.Prefixes.Add("http://127.0.0.1:" + _listenerPort + "/");
            _listener.Start();
            _thread = new Thread(Serve) { IsBackground = true, Name = "MockScanServer" };
            _thread.Start();
            Port = _listenerPort;
            if (canGoOffline)
            {
                _front = new TcpListener(IPAddress.Loopback, 0);
                _front.Start();
                Port = ((IPEndPoint)_front.LocalEndpoint).Port;
                new Thread(Relay) { IsBackground = true, Name = "MockScanServer relay" }.Start();
            }
            BaseUrl = "http://127.0.0.1:" + Port;
        }

        public int Port { get; }
        public string BaseUrl { get; }

        public string[] Sessions { get { lock (_lock) return _sessions.ToArray(); } }
        public Keyframe[] Keyframes { get { lock (_lock) return _keyframes.ToArray(); } }
        public string[] Finalized { get { lock (_lock) return _finalized.ToArray(); } }
        /// The JSON bodies of the finalize calls, in order.
        public string[] FinalizeBodies { get { lock (_lock) return _finalizeBodies.ToArray(); } }
        public string[] Deleted { get { lock (_lock) return _deleted.ToArray(); } }
        public Upload[] Uploads { get { lock (_lock) return _uploads.ToArray(); } }
        public string[] DeletedScans { get { lock (_lock) return _deletedScans.ToArray(); } }

        /// The next `count` keyframe uploads answer 503, as a server that is down for a moment would.
        public void FailNextKeyframes(int count)
        {
            lock (_lock) _failKeyframes = count;
        }

        /// The next `count` finalize calls answer 503, and are not recorded as finalized.
        public void FailNextFinalizes(int count)
        {
            lock (_lock) _failFinalizes = count;
        }

        /// The next `count` scan deletions answer 503, and delete nothing.
        public void FailNextScanDeletes(int count)
        {
            lock (_lock) _failScanDeletes = count;
        }

        /// While set, the jobs an upload starts (optimize, floor plan, place) still run: a delete of a scan or a session
        /// answers 202 and deletes nothing yet, and what it names is hidden (a finalize of the session answers 404), as
        /// Companion-Scan's server does since 2026-12-02 (server/scan_deletion.ts, server/session_deletion.ts). Asked again
        /// meanwhile, it answers 202 again. Cleared, the jobs have ended and what was taken is deleted (DeletedScans,
        /// Deleted): asked again, 404.
        public bool HoldJobs
        {
            get { lock (_lock) return _holdJobs; }
            set
            {
                lock (_lock)
                {
                    _holdJobs = value;
                    if (value) return;
                    _deletedScans.AddRange(_scanDeletesWaiting);
                    _scanDeletesWaiting.Clear();
                    _deleted.AddRange(_sessionDeletesWaiting);
                    _sessionDeletesWaiting.Clear();
                }
            }
        }

        /// The scans and sessions a delete was answered 202 for, which wait for HoldJobs to be cleared.
        public string[] DeletesWaiting
        {
            get
            {
                lock (_lock)
                {
                    var waiting = new List<string>(_scanDeletesWaiting);
                    waiting.AddRange(_sessionDeletesWaiting);
                    return waiting.ToArray();
                }
            }
        }

        /// The next `count` deletes of a scan or a session answer 409 and delete nothing, as a Scan server from before
        /// 2026-12-02 answered while a job ran on the scan.
        public void RefuseNextDeletes(int count)
        {
            lock (_lock) _refuseDeletes = count;
        }

        /// While set, the server cannot be reached: the relay closes the connections it has open, and each new one before
        /// reading a byte of it, so a request gets no response (status 0) and nothing is recorded but the count of them
        /// (Unanswered). Only for a server made with canGoOffline: HttpListener's own Response.Abort sends an empty 200 under
        /// Mono, and a stopped listener may not get its port back.
        public bool Offline
        {
            get { lock (_lock) return _offline; }
            set
            {
                if (_front == null) throw new InvalidOperationException("only a MockScanServer made with canGoOffline can go offline");
                TcpClient[] cut;
                lock (_lock)
                {
                    _offline = value;
                    cut = value ? _piped.ToArray() : new TcpClient[0];
                    if (value) _piped.Clear();
                }
                foreach (TcpClient connection in cut) connection.Close();
            }
        }

        /// How many connections the relay closed unread while Offline was set: one or more for each request sent meanwhile.
        public int Unanswered { get { lock (_lock) return _unanswered; } }

        /// Every request's "METHOD /path" and its Authorization header (null when it had none), in order.
        public KeyValuePair<string, string>[] Authorizations { get { lock (_lock) return _authorizations.ToArray(); } }

        /// While set, every request but `GET /health` without `Authorization: Bearer <token>` answers 401, as a Scan
        /// server with sign-in on does. Null: no sign-in needed (the default).
        public string RequiredToken
        {
            get { lock (_lock) return _requiredToken; }
            set { lock (_lock) _requiredToken = value; }
        }

        /// While set, a keyframe upload is read but neither recorded nor answered until it is cleared: an answer that
        /// has not come back yet (disposing the server drops it). The server answers one request at a time, so others
        /// wait too.
        public bool HoldKeyframes
        {
            get { lock (_lock) return _holdKeyframes; }
            set
            {
                lock (_lock)
                {
                    _holdKeyframes = value;
                    Monitor.PulseAll(_lock);
                }
            }
        }

        /// How many keyframe uploads HoldKeyframes has held so far.
        public int HeldKeyframes { get { lock (_lock) return _heldKeyframes; } }

        /// While set, a scan upload is stored (Uploads), but the reply that names it is held until this is cleared: the
        /// reply is on its way. Gone Offline meanwhile, the reply is lost (disposing the server drops it too). The server
        /// answers one request at a time, so others wait too.
        public bool HoldUploadReplies
        {
            get { lock (_lock) return _holdUploadReplies; }
            set
            {
                lock (_lock)
                {
                    _holdUploadReplies = value;
                    Monitor.PulseAll(_lock);
                }
            }
        }

        /// How many scan uploads HoldUploadReplies has held the reply of so far.
        public int HeldUploadReplies { get { lock (_lock) return _heldUploadReplies; } }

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
                    try
                    {
                        Reply(context, 500, "{\"error\":" + JsonText.Quote(e.Message) + "}");
                    }
                    catch (Exception)
                    {
                        // The connection is gone (the relay cut it): there is no one to answer.
                    }
                }
            }
        }

        /// Passes each connection to the relay's port on to the listener; while Offline, closes it unread.
        private void Relay()
        {
            while (_running)
            {
                TcpClient client;
                try
                {
                    client = _front.AcceptTcpClient();
                }
                catch (Exception)
                {
                    return; // stopped
                }
                bool offline;
                lock (_lock)
                {
                    offline = _offline;
                    if (offline) _unanswered++;
                }
                if (offline)
                {
                    client.Close();
                    continue;
                }
                var server = new TcpClient();
                try
                {
                    server.Connect(IPAddress.Loopback, _listenerPort);
                }
                catch (Exception)
                {
                    client.Close();
                    server.Close();
                    continue;
                }
                lock (_lock)
                {
                    _piped.Add(client);
                    _piped.Add(server);
                }
                Pipe(client, server);
                Pipe(server, client);
            }
        }

        /// Copies what <paramref name="from"/> receives to <paramref name="to"/> until either end closes, then closes both.
        private void Pipe(TcpClient from, TcpClient to)
        {
            new Thread(() =>
            {
                var buffer = new byte[16384];
                try
                {
                    NetworkStream source = from.GetStream();
                    NetworkStream target = to.GetStream();
                    int read;
                    while ((read = source.Read(buffer, 0, buffer.Length)) > 0) target.Write(buffer, 0, read);
                }
                catch (Exception)
                {
                    // cut (Offline, Dispose) or closed at the other end
                }
                finally
                {
                    lock (_lock)
                    {
                        _piped.Remove(from);
                        _piped.Remove(to);
                    }
                    from.Close();
                    to.Close();
                }
            }) { IsBackground = true, Name = "MockScanServer pipe" }.Start();
        }

        private void Handle(HttpListenerContext context)
        {
            HttpListenerRequest request = context.Request;
            string[] parts = request.Url.AbsolutePath.Trim('/').Split('/');
            string method = request.HttpMethod;

            string authorization = request.Headers["Authorization"];
            string required;
            lock (_lock)
            {
                _authorizations.Add(new KeyValuePair<string, string>(method + " " + request.Url.AbsolutePath, authorization));
                required = _requiredToken;
            }
            if (required != null && authorization != "Bearer " + required && !(method == "GET" && request.Url.AbsolutePath == "/health"))
            {
                ReadAll(request.InputStream); // read the upload before answering, so the client sees the 401 and not a reset
                Reply(context, 401, "{\"error\":\"unauthorized\"}");
                return;
            }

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
            if (method == "POST" && parts.Length == 1 && parts[0] == "upload-scan")
            {
                // server/main.ts: multipart { file (.glb), metadata? }; the stored name gets a time prefix.
                Dictionary<string, Part> form = Multipart(ReadAll(request.InputStream), request.ContentType);
                if (!form.TryGetValue("file", out Part file) || file.FileName == null) { Reply(context, 400, "{\"error\":\"Missing file field (expected .glb)\"}"); return; }
                string stored;
                lock (_lock)
                {
                    stored = "1764324000" + _uploads.Count + "_" + file.FileName;
                    _uploads.Add(new Upload
                    {
                        StoredName = stored,
                        FileName = file.FileName,
                        FileType = file.ContentType,
                        Bytes = file.Data,
                        Metadata = form.TryGetValue("metadata", out Part metadata) ? Encoding.UTF8.GetString(metadata.Data) : null,
                    });
                    if (_holdUploadReplies) _heldUploadReplies++;
                    while (_holdUploadReplies && _running) Monitor.Wait(_lock);
                    if (!_running) return; // disposed while held: the listener closes the connection
                }
                Reply(context, 200, "{\"filename\":" + JsonText.Quote(stored) + ",\"size\":" + file.Data.Length + ",\"job\":\"job-1\"}");
                return;
            }
            if (method == "DELETE" && parts.Length == 2 && parts[0] == "scans")
            {
                string name = Uri.UnescapeDataString(parts[1]);
                int status;
                lock (_lock)
                {
                    if (_failScanDeletes > 0)
                    {
                        _failScanDeletes--;
                        status = 503;
                    }
                    else if (_refuseDeletes > 0)
                    {
                        _refuseDeletes--;
                        status = 409;
                    }
                    else status = DeleteScanLocked(name);
                }
                Reply(context, status, DeleteReply(status, "Scan not found"));
                return;
            }
            if (parts.Length >= 2 && parts[0] == "sessions")
            {
                string id = Uri.UnescapeDataString(parts[1]);
                bool known;
                lock (_lock) known = _sessions.Contains(id) && !_deleted.Contains(id) && !_sessionDeletesWaiting.Contains(id);
                if (method == "DELETE" && parts.Length == 2)
                {
                    // server/session_deletion.ts: with ?withScans=1 the scans made from the session go too (here, those whose
                    // sidecar names it), each as DELETE /scans/:name takes it. The answer is 202 while any of it waits, else 200
                    // when any of it went, else 404.
                    bool withScans = request.QueryString["withScans"] == "1";
                    int status;
                    lock (_lock)
                    {
                        if (_refuseDeletes > 0)
                        {
                            _refuseDeletes--;
                            status = 409;
                        }
                        else
                        {
                            if (_sessionDeletesWaiting.Contains(id)) status = 202;
                            else if (!known) status = 404;
                            else if (_holdJobs)
                            {
                                _sessionDeletesWaiting.Add(id);
                                status = 202;
                            }
                            else
                            {
                                _deleted.Add(id);
                                status = 200;
                            }
                            if (withScans)
                            {
                                foreach (Upload upload in _uploads.ToArray())
                                {
                                    if (!JsonText.TryGetString(upload.Metadata ?? "", "sessionId", out string named) || named != id) continue;
                                    int scan = DeleteScanLocked(upload.StoredName);
                                    status = status == 202 || scan == 202 ? 202 : status == 200 || scan == 200 ? 200 : 404;
                                }
                            }
                        }
                    }
                    Reply(context, status, DeleteReply(status, "Session not found"));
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
                        if (_holdKeyframes) _heldKeyframes++;
                        while (_holdKeyframes && _running) Monitor.Wait(_lock);
                        if (!_running) return; // disposed while held: the listener closes the connection
                    }
                    lock (_lock)
                    {
                        _keyframes.Add(new Keyframe { SessionId = id, Meta = metaText, ImageBytes = image.Data.Length, ImageName = image.FileName, ImageType = image.ContentType });
                    }
                    Reply(context, 200, "{\"ok\":true,\"index\":" + index + "}");
                    return;
                }
                if (method == "POST" && parts.Length == 3 && parts[2] == "finalize")
                {
                    int count = 0;
                    bool refuse = false;
                    string body = Encoding.UTF8.GetString(ReadAll(request.InputStream));
                    lock (_lock)
                    {
                        if (_failFinalizes > 0)
                        {
                            _failFinalizes--;
                            refuse = true;
                        }
                        else
                        {
                            _finalized.Add(id);
                            _finalizeBodies.Add(body);
                            count = _keyframes.FindAll(k => k.SessionId == id).Count;
                        }
                    }
                    if (refuse)
                    {
                        Reply(context, 503, "{\"error\":\"down for a moment\"}");
                        return;
                    }
                    Reply(context, 200, "{\"sessionId\":\"" + id + "\",\"keyframeCount\":" + count + ",\"finalizedAt\":\"2026-11-25T00:00:01.000Z\"}");
                    return;
                }
            }
            Reply(context, 404, "{\"error\":\"not found\"}");
        }

        /// Deletes the scan stored as <paramref name="name"/>, as DELETE /scans/:name does, and says how: 202 while the jobs
        /// hold it (HoldJobs), 404 when there is no such scan or it is gone, else 200. Called under the lock.
        private int DeleteScanLocked(string name)
        {
            if (_scanDeletesWaiting.Contains(name)) return 202;
            if (!_uploads.Exists(u => u.StoredName == name) || _deletedScans.Contains(name)) return 404;
            if (_holdJobs)
            {
                _scanDeletesWaiting.Add(name);
                return 202;
            }
            _deletedScans.Add(name);
            return 200;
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

        /// The body of a delete's answer, in the shape server/scan_deletion.ts and server/session_deletion.ts give it, the
        /// messages shortened (the app reads only the status).
        private static string DeleteReply(int status, string notFound)
        {
            switch (status)
            {
                case 200:
                    return "{\"deleted\":true}";
                case 202:
                    return "{\"ok\":true,\"pending\":true,\"message\":\"A job was still working on this scan. It has been asked to stop, " +
                           "and it will be deleted as soon as it has ended. Ask again to see when it is gone: the answer is then 404.\"}";
                case 404:
                    return "{\"error\":\"" + notFound + "\"}";
                case 409:
                    return "{\"error\":\"A job is running on this scan\"}";
                default:
                    return "{\"error\":\"down for a moment\"}";
            }
        }

        public void Dispose()
        {
            _running = false;
            TcpClient[] piped;
            lock (_lock)
            {
                Monitor.PulseAll(_lock); // lets a held keyframe or upload reply go
                piped = _piped.ToArray();
                _piped.Clear();
            }
            try
            {
                _front?.Stop();
            }
            catch (Exception)
            {
                // already stopped
            }
            foreach (TcpClient connection in piped) connection.Close();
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

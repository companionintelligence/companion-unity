// The Scan server's session routes on a loopback port, for PlayMode tests of ScanCapture: POST /sessions,
// GET /sessions/:id, POST /sessions/:id/keyframes (multipart image and meta, and depth when there is one), POST /sessions/:id/finalize and
// DELETE /sessions/:id (with ?withScans=1, the scans whose sidecar names the session too), and the scan's POST
// /upload-scan, HEAD and DELETE /scans/:name, with the replies Companion-Scan's server/main.ts gives, and GET
// /authenticate/status and /authenticate/whoami. GET /projects and GET /worlds/:slug/scans/:scanId/geo-pose answer what
// a test sets (PlacesJson, SetScanGeoPose). It records what it receives; nothing leaves this Mac.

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
            /// The depth map's PNG (the `depth` part), when one went with the keyframe.
            public byte[] DepthBytes;
        }

        internal sealed class Upload
        {
            public string StoredName;
            public string FileName;
            public string FileType;
            public byte[] Bytes;
            public string Metadata;
        }

        /// What something that is not the Scan server answers a request with that was meant for it (AnswerAs).
        internal sealed class Stranger
        {
            public readonly int Status;
            public readonly string Body;
            public readonly string ContentType;

            public Stranger(int status, string body, string contentType)
            {
                Status = status;
                Body = body;
                ContentType = contentType;
            }

            public override string ToString() => Status + " " + Body.Trim();
        }

        /// A network's sign-in page: 200, whatever is asked.
        internal static readonly Stranger SignInPage = new Stranger(200, "<!doctype html><title>Sign in</title>", "text/html; charset=utf-8");

        /// A file server that has the address now.
        internal static readonly Stranger FileServer = new Stranger(405, "<h1>405 Not Allowed</h1>", "text/html");

        /// The Scan server's web front while the server behind it is down: a failure, but not in the server's words. Not one
        /// of Strangers: uploads and deletes are tried again at once after it.
        internal static readonly Stranger WebFront = new Stranger(502, "", "text/plain");

        /// A proxy, or another server, that takes nothing as large as this.
        internal static readonly Stranger SmallProxy = new Stranger(413, "<h1>413 Request Entity Too Large</h1>", "text/html");

        /// The first two; a proxy while the server's app restarts; another API, whose 404 names no session; a server that cannot
        /// read the request; and the Scan server itself, called by a host name it does not take.
        internal static readonly Stranger[] Strangers =
        {
            SignInPage,
            FileServer,
            new Stranger(404, "404 page not found\n", "text/plain; charset=utf-8"),
            new Stranger(404, "{\"message\":\"Cannot POST\",\"error\":\"Not Found\",\"statusCode\":404}", "application/json"),
            new Stranger(400, "<h1>400 Bad Request</h1>", "text/html"),
            new Stranger(421, "{\"error\":\"This server does not answer to that name\"}", "application/json"),
        };

        private readonly HttpListener _listener;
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
        private int _failFinalizeStatus;
        private bool _holdJobs;
        private readonly List<string> _scanDeletesWaiting = new List<string>();
        private readonly List<string> _sessionDeletesWaiting = new List<string>();
        private int _refuseDeletes;
        /// The relay's listener when the server can go offline or drop a request (canGoOffline), else null.
        private readonly TcpListener _front;
        /// The port the HttpListener itself listens on.
        private readonly int _listenerPort;
        /// The relay's open connections, both ends of each: Offline closes them.
        private readonly List<TcpClient> _piped = new List<TcpClient>();
        /// Each relayed connection's two ends, by the port the relay reaches the listener from: the request's RemoteEndPoint.
        private readonly Dictionary<int, TcpClient[]> _relayed = new Dictionary<int, TcpClient[]>();
        private bool _offline;
        private int _unanswered;
        private int _failScanDeletes;
        private int _failScanUploads;
        private readonly List<KeyValuePair<string, string>> _authorizations = new List<KeyValuePair<string, string>>();
        private string _requiredToken;
        private string _notAllowedToken;
        private Refusal _refuseWith;
        private int _dropUploads;
        private readonly List<string> _uploadKeys = new List<string>();
        private bool _holdKeyframes;
        private int _heldKeyframes;
        private bool _holdUploadReplies;
        private int _heldUploadReplies;
        private bool _holdSignInChecks;
        private int _heldSignInChecks;
        private string _placesJson = "[]";
        private readonly Dictionary<string, string> _geoPoses = new Dictionary<string, string>();
        private readonly List<string> _geoPoseRequests = new List<string>();
        private bool _holdSessions;
        private int _heldSessions;
        private bool _holdScanDeletes;
        private int _heldScanDeletes;
        private bool _holdFinalizeReplies;
        private int _heldFinalizeReplies;
        private bool _noSessionDeleteRoute;
        private bool _sessionDeleteWithoutScans;
        private int _scanUploadStatus;
        private Stranger _stranger;
        private Func<string, bool> _strangerTakes;
        private volatile bool _running = true;
        private static int s_sessionCount;

        /// A server that can go offline or drop a request (<paramref name="canGoOffline"/>: see Offline, Refusal.Dropped and
        /// DropNextUploads) is reached through a relay on a port of its own, which passes each connection on to the listener
        /// byte for byte.
        public MockScanServer(bool canGoOffline = false, int firstCandidate = 0)
        {
            // Mono's HttpListener cannot bind port zero. Another test can take the probe's port
            // before Start. Only retry binding, never the request or the test itself.
            for (int attempt = 0; ; attempt++)
            {
                _listenerPort = attempt == 0 && firstCandidate != 0 ? firstCandidate : FreePort();
                _listener = new HttpListener();
                _listener.Prefixes.Add("http://127.0.0.1:" + _listenerPort + "/");
                try
                {
                    _listener.Start();
                    break;
                }
                catch (Exception e) when (e is SocketException || e is HttpListenerException)
                {
                    _listener.Close();
                    if (attempt >= 3) throw;
                }
            }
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

        private static int FreePort()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            try { return ((IPEndPoint)probe.LocalEndpoint).Port; }
            finally { probe.Stop(); }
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

        /// The next `count` finalize calls answer `status` (503 by default), and are not recorded as finalized.
        public void FailNextFinalizes(int count, int status = 503)
        {
            lock (_lock)
            {
                _failFinalizes = count;
                _failFinalizeStatus = status;
            }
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

        /// While set, DELETE /sessions/:id answers 404 with the plain text a server without that route answers (Hono's
        /// default for a route it does not have), and deletes nothing.
        public bool NoSessionDeleteRoute
        {
            get { lock (_lock) return _noSessionDeleteRoute; }
            set { lock (_lock) _noSessionDeleteRoute = value; }
        }

        /// While set, DELETE /sessions/:id ignores ?withScans=1 and answers without `scans`, as a server from before that
        /// query did: the session's frames go, and the scans made from the session stay.
        public bool SessionDeleteWithoutScans
        {
            get { lock (_lock) return _sessionDeleteWithoutScans; }
            set { lock (_lock) _sessionDeleteWithoutScans = value; }
        }

        /// While set, POST /sessions opens a session (Sessions) but holds the reply until this is cleared (disposing the
        /// server drops it). The server answers one request at a time, so others wait too.
        public bool HoldSessions
        {
            get { lock (_lock) return _holdSessions; }
            set
            {
                lock (_lock)
                {
                    _holdSessions = value;
                    Monitor.PulseAll(_lock);
                }
            }
        }

        /// How many session replies HoldSessions has held so far.
        public int HeldSessions { get { lock (_lock) return _heldSessions; } }

        /// While set, a finalize is done (Finalized), or refused (FailNextFinalizes), but its reply is held until this is
        /// cleared: the reply is on its way (disposing the server drops it). The server answers one request at a time, so
        /// others wait too.
        public bool HoldFinalizeReplies
        {
            get { lock (_lock) return _holdFinalizeReplies; }
            set
            {
                lock (_lock)
                {
                    _holdFinalizeReplies = value;
                    Monitor.PulseAll(_lock);
                }
            }
        }

        /// How many finalizes HoldFinalizeReplies has held the reply of so far.
        public int HeldFinalizeReplies { get { lock (_lock) return _heldFinalizeReplies; } }

        /// While set, a scan's delete is neither done nor answered until it is cleared (disposing the server drops it). The
        /// server answers one request at a time, so others wait too.
        public bool HoldScanDeletes
        {
            get { lock (_lock) return _holdScanDeletes; }
            set
            {
                lock (_lock)
                {
                    _holdScanDeletes = value;
                    Monitor.PulseAll(_lock);
                }
            }
        }

        /// How many scan deletes HoldScanDeletes has held so far.
        public int HeldScanDeletes { get { lock (_lock) return _heldScanDeletes; } }

        /// Someone deletes the scan stored as <paramref name="name"/> on the server itself, where the app does not see it. It
        /// joins DeletedScans.
        public void DeleteScanByHand(string name)
        {
            lock (_lock) _deletedScans.Add(name);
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

        /// The next `count` scan uploads are read, then answer 503 and store nothing. The client tries one scan's upload
        /// UploadPolicy.Attempts times, so that many fail it.
        public void FailNextScanUploads(int count)
        {
            lock (_lock) _failScanUploads = count;
        }

        /// What `GET /projects` answers: the Places as Companion-Scan's server lists them (an empty list at first).
        public string PlacesJson
        {
            get { lock (_lock) return _placesJson; }
            set { lock (_lock) _placesJson = value; }
        }

        /// What `GET /worlds/<paramref name="worldSlug"/>/scans/<paramref name="scanId"/>/geo-pose` answers (200); any other
        /// world or scan is answered 404, as the route answers one it does not hold.
        public void SetScanGeoPose(string worldSlug, string scanId, string replyJson)
        {
            lock (_lock) _geoPoses[worldSlug + "/" + scanId] = replyJson;
        }

        /// The world and the scan of each geo-pose request, "slug/scanId", unescaped, in order.
        public string[] GeoPoseRequests { get { lock (_lock) return _geoPoseRequests.ToArray(); } }

        /// While set (not 0), scan uploads are read, answer with this status and store nothing, as a server that will not
        /// take the scan (413: too large) would.
        public int ScanUploadStatus
        {
            get { lock (_lock) return _scanUploadStatus; }
            set { lock (_lock) _scanUploadStatus = value; }
        }

        /// From now on <paramref name="stranger"/> has the server's address, and answers the requests
        /// <paramref name="which"/> takes by their "METHOD /path" (null: every one). Each is read whole and answered so, and
        /// the server records nothing of it but Authorizations and UploadKeys. Null: the server has its address back.
        public void AnswerAs(Stranger stranger, Func<string, bool> which = null)
        {
            lock (_lock)
            {
                _stranger = stranger;
                _strangerTakes = which;
            }
        }

        /// A session the server has with no request for it, as one an earlier run of the app opened: its id.
        public string PlantSession()
        {
            lock (_lock)
            {
                string id = "sess-test-" + Interlocked.Increment(ref s_sessionCount);
                _sessions.Add(id);
                return id;
            }
        }

        /// Every request's "METHOD /path" and its Authorization header (null when it had none), in order.
        public KeyValuePair<string, string>[] Authorizations { get { lock (_lock) return _authorizations.ToArray(); } }

        /// While set, every request but `GET /health` and `/authenticate/*` without `Authorization: Bearer <token>` answers
        /// 401, as a Scan server with sign-in on does (RefuseWith says how). Null: no sign-in needed (the default).
        public string RequiredToken
        {
            get { lock (_lock) return _requiredToken; }
            set { lock (_lock) _requiredToken = value; }
        }

        /// A token whose account this server does not take, one taken off its allowlist: `/authenticate/whoami` answers it
        /// 403, as server/portal_auth.ts does, and every other request refuses it as any token but RequiredToken (401).
        public string NotAllowedToken
        {
            get { lock (_lock) return _notAllowedToken; }
            set { lock (_lock) _notAllowedToken = value; }
        }

        /// How a request RequiredToken refuses is answered.
        public enum Refusal
        {
            /// The body is read, then 401: the client always sees the 401 (the default).
            AfterReading,
            /// 401 before the body is read, as server/main.ts's session guard answers, and the connection closed without
            /// reading the rest: a client still sending a large body may see no response at all.
            BeforeReading,
            /// No answer, the connection dropped: all a phone on a slow link sees of the refusal of a large upload. Only for a
            /// server made with canGoOffline, whose relay cuts the connection (see Drop).
            Dropped,
        }

        public Refusal RefuseWith
        {
            get { lock (_lock) return _refuseWith; }
            set
            {
                if (value == Refusal.Dropped) MustDrop();
                lock (_lock) _refuseWith = value;
            }
        }

        /// The next `count` scan uploads that pass the sign-in are dropped without an answer, before they are read: a reply
        /// lost on the way. Only for a server made with canGoOffline (see Drop).
        public void DropNextUploads(int count)
        {
            if (count > 0) MustDrop();
            lock (_lock) _dropUploads = count;
        }

        private void MustDrop()
        {
            if (_front == null) throw new InvalidOperationException("only a MockScanServer made with canGoOffline can drop a request");
        }

        /// The Idempotency-Key header of every scan upload that came in, in order (null when one had none), the refused
        /// and dropped ones included.
        public string[] UploadKeys { get { lock (_lock) return _uploadKeys.ToArray(); } }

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
        /// reply is on its way, as is a refusal for ScanUploadStatus. Gone Offline meanwhile, the reply is lost (disposing
        /// the server drops it too). The server answers one request at a time, so others wait too.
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

        /// While set, `GET /authenticate/status` is neither answered nor let go until it is cleared or the server disposed:
        /// an upload's sign-in check still out. The server answers one request at a time, so others wait too.
        public bool HoldSignInChecks
        {
            get { lock (_lock) return _holdSignInChecks; }
            set
            {
                lock (_lock)
                {
                    _holdSignInChecks = value;
                    Monitor.PulseAll(_lock);
                }
            }
        }

        /// How many scan uploads HoldUploadReplies has held the reply of so far.
        public int HeldUploadReplies { get { lock (_lock) return _heldUploadReplies; } }

        /// How many sign-in checks HoldSignInChecks has held so far.
        public int HeldSignInChecks { get { lock (_lock) return _heldSignInChecks; } }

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
                int port = ((IPEndPoint)server.Client.LocalEndPoint).Port;
                lock (_lock)
                {
                    _piped.Add(client);
                    _piped.Add(server);
                    _relayed[port] = new[] { client, server };
                }
                Pipe(client, server, port);
                Pipe(server, client, port);
            }
        }

        /// Copies what <paramref name="from"/> receives to <paramref name="to"/> until either end closes, then closes both.
        private void Pipe(TcpClient from, TcpClient to, int port)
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
                        _relayed.Remove(port);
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
            string notAllowed;
            Refusal refusal;
            Stranger stranger;
            lock (_lock)
            {
                string call = method + " " + request.Url.AbsolutePath;
                _authorizations.Add(new KeyValuePair<string, string>(call, authorization));
                stranger = _strangerTakes == null || _strangerTakes(call) ? _stranger : null;
                if (method == "POST" && request.Url.AbsolutePath == ScanServer.UploadScanPath) _uploadKeys.Add(request.Headers[ScanServer.UploadKeyHeader]);
                required = _requiredToken;
                notAllowed = _notAllowedToken;
                refusal = _refuseWith;
            }
            if (stranger != null)
            {
                ReadAll(request.InputStream); // an upload whole, so the client sees the answer and not a reset
                Reply(context, stranger.Status, stranger.Body, stranger.ContentType);
                return;
            }
            // server/main.ts: both are open, and whoami reads the token itself.
            if (method == "GET" && request.Url.AbsolutePath == ScanServer.SignInStatusPath)
            {
                lock (_lock)
                {
                    if (_holdSignInChecks) _heldSignInChecks++;
                    while (_holdSignInChecks && _running) Monitor.Wait(_lock);
                    if (!_running) return; // disposed while held: the listener closes the connection
                }
                Reply(context, 200, "{\"enabled\":" + (required != null ? "true" : "false") + "}");
                return;
            }
            if (method == "GET" && request.Url.AbsolutePath == ScanServer.WhoAmIPath)
            {
                if (required != null && authorization == "Bearer " + required)
                {
                    Reply(context, 200, "{\"sub\":\"sub-test\",\"email\":\"test@example.com\",\"name\":\"Test\",\"via\":\"shell-token\"}");
                }
                else if (notAllowed != null && authorization == "Bearer " + notAllowed)
                {
                    Reply(context, 403, "{\"error\":\"Not authorized for this scanner\"}");
                }
                else
                {
                    Reply(context, 401, "{\"error\":\"Not signed in\"}");
                }
                return;
            }
            if (required != null && authorization != "Bearer " + required && !(method == "GET" && request.Url.AbsolutePath == "/health"))
            {
                Refuse(context, refusal);
                return;
            }

            if (method == "POST" && parts.Length == 1 && parts[0] == "sessions")
            {
                string id;
                lock (_lock)
                {
                    // Numbered across the test run, not per server: a keyframe a test leaves on the device can never
                    // pass for one of a later test's sessions, whatever port that server gets.
                    id = "sess-test-" + Interlocked.Increment(ref s_sessionCount);
                    _sessions.Add(id);
                    if (_holdSessions) _heldSessions++;
                    while (_holdSessions && _running) Monitor.Wait(_lock);
                    if (!_running) return; // disposed while held: the listener closes the connection
                }
                Reply(context, 201, "{\"sessionId\":\"" + id + "\",\"startedAt\":\"2026-11-25T00:00:00.000Z\",\"keyframeCount\":0}");
                return;
            }
            if (method == "GET" && parts.Length == 1 && parts[0] == "projects")
            {
                string places;
                lock (_lock) places = _placesJson;
                Reply(context, 200, places);
                return;
            }
            if (method == "GET" && parts.Length == 5 && parts[0] == "worlds" && parts[2] == "scans" && parts[4] == "geo-pose")
            {
                string key = Uri.UnescapeDataString(parts[1]) + "/" + Uri.UnescapeDataString(parts[3]);
                string reply;
                lock (_lock)
                {
                    _geoPoseRequests.Add(key);
                    _geoPoses.TryGetValue(key, out reply);
                }
                if (reply != null) Reply(context, 200, reply);
                else Reply(context, 404, "{\"error\":\"Scan not found in this Place.\"}");
                return;
            }
            if (method == "POST" && parts.Length == 1 && parts[0] == "upload-scan")
            {
                bool drop = false;
                lock (_lock)
                {
                    if (_dropUploads > 0)
                    {
                        _dropUploads--;
                        drop = true;
                    }
                }
                if (drop)
                {
                    Drop(context);
                    return;
                }
                // server/main.ts: multipart { file (.glb), metadata? }; the stored name gets a time prefix.
                Dictionary<string, Part> form = Multipart(ReadAll(request.InputStream), request.ContentType);
                if (!form.TryGetValue("file", out Part file) || file.FileName == null) { Reply(context, 400, "{\"error\":\"Missing file field (expected .glb)\"}"); return; }
                bool refuse = false;
                int status;
                lock (_lock)
                {
                    status = _scanUploadStatus;
                    if (status == 0 && _failScanUploads > 0)
                    {
                        _failScanUploads--;
                        refuse = true;
                    }
                }
                if (status != 0)
                {
                    lock (_lock)
                    {
                        if (_holdUploadReplies) _heldUploadReplies++;
                        while (_holdUploadReplies && _running) Monitor.Wait(_lock);
                        if (!_running) return; // disposed while held: the listener closes the connection
                    }
                    Reply(context, status, "{\"error\":\"refused\"}");
                    return;
                }
                if (refuse)
                {
                    Reply(context, 503, "{\"error\":\"down for a moment\"}");
                    return;
                }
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
            if (method == "HEAD" && parts.Length == 2 && parts[0] == "scans")
            {
                // server/main.ts has GET /scans/:filename, and Hono answers HEAD with it, less its body.
                string name = Uri.UnescapeDataString(parts[1]);
                bool there;
                lock (_lock) there = _uploads.Exists(u => u.StoredName == name) && !_deletedScans.Contains(name) && !_scanDeletesWaiting.Contains(name);
                if (there) Reply(context, 200, "", ScanServer.GlbType);
                else Reply(context, 404, "{\"error\":\"Scan not found\"}");
                return;
            }
            if (method == "DELETE" && parts.Length == 2 && parts[0] == "scans")
            {
                string name = Uri.UnescapeDataString(parts[1]);
                int status;
                lock (_lock)
                {
                    if (_holdScanDeletes) _heldScanDeletes++;
                    while (_holdScanDeletes && _running) Monitor.Wait(_lock);
                    if (!_running) return; // disposed while held: the listener closes the connection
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
                Reply(context, status, DeleteReply(status, "Scan not found", "{\"ok\":true,\"filename\":" + JsonText.Quote(name) + "}"));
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
                    if (NoSessionDeleteRoute)
                    {
                        Reply(context, 404, "404 Not Found", "text/plain; charset=UTF-8");
                        return;
                    }
                    if (SessionDeleteWithoutScans) withScans = false;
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
                    string rest = withScans ? "\"scans\":[]" : "\"bytes\":1";
                    Reply(context, status, DeleteReply(status, "Session not found",
                                                       "{\"ok\":true,\"sessionId\":" + JsonText.Quote(id) + "," + rest + "}"));
                    return;
                }
                if (!known)
                {
                    ReadAll(request.InputStream); // a keyframe's upload whole, so the client sees the 404 and not a reset
                    Reply(context, 404, "{\"error\":\"Session not found\"}");
                    return;
                }
                if (method == "GET" && parts.Length == 2)
                {
                    // The session's record and the indices of the keyframes it holds.
                    var indices = new List<int>();
                    lock (_lock)
                    {
                        foreach (Keyframe keyframe in _keyframes)
                        {
                            if (keyframe.SessionId == id) indices.Add(IndexOfKeyframe(keyframe.Meta));
                        }
                    }
                    Reply(context, 200, "{\"sessionId\":" + JsonText.Quote(id) + ",\"keyframeCount\":" + indices.Count +
                                        ",\"keyframeIndices\":[" + string.Join(",", indices) + "]}");
                    return;
                }
                if (method == "POST" && parts.Length == 3 && parts[2] == "keyframes")
                {
                    lock (_lock)
                    {
                        if (_failKeyframes > 0)
                        {
                            _failKeyframes--;
                            ReadAll(request.InputStream); // answered unread, Windows can reset the connection, and no 503 arrives
                            Reply(context, 503, "{\"error\":\"down for a moment\"}");
                            return;
                        }
                    }
                    byte[] body = ReadAll(request.InputStream);
                    Dictionary<string, Part> form = Multipart(body, request.ContentType);
                    if (!form.TryGetValue("image", out Part image) || image.FileName == null) { Reply(context, 400, "{\"error\":\"Missing image field\"}"); return; }
                    if (!form.TryGetValue("meta", out Part meta)) { Reply(context, 400, "{\"error\":\"Missing meta field\"}"); return; }
                    string metaText = Encoding.UTF8.GetString(meta.Data);
                    int index = IndexOfKeyframe(metaText);
                    if (index < 0 || index >= ScanServer.MaxKeyframesPerSession) { Reply(context, 400, "{\"error\":\"index must be 0…1999\"}"); return; }
                    lock (_lock)
                    {
                        if (_holdKeyframes) _heldKeyframes++;
                        while (_holdKeyframes && _running) Monitor.Wait(_lock);
                        if (!_running) return; // disposed while held: the listener closes the connection
                    }
                    lock (_lock)
                    {
                        _keyframes.Add(new Keyframe
                        {
                            SessionId = id,
                            Meta = metaText,
                            ImageBytes = image.Data.Length,
                            ImageName = image.FileName,
                            ImageType = image.ContentType,
                            DepthBytes = form.TryGetValue("depth", out Part depth) ? depth.Data : null,
                        });
                    }
                    Reply(context, 200, "{\"ok\":true,\"index\":" + index + "}");
                    return;
                }
                if (method == "POST" && parts.Length == 3 && parts[2] == "finalize")
                {
                    int count = 0;
                    int refuse = 0;
                    string body = Encoding.UTF8.GetString(ReadAll(request.InputStream));
                    lock (_lock)
                    {
                        if (_failFinalizes > 0)
                        {
                            _failFinalizes--;
                            refuse = _failFinalizeStatus;
                        }
                        else
                        {
                            _finalized.Add(id);
                            _finalizeBodies.Add(body);
                            count = _keyframes.FindAll(k => k.SessionId == id).Count;
                        }
                        if (_holdFinalizeReplies) _heldFinalizeReplies++;
                        while (_holdFinalizeReplies && _running) Monitor.Wait(_lock);
                        if (!_running) return; // disposed while held: the listener closes the connection
                    }
                    if (refuse != 0)
                    {
                        Reply(context, refuse, refuse < 500 ? "{\"error\":\"refused\"}" : "{\"error\":\"down for a moment\"}");
                        return;
                    }
                    Reply(context, 200, "{\"sessionId\":\"" + id + "\",\"keyframeCount\":" + count + ",\"finalizedAt\":\"2026-11-25T00:00:01.000Z\"}");
                    return;
                }
            }
            Reply(context, 404, "{\"error\":\"not found\"}");
        }

        private static int IndexOfKeyframe(string meta) =>
            JsonText.TryParse(meta, out object parsed, out _) && parsed is Dictionary<string, object> m &&
            m.TryGetValue("index", out object i) && i is double d ? (int)d : -1;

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

        /// A 401 for a request without the token, as RefuseWith says.
        private void Refuse(HttpListenerContext context, Refusal how)
        {
            switch (how)
            {
                case Refusal.Dropped:
                    Drop(context);
                    return;
                case Refusal.BeforeReading:
                    // "Connection: close" makes the listener close the connection once the 401 is written, without reading
                    // the rest of the body first.
                    context.Response.KeepAlive = false;
                    Reply(context, 401, "{\"error\":\"unauthorized\"}");
                    return;
                default:
                    ReadAll(context.Request.InputStream); // read the upload before answering, so the client sees the 401 and not a reset
                    Reply(context, 401, "{\"error\":\"unauthorized\"}");
                    return;
            }
        }

        /// Closes both ends of the relayed connection a request came in on, before any answer: the client sees the
        /// connection close with no response (status 0), as when it drops on the way. HttpListener's Response.Abort alone
        /// does not do that under Mono, where it sends an empty 200 first.
        private void Drop(HttpListenerContext context)
        {
            TcpClient[] ends;
            lock (_lock)
            {
                if (!_relayed.TryGetValue(context.Request.RemoteEndPoint.Port, out ends))
                    throw new InvalidOperationException("the request to drop did not come through the relay");
                _relayed.Remove(context.Request.RemoteEndPoint.Port);
                foreach (TcpClient end in ends) _piped.Remove(end);
            }
            foreach (TcpClient end in ends) end.Close();
            try
            {
                context.Response.Abort(); // the listener lets the request go: what it sends now reaches no one
            }
            catch (Exception)
            {
                // its end of the connection is gone already
            }
        }

        private static void Reply(HttpListenerContext context, int status, string json, string contentType = "application/json")
        {
            byte[] data = context.Request.HttpMethod == "HEAD" ? new byte[0] : Encoding.UTF8.GetBytes(json);
            context.Response.StatusCode = status;
            context.Response.ContentType = contentType;
            context.Response.ContentLength64 = data.Length;
            context.Response.OutputStream.Write(data, 0, data.Length);
            context.Response.OutputStream.Close();
        }

        /// The body of a delete's answer, in the shape server/scan_deletion.ts and server/session_deletion.ts give it, the
        /// messages shortened: <paramref name="deleted"/> is the 200's, which names what went.
        private static string DeleteReply(int status, string notFound, string deleted)
        {
            switch (status)
            {
                case 200:
                    return deleted;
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
                _relayed.Clear();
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

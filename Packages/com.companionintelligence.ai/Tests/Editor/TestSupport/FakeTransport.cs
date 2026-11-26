using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Companion.Core.Net;

namespace Companion.AI.Tests
{
    /// <summary>
    /// A scripted HTTP transport on the core package's seam. Requests wait until the test answers them
    /// (<see cref="Respond"/>), unless a responder for their URL answers at once. A cancelled request completes the way
    /// UnityWebRequest's abort does: no status and "Request aborted". The test's thread completes every task, so the
    /// clients' callbacks run inline and the assertions after a <see cref="Respond"/> see them.
    /// </summary>
    internal sealed class FakeTransport : IHttpTransport
    {
        public sealed class Call
        {
            public HttpCall Request;
            public TaskCompletionSource<HttpReply> Reply;
            public bool Aborted;
            public bool IsDone => Reply.Task.IsCompleted;
            public string BodyText => Request.Body == null ? string.Empty : Encoding.UTF8.GetString(Request.Body);
            public string Header(string name) => Request.Headers.TryGetValue(name, out var value) ? value : null;
        }

        public readonly List<Call> Calls = new List<Call>();
        private readonly List<KeyValuePair<Func<HttpCall, bool>, Func<HttpCall, HttpReply>>> _responders =
            new List<KeyValuePair<Func<HttpCall, bool>, Func<HttpCall, HttpReply>>>();

        public IEnumerable<Call> Open => Calls.Where(c => !c.IsDone);

        /// <summary>Answers every request whose URL ends with <paramref name="path"/> at once.</summary>
        public FakeTransport When(string path, Func<HttpCall, HttpReply> respond)
        {
            _responders.Add(new KeyValuePair<Func<HttpCall, bool>, Func<HttpCall, HttpReply>>(
                c => c.Url.EndsWith(path, StringComparison.Ordinal), respond));
            return this;
        }

        public Task<HttpReply> SendAsync(HttpCall request, CancellationToken cancellation = default)
        {
            var call = new Call { Request = request, Reply = new TaskCompletionSource<HttpReply>() };
            Calls.Add(call);
            foreach (var responder in _responders)
            {
                if (!responder.Key(request)) continue;
                call.Reply.SetResult(responder.Value(request));
                return call.Reply.Task;
            }
            if (cancellation.IsCancellationRequested) Abort(call);
            else cancellation.Register(() => Abort(call));
            return call.Reply.Task;
        }

        private static void Abort(Call call)
        {
            if (call.IsDone) return;
            call.Aborted = true;
            call.Reply.TrySetResult(new HttpReply { Status = 0, Error = "Cancelled.", Cancelled = true });
        }

        public void Respond(Call call, long status, string body, string error = null)
        {
            if (call.IsDone) throw new InvalidOperationException("That request already finished.");
            call.Reply.SetResult(Reply(status, body, error));
        }

        public void Complete(Call call, HttpReply reply)
        {
            if (call.IsDone) throw new InvalidOperationException("That request already finished.");
            call.Reply.SetResult(reply);
        }

        public static HttpReply Reply(long status, string body, string error = null) =>
            new HttpReply { Status = status, Body = Encoding.UTF8.GetBytes(body ?? string.Empty), Text = body ?? string.Empty, Error = error };

        public static HttpReply Ok(string body) => Reply(200, body);

        public static HttpReply Status(long status, string body) => Reply(status, body, "HTTP/1.1 " + status);

        public static HttpReply Unreachable() => new HttpReply { Status = 0, Error = "Cannot connect to destination host" };

        /// <summary>A timeout, as UnityWebRequest reports it.</summary>
        public static HttpReply Timeout() => new HttpReply { Status = 0, Error = "Request timeout", TimedOut = true };

        /// <summary>An Ollama /api/chat answer whose message says <paramref name="content"/>.</summary>
        public static string ChatAnswer(string content) =>
            "{\"model\":\"granite3-guardian:2b\",\"message\":{\"role\":\"assistant\",\"content\":" +
            AI.Json.JsonWriter.Quote(content) + "},\"done\":true}";

        /// <summary>An Ollama /api/generate answer.</summary>
        public static string GenerateAnswer(string response) =>
            "{\"model\":\"llava:7b\",\"response\":" + AI.Json.JsonWriter.Quote(response) + ",\"done\":true}";
    }
}

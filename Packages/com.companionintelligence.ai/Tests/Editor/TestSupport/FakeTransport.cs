using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Companion.Net;

namespace Companion.AI.Tests
{
    /// <summary>
    /// A scripted HTTP transport. Requests wait until the test answers them (<see cref="Respond"/>), unless a responder
    /// for their URL answers at once. It records every request and every abort, so a test can check exactly what would
    /// have left the app.
    /// </summary>
    internal sealed class FakeTransport : IHttpTransport
    {
        public sealed class Call : IHttpCall
        {
            public HttpRequest Request;
            public Action<HttpResponse> Done;
            public bool Aborted;
            public bool IsDone { get; set; }

            public void Abort()
            {
                if (IsDone) return;
                Aborted = true;
                IsDone = true;
                Done(new HttpResponse(0, null, "aborted", true));
            }
        }

        public readonly List<Call> Calls = new List<Call>();
        private readonly List<KeyValuePair<Func<HttpRequest, bool>, Func<HttpRequest, HttpResponse>>> _responders =
            new List<KeyValuePair<Func<HttpRequest, bool>, Func<HttpRequest, HttpResponse>>>();

        public IEnumerable<HttpRequest> Requests => Calls.Select(c => c.Request);
        public IEnumerable<Call> Open => Calls.Where(c => !c.IsDone);

        /// <summary>Answers every request whose URL ends with <paramref name="path"/> at once.</summary>
        public FakeTransport When(string path, Func<HttpRequest, HttpResponse> respond)
        {
            _responders.Add(new KeyValuePair<Func<HttpRequest, bool>, Func<HttpRequest, HttpResponse>>(
                r => r.Url.EndsWith(path, StringComparison.Ordinal), respond));
            return this;
        }

        public IHttpCall Send(HttpRequest request, Action<HttpResponse> done)
        {
            var call = new Call { Request = request, Done = done };
            Calls.Add(call);
            foreach (var responder in _responders)
            {
                if (!responder.Key(request)) continue;
                call.IsDone = true;
                done(responder.Value(request));
                break;
            }
            return call;
        }

        public void Respond(Call call, long status, string body, string error = null)
        {
            if (call.IsDone) throw new InvalidOperationException("That request already finished.");
            call.IsDone = true;
            call.Done(new HttpResponse(status, Encoding.UTF8.GetBytes(body ?? string.Empty), error));
        }

        public static HttpResponse Ok(string body) => new HttpResponse(200, Encoding.UTF8.GetBytes(body ?? string.Empty), null);

        public static HttpResponse Status(long status, string body) =>
            new HttpResponse(status, Encoding.UTF8.GetBytes(body ?? string.Empty), "HTTP/1.1 " + status);

        public static HttpResponse Unreachable() => new HttpResponse(0, null, "Cannot connect to destination host");

        /// <summary>An Ollama /api/chat answer whose message says <paramref name="content"/>.</summary>
        public static string ChatAnswer(string content) =>
            "{\"model\":\"granite3-guardian:2b\",\"message\":{\"role\":\"assistant\",\"content\":" +
            Json.JsonWriter.Quote(content) + "},\"done\":true}";

        /// <summary>An Ollama /api/generate answer.</summary>
        public static string GenerateAnswer(string response) =>
            "{\"model\":\"llava:7b\",\"response\":" + Json.JsonWriter.Quote(response) + ",\"done\":true}";
    }
}

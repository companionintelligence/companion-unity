using System;
using System.Linq;
using System.Text;
using Companion.AI.Json;
using Companion.AI.Net;
using Companion.Core.Net;
using Companion.Core.Settings;
using NUnit.Framework;

namespace Companion.AI.Tests
{
    /// <summary>The JSON writer and reader that replace JsonUtility in the engine-free code.</summary>
    public class JsonTests
    {
        [Test]
        public void TheWriter_WritesCompactJsonInCallOrder()
        {
            string json = new JsonWriter().BeginObject()
                .Property("a", "x\"y\\z\n")
                .Property("n", 3)
                .Property("f", 0.7f)
                .Property("t", true)
                .Name("list").BeginArray().String("p").Null().Number(1.5).EndArray()
                .Name("o").BeginObject().EndObject()
                .EndObject().ToString();
            Assert.AreEqual("{\"a\":\"x\\\"y\\\\z\\n\",\"n\":3,\"f\":0.7,\"t\":true,\"list\":[\"p\",null,1.5],\"o\":{}}", json);
        }

        [Test]
        public void TheWriter_EscapesControlCharactersAndLineSeparators()
        {
            Assert.AreEqual("\"\\u0001\\t\\u2028\"", JsonWriter.Quote("\u0001\t\u2028"));
            Assert.AreEqual("0", new JsonWriter().Number(float.NaN).ToString(), "a NaN never reaches a server as NaN");
        }

        [Test]
        public void TheWriter_RefusesUnbalancedOutput()
        {
            Assert.Throws<InvalidOperationException>(() => new JsonWriter().BeginObject().ToString());
            Assert.Throws<InvalidOperationException>(() => new JsonWriter().EndArray());
        }

        [Test]
        public void TheReader_ReadsNestedValues()
        {
            var root = JsonNode.Parse("{\"models\":[{\"name\":\"a:1\",\"size\":42},{\"name\":\"b\"}],\"ok\":true,\"x\":null,\"u\":\"\\u00e9\\ud83d\\ude00\"}");
            Assert.AreEqual("a:1", root["models"][0]["name"].AsString);
            Assert.AreEqual(42L, root["models"][0]["size"].AsLong);
            Assert.AreEqual(2, root["models"].Count);
            Assert.IsTrue(root["ok"].AsBool.Value);
            Assert.IsTrue(root["x"].IsNull);
            Assert.AreEqual("é\U0001F600", root["u"].AsString);
            Assert.IsNull(root["missing"]);
            Assert.IsNull(root["models"][5]);
            Assert.IsNull(root["ok"].AsString, "a typed getter of the wrong type gives null");
        }

        [Test]
        public void TheReader_RoundTripsTheWriter()
        {
            string text = new JsonWriter().BeginObject().Property("s", "line\r\nquote\" tab\t").Property("n", -12.25f).EndObject().ToString();
            var root = JsonNode.Parse(text);
            Assert.AreEqual("line\r\nquote\" tab\t", root["s"].AsString);
            Assert.AreEqual(-12.25, root["n"].AsNumber);
        }

        [TestCase("")]
        [TestCase("{")]
        [TestCase("{\"a\":}")]
        [TestCase("[1,]")]
        [TestCase("{\"a\":1}x")]
        [TestCase("{'a':1}")]
        [TestCase("01")]
        [TestCase("\"unterminated")]
        [TestCase("<html>Bad gateway</html>")]
        [TestCase("{\"a\":\"\u0001\"}")]
        public void TheReader_RefusesWhatIsNotJson(string text)
        {
            Assert.IsNull(JsonNode.TryParse(text, out string error));
            Assert.IsNotEmpty(error);
        }

        [Test]
        public void TheReader_LimitsNesting()
        {
            string deep = new string('[', JsonNode.MaxDepth + 2) + new string(']', JsonNode.MaxDepth + 2);
            Assert.IsNull(JsonNode.TryParse(deep, out string error));
            StringAssert.Contains("deeply", error);
        }
    }

    /// <summary>
    /// The avatar's side of the HTTPS-only policy; the policy itself is the core package's and has its own tests. The
    /// tailnet servers the config presets pass a release build, and speech never treats a cloud provider as self-hosted.
    /// </summary>
    public class AvatarEndpointTests
    {
        private static readonly string[] NoHosts = new string[0];

        [Test]
        public void TheTailnetServers_PassAReleaseBuild()
        {
            Assert.IsTrue(EndpointUrl.TryParse("https://beta-red.capybara-ulmer.ts.net:11443", out var llm, out _));
            Assert.AreEqual("https://beta-red.capybara-ulmer.ts.net:11443/api/generate", llm.Combine("/api/generate"));
            Assert.IsTrue(CleartextPolicy.Evaluate("beta-red.capybara-ulmer.ts.net:18000", false, NoHosts, "test").IsUsable);
            Assert.IsFalse(CleartextPolicy.IsLanHost("beta-red.capybara-ulmer.ts.net"), "a tailnet name is not a LAN host: http stays off");
        }

        [TestCase("api.openai.com", true)]
        [TestCase("speech.googleapis.com", true)]
        [TestCase("openai.com.example.lan", false)]
        [TestCase("hub.local", false)]
        [TestCase("beta-red.capybara-ulmer.ts.net", false)]
        public void CloudProviderHosts_AreRecognized(string host, bool expected)
        {
            Assert.AreEqual(expected, CloudProviderHosts.IsKnownCloudHost(host));
        }

        [TestCase("https://beta-red.capybara-ulmer.ts.net:11443/api/generate", false, true)]
        [TestCase("http://192.168.1.20:11434/api/generate", true, true)]
        [TestCase("http://192.168.1.20:11434/api/generate", false, false)]
        [TestCase("http://llm.example.org/api/generate", true, false)]
        [TestCase("file:///etc/passwd", true, false)]
        public void TheTransportsOwnCheck_SendsOnlyWhatThePolicyAllows(string url, bool development, bool allowed)
        {
            Assert.AreEqual(allowed, CleartextPolicy.CheckRequestUrl(url, development, out string reason), reason);
            if (!allowed) Assert.IsNotEmpty(reason);
        }
    }

    /// <summary>The multipart body speech-to-text sends.</summary>
    public class MultipartFormTests
    {
        [Test]
        public void TheBody_HasEachPartAndTheClosingBoundary()
        {
            var form = new MultipartForm("XyZ")
                .AddFile("file", "audio.wav", "audio/wav", new byte[] { 1, 2, 3 })
                .AddField("model", "whisper-1");
            byte[] body = form.ToBytes();
            Assert.AreEqual("multipart/form-data; boundary=XyZ", form.ContentType);

            string head = Encoding.UTF8.GetString(body, 0, body.Length);
            StringAssert.StartsWith("--XyZ\r\nContent-Disposition: form-data; name=\"file\"; filename=\"audio.wav\"\r\nContent-Type: audio/wav\r\n\r\n", head);
            StringAssert.Contains("\u0001\u0002\u0003\r\n--XyZ\r\nContent-Disposition: form-data; name=\"model\"\r\n\r\nwhisper-1\r\n", head);
            StringAssert.EndsWith("--XyZ--\r\n", head);
            Assert.Throws<InvalidOperationException>(() => form.AddField("late", "x"));
        }

        [Test]
        public void HeaderValues_CannotBreakOutOfTheirQuotes()
        {
            string body = Encoding.UTF8.GetString(new MultipartForm("b").AddField("a\"\r\nX-Evil: 1", "v").ToBytes());
            StringAssert.DoesNotContain("\r\nX-Evil", body);
        }

        [Test]
        public void ARandomBoundary_IsUsedByDefault()
        {
            Assert.AreNotEqual(new MultipartForm().Boundary, new MultipartForm().Boundary);
        }
    }

    /// <summary>The ai clients' use of core's HTTP seam.</summary>
    public class AiHttpTests
    {
        [Test]
        public void Timeouts_AreWholeSecondsOfAtLeastOne()
        {
            Assert.AreEqual(1, AiHttp.Get("https://a", 0f).TimeoutSeconds);
            Assert.AreEqual(1, AiHttp.Get("https://a", float.NaN).TimeoutSeconds);
            Assert.AreEqual(21, AiHttp.Get("https://a", 20.2f).TimeoutSeconds);
            Assert.AreEqual("application/json", AiHttp.PostJson("https://a", "{}", 5).Headers["Content-Type"]);
            Assert.AreEqual("audio/wav", AiHttp.Post("https://a", new byte[1], "audio/wav", 5).Headers["Content-Type"]);
        }

        [Test]
        public void ABlankToken_AddsNoHeader()
        {
            Assert.IsFalse(AiHttp.Get("https://a", 5).WithBearer("").Headers.ContainsKey("Authorization"));
            Assert.AreEqual("Bearer t0k", AiHttp.Get("https://a", 5).WithBearer("t0k").Headers["Authorization"]);
        }

        [Test]
        public void Replies_SayWhyTheyFailed_AndATimeoutIsToldApart()
        {
            Assert.IsTrue(FakeTransport.Ok("{}").IsSuccess);
            Assert.AreEqual("HTTP 502", AiHttp.Describe(FakeTransport.Status(502, "")));
            Assert.AreEqual("Cannot connect to destination host", AiHttp.Describe(FakeTransport.Unreachable()));
            Assert.IsTrue(AiHttp.TimedOut(FakeTransport.Timeout()), "UnityWebRequest's \"Request timeout\"");
            Assert.AreEqual("no answer in time", AiHttp.Describe(FakeTransport.Timeout()));
            Assert.IsFalse(AiHttp.TimedOut(FakeTransport.Unreachable()));
            Assert.IsFalse(AiHttp.TimedOut(new HttpReply { Status = 0, Error = "Request aborted" }));
            Assert.AreEqual("{}", AiHttp.TextOf(new HttpReply { Body = System.Text.Encoding.UTF8.GetBytes("{}") }), "the bytes when the transport gave no text");
        }

        [Test]
        public void ATransportThatThrows_GivesAFailedReply()
        {
            HttpReply reply = null;
            AiHttp.Send(new ThrowingTransport(), AiHttp.Get("https://a", 5), System.Threading.CancellationToken.None, r => reply = r);
            Assert.IsNotNull(reply, "at once");
            Assert.IsFalse(reply.IsSuccess);
            StringAssert.Contains("InvalidOperationException", reply.Error);
        }

        /// <summary>
        /// Unity's main thread has a SynchronizationContext, and core's transport completes its task there. The callback
        /// must still run inline, on that thread: an await continuation would go to the thread pool (ConfigureAwait(false))
        /// or wait for the next frame (plain await). The first EditMode run caught this on 2026-11-25.
        /// </summary>
        [Test]
        public void TheCallback_RunsInlineOnTheCompletingThread_EvenUnderAContextLikeUnitysMainThread()
        {
            var previous = System.Threading.SynchronizationContext.Current;
            var context = new HoldingContext();
            System.Threading.SynchronizationContext.SetSynchronizationContext(context);
            try
            {
                var transport = new FakeTransport();
                HttpReply reply = null;
                int thread = -1;
                AiHttp.Send(transport, AiHttp.Get("https://a", 5), System.Threading.CancellationToken.None, r =>
                {
                    reply = r;
                    thread = System.Threading.Thread.CurrentThread.ManagedThreadId;
                });
                Assert.IsNull(reply, "not before the answer");
                transport.Respond(transport.Calls[0], 200, "{}");
                Assert.IsNotNull(reply, "inline, as the task completed");
                Assert.AreEqual(System.Threading.Thread.CurrentThread.ManagedThreadId, thread, "on the completing thread");
                Assert.AreEqual(0, context.Posted, "nothing waited for the context");
            }
            finally
            {
                System.Threading.SynchronizationContext.SetSynchronizationContext(previous);
            }
        }

        /// <summary>Holds what is posted to it and never runs it, as a frame that never comes.</summary>
        private sealed class HoldingContext : System.Threading.SynchronizationContext
        {
            public int Posted;
            public override void Post(System.Threading.SendOrPostCallback d, object state) => Posted++;
        }

        private sealed class ThrowingTransport : IHttpTransport
        {
            public System.Threading.Tasks.Task<HttpReply> SendAsync(HttpCall call, System.Threading.CancellationToken cancellation = default) =>
                throw new InvalidOperationException("broken");
        }
    }
}

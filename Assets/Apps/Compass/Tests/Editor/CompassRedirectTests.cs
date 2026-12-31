using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Companion.Core.Net;
using Companion.Geo.Unity;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Companion.Apps.Compass.Tests
{
    /// <summary>
    /// Where a redirect takes the geo package's requests, with two servers on this computer: the first answers everything
    /// with a redirect to the second, as a gateway in front of a Memory might. Nothing leaves the computer.
    /// </summary>
    public class CompassRedirectTests
    {
        private string[] _allowedBefore;
        private Server _elsewhere, _gateway;

        [SetUp]
        public void SetUp()
        {
            _allowedBefore = CleartextPolicy.DevAllowlist.ToArray();
            CleartextPolicy.SetDevAllowlist(new[] { "127.0.0.1" });
            _elsewhere = new Server(null);
            _gateway = new Server(_elsewhere.Address);
        }

        [TearDown]
        public void TearDown()
        {
            _gateway.Dispose();
            _elsewhere.Dispose();
            CleartextPolicy.SetDevAllowlist(_allowedBefore);
        }

        [UnityTest]
        public IEnumerator ASignInAQuestionOrAPosition_StaysWithTheServerThatWasChecked()
        {
            var signIn = new Dictionary<string, string> { { "x-api-key", "test key" }, { "Authorization", "Bearer test token" } };
            var requests = new Func<Task<WebReply>>[]
            {
                () => GeoWeb.PostAsync(_gateway.Address + "/graphql", "{\"latitude\":37.8}", "application/json", headers: signIn),
                () => GeoWeb.GetAsync(_gateway.Address + "/signed-in", headers: signIn),
                () => GeoWeb.GetAsync(_gateway.Address + "/api?gscoord=37.8%7C-122.4"),
                () => GeoWeb.GetBytesAsync(_gateway.Address + "/static/photo.jpg?signature=1"),
            };
            foreach (int status in new[] { 302, 307, 308 })
            {
                _gateway.Status = status;
                foreach (Func<Task<WebReply>> send in requests)
                {
                    Task<WebReply> reply = send();
                    yield return Until(reply);
                    Assert.IsFalse(reply.Result.Ok, "a redirect is no answer");
                }
            }
            Assert.AreEqual(12, _gateway.Requests.Count);
            CollectionAssert.IsEmpty(_elsewhere.Requests, "went on to an address nobody checked");
        }

        [UnityTest]
        public IEnumerator APublicPicture_IsFollowedWhereItMoved()
        {
            Task<WebReply> picture = GeoWeb.GetBytesAsync(_gateway.Address + "/wikipedia/thumb.jpg", publicPage: true);
            yield return Until(picture);
            Assert.IsTrue(picture.Result.Ok, picture.Result.Describe());
            Assert.AreEqual(1, _elsewhere.Requests.Count);

            // A sign-in never travels, whatever the caller says.
            Task<WebReply> signedIn = GeoWeb.GetAsync(_gateway.Address + "/page", headers: new Dictionary<string, string> { { "x-api-key", "test key" } }, publicPage: true);
            yield return Until(signedIn);
            Assert.AreEqual(1, _elsewhere.Requests.Count);
        }

        private static IEnumerator Until(Task task)
        {
            float deadline = Time.realtimeSinceStartup + 20f;
            while (!task.IsCompleted)
            {
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("no answer from this computer in 20 seconds");
                yield return null;
            }
        }

        /// <summary>Records what it is asked and answers "ok", or sends every request on to another server.</summary>
        private sealed class Server : IDisposable
        {
            private readonly HttpListener _listener = new HttpListener();
            private readonly string _sendOnTo;
            private volatile bool _closed;
            public readonly ConcurrentQueue<string> Requests = new ConcurrentQueue<string>();
            public volatile int Status = 307;
            public readonly string Address;

            public Server(string sendOnTo)
            {
                _sendOnTo = sendOnTo;
                var probe = new TcpListener(IPAddress.Loopback, 0);
                probe.Start();
                Address = "http://127.0.0.1:" + ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();
                _listener.Prefixes.Add(Address + "/");
                _listener.Start();
                new Thread(Serve) { IsBackground = true }.Start();
            }

            private void Serve()
            {
                while (!_closed)
                {
                    try
                    {
                        HttpListenerContext context = _listener.GetContext();
                        string body = new StreamReader(context.Request.InputStream).ReadToEnd();
                        Requests.Enqueue(context.Request.HttpMethod + " " + context.Request.RawUrl + " key=" + context.Request.Headers["x-api-key"] +
                                         " authorization=" + context.Request.Headers["Authorization"] + " body=" + body);
                        context.Response.StatusCode = _sendOnTo == null ? 200 : Status;
                        if (_sendOnTo != null) context.Response.RedirectLocation = _sendOnTo + context.Request.RawUrl;
                        byte[] answer = _sendOnTo == null ? new byte[] { (byte)'o', (byte)'k' } : new byte[0];
                        context.Response.OutputStream.Write(answer, 0, answer.Length);
                        context.Response.Close();
                    }
                    catch (Exception) when (_closed) // closing ends the wait for the next request with one
                    {
                        return;
                    }
                }
            }

            public void Dispose()
            {
                _closed = true;
                _listener.Close();
            }
        }
    }
}

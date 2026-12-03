using System;
using System.Collections;
using System.Collections.Generic;
using Companion.Capture;
using Companion.Perception.Detection;

namespace Companion.Perception
{
    /// <summary>
    /// The Scan server's vision model, <c>POST /infer</c>, as a coroutine on the Scan server's own client (its address,
    /// its bearer token, its transport policy). <see cref="InferService"/> holds the reply's shape and the error rules.
    /// </summary>
    public sealed class InferClient
    {
        private readonly ScanServerClient _server;

        public InferClient(ScanServerClient server)
        {
            _server = server;
        }

        public bool IsUsable => _server != null && _server.IsUsable;
        public string Address => _server != null ? _server.Address : "no Scan server";
        public string Problem => _server == null ? "no Scan server" : _server.Problem;

        /// <summary>
        /// Sends one JPEG for detection. <paramref name="done"/> gets the reply, or null with the reason and whether a later
        /// frame may succeed (the model still loading, a timeout, no response).
        /// </summary>
        public IEnumerator Detect(byte[] jpeg, Action<InferReply, string, bool> done)
        {
            if (_server == null)
            {
                done(null, "no Scan server", false);
                yield break;
            }
            ApiResult result = default;
            var fields = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(InferService.ModeField, InferService.DetectMode) };
            yield return _server.PostImage(InferService.InferPath, jpeg, InferService.ImageFileName, fields, InferService.TimeoutSeconds,
                                           r => result = r);
            if (!result.Ok)
            {
                string error = result.Status > 0 ? InferService.DescribeError(result.Status, result.Body) : result.Describe();
                done(null, error, InferService.IsRetryable(result.Status, result.Body));
                yield break;
            }
            if (!InferService.TryParseReply(result.Body, out InferReply reply, out string why))
            {
                done(null, "not the vision model's reply (" + why + ") from " + _server.Address + InferService.InferPath, false);
                yield break;
            }
            done(reply, null, false);
        }
    }
}

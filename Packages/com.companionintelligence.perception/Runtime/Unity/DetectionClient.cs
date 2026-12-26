using System;
using System.Collections;
using Companion.Core.Net;
using Companion.Perception.Detection;
using UnityEngine;
using UnityEngine.Networking;

namespace Companion.Perception
{
    /// The detection service (Grounding DINO behind POST /detect), as a coroutine. The address is an
    /// EndpointCheck from Companion Core's ServiceEndpoints (CompanionService.Detection), so a release build only sends to
    /// an https address. DetectService holds the request and reply shapes.
    public sealed class DetectionClient
    {
        /// The service answers in about 150 ms warm; the first request after a restart waits for the model.
        public const int TimeoutSeconds = 20;

        private readonly EndpointCheck _endpoint;
        private readonly string _bearerToken;

        public DetectionClient(EndpointCheck endpoint, string bearerToken)
        {
            _endpoint = endpoint;
            _bearerToken = bearerToken ?? "";
        }

        public bool IsUsable => _endpoint.IsUsable;
        public string Address => _endpoint.UrlOrUnavailable("detection");
        public string Problem => _endpoint.IsUsable ? null : _endpoint.ToString();

        /// Sends one JPEG. `done` gets the reply, or null with the reason and whether a later try may succeed.
        public IEnumerator Detect(byte[] jpeg, string prompt, double threshold, int maxDetections,
                                  Action<DetectReply, string, bool> done)
        {
            string body;
            string url;
            try
            {
                body = DetectService.RequestJson(jpeg, prompt, threshold, DetectService.DefaultTextThreshold, maxDetections);
                url = HttpsRequests.UrlFor(_endpoint, DetectService.DetectPath);
            }
            catch (Exception e) when (e is ArgumentException || e is InvalidOperationException)
            {
                done(null, e.Message, false);
                yield break;
            }

            using (UnityWebRequest request = HttpsRequests.PostJson(_endpoint, DetectService.DetectPath, body, TimeoutSeconds))
            {
                if (_bearerToken.Length > 0) request.SetRequestHeader("Authorization", "Bearer " + _bearerToken);
                request.redirectLimit = 0;
                yield return request.SendWebRequest();
                string text = request.downloadHandler != null ? request.downloadHandler.text : null;
                if (request.result != UnityWebRequest.Result.Success || request.responseCode < 200 || request.responseCode >= 300)
                {
                    done(null, DetectService.DescribeError(request.responseCode, text), DetectService.IsRetryable(request.responseCode));
                    yield break;
                }
                if (!DetectService.TryParseReply(text, out DetectReply reply, out string error))
                {
                    done(null, "not the detection service's reply (" + error + ") from " + url, false);
                    yield break;
                }
                done(reply, null, false);
            }
        }
    }
}

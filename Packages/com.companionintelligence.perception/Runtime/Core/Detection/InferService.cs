using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Companion.Perception.Facts;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Companion.Perception.Detection
{
    /// <summary>
    /// The Scan server's own vision model: <c>POST /infer</c> (Companion-Scan server/main.ts), the route the web scanner
    /// tags with. The headset sends a keyframe and gets back the same objects, labels and facts a phone would.
    /// </summary>
    /// <remarks>
    /// <code>
    /// POST /infer   multipart: image (JPEG), mode? ("detect", the default, or "describe"), label? (a hint for describe)
    ///   -> [{"label": "sofa", "bbox": [x1, y1, x2, y2], "confidence": 0.92, "description": "grey fabric, three seats",
    ///        "attributes": {"name": ..., "colors": [...], "materials": [...], "dimensions": "200 x 90 x 85 cm", "mass": "40 kg"}}]
    /// </code>
    /// <c>bbox</c> is fractions 0..1 of the image from the top left. Labels are Companion-Scan's words (sofa, tv), not
    /// the tracker's (couch, screen). <c>attributes</c> is the model's own words (RawObjectFacts), absent from engines that
    /// give none; <see cref="FactsNormalizer"/> turns them into facts. An error is <c>{"error": "...", "code": "..."}</c>:
    /// 503 <c>model-loading</c> (try again shortly) or <c>model-failed</c>, 504 <c>timeout</c> (the server gives the
    /// model 60 s), 413 <c>too-large</c>, 400 <c>bad-image</c> or <c>bad-request</c>. The Scan contract's infer.json and
    /// limits.json hold the same (ScanSidecarContractTests).
    /// </remarks>
    public static class InferService
    {
        public const string InferPath = "/infer";

        /// <summary>The multipart file name a keyframe goes up as.</summary>
        public const string ImageFileName = "capture.jpg";

        /// <summary>The multipart field that says what the model is asked, and the value that asks it for the objects.</summary>
        public const string ModeField = "mode";
        public const string DetectMode = "detect";

        /// <summary>
        /// Seconds a request may take: the server waits up to 15 s for its model to load and then gives it 60 s, and the
        /// upload and reply need a little more, so a slow call ends in the server's 503 or 504 rather than the client's own
        /// timeout (the Scan contract's inferClientTimeoutMinMs).
        /// </summary>
        public const int TimeoutSeconds = 90;

        /// <summary>
        /// Waits, one step (a frame, in a coroutine) at a time, while <paramref name="inFlight"/> says a tagging request is
        /// out, for at most <paramref name="seconds"/> of <paramref name="clock"/> (seconds): Stop builds the scan only
        /// after the last reply has landed, so what it finds is in the upload. The request ends by its own timeout
        /// (<see cref="TimeoutSeconds"/>), so that bounds the wait. With nothing in flight it ends at once, without a step.
        /// </summary>
        public static IEnumerator WaitForReply(Func<bool> inFlight, Func<double> clock, double seconds)
        {
            if (inFlight == null || clock == null) yield break;
            double deadline = clock() + seconds;
            while (inFlight() && clock() < deadline) yield return null;
        }

        /// <summary>Reads a 200 reply: an array of detections, or an object with a <c>detections</c> array. False, with the reason, otherwise.</summary>
        public static bool TryParseReply(string json, out InferReply reply, out string error)
        {
            reply = null;
            error = null;
            JToken root = Parse(json);
            JArray list = root as JArray ?? (root as JObject)?["detections"] as JArray;
            if (list == null)
            {
                error = root == null ? "the reply is not JSON" : "the reply is not a list of detections";
                return false;
            }

            var detections = new List<InferDetection>(list.Count);
            int skipped = 0;
            foreach (JToken item in list)
            {
                if (TryDetection(item, out InferDetection detection)) detections.Add(detection);
                else skipped++;
            }
            reply = new InferReply(detections, skipped);
            return true;
        }

        /// <summary>The server's <c>error</c> (and <c>code</c>) of a failed reply, or the status alone.</summary>
        public static string DescribeError(long status, string body)
        {
            string what = status > 0 ? "HTTP " + status.ToString(CultureInfo.InvariantCulture) : "no response";
            JObject obj = Parse(body) as JObject;
            string message = obj?["error"]?.Type == JTokenType.String ? (string)obj["error"] : null;
            string code = ErrorCode(body);
            if (string.IsNullOrEmpty(message)) return code != null ? what + " (" + code + ")" : what;
            return what + ": " + message;
        }

        /// <summary>The reply's <c>code</c> ("model-loading", "timeout"...), or null.</summary>
        public static string ErrorCode(string body)
        {
            JObject obj = Parse(body) as JObject;
            return obj?["code"]?.Type == JTokenType.String ? (string)obj["code"] : null;
        }

        /// <summary>
        /// Whether a later frame may succeed where this one failed: no response, 502, 503 while the model loads (not
        /// <c>model-failed</c>), 504, 408 or 429. A 400 or 413 would fail the same way, and so would a model that failed.
        /// </summary>
        public static bool IsRetryable(long status, string body)
        {
            if (status == 0 || status == 408 || status == 429 || status == 502 || status == 504) return true;
            if (status == 503) return ErrorCode(body) != "model-failed";
            return status >= 500;
        }

        private static bool TryDetection(JToken item, out InferDetection detection)
        {
            detection = null;
            if (!(item is JObject d)) return false;
            string label = d["label"]?.Type == JTokenType.String ? ((string)d["label"]).Trim() : null;
            if (string.IsNullOrEmpty(label)) return false;
            if (!(d["bbox"] is JArray box) || box.Count != 4) return false;
            if (!TryNumber(box[0], out double x1) || !TryNumber(box[1], out double y1) ||
                !TryNumber(box[2], out double x2) || !TryNumber(box[3], out double y2))
            {
                return false;
            }
            if (!NormalizedBox.TryCreate(x1, y1, x2, y2, out NormalizedBox normalized)) return false;
            double confidence = TryNumber(d["confidence"], out double c) ? Math.Max(0, Math.Min(1, c)) : 0.5;
            string description = d["description"]?.Type == JTokenType.String ? ((string)d["description"]).Trim() : string.Empty;
            JObject attributes = d["attributes"] as JObject;
            var problems = new List<string>();
            ObjectFacts facts = FactsNormalizer.Normalize(attributes, problems);
            detection = new InferDetection(label, confidence, normalized, description, attributes, facts, problems);
            return true;
        }

        private static JToken Parse(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            try
            {
                using (var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None })
                {
                    return JToken.ReadFrom(reader);
                }
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static bool TryNumber(JToken token, out double value)
        {
            value = 0;
            if (token == null || (token.Type != JTokenType.Float && token.Type != JTokenType.Integer)) return false;
            value = token.Value<double>();
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }
    }

    /// <summary>One object the Scan server's model found in a frame.</summary>
    public sealed class InferDetection
    {
        public InferDetection(string label, double confidence, NormalizedBox box, string description, Newtonsoft.Json.Linq.JObject attributes,
                              ObjectFacts facts, IReadOnlyList<string> factProblems)
        {
            Label = label;
            Confidence = confidence;
            Box = box;
            Description = description ?? string.Empty;
            Attributes = attributes;
            Facts = facts ?? new ObjectFacts();
            FactProblems = factProblems ?? new List<string>();
        }

        /// <summary>The model's label, Companion-Scan's word for the kind of thing ("sofa", "tv").</summary>
        public string Label { get; }
        public double Confidence { get; }
        /// <summary>The box as fractions of the image, from the top left.</summary>
        public NormalizedBox Box { get; }
        public string Description { get; }
        /// <summary>The model's own words, as it sent them; null when it gave none.</summary>
        public Newtonsoft.Json.Linq.JObject Attributes { get; }
        /// <summary>The words as facts (source vision).</summary>
        public ObjectFacts Facts { get; }
        /// <summary>What could not be read from the words, for the log.</summary>
        public IReadOnlyList<string> FactProblems { get; }

        /// <summary>
        /// The detection as a <see cref="Detection2D"/> in pixels of a frame of the given size (the JPEG that was sent),
        /// for <see cref="DetectionRay"/>.
        /// </summary>
        public Detection2D ToPixels(int frameWidth, int frameHeight)
        {
            return new Detection2D(Label, Confidence, Box.X1 * frameWidth, Box.Y1 * frameHeight, Box.Width * frameWidth, Box.Height * frameHeight);
        }
    }

    /// <summary>A 200 reply of <c>POST /infer</c>.</summary>
    public sealed class InferReply
    {
        public InferReply(IReadOnlyList<InferDetection> detections, int skipped)
        {
            Detections = detections ?? new List<InferDetection>();
            Skipped = skipped;
        }

        public IReadOnlyList<InferDetection> Detections { get; }
        /// <summary>Entries that were not a usable detection (no label, no box with area).</summary>
        public int Skipped { get; }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Companion.Perception.Detection
{
    /// <summary>
    /// The detection service's contract: Grounding DINO behind <c>POST /detect</c> on beta-glass (<c>:8010</c>,
    /// Companion-Scan <c>scripts/grounding_dino_server.py</c>, #315). Not <c>POST /v1/detect</c>: nothing on the tailnet
    /// serves that route, and the Scan server answers it with 404.
    /// </summary>
    /// <remarks>
    /// <code>
    /// POST /detect  {"prompt": "a cup, a laptop", "threshold": 0.3, "max_detections": 50, "image_base64": "..."}
    ///   -> {"frame_width": 1280, "frame_height": 960,
    ///       "detections": [{"label": "cup", "confidence": 0.61, "bbox": [x, y, w, h]}],
    ///       "model": "...", "device": "...", "inference_ms": 92}
    /// GET /health   -> {"status": "ok", "ready": true, "state": "ready", "model": ..., "device": ..., "error": null}
    /// </code>
    /// <c>bbox</c> is in pixels of the frame as sent, from the top left. An error is <c>{"error": "..."}</c>: 400 for a bad
    /// request, 401 without the bearer token the service was started with (<c>GDINO_TOKEN</c>), 413 for a body over
    /// 16 MiB, and 503, with <c>Retry-After: 5</c>, while the model loads.
    /// </remarks>
    public static class DetectService
    {
        public const string DetectPath = "/detect";
        public const string HealthPath = "/health";

        /// <summary>The service's limits (grounding_dino_server.py), checked here first so a bad request fails with a clear reason.</summary>
        public const int MaxPromptChars = 1000;
        public const int MaxLabels = 40;
        public const int MaxDetectionsLimit = 200;
        public const double DefaultThreshold = 0.3;
        public const double DefaultTextThreshold = 0.25;
        public const int DefaultMaxDetections = 50;

        /// <summary>
        /// The 26 classes the Unity scanner asks Grounding DINO for (companion-scan-unity's
        /// <c>SpatialCapturePipeline.DefaultGroundingDinoPrompt</c>, the GDino preset of #31), in the service's own phrase
        /// separator. Every one is a tag of <see cref="Vocabulary.TagVocabulary.Default"/>.
        /// </summary>
        public const string DefaultPrompt =
            "chair . table . sofa . bed . lamp . cup . mug . bottle . bowl . book . laptop . monitor . " +
            "keyboard . phone . remote control . plant . vase . clock . picture frame . shelf . cabinet . " +
            "door . window . box . bag . pillow .";

        private static readonly Regex Separators = new Regex("[,.;\\n]+", RegexOptions.CultureInvariant);

        /// <summary>
        /// The phrases of a prompt as the service reads them (<c>parse_labels</c>): split on commas, full stops,
        /// semicolons and new lines, white space collapsed, lower case, each once, in the order given.
        /// </summary>
        public static IReadOnlyList<string> ParseLabels(string prompt)
        {
            var labels = new List<string>();
            if (string.IsNullOrEmpty(prompt)) return labels;
            foreach (string part in Separators.Split(prompt))
            {
                string phrase = string.Join(" ", part.Split(new[] { ' ', '\t', '\r', '\f', '\v' }, StringSplitOptions.RemoveEmptyEntries))
                    .ToLowerInvariant();
                if (phrase.Length > 0 && !labels.Contains(phrase)) labels.Add(phrase);
            }
            return labels;
        }

        /// <summary>Whether the service will accept these settings; the reason when it will not.</summary>
        public static bool TryValidate(string prompt, double threshold, double textThreshold, int maxDetections, out string error)
        {
            error = null;
            if (prompt == null) prompt = "";
            if (prompt.Length > MaxPromptChars) error = "the prompt is longer than " + MaxPromptChars + " characters";
            else if (ParseLabels(prompt).Count == 0) error = "the prompt names nothing to find";
            else if (ParseLabels(prompt).Count > MaxLabels) error = "the prompt names more than " + MaxLabels + " things";
            else if (!(threshold >= 0 && threshold <= 1)) error = "the threshold must be between 0 and 1";
            else if (!(textThreshold >= 0 && textThreshold <= 1)) error = "the text threshold must be between 0 and 1";
            else if (maxDetections < 1 || maxDetections > MaxDetectionsLimit) error = "max_detections must be between 1 and " + MaxDetectionsLimit;
            return error == null;
        }

        /// <summary>The JSON body of <c>POST /detect</c> for one JPEG (or PNG). Throws <see cref="ArgumentException"/> for settings the service would refuse.</summary>
        public static string RequestJson(byte[] image, string prompt, double threshold = DefaultThreshold,
                                         double textThreshold = DefaultTextThreshold, int maxDetections = DefaultMaxDetections)
        {
            if (image == null || image.Length == 0) throw new ArgumentException("an image is required", nameof(image));
            if (!TryValidate(prompt, threshold, textThreshold, maxDetections, out string error)) throw new ArgumentException(error);

            var text = new StringBuilder(image.Length * 4 / 3 + 256);
            using (var writer = new JsonTextWriter(new StringWriter(text, CultureInfo.InvariantCulture)))
            {
                writer.Formatting = Formatting.None;
                writer.WriteStartObject();
                writer.WritePropertyName("prompt");
                writer.WriteValue(prompt);
                writer.WritePropertyName("threshold");
                writer.WriteValue(threshold);
                writer.WritePropertyName("text_threshold");
                writer.WriteValue(textThreshold);
                writer.WritePropertyName("max_detections");
                writer.WriteValue(maxDetections);
                writer.WritePropertyName("image_base64");
                writer.WriteValue(Convert.ToBase64String(image));
                writer.WriteEndObject();
            }
            return text.ToString();
        }

        /// <summary>The <c>error</c> text of a failed reply, or the status alone when the body says nothing.</summary>
        public static string DescribeError(long status, string body)
        {
            string message = null;
            JObject obj = ParseObject(body);
            if (obj != null && obj.TryGetValue("error", out JToken token) && token.Type == JTokenType.String)
            {
                message = (string)token;
            }
            string what = status > 0 ? "HTTP " + status.ToString(CultureInfo.InvariantCulture) : "no response";
            return string.IsNullOrEmpty(message) ? what : what + ": " + message;
        }

        /// <summary>
        /// Whether a failed request is worth sending again later: no response, a 5xx (503 while the model loads), 408 or
        /// 429. A 400, 401 or 413 would fail the same way again.
        /// </summary>
        public static bool IsRetryable(long status)
        {
            if (status == 408 || status == 429) return true;
            return !(status >= 400 && status < 500);
        }

        /// <summary>Reads a 200 reply. False, with a reason, when it is not the service's shape.</summary>
        public static bool TryParseReply(string json, out DetectReply reply, out string error)
        {
            reply = null;
            error = null;
            JObject obj = ParseObject(json);
            if (obj == null)
            {
                error = "the reply is not a JSON object";
                return false;
            }
            if (!TryInt(obj["frame_width"], out int width) || !TryInt(obj["frame_height"], out int height) || width <= 0 || height <= 0)
            {
                error = "the reply has no frame size";
                return false;
            }
            if (!(obj["detections"] is JArray list))
            {
                error = "the reply has no detections list";
                return false;
            }

            var detections = new List<Detection2D>(list.Count);
            int skipped = 0;
            foreach (JToken item in list)
            {
                if (TryDetection(item, out Detection2D detection)) detections.Add(detection);
                else skipped++;
            }

            reply = new DetectReply(width, height, detections, skipped, Text(obj["model"]), Text(obj["device"]),
                                    TryDouble(obj["inference_ms"], out double ms) ? ms : double.NaN);
            return true;
        }

        private static bool TryDetection(JToken item, out Detection2D detection)
        {
            detection = default;
            if (!(item is JObject d)) return false;
            string label = Text(d["label"]);
            if (string.IsNullOrWhiteSpace(label)) return false;
            if (!TryDouble(d["confidence"], out double confidence)) return false;
            if (!(d["bbox"] is JArray box) || box.Count != 4) return false;
            if (!TryDouble(box[0], out double x) || !TryDouble(box[1], out double y) ||
                !TryDouble(box[2], out double w) || !TryDouble(box[3], out double h))
            {
                return false;
            }
            if (!(w > 0) || !(h > 0)) return false;
            detection = new Detection2D(label, confidence, x, y, w, h);
            return true;
        }

        private static JObject ParseObject(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            try
            {
                using (var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None })
                {
                    return JToken.ReadFrom(reader) as JObject;
                }
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static string Text(JToken token)
        {
            return token != null && token.Type == JTokenType.String ? (string)token : null;
        }

        private static bool TryDouble(JToken token, out double value)
        {
            value = 0;
            if (token == null || (token.Type != JTokenType.Float && token.Type != JTokenType.Integer)) return false;
            value = token.Value<double>();
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private static bool TryInt(JToken token, out int value)
        {
            value = 0;
            if (token == null || token.Type != JTokenType.Integer) return false;
            long raw = token.Value<long>();
            if (raw < int.MinValue || raw > int.MaxValue) return false;
            value = (int)raw;
            return true;
        }
    }

    /// <summary>One box the service found: its label, score, and [x, y, w, h] in pixels of the frame as sent.</summary>
    public readonly struct Detection2D
    {
        public Detection2D(string label, double confidence, double x, double y, double width, double height)
        {
            Label = label;
            Confidence = confidence;
            X = x;
            Y = y;
            Width = width;
            Height = height;
        }

        public string Label { get; }
        public double Confidence { get; }
        public double X { get; }
        public double Y { get; }
        public double Width { get; }
        public double Height { get; }

        /// <summary>The box centre, in pixels.</summary>
        public double CenterX => X + Width / 2;
        public double CenterY => Y + Height / 2;

        /// <summary>The box as fractions of a frame of the given size; false when nothing of it is in the frame.</summary>
        public bool TryNormalize(int frameWidth, int frameHeight, out NormalizedBox box)
        {
            box = default;
            if (frameWidth <= 0 || frameHeight <= 0) return false;
            return NormalizedBox.TryFromXywh(X / frameWidth, Y / frameHeight, Width / frameWidth, Height / frameHeight, out box);
        }
    }

    /// <summary>A 200 reply of <c>POST /detect</c>.</summary>
    public sealed class DetectReply
    {
        public DetectReply(int frameWidth, int frameHeight, IReadOnlyList<Detection2D> detections, int skipped, string model,
                           string device, double inferenceMs)
        {
            FrameWidth = frameWidth;
            FrameHeight = frameHeight;
            Detections = detections ?? new List<Detection2D>();
            Skipped = skipped;
            Model = model;
            Device = device;
            InferenceMs = inferenceMs;
        }

        /// <summary>The frame's size as the service decoded it: the boxes are in this grid.</summary>
        public int FrameWidth { get; }
        public int FrameHeight { get; }
        /// <summary>The usable detections, best first as the service sorts them.</summary>
        public IReadOnlyList<Detection2D> Detections { get; }
        /// <summary>Entries of the list that were not a usable detection (no label, no score, a box with no area).</summary>
        public int Skipped { get; }
        public string Model { get; }
        public string Device { get; }
        /// <summary>The service's own inference time, NaN when it did not say.</summary>
        public double InferenceMs { get; }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Companion.Capture;
using Companion.Core.Net;
using Companion.Perception.Scene;
using Companion.Perception.Tagging;

namespace Companion.Apps.Scan
{
    /// The text-only contract of Scan's live scene agent. No Hub credentials or destination
    /// on the headset. Model IDs can only come from the signed-in Scan server's allowlist.
    internal sealed class ScanAsk
    {
        internal IReadOnlyList<string> Models { get; private set; } = Array.Empty<string>();
        internal string Selected { get; private set; }

        private static bool ModelId(string id) =>
            !string.IsNullOrEmpty(id) && id.Length <= 200 &&
            Regex.IsMatch(id, @"\A[A-Za-z0-9][A-Za-z0-9_.:@+/-]*\z") &&
            !Regex.IsMatch(id, @"(?:^|[.:@+/-])cloud(?:$|[.:@+/-])|^auto$|://", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal bool AcceptModels(string json)
        {
            if (json == null || json.Length > 32768 ||
                !JsonText.TryParse(json, out object root, out _) || !(root is Dictionary<string, object> fields) ||
                !fields.TryGetValue("models", out object ids) || !(ids is List<object> list) ||
                list.Count == 0 || list.Count > 64 ||
                !fields.TryGetValue("defaultModel", out object first) || !(first is string primary) ||
                primary != list[0] as string) return false;

            var items = new List<string>();
            foreach (object entry in list)
            {
                if (!(entry is string id) || !ModelId(id) || items.Contains(id)) return false;
                items.Add(id);
            }
            Models = items.AsReadOnly();
            if (!items.Contains(Selected) || Selected == primary) Selected = null;
            return true;
        }

        internal bool Select(string id)
        {
            if (id != null && !Models.Contains(id)) return false;
            Selected = id != null && id != Models[0] ? id : null;
            return true;
        }

        // The intersection of Unity's common tags and Scan's briefKind vocabulary.
        // Never pass through an arbitrary user label, note, identifier or detector phrase.
        private static readonly HashSet<string> Kinds = new HashSet<string>((
            "floor,ceiling,wall,door,window,wall art,couch,table,desk,bed,lamp,plant,screen,shelf,cabinet,storage," +
            "chair,cup,mug,bottle,bowl,book,laptop,keyboard,phone,vase,clock,box,bag,pillow,rug,sink,counter,tree," +
            "bush,fireplace,stairs,toilet,stool,bench,ottoman,mirror,curtain,candle,mouse,computer,printer,camera," +
            "headphones,projector,refrigerator,stove,oven,microwave,dishwasher,toaster,kettle,fan,heater,hair dryer," +
            "tool,towel,basket,shoe,trash can,cable").Split(','), StringComparer.Ordinal);

        private static string Kind(TaggedObject item)
        {
            string label = item.Label?.Trim().ToLowerInvariant();
            return Kinds.Contains(label) ? label : "object";
        }

        internal string Question(string question, IEnumerable<TaggedObject> tags, bool tracked, int photos,
            IReadOnlyList<ScenePlaneRecord> planes)
        {
            question = question?.Trim();
            if (string.IsNullOrEmpty(question) || question.Length > 1000) return null;

            var body = new StringBuilder("{\"question\":").Append(JsonText.Quote(question));
            if (Selected != null) body.Append(",\"modelId\":").Append(JsonText.Quote(Selected));
            body.Append(",\"live\":{\"observations\":[");
            bool truncated = false;
            int rows = 0;
            foreach (var group in tags.Where(item => item.IsListed).GroupBy(Kind)
                         .OrderBy(g => g.Key == "object").ThenByDescending(g => g.Count()))
            {
                if (rows == 32) { truncated = true; break; }
                if (rows++ > 0) body.Append(',');
                int count = group.Count();
                if (count > 100000) truncated = true;
                int uncertain = group.Key == "object" ? count : group.Count(item => !item.Reviewed);
                body.Append("{\"kind\":").Append(JsonText.Quote(group.Key))
                    .Append(",\"count\":").Append(Math.Min(count, 100000))
                    .Append(",\"uncertain\":").Append(Math.Min(uncertain, 100000)).Append('}');
            }

            body.Append("],\"tracking\":").Append(tracked ? "true" : "false")
                .Append(",\"truncated\":").Append(truncated ? "true" : "false")
                .Append(",\"photos\":").Append(Math.Max(0, Math.Min(photos, 100000)))
                .Append(",\"planes\":");
            int Count(string kind) => Math.Min(planes.Count(p => p.SemanticLabel == kind), 100000);
            if (tracked && planes != null && planes.Any(p =>
                    p.SemanticLabel == "floor" || p.SemanticLabel == "wall" || p.SemanticLabel == "ceiling"))
                body.Append("{\"floors\":").Append(Count("floor"))
                    .Append(",\"walls\":").Append(Count("wall"))
                    .Append(",\"ceilings\":").Append(Count("ceiling")).Append('}');
            else body.Append("null");
            return body.Append("}}").ToString();
        }

        internal static HttpCall Request(EndpointCheck server, string bearer, string body)
        {
            if (!server.IsUsable || string.IsNullOrEmpty(bearer)) return null;
            string url = HttpsRequests.UrlFor(server, "/capture/ask");
            if (body == null) return HttpCall.Get(url + "/models").WithBearer(bearer);
            var call = HttpCall.PostJson(url, body).WithBearer(bearer);
            call.TimeoutSeconds = 95; // Scan allows the Hub up to 90 seconds.
            return call;
        }

        // Never show server error bodies, tool output, or formatting instructions as UI.
        internal static string Answer(string json, out string source)
        {
            source = null;
            if (json == null || json.Length > 65536 || !JsonText.TryGetString(json, "answer", out string answer) ||
                string.IsNullOrWhiteSpace(answer) || !JsonText.TryGetString(json, "mode", out string mode)) return null;
            if (mode == "evidence") source = "Scan evidence";
            else if (mode == "tools" || mode == "context") source = "Companion Hub";
            else return null;
            return Regex.Replace(answer.Trim().Replace('<', '‹').Replace('>', '›'), @"[\p{Cc}\p{Cf}]", " ");
        }

        internal static string Failure(HttpReply reply, bool catalog)
        {
            if (reply == null) return "Check your connection and try again.";
            if (reply.TimedOut || reply.Status == 504) return "The Hub timed out. Try again.";
            switch (reply.Status)
            {
                case 0: return "Check your connection and try again.";
                case 401: case 403: return "Sign in to your Scan server first.";
                case 404: case 405: return catalog ? "This server only supports the default model." : "Ask is unavailable on this server.";
                case 400:
                    if (JsonText.TryGetString(reply.Text, "code", out string code) && code == "invalid-model")
                        return "Model unavailable. Refresh the model list.";
                    break;
                case 429: return "The Hub is busy. Try again shortly.";
                case 503: return "Ask is unavailable on this server.";
            }
            return catalog ? "Could not load models. Try again." : "No answer yet. Try another question.";
        }
    }
}

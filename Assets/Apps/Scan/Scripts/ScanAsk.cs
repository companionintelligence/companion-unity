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
            !Regex.IsMatch(id, @"(?:^|[.:@+/-])cloud(?:$|[.:@+/-])|^auto(?:$|[:@])|://", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static Dictionary<string, object> Fields(string json, int limit)
        {
            if (json == null || json.Length > limit) return null;
            // JsonText reads plain values. Some player runtimes throw on a numeric
            // overflow, even in an unused field. Treat it like any other bad reply.
            try
            {
                return JsonText.TryParse(json, out object root, out _) ? root as Dictionary<string, object> : null;
            }
            catch (OverflowException) { return null; }
        }

        internal bool AcceptModels(string json)
        {
            var fields = Fields(json, 32768);
            if (fields == null ||
                !fields.TryGetValue("models", out object ids) || !(ids is List<object> list) ||
                list.Count == 0 || list.Count > 64 ||
                !fields.TryGetValue("defaultModel", out object first) || !(first is string primary)) return false;

            var items = new List<string>();
            foreach (object entry in list)
            {
                if (!(entry is string id) || !ModelId(id) || items.Contains(id)) return false;
                items.Add(id);
            }
            // Slot zero means omit modelId. Keep this true even if a server sorts the list.
            if (!items.Remove(primary)) return false;
            items.Insert(0, primary);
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
            // Scene volumes survive TagBook.ClearSession, including earlier people's
            // renames and reviews. Use only the runtime's own tentative category.
            string label = (item.Origin == ObjectOrigin.Scene ? item.SceneLabel : item.Label)?.Trim().ToLowerInvariant();
            return Kinds.Contains(label) ? label : "object";
        }

        internal string Question(string question, IEnumerable<TaggedObject> tags, bool tracked, int photos,
            IReadOnlyList<ScenePlaneRecord> planes) => Question(question, new Room(tags, tracked, photos, planes));

        internal string Question(string question, Room room)
        {
            question = question?.Trim();
            if (room == null || string.IsNullOrEmpty(question) || question.Length > 1000) return null;

            var body = new StringBuilder("{\"question\":").Append(JsonText.Quote(question));
            if (Selected != null) body.Append(",\"modelId\":").Append(JsonText.Quote(Selected));
            return body.Append(",\"live\":").Append(room.Json).Append('}').ToString();
        }

        // Keep only the bounded text sent to /capture/ask. A stopped walk must
        // never read the headset's current pose, planes or mutable tag book.
        internal sealed class Room
        {
            internal readonly string Json;

            internal Room(IEnumerable<TaggedObject> tags, bool tracked, int photos, IReadOnlyList<ScenePlaneRecord> planes)
            {
                Json = Counts(tags, tracked, photos, planes);
            }
        }

        private static string Counts(IEnumerable<TaggedObject> tags, bool tracked, int photos, IReadOnlyList<ScenePlaneRecord> planes)
        {
            var body = new StringBuilder("{\"observations\":[");
            bool truncated = false;
            int rows = 0;
            foreach (var group in tags.Where(item => item.IsListed).GroupBy(Kind)
                         .OrderBy(g => g.Key == "object").ThenByDescending(g => g.Count()))
            {
                if (rows == 32) { truncated = true; break; }
                if (rows++ > 0) body.Append(',');
                int count = group.Count();
                if (count > 100000) truncated = true;
                int uncertain = group.Key == "object" ? count : group.Count(item => item.Origin == ObjectOrigin.Scene || !item.Reviewed);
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
            return body.Append('}').ToString();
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
            var fields = Fields(json, 65536);
            if (fields == null || !fields.TryGetValue("answer", out object text) || !(text is string answer) ||
                !fields.TryGetValue("mode", out object kind) || !(kind is string mode)) return null;
            answer = Regex.Replace(answer.Replace('<', '‹').Replace('>', '›'), @"[\p{Cc}\p{Cf}]", " ").Trim();
            if (answer.Length == 0) return null;
            if (mode == "evidence") source = "Scan evidence";
            else if (mode == "tools" || mode == "context") source = "Companion Hub";
            else return null;
            return answer;
        }

        internal static string Failure(HttpReply reply, bool catalog)
        {
            if (reply == null) return "Check your connection and try again.";
            if (reply.TimedOut || reply.Status == 408 || reply.Status == 504) return "The Hub timed out. Try again.";
            switch (reply.Status)
            {
                case 0: return "Check your connection and try again.";
                case 401: case 403: return "Sign in to your Scan server first.";
                case 404: case 405: return catalog ? "This server only supports the default model." : "Ask is unavailable on this server.";
                case 400:
                    var fields = Fields(reply.Text, 32768);
                    if (fields != null && fields.TryGetValue("code", out object code) && code as string == "invalid-model")
                        return "Model unavailable. Refresh the model list.";
                    break;
                case 409: return "The scan or account changed. Open Ask again.";
                case 429: return "The Hub is busy. Try again shortly.";
                case 502: return "The Hub did not answer. Try another model.";
                case 503: return "Ask is unavailable on this server.";
            }
            return catalog ? "Could not load models. Try again." : "No answer yet. Try another question.";
        }
    }
}

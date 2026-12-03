using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using Companion.Geo.History;
using Companion.Geo.Json;
using Companion.Geo.Places;
using NUnit.Framework;

namespace Companion.Geo.Tests
{
    /// <summary>
    /// Every GraphQL document Compass sends to Companion Memory, checked against the slice of Memory's committed schema in
    /// Tests/Fixtures~/memory-schema (introspection is off in production, so the committed schema is the contract): each
    /// field, argument, inline fragment and input field exists, the variables a request sends are the ones its operation
    /// declares, and each document stays under Memory's limits (complexity 150, one point a field; depth 12).
    /// </summary>
    public class MemorySchemaTests
    {
        private static Schema s_schema;

        private static Schema Slice => s_schema ?? (s_schema = Schema.Parse(File.ReadAllText(Path.Combine(FixtureDirectory(), "compass-slice.graphql"))));

        /// <summary>Every document Compass sends to Memory, by operation name.</summary>
        private static IEnumerable<KeyValuePair<string, string>> Documents()
        {
            foreach (KeyValuePair<string, string> d in MemoryHistory.Documents) yield return d;
            yield return new KeyValuePair<string, string>("CompanionCompassPlaces", CiServerMemories.PlacesQuery);
            yield return new KeyValuePair<string, string>("CompanionCompassPins", CiServerMemories.PinsQuery);
            yield return new KeyValuePair<string, string>("CompanionCompassPinsSearch", CiServerMemories.PinsSearchQuery);
            yield return new KeyValuePair<string, string>("CompanionCompassLatestPosition", CiServerMemories.LatestPositionQuery);
        }

        [Test]
        public void EveryDocument_SelectsOnlyWhatMemorysSchemaHas_AndStaysUnderItsLimits()
        {
            int checkedDocuments = 0;
            foreach (KeyValuePair<string, string> d in Documents())
            {
                Operation op = Operation.Parse(d.Value, Slice);
                Assert.AreEqual(d.Key, op.Name, "the operation's name");
                Assert.LessOrEqual(op.Complexity, MemoryHistory.MaxComplexity, d.Key + " is too complex for Memory");
                Assert.LessOrEqual(op.Depth, MemoryHistory.MaxDepth, d.Key + " nests too deep for Memory");
                Assert.Greater(op.Complexity, 0, d.Key);
                checkedDocuments++;
            }
            Assert.AreEqual(MemoryHistory.Documents.Count + 4, checkedDocuments);
        }

        /// <summary>A request of each kind, as the app builds it.</summary>
        private static IEnumerable<string> Requests()
        {
            var day = new DateTime(2026, 11, 29, 0, 0, 0, DateTimeKind.Local);
            yield return MemoryHistory.BuildActivityDaysRequest(day.AddDays(-29), day);
            yield return MemoryHistory.BuildDayEventsRequest(day.ToUniversalTime(), day.AddDays(1).ToUniversalTime(), "cursor-1");
            // A trail window's pins: its newest page.
            yield return MemoryHistory.BuildDayEventsRequest(day.AddDays(-29).ToUniversalTime(), day.AddDays(1).ToUniversalTime(), null, newestFirst: true);
            yield return MemoryHistory.BuildHereBeforeRequest(37.8029, -122.4484);
            yield return MemoryHistory.BuildEventRequest("event-1");
            yield return MemoryHistory.BuildTrailRequest(day.ToUniversalTime(), day.AddDays(1).ToUniversalTime());
            yield return MemoryHistory.BuildRefreshMediaRequest(new[] { "/photos/a?sig=1" });
            yield return CiServerMemories.BuildPlacesRequest(37.8047, -122.443, 5000);
            yield return CiServerMemories.BuildPinsRequest(37.8047, -122.443, 5000);
            yield return CiServerMemories.BuildPinsRequest(37.8047, -122.443, 5000, day.ToUniversalTime(), day.AddDays(1).ToUniversalTime(), new[] { "photo" });
            yield return CiServerMemories.BuildPinsSearchRequest(37.8047, -122.443, 5000);
            yield return CiServerMemories.BuildPinsSearchRequest(37.8047, -122.443, 5000, day.ToUniversalTime(), day.AddDays(1).ToUniversalTime(),
                new[] { "photo" });
            yield return MemoryHistory.BuildSearchRequest("palace", 37.8029, -122.4484, 5000, day.ToUniversalTime(), day.AddDays(1).ToUniversalTime(),
                new[] { "visited" });
            yield return MemoryHistory.BuildEventTypesRequest();
            yield return CiServerMemories.BuildLatestPositionRequest(day.ToUniversalTime());
        }

        [Test]
        public void EveryRequest_SendsOnlyDeclaredVariables_AndInputFieldsThatExist()
        {
            foreach (string body in Requests())
            {
                JsonNode request = JsonText.Parse(body);
                Operation op = Operation.Parse(request["query"].AsString(), Slice);
                foreach (KeyValuePair<string, JsonNode> v in request["variables"].Members)
                {
                    Assert.IsTrue(op.Variables.ContainsKey(v.Key), op.Name + " sends $" + v.Key + " but does not declare it");
                    string type = Schema.BaseType(op.Variables[v.Key]);
                    if (Slice.Inputs.TryGetValue(type, out Dictionary<string, string> fields))
                    {
                        foreach (KeyValuePair<string, JsonNode> f in v.Value.Members)
                            Assert.IsTrue(fields.ContainsKey(f.Key), op.Name + ": " + type + " has no field " + f.Key);
                    }
                }
                foreach (KeyValuePair<string, string> declared in op.Variables)
                {
                    if (declared.Value.EndsWith("!", StringComparison.Ordinal))
                        Assert.IsTrue(request["variables"].Has(declared.Key), op.Name + " needs $" + declared.Key);
                }
            }
        }

        [Test]
        public void TheSliceIsReadable_AndHasWhatCompassUses()
        {
            Assert.IsTrue(Slice.Types.ContainsKey("Query"));
            Assert.IsTrue(Slice.Types["EventType"].ContainsKey("previewUrl"));
            CollectionAssert.Contains(Slice.Unions["SearchResultType"], "EventType");
            Assert.IsTrue(Slice.Inputs["SearchInput"].ContainsKey("hasLocation"));
            Assert.AreEqual("PositionTrackInput", Slice.Types["Query"]["positionTrack"].Arguments["input"]);
        }

        [Test]
        public void AFieldMemoryDoesNotHave_IsCaught()
        {
            const string wrong = "query Wrong { search(input: { first: 1 }) { edges { node { ... on EventType { id previewURL } } } } }";
            Assert.Throws<SchemaMismatch>(() => Operation.Parse(wrong, Slice), "previewURL is not previewUrl");
            const string badInput = "query Wrong { search(input: { firstt: 1 }) { totalCount } }";
            Assert.Throws<SchemaMismatch>(() => Operation.Parse(badInput, Slice), "SearchInput has no firstt");
        }

        // ---- A read-only CI Portal sign-in (Memory's history scope) ------------------------------------------------------

        /// <summary>
        /// Every <c>Type.field</c> a read-only CI Portal sign-in may select, at any depth: Memory's HISTORY_GRAPHQL_FIELDS
        /// (backend/apps/api/src/common/guards/historyScope.ts, Companion-Memory #3725), copied so a change on either side shows
        /// here. Memory refuses a whole document with FORBIDDEN (over HTTP 200) when any one field is outside it.
        /// </summary>
        private static readonly HashSet<string> HistoryScope = new HashSet<string>(StringComparer.Ordinal)
        {
            "Query.search", "Query.activityTimeline", "Query.events", "Query.event", "Query.places", "Query.place", "Query.placesNear",
            "Query.placesContaining", "Query.knownPlaces", "Query.positionTrack", "Query.positionTrackExtent", "Query.refreshMediaUrls",
            "PageInfo.startCursor", "PageInfo.endCursor", "PageInfo.hasNextPage", "PageInfo.hasPreviousPage", "SearchResultConnection.edges",
            "SearchResultConnection.pageInfo", "SearchResultConnection.totalCount", "SearchResultConnection.nameSortCutShort",
            "SearchResultEdge.cursor", "SearchResultEdge.node", "EventConnection.edges", "EventConnection.pageInfo", "EventConnection.totalCount",
            "EventEdge.cursor", "EventEdge.node", "EventType.id", "EventType.title", "EventType.startTime", "EventType.endTime",
            "EventType.isAllDay", "EventType.durationMinutes", "EventType.timePrecision", "EventType.timeSource", "EventType.eventType",
            "EventType.category", "EventType.status", "EventType.sourceSystem", "EventType.sourceType", "EventType.locationName",
            "EventType.locationCoordinates", "EventType.locationEntityId", "EventType.location", "EventType.previewUrl", "EventType.mediaUrl",
            "EventType.mediaContentType", "EventType.mediaWidth", "EventType.mediaHeight", "EventType.mediaSize", "EventType.playbackUrl",
            "EventType.playbackContentType", "ActivityBucketType.date", "ActivityBucketType.count", "PlaceConnection.edges",
            "PlaceConnection.pageInfo", "PlaceConnection.totalCount", "PlaceEdge.cursor", "PlaceEdge.node", "PlaceNearType.distanceMeters",
            "PlaceNearType.place", "PlaceType.id", "PlaceType.name", "PlaceType.type", "PlaceType.placeKind", "PlaceType.entityType",
            "PlaceType.latitude", "PlaceType.longitude", "PlaceType.geolocation", "PlaceType.geoFormat", "PlaceType.boundary",
            "PlaceType.locationBoundary", "PlaceType.estimated", "PlaceType.tracked", "PlaceType.appearedAt", "PlaceType.parentId",
            "PlaceType.parent", "PlaceType.visitStats", "PlaceVisitStatsType.firstVisitAt", "PlaceVisitStatsType.lastVisitAt",
            "PlaceVisitStatsType.status", "PlaceVisitStatsType.visitCount", "KnownPlaceType.id", "KnownPlaceType.kind", "KnownPlaceType.label",
            "KnownPlaceType.coordinates", "KnownPlaceType.locationId", "KnownPlaceCoordinates.lat", "KnownPlaceCoordinates.lng",
            "PositionTrackType.points", "PositionTrackType.bucketSeconds", "PositionTrackType.endCursor", "PositionTrackType.hasNextPage",
            "PositionTrackType.totalCount", "PositionPointType.latitude", "PositionPointType.longitude", "PositionPointType.startTime",
            "PositionPointType.endTime", "PositionPointType.fixCount", "PositionPointType.activityType", "PositionPointType.cursor",
            "PositionTrackExtentType.start", "PositionTrackExtentType.end", "PositionTrackExtentType.count"
        };

        /// <summary>
        /// Compass's documents a Portal sign-in cannot send, and what Compass does instead: the pins come from
        /// CompanionCompassPinsSearch, and the Filters page says the kinds of memory need a Memory key.
        /// </summary>
        private static readonly string[] OutsideTheHistoryScope = { "CompanionCompassPins", "CompanionCompassEventTypes" };

        [Test]
        public void WithAPortalSignIn_EveryDocumentButThePinsAndTheKinds_StaysInMemorysHistoryScope()
        {
            foreach (KeyValuePair<string, string> d in Documents())
            {
                Operation op = Operation.Parse(d.Value, Slice);
                var outside = new List<string>();
                foreach (string f in op.Selected)
                {
                    if (!HistoryScope.Contains(f)) outside.Add(f);
                }
                if (Array.IndexOf(OutsideTheHistoryScope, d.Key) >= 0)
                    Assert.IsNotEmpty(outside, d.Key + " is inside the history scope now: Compass could send it with a Portal sign-in");
                else
                    Assert.IsEmpty(outside, d.Key + " selects what a Portal sign-in may not: " + string.Join(", ", outside));
            }
            CollectionAssert.Contains(Operation.Parse(CiServerMemories.PinsQuery, Slice).Selected, "Query.mapPins");
            CollectionAssert.DoesNotContain(Operation.Parse(CiServerMemories.PlacesQuery, Slice).Selected, "Query.mapPins",
                "the places never share a document with mapPins");
        }

        [Test]
        public void WithAPortalSignIn_SearchesAskForLocatedThings_AndTheTimelineCountsEventsOnly()
        {
            int searches = 0, timelines = 0;
            foreach (string body in Requests())
            {
                JsonNode request = JsonText.Parse(body);
                Operation op = Operation.Parse(request["query"].AsString(), Slice);
                if (op.Selected.Contains("Query.search"))
                {
                    JsonNode input = request["variables"]["input"];
                    Assert.IsTrue(input["hasLocation"].AsBool(false), op.Name + ": Memory takes a history search only with hasLocation: true");
                    Assert.IsTrue(input["shareToken"].IsNull, op.Name + ": a history search may not open a shared search");
                    searches++;
                }
                if (op.Selected.Contains("Query.activityTimeline"))
                {
                    JsonNode types = request["variables"]["filters"]["includeTypes"];
                    Assert.AreEqual(1, types.Count, op.Name + ": count events only");
                    Assert.AreEqual("event", types[0].AsString(), op.Name);
                    timelines++;
                }
            }
            Assert.Greater(searches, 0);
            Assert.Greater(timelines, 0);
        }

        // ---- A small GraphQL reader: enough for a schema slice and Compass's documents --------------------------------

        /// <summary>A document asks for something the schema does not have.</summary>
        private sealed class SchemaMismatch : Exception
        {
            public SchemaMismatch(string message) : base(message) { }
        }

        private sealed class Field
        {
            public string Type;
            /// <summary>Argument name to its type.</summary>
            public readonly Dictionary<string, string> Arguments = new Dictionary<string, string>(StringComparer.Ordinal);
        }

        private sealed class Schema
        {
            public readonly Dictionary<string, Dictionary<string, Field>> Types = new Dictionary<string, Dictionary<string, Field>>();
            public readonly Dictionary<string, Dictionary<string, string>> Inputs = new Dictionary<string, Dictionary<string, string>>();
            public readonly Dictionary<string, List<string>> Unions = new Dictionary<string, List<string>>();

            public static string BaseType(string type) => type.Replace("[", string.Empty).Replace("]", string.Empty).Replace("!", string.Empty).Trim();

            public static Schema Parse(string sdl)
            {
                var schema = new Schema();
                var tokens = new Tokens(sdl);
                while (!tokens.AtEnd)
                {
                    string keyword = tokens.Name();
                    string name = tokens.Name();
                    if (keyword == "union")
                    {
                        tokens.Expect("=");
                        var members = new List<string> { tokens.Name() };
                        while (tokens.Peek == "|")
                        {
                            tokens.Next();
                            members.Add(tokens.Name());
                        }
                        schema.Unions[name] = members;
                        continue;
                    }
                    tokens.Expect("{");
                    var fields = new Dictionary<string, Field>();
                    while (tokens.Peek != "}")
                    {
                        string fieldName = tokens.Name();
                        var field = new Field();
                        if (tokens.Peek == "(")
                        {
                            tokens.Next();
                            while (tokens.Peek != ")")
                            {
                                string argument = tokens.Name();
                                tokens.Expect(":");
                                field.Arguments[argument] = Schema.BaseType(tokens.TypeRef());
                            }
                            tokens.Next();
                        }
                        tokens.Expect(":");
                        field.Type = tokens.TypeRef();
                        fields[fieldName] = field;
                    }
                    tokens.Next();
                    if (keyword == "input")
                    {
                        var input = new Dictionary<string, string>();
                        foreach (KeyValuePair<string, Field> f in fields) input[f.Key] = f.Value.Type;
                        schema.Inputs[name] = input;
                    }
                    else
                    {
                        schema.Types[name] = fields;
                    }
                }
                return schema;
            }
        }

        private sealed class Operation
        {
            public string Name;
            public readonly Dictionary<string, string> Variables = new Dictionary<string, string>(StringComparer.Ordinal);
            public int Complexity;
            public int Depth;

            /// <summary>Every field selected, as <c>Type.field</c> (the parent type, or an inline fragment's), as Memory names them.</summary>
            public readonly HashSet<string> Selected = new HashSet<string>(StringComparer.Ordinal);
            private Schema _schema;

            private static void Check(bool ok, string why)
            {
                if (!ok) throw new SchemaMismatch(why);
            }

            private static void CheckNot(bool wrong, string why) => Check(!wrong, why);

            public static Operation Parse(string document, Schema schema)
            {
                var tokens = new Tokens(document);
                var op = new Operation { _schema = schema };
                Check(tokens.Name() == "query", "a query");
                op.Name = tokens.Name();
                if (tokens.Peek == "(")
                {
                    tokens.Next();
                    while (tokens.Peek != ")")
                    {
                        tokens.Expect("$");
                        string variable = tokens.Name();
                        tokens.Expect(":");
                        op.Variables[variable] = tokens.TypeRef();
                    }
                    tokens.Next();
                }
                op.SelectionSet(tokens, "Query", 1);
                Check(tokens.AtEnd, op.Name + ": nothing after the selection");
                return op;
            }

            private void SelectionSet(Tokens tokens, string type, int depth)
            {
                Depth = Math.Max(Depth, depth);
                tokens.Expect("{");
                while (tokens.Peek != "}")
                {
                    if (tokens.Peek == "...")
                    {
                        tokens.Next();
                        Check(tokens.Name() == "on", Name + ": an inline fragment");
                        string on = tokens.Name();
                        bool fits = on == type || (_schema.Unions.TryGetValue(type, out List<string> members) && members.Contains(on));
                        Check(fits, Name + ": " + on + " is not a " + type);
                        Check(_schema.Types.ContainsKey(on), Name + ": the slice has no type " + on);
                        SelectionSet(tokens, on, depth);
                        continue;
                    }
                    string name = tokens.Name();
                    if (tokens.Peek == ":")
                    {
                        // An alias: the field's own name follows.
                        tokens.Next();
                        name = tokens.Name();
                    }
                    Complexity++;
                    if (name == "__typename") continue;
                    Check(_schema.Types.TryGetValue(type, out Dictionary<string, Field> fields), Name + ": the slice has no type " + type);
                    Check(fields.TryGetValue(name, out Field field), Name + ": " + type + " has no field " + name);
                    Selected.Add(type + "." + name);
                    if (tokens.Peek == "(")
                    {
                        tokens.Next();
                        while (tokens.Peek != ")")
                        {
                            string argument = tokens.Name();
                            Check(field.Arguments.TryGetValue(argument, out string argumentType),
                                Name + ": " + type + "." + name + " takes no argument " + argument);
                            tokens.Expect(":");
                            Value(tokens, argumentType);
                        }
                        tokens.Next();
                    }
                    string target = Schema.BaseType(field.Type);
                    if (tokens.Peek == "{") SelectionSet(tokens, target, depth + 1);
                    else CheckNot(_schema.Types.ContainsKey(target), Name + ": " + type + "." + name + " is an object and needs a selection");
                }
                tokens.Next();
            }

            /// <summary>An argument's value; an inline input object's fields are checked against <paramref name="type"/>.</summary>
            private void Value(Tokens tokens, string type)
            {
                string t = tokens.Next();
                switch (t)
                {
                    case "$":
                        string variable = tokens.Name();
                        Check(Variables.ContainsKey(variable), Name + " uses $" + variable + " without declaring it");
                        return;
                    case "[":
                        while (tokens.Peek != "]") Value(tokens, type);
                        tokens.Next();
                        return;
                    case "{":
                        _schema.Inputs.TryGetValue(type ?? string.Empty, out Dictionary<string, string> fields);
                        while (tokens.Peek != "}")
                        {
                            string field = tokens.Name();
                            string fieldType = null;
                            if (fields != null)
                            {
                                Check(fields.TryGetValue(field, out fieldType), Name + ": " + type + " has no field " + field);
                                fieldType = Schema.BaseType(fieldType);
                            }
                            tokens.Expect(":");
                            Value(tokens, fieldType);
                        }
                        tokens.Next();
                        return;
                    default:
                        // A literal: a number, a string, true, false, null or an enum value.
                        return;
                }
            }
        }

        /// <summary>GraphQL's tokens, without commas (they are insignificant) or comments.</summary>
        private sealed class Tokens
        {
            private readonly List<string> _list = new List<string>();
            private int _at;

            public Tokens(string text)
            {
                int i = 0;
                while (i < text.Length)
                {
                    char c = text[i];
                    if (char.IsWhiteSpace(c) || c == ',')
                    {
                        i++;
                        continue;
                    }
                    if (c == '#')
                    {
                        while (i < text.Length && text[i] != '\n') i++;
                        continue;
                    }
                    if (c == '.' && i + 2 < text.Length && text[i + 1] == '.' && text[i + 2] == '.')
                    {
                        _list.Add("...");
                        i += 3;
                        continue;
                    }
                    if (char.IsLetter(c) || c == '_')
                    {
                        int start = i;
                        while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
                        _list.Add(text.Substring(start, i - start));
                        continue;
                    }
                    if (char.IsDigit(c) || c == '-')
                    {
                        int start = i++;
                        while (i < text.Length && (char.IsDigit(text[i]) || text[i] == '.' || text[i] == 'e' || text[i] == 'E')) i++;
                        _list.Add(text.Substring(start, i - start));
                        continue;
                    }
                    if (c == '"')
                    {
                        var sb = new StringBuilder("\"");
                        i++;
                        while (i < text.Length && text[i] != '"') sb.Append(text[i++]);
                        i++;
                        _list.Add(sb.Append('"').ToString());
                        continue;
                    }
                    _list.Add(c.ToString());
                    i++;
                }
            }

            public bool AtEnd => _at >= _list.Count;

            public string Peek => _at < _list.Count ? _list[_at] : null;

            public string Next()
            {
                if (_at >= _list.Count) throw new FormatException("unexpected end");
                return _list[_at++];
            }

            public string Name()
            {
                string t = Next();
                if (t.Length == 0 || !(char.IsLetter(t[0]) || t[0] == '_')) throw new FormatException("expected a name, got " + t);
                return t;
            }

            public void Expect(string token)
            {
                string t = Next();
                if (t != token) throw new FormatException("expected " + token + ", got " + t);
            }

            /// <summary>A type reference: Name or [Type], each with an optional !.</summary>
            public string TypeRef()
            {
                var sb = new StringBuilder();
                string t = Next();
                if (t == "[")
                {
                    sb.Append('[').Append(TypeRef());
                    Expect("]");
                    sb.Append(']');
                }
                else
                {
                    sb.Append(t);
                }
                if (Peek == "!")
                {
                    Next();
                    sb.Append('!');
                }
                return sb.ToString();
            }
        }

        private static string FixtureDirectory()
        {
            const string Name = "memory-schema";
            string inProject = Path.Combine(Environment.CurrentDirectory, "Packages", "com.companionintelligence.geo", "Tests", "Fixtures~", Name);
            if (Directory.Exists(inProject)) return inProject;
            foreach (string start in new[] { AppContext.BaseDirectory, Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), Environment.CurrentDirectory })
            {
                if (string.IsNullOrEmpty(start)) continue;
                for (DirectoryInfo d = new DirectoryInfo(start); d != null; d = d.Parent)
                {
                    string inPackage = Path.Combine(d.FullName, "Tests", "Fixtures~", Name);
                    if (Directory.Exists(inPackage)) return inPackage;
                    string below = Path.Combine(d.FullName, "Packages", "com.companionintelligence.geo", "Tests", "Fixtures~", Name);
                    if (Directory.Exists(below)) return below;
                }
            }
            throw new DirectoryNotFoundException("Tests/Fixtures~/" + Name + " not found");
        }
    }
}

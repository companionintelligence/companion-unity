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
    /// declares, and each document stays under Memory's limits (complexity 150, one point a field; depth 12). Then what a
    /// read-only CI Portal sign-in may send (Memory's history scope): the fields each document selects, the inputs each
    /// request sets and what those inputs say, and the documents a Memory released before mapPins and eventTypes joined that
    /// scope refuses.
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
            yield return MemoryHistory.BuildSearchRequest("palace", day.ToUniversalTime(), day.AddDays(1).ToUniversalTime(), new[] { "visited" });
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
        /// (backend/apps/api/src/common/guards/historyScope.ts, Companion-Memory #3725, with mapPins and eventTypes from #3757),
        /// copied so a change on either side shows here. Memory refuses a whole document with FORBIDDEN (over HTTP 200) when any
        /// one field is outside it. A Memory released before #3757 lists all but <see cref="OpenedForThePinsAndTheKinds"/>.
        /// </summary>
        private static readonly HashSet<string> HistoryScope = new HashSet<string>(StringComparer.Ordinal)
        {
            "Query.search", "Query.mapPins", "Query.activityTimeline", "Query.events", "Query.event", "Query.eventTypes", "Query.places",
            "Query.place", "Query.placesNear", "Query.placesContaining", "Query.knownPlaces", "Query.positionTrack", "Query.positionTrackExtent",
            "Query.refreshMediaUrls",
            "PageInfo.startCursor", "PageInfo.endCursor", "PageInfo.hasNextPage", "PageInfo.hasPreviousPage", "SearchResultConnection.edges",
            "SearchResultConnection.pageInfo", "SearchResultConnection.totalCount", "SearchResultConnection.nameSortCutShort",
            "SearchResultEdge.cursor", "SearchResultEdge.node", "EventConnection.edges", "EventConnection.pageInfo", "EventConnection.totalCount",
            "EventEdge.cursor", "EventEdge.node", "EventType.id", "EventType.title", "EventType.startTime", "EventType.endTime",
            "EventType.isAllDay", "EventType.durationMinutes", "EventType.timePrecision", "EventType.timeSource", "EventType.eventType",
            "EventType.category", "EventType.status", "EventType.sourceSystem", "EventType.sourceType", "EventType.locationName",
            "EventType.locationCoordinates", "EventType.locationEntityId", "EventType.location", "EventType.previewUrl", "EventType.mediaUrl",
            "EventType.mediaContentType", "EventType.mediaWidth", "EventType.mediaHeight", "EventType.mediaSize", "EventType.playbackUrl",
            "EventType.playbackContentType", "MapPinsType.pins", "MapPinsType.totalCount", "MapPinsType.truncated", "MapPinType.id",
            "MapPinType.title", "MapPinType.latitude", "MapPinType.longitude", "MapPinType.startTime", "MapPinType.endTime",
            "MapPinType.eventType", "MapPinType.locationName", "MapPinType.timeSource",
            "ActivityBucketType.date", "ActivityBucketType.count", "PlaceConnection.edges",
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
        /// Every input a read-only CI Portal sign-in may set: Memory's HISTORY_GRAPHQL_ARGUMENTS (the same file, Companion-Memory
        /// #3728, with mapPins's from #3757), copied so a change on either side shows here. A root query's argument is written
        /// <c>Query.field(argument:)</c> and an input object's field <c>Input.field</c>, at any depth. Memory refuses a call that
        /// sets any other input, even to null, with FORBIDDEN (over HTTP 200); an input the request leaves out is not set.
        /// </summary>
        private static readonly HashSet<string> HistoryScopeInputs = new HashSet<string>(StringComparer.Ordinal)
        {
            "Query.search(input:)", "SearchInput.hasLocation", "SearchInput.includeTypes", "SearchInput.bbox", "SearchInput.startTime",
            "SearchInput.endTime", "SearchInput.eventTypes", "SearchInput.places", "SearchInput.first", "SearchInput.after",
            "SearchInput.sortBy", "SearchInput.sortOrder", "Query.mapPins(input:)", "Query.mapPins(limit:)",
            "Query.activityTimeline(start:)", "Query.activityTimeline(end:)",
            "Query.activityTimeline(filters:)", "ActivityTimelineFiltersInput.includeTypes", "Query.events(first:)", "Query.events(after:)",
            "Query.events(last:)", "Query.events(before:)", "Query.event(id:)", "Query.places(first:)", "Query.places(after:)",
            "Query.places(last:)", "Query.places(before:)", "Query.places(query:)", "Query.place(id:)", "Query.placesNear(latitude:)",
            "Query.placesNear(longitude:)", "Query.placesNear(radiusMeters:)", "Query.placesNear(limit:)",
            "Query.placesContaining(latitude:)", "Query.placesContaining(longitude:)", "Query.placesContaining(limit:)",
            "Query.knownPlaces(kind:)", "Query.positionTrack(input:)", "Query.positionTrackExtent(input:)", "PositionTrackInput.startTime",
            "PositionTrackInput.endTime", "PositionTrackInput.bbox", "PositionTrackInput.maxPoints", "PositionTrackInput.first",
            "PositionTrackInput.after", "Query.refreshMediaUrls(urls:)"
        };

        /// <summary>
        /// The fields Companion-Memory #3757 added to the history scope: <c>mapPins</c> and <c>eventTypes</c>. A Memory released
        /// before it (v2026.12.5 and earlier, what devices run until a release has it) refuses them to a Portal sign-in.
        /// </summary>
        private static readonly HashSet<string> OpenedForThePinsAndTheKinds = new HashSet<string>(StringComparer.Ordinal)
        {
            "Query.mapPins", "Query.eventTypes", "MapPinsType.pins", "MapPinsType.totalCount", "MapPinsType.truncated", "MapPinType.id",
            "MapPinType.title", "MapPinType.latitude", "MapPinType.longitude", "MapPinType.startTime", "MapPinType.endTime",
            "MapPinType.eventType", "MapPinType.locationName", "MapPinType.timeSource"
        };

        /// <summary>
        /// Compass's documents an older Memory refuses to a Portal sign-in, and what Compass does there instead: the pins come
        /// from CompanionCompassPinsSearch, and the Filters page says the kinds of memory need a Memory key.
        /// </summary>
        private static readonly string[] OutsideAnOlderHistoryScope = { "CompanionCompassPins", "CompanionCompassEventTypes" };

        [Test]
        public void WithAPortalSignIn_EveryDocument_StaysInMemorysHistoryScope()
        {
            foreach (KeyValuePair<string, string> d in Documents())
            {
                List<string> outside = Outside(Operation.Parse(d.Value, Slice), HistoryScope);
                Assert.IsEmpty(outside, d.Key + " selects what a Portal sign-in may not: " + string.Join(", ", outside));
            }
        }

        [Test]
        public void WithAPortalSignIn_AnOlderMemory_RefusesThePinsAndTheKinds_AndNothingElse()
        {
            CollectionAssert.IsSubsetOf(OpenedForThePinsAndTheKinds, HistoryScope);
            var older = new HashSet<string>(HistoryScope, StringComparer.Ordinal);
            older.ExceptWith(OpenedForThePinsAndTheKinds);
            foreach (KeyValuePair<string, string> d in Documents())
            {
                List<string> outside = Outside(Operation.Parse(d.Value, Slice), older);
                if (Array.IndexOf(OutsideAnOlderHistoryScope, d.Key) >= 0)
                    Assert.IsNotEmpty(outside, d.Key + " is inside an older Memory's history scope: list it no more");
                else
                    Assert.IsEmpty(outside, d.Key + " selects what an older Memory refuses to a Portal sign-in, with nothing to fall back on: " +
                                            string.Join(", ", outside));
            }
            CollectionAssert.Contains(Operation.Parse(CiServerMemories.PinsQuery, Slice).Selected, "Query.mapPins");
            CollectionAssert.DoesNotContain(Operation.Parse(CiServerMemories.PlacesQuery, Slice).Selected, "Query.mapPins",
                "the places never share a document with mapPins");
        }

        /// <summary>The fields a document selects that <paramref name="scope"/> does not list.</summary>
        private static List<string> Outside(Operation op, HashSet<string> scope)
        {
            var outside = new List<string>();
            foreach (string f in op.Selected)
            {
                if (!scope.Contains(f)) outside.Add(f);
            }
            return outside;
        }

        [Test]
        public void WithAPortalSignIn_EveryRequestSetsOnlyInputsTheHistoryScopeLists()
        {
            int checkedRequests = 0;
            foreach (string body in Requests())
            {
                JsonNode request = JsonText.Parse(body);
                Operation op = Operation.Parse(request["query"].AsString(), Slice);
                List<string> unlisted = Unlisted(op.InputsSet(request["variables"]));
                Assert.IsEmpty(unlisted, op.Name + " sets what a Portal sign-in may not: " + string.Join(", ", unlisted));
                checkedRequests++;
            }
            Assert.Greater(checkedRequests, 0);
        }

        /// <summary>
        /// What Memory requires of the inputs it lists (historyArgumentRefusal): a search, and the pins since Companion-Memory
        /// #3757, ask for located things only (<c>hasLocation: true</c>) and name no kind but events (<c>includeTypes</c> left
        /// out or <c>["event"]</c>), and the timeline counts events only. Read per call as its resolver gets it: the document's
        /// literals with the request's variables in place.
        /// </summary>
        [Test]
        public void WithAPortalSignIn_SearchesAndPinsAskForLocatedThings_AndTheTimelineCountsEventsOnly()
        {
            var calls = new HashSet<string>(StringComparer.Ordinal);
            foreach (string body in Requests())
            {
                JsonNode request = JsonText.Parse(body);
                Operation op = Operation.Parse(request["query"].AsString(), Slice);
                foreach (RootCall call in op.Calls)
                {
                    string what = op.Name + "'s " + call.Field;
                    if (call.Field == "search" || call.Field == "mapPins")
                    {
                        JsonNode input = op.Argument(call, "input", request["variables"]);
                        Assert.IsTrue(input["hasLocation"].AsBool(false), what + ": Memory takes it only with hasLocation: true");
                        JsonNode kinds = input["includeTypes"];
                        if (!kinds.IsNull)
                        {
                            Assert.AreEqual(1, kinds.Count, what + " names events only");
                            Assert.AreEqual("event", kinds[0].AsString(), what + " names events only");
                        }
                        calls.Add(call.Field);
                    }
                    if (call.Field == "activityTimeline")
                    {
                        JsonNode types = op.Argument(call, "filters", request["variables"])["includeTypes"];
                        Assert.AreEqual(1, types.Count, what + ": count events only");
                        Assert.AreEqual("event", types[0].AsString(), what + ": count events only");
                        calls.Add(call.Field);
                    }
                }
            }
            CollectionAssert.AreEquivalent(new[] { "search", "mapPins", "activityTimeline" }, calls);
        }

        [Test]
        public void TheInputsARequestSets_AreNamedAsMemoryNamesThem_SentAsNullIsSet_LeftOutIsNot()
        {
            // The root query's arguments, and its input object's fields whether the document writes them or a variable sends
            // them. No time range or kinds here: they go as null, and null is set.
            CollectionAssert.AreEquivalent(new[]
            {
                "Query.mapPins(input:)", "Query.mapPins(limit:)", "SearchInput.bbox", "SearchInput.hasLocation", "SearchInput.startTime",
                "SearchInput.endTime", "SearchInput.eventTypes"
            }, InputsSet(CiServerMemories.BuildPinsRequest(37.8047, -122.443, 5000)));
            // A variable the request does not send sets nothing, not even the field it stands in.
            CollectionAssert.AreEquivalent(new[] { "Query.positionTrack(input:)", "PositionTrackInput.startTime" },
                InputsSet(Request(CiServerMemories.LatestPositionQuery, "{\"startTime\":\"2026-11-29T00:00:00.000Z\"}")));
            CollectionAssert.IsEmpty(InputsSet(Request(MemoryHistory.TrailQuery, "{}")));
        }

        [Test]
        public void AnInputTheHistoryScopeDoesNotList_IsCaught_WrittenOrSent_AsNull_AndAtAnyDepth()
        {
            // query also reads descriptions and photos, and people the names of who was there. A share token is refused even as null.
            CollectionAssert.AreEquivalent(new[] { "SearchInput.query" },
                Unlisted(InputsSet(Request(MemoryHistory.SearchQuery, "{\"input\":{\"hasLocation\":true,\"query\":\"palace\"}}"))));
            CollectionAssert.AreEquivalent(new[] { "SearchInput.people" },
                Unlisted(InputsSet(Request("query Q { search(input: { hasLocation: true, people: [\"a%\"] }) { totalCount } }", "{}"))));
            CollectionAssert.AreEquivalent(new[] { "SearchInput.shareToken" },
                Unlisted(InputsSet(Request(MemoryHistory.SearchQuery, "{\"input\":{\"hasLocation\":true,\"shareToken\":null}}"))));
            CollectionAssert.AreEquivalent(new[] { "ActivityTimelineFiltersInput.tags" },
                Unlisted(InputsSet(Request(MemoryHistory.ActivityDaysQuery,
                    "{\"start\":\"2026-11-01\",\"end\":\"2026-11-29\",\"filters\":{\"includeTypes\":[\"event\"],\"tags\":null}}"))));

            // Input objects inside input objects and in lists, which Memory walks too: the slice has none, so a schema of its own.
            Schema nested = Schema.Parse(
                "type Query { find(where: Where): Int } input Where { inner: Inner all: [Inner!] } input Inner { at: Int hidden: Int }");
            CollectionAssert.AreEquivalent(new[] { "Query.find(where:)", "Where.inner", "Inner.at", "Where.all", "Inner.hidden" },
                InputsSet(Request("query Deep($where: Where) { find(where: $where) }",
                    "{\"where\":{\"inner\":{\"at\":1},\"all\":[{},{\"hidden\":null}]}}"), nested));
            CollectionAssert.AreEquivalent(new[] { "Query.find(where:)", "Where.inner", "Where.all", "Inner.hidden" },
                InputsSet(Request("query Deep($at: Int) { find(where: { inner: { at: $at }, all: [{ hidden: 2 }] }) }", "{}"), nested));
        }

        /// <summary>A request as Compass sends one: the document, and its variables as JSON.</summary>
        private static string Request(string document, string variables) =>
            "{\"query\":" + JsonText.Quote(document) + ",\"variables\":" + variables + "}";

        /// <summary>The inputs a request sets (<see cref="Operation.InputsSet"/>), read against the slice or another schema.</summary>
        private static HashSet<string> InputsSet(string body, Schema schema = null)
        {
            JsonNode request = JsonText.Parse(body);
            return Operation.Parse(request["query"].AsString(), schema ?? Slice).InputsSet(request["variables"]);
        }

        /// <summary>Those of <paramref name="inputs"/> that Memory's history scope does not list.</summary>
        private static List<string> Unlisted(IEnumerable<string> inputs)
        {
            var unlisted = new List<string>();
            foreach (string input in inputs)
            {
                if (!HistoryScopeInputs.Contains(input)) unlisted.Add(input);
            }
            return unlisted;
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

        /// <summary>An input as a document writes it: a variable, a list, an input object, or a literal (its token).</summary>
        private sealed class InputValue
        {
            public string Variable;
            public List<InputValue> Items;
            public Dictionary<string, InputValue> Fields;
            public string Literal;
        }

        /// <summary>A root field a document calls, by its own name (not an alias), with the arguments it writes.</summary>
        private sealed class RootCall
        {
            public string Field;
            public readonly Dictionary<string, InputValue> Arguments = new Dictionary<string, InputValue>(StringComparer.Ordinal);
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

            /// <summary>
            /// Every root field called, with its arguments: Memory checks a root query's inputs only, as no field below the root
            /// that its history scope lists takes an argument.
            /// </summary>
            public readonly List<RootCall> Calls = new List<RootCall>();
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
                    var call = new RootCall { Field = name };
                    if (tokens.Peek == "(")
                    {
                        tokens.Next();
                        while (tokens.Peek != ")")
                        {
                            string argument = tokens.Name();
                            Check(field.Arguments.TryGetValue(argument, out string argumentType),
                                Name + ": " + type + "." + name + " takes no argument " + argument);
                            tokens.Expect(":");
                            call.Arguments[argument] = Value(tokens, argumentType);
                        }
                        tokens.Next();
                    }
                    if (type == "Query") Calls.Add(call);
                    string target = Schema.BaseType(field.Type);
                    if (tokens.Peek == "{") SelectionSet(tokens, target, depth + 1);
                    else CheckNot(_schema.Types.ContainsKey(target), Name + ": " + type + "." + name + " is an object and needs a selection");
                }
                tokens.Next();
            }

            /// <summary>An argument's value, as written; an inline input object's fields are checked against <paramref name="type"/>.</summary>
            private InputValue Value(Tokens tokens, string type)
            {
                string t = tokens.Next();
                switch (t)
                {
                    case "$":
                        string variable = tokens.Name();
                        Check(Variables.ContainsKey(variable), Name + " uses $" + variable + " without declaring it");
                        return new InputValue { Variable = variable };
                    case "[":
                        var items = new List<InputValue>();
                        while (tokens.Peek != "]") items.Add(Value(tokens, type));
                        tokens.Next();
                        return new InputValue { Items = items };
                    case "{":
                        _schema.Inputs.TryGetValue(type ?? string.Empty, out Dictionary<string, string> fields);
                        var written = new Dictionary<string, InputValue>(StringComparer.Ordinal);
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
                            written[field] = Value(tokens, fieldType);
                        }
                        tokens.Next();
                        return new InputValue { Fields = written };
                    default:
                        // A literal: a number, a string, true, false, null or an enum value.
                        return new InputValue { Literal = t };
                }
            }

            /// <summary>
            /// A call's argument as its resolver gets it, as JSON: the document's literals with the request's variables in
            /// place, and any input whose variable the request does not send left out. Missing when the call does not set it.
            /// </summary>
            public JsonNode Argument(RootCall call, string name, JsonNode variables)
            {
                if (!call.Arguments.TryGetValue(name, out InputValue value) || !Sent(value, variables)) return JsonNode.Missing;
                return JsonText.Parse(Json(value, variables));
            }

            private static string Json(InputValue value, JsonNode variables)
            {
                if (value.Variable != null) return Json(variables[value.Variable]);
                var parts = new List<string>();
                if (value.Items != null)
                {
                    foreach (InputValue item in value.Items) parts.Add(Json(item, variables));
                    return "[" + string.Join(",", parts) + "]";
                }
                if (value.Fields != null)
                {
                    foreach (KeyValuePair<string, InputValue> f in value.Fields)
                    {
                        if (Sent(f.Value, variables)) parts.Add(JsonText.Quote(f.Key) + ":" + Json(f.Value, variables));
                    }
                    return "{" + string.Join(",", parts) + "}";
                }
                // An enum value is a name JSON does not have: it stands as its string.
                bool name = char.IsLetter(value.Literal[0]) || value.Literal[0] == '_';
                return name && value.Literal != "true" && value.Literal != "false" && value.Literal != "null" ? JsonText.Quote(value.Literal) : value.Literal;
            }

            private static string Json(JsonNode node)
            {
                var parts = new List<string>();
                switch (node.Kind)
                {
                    case JsonKind.Bool: return node.AsBool() ? "true" : "false";
                    case JsonKind.Number: return JsonText.Number(node.AsDouble());
                    case JsonKind.String: return JsonText.Quote(node.AsString());
                    case JsonKind.Array:
                        foreach (JsonNode item in node.Items) parts.Add(Json(item));
                        return "[" + string.Join(",", parts) + "]";
                    case JsonKind.Object:
                        foreach (KeyValuePair<string, JsonNode> m in node.Members) parts.Add(JsonText.Quote(m.Key) + ":" + Json(m.Value));
                        return "{" + string.Join(",", parts) + "}";
                    default:
                        return "null";
                }
            }

            /// <summary>
            /// The inputs a request of this document sets, named as Memory's historyInputRefusals names them: each root
            /// field's arguments as <c>Query.field(argument:)</c>, and the fields of the input objects among them as
            /// <c>Input.field</c>, at any depth and in every item of a list. An input whose variable the request does not send
            /// is not set, as graphql-js leaves it out of the arguments; one sent as null is set.
            /// </summary>
            public HashSet<string> InputsSet(JsonNode variables)
            {
                var set = new HashSet<string>(StringComparer.Ordinal);
                foreach (RootCall call in Calls)
                {
                    Field field = _schema.Types["Query"][call.Field];
                    foreach (KeyValuePair<string, InputValue> argument in call.Arguments)
                    {
                        if (!Sent(argument.Value, variables)) continue;
                        set.Add("Query." + call.Field + "(" + argument.Key + ":)");
                        AddInputFields(field.Arguments[argument.Key], argument.Value, variables, set);
                    }
                }
                return set;
            }

            private static bool Sent(InputValue value, JsonNode variables) => value.Variable == null || variables.Has(value.Variable);

            /// <summary>Adds the fields that <paramref name="value"/>, an input of <paramref name="type"/> as written, sets.</summary>
            private void AddInputFields(string type, InputValue value, JsonNode variables, HashSet<string> set)
            {
                if (value.Variable != null)
                {
                    AddInputFields(type, variables[value.Variable], set);
                    return;
                }
                if (value.Items != null)
                {
                    foreach (InputValue item in value.Items) AddInputFields(type, item, variables, set);
                    return;
                }
                if (value.Fields == null || !_schema.Inputs.TryGetValue(type, out Dictionary<string, string> fields)) return;
                foreach (KeyValuePair<string, InputValue> f in value.Fields)
                {
                    if (!Sent(f.Value, variables)) continue;
                    set.Add(type + "." + f.Key);
                    if (fields.TryGetValue(f.Key, out string fieldType)) AddInputFields(Schema.BaseType(fieldType), f.Value, variables, set);
                }
            }

            /// <summary>The same for a variable's value as the request sends it: every member is set, null or not.</summary>
            private void AddInputFields(string type, JsonNode value, HashSet<string> set)
            {
                foreach (JsonNode item in value.Items) AddInputFields(type, item, set);
                if (!_schema.Inputs.TryGetValue(type, out Dictionary<string, string> fields)) return;
                foreach (KeyValuePair<string, JsonNode> member in value.Members)
                {
                    set.Add(type + "." + member.Key);
                    if (fields.TryGetValue(member.Key, out string fieldType)) AddInputFields(Schema.BaseType(fieldType), member.Value, set);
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

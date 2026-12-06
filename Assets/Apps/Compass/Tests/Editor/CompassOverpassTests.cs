using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Companion.Core.Net;
using Companion.Geo;
using Companion.Geo.Places;
using Companion.Geo.Unity;
using NUnit.Framework;

namespace Companion.Apps.Compass.Tests
{
    /// <summary>
    /// The OpenStreetMap layers while an Overpass server is down, as overpass-api.de's z was on 2026-12-05. A query goes
    /// on to the next server, and the one that answered is asked first from then on. A refusal of the query itself is not
    /// sent anywhere else, and the feed backs off only when no server answers. In-memory servers answer at once.
    /// </summary>
    public class CompassOverpassTests
    {
        private const string First = "https://first.example.org/api/interpreter";
        private const string Second = "https://second.example.org/api/interpreter";
        private static readonly GeoPoint Here = new GeoPoint(33.55, -117.71);

        private const string Park =
            "{\"elements\":[{\"type\":\"node\",\"id\":1,\"lat\":33.55,\"lon\":-117.71,\"tags\":{\"leisure\":\"park\",\"name\":\"Regional Park\"}}]}";

        private Servers _servers;

        [SetUp]
        public void SetUp()
        {
            _servers = new Servers();
            GeoWeb.TransportForTests = _servers;
        }

        [TearDown]
        public void TearDown() => GeoWeb.TransportForTests = null;

        [Test]
        public void TheServers_AreOverpassApiDesTwo_WaitedOnLongerThanAQueryMayRun()
        {
            CollectionAssert.AreEqual(
                new[] { "https://lz4.overpass-api.de/api/interpreter", "https://z.overpass-api.de/api/interpreter" }, Overpass.Servers);
            Assert.Greater(Overpass.TimeoutSeconds, 25, "longer than the [timeout:25] each query asks for");
            CollectionAssert.AreEqual(Overpass.Servers, new PlaceFeed().OverpassServers);
        }

        [Test]
        public void AServerThatGivesNoAnswer_HandsTheQueryToTheNext_WhichIsAskedFirstFromThenOn()
        {
            _servers.Answer["first.example.org"] = NoAnswer;
            _servers.Answer["second.example.org"] = () => Ok(Park);
            PlaceFeed feed = Feed();

            Done(feed.RefreshAsync(Here));

            Assert.AreEqual("OpenStreetMap 3", feed.DescribeShort());
            Assert.AreEqual(1, feed.Places().Count);
            CollectionAssert.AreEqual(new[] { "first", "second", "second", "second" }, Asked(), "the first server is given up on once");
            Assert.IsTrue(_servers.Calls.All(c => c.TimeoutSeconds == Overpass.TimeoutSeconds), "each waited on for Overpass's time");

            _servers.Calls.Clear();
            Done(feed.RefreshAsync(Here));

            CollectionAssert.AreEqual(new[] { "second", "second", "second" }, Asked());
        }

        [Test]
        public void AnAnswerWithNothingToRead_IsAskedOfTheNextServer()
        {
            // As overpass.private.coffee answered on 2026-12-05: a 200 with an HTML page about its missing database.
            _servers.Answer["first.example.org"] =
                () => Ok("<html><body><p><strong>Error</strong>: runtime error: open64: 2 No such file or directory</p></body></html>");
            _servers.Answer["second.example.org"] = () => Ok(Park);
            PlaceFeed feed = Feed();

            Done(feed.RefreshAsync(Here));

            Assert.AreEqual("OpenStreetMap 3", feed.DescribeShort());
            CollectionAssert.AreEqual(new[] { "first", "second", "second", "second" }, Asked());
        }

        [Test]
        public void ARefusalOfTheQueryItself_IsNotSentElsewhere_NorBackedOffFrom()
        {
            _servers.Answer["first.example.org"] = () => Reply(400, "bad query");
            _servers.Answer["second.example.org"] = () => Ok(Park);
            PlaceFeed feed = Feed();

            Done(feed.RefreshAsync(Here));

            Assert.AreEqual("OpenStreetMap failed (HTTP 400)", feed.DescribeShort());
            CollectionAssert.AreEqual(new[] { "first", "first", "first" }, Asked());

            _servers.Calls.Clear();
            Done(feed.RefreshAsync(Here));

            Assert.AreEqual(3, _servers.Calls.Count, "asked again at the next refresh: no server was busy");
        }

        [Test]
        public void NoServerAnswering_SaysWhatEachSaid_ThenBacksOff()
        {
            _servers.Answer["first.example.org"] = NoAnswer;
            _servers.Answer["second.example.org"] = () => Reply(504, "busy");
            PlaceFeed feed = Feed();

            Done(feed.RefreshAsync(Here));

            Assert.AreEqual("OpenStreetMap failed (no server answered: Request timeout; HTTP 504)", feed.DescribeShort());
            Assert.AreEqual(6, _servers.Calls.Count, "each part asked of both servers");
            Assert.AreEqual(0, feed.Places().Count);

            _servers.Calls.Clear();
            Done(feed.RefreshAsync(Here));

            Assert.AreEqual(0, _servers.Calls.Count, "backed off");
            StringAssert.Contains("OpenStreetMap: failed (Overpass is busy; asking again after ", feed.Describe());
        }

        [Test]
        public void OneServer_FailsWithItsOwnReason()
        {
            _servers.Answer["first.example.org"] = NoAnswer;
            PlaceFeed feed = Feed();
            feed.OverpassServers = new[] { First };

            Done(feed.RefreshAsync(Here));

            Assert.AreEqual("OpenStreetMap failed (Request timeout)", feed.DescribeShort());
        }

        private PlaceFeed Feed() => new PlaceFeed { UseWikipedia = false, RadiusM = 5000, OverpassServers = new[] { First, Second } };

        /// <summary>The servers asked, in order, by the first label of their host.</summary>
        private string[] Asked() => _servers.Calls.Select(c => new Uri(c.Url).Host.Split('.')[0]).ToArray();

        private static HttpReply Ok(string text) => Reply(200, text);

        private static HttpReply Reply(long status, string text) =>
            new HttpReply { Status = status, Text = text, Body = Encoding.UTF8.GetBytes(text) };

        private static HttpReply NoAnswer() => new HttpReply { Status = 0, Error = "Request timeout", TimedOut = true };

        private static void Done(Task task)
        {
            Assert.IsTrue(task.IsCompleted, "finished at once");
            if (task.IsFaulted) throw task.Exception;
        }

        /// <summary>Overpass servers by host, each answering with what <see cref="Answer"/> holds for it.</summary>
        private sealed class Servers : IHttpTransport
        {
            public readonly Dictionary<string, Func<HttpReply>> Answer = new Dictionary<string, Func<HttpReply>>();
            public readonly List<HttpCall> Calls = new List<HttpCall>();

            public Task<HttpReply> SendAsync(HttpCall call, CancellationToken cancellationToken = default)
            {
                Calls.Add(call);
                return Task.FromResult(Answer.TryGetValue(new Uri(call.Url).Host, out Func<HttpReply> answer)
                    ? answer()
                    : HttpReply.Refused("no such server"));
            }
        }
    }
}

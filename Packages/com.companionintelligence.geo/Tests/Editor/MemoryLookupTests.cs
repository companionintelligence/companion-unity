using Companion.Geo.Places;
using NUnit.Framework;

namespace Companion.Geo.Tests
{
    /// <summary>Finding the person's Memory in the CI Portal's list of their apps, by the sign-in's audience.</summary>
    public class MemoryLookupTests
    {
        private const string Audience = "urn:ci:device:dev-2";

        // As CI-Portal's GET /api/users/me/apps?slug=ci-memory&include=self-hosted answers: every Memory the person has.
        private const string Apps = @"{""apps"":[
            {""slug"":""ci-memory"",""url"":""https://hub-one.example"",""deviceName"":""Hall closet"",""deviceSlug"":""hall"",""resource"":""urn:ci:device:dev-1""},
            {""slug"":""ci-memory"",""url"":""https://hub-two.example/"",""deviceName"":""Office Hub"",""deviceSlug"":""office"",""resource"":""urn:ci:device:dev-2""},
            {""slug"":""ci-memory"",""url"":""https://mine.example"",""deviceName"":null,""deviceSlug"":""laptop"",""resource"":""urn:ci:device:sh-9"",
             ""source"":""self-hosted"",""scope"":""history""}
        ]}";

        [Test]
        public void TheListIsAskedForMemoriesOnly_TheSelfHostedOnesToo()
        {
            Assert.AreEqual("https://portal.example/api/users/me/apps?slug=ci-memory&include=self-hosted", MemoryLookup.AppsUrl("https://portal.example/"));
        }

        [Test]
        public void TheMemoryIsTheEntryWhoseResourceIsTheTokensAudience()
        {
            MemoryLookupResult found = MemoryLookup.Parse(Apps, Audience);
            Assert.IsTrue(found.Ok, found.Error);
            Assert.AreEqual("https://hub-two.example", found.Memory.Url, "the gateway's address, with no trailing slash");
            Assert.AreEqual("Office Hub", found.Memory.Name);
            Assert.AreEqual(Audience, found.Memory.Resource);
            Assert.IsFalse(found.Memory.SelfHosted);
            Assert.AreEqual(3, found.Listed);
            Assert.AreEqual("https://hub-two.example/api/graphql", CiServerMemories.GatewayGraphqlUrl(found.Memory.Url));

            MemoryLookupResult mine = MemoryLookup.Parse(Apps, "urn:ci:device:sh-9");
            Assert.AreEqual("https://mine.example", mine.Memory.Url);
            Assert.AreEqual("laptop", mine.Memory.Name, "the device's slug when it has no name");
            Assert.IsTrue(mine.Memory.SelfHosted);
        }

        [Test]
        public void NotTheFirstMemory_NorOneOfAnotherAudience()
        {
            MemoryLookupResult none = MemoryLookup.Parse(Apps, "urn:ci:device:dev-3");
            Assert.IsFalse(none.Ok);
            StringAssert.Contains("not among the 3", none.Error);
            Assert.AreEqual(3, none.Listed);
            Assert.IsFalse(MemoryLookup.Parse(Apps, "urn:ci:device:dev").Ok, "a prefix of an id is another id");
        }

        [Test]
        public void ASignInForNoMemory_SaysToPickOne()
        {
            Assert.AreEqual(MemoryLookup.NoMemoryPicked, MemoryLookup.Parse(Apps, null).Error);
            Assert.AreEqual(MemoryLookup.NoMemoryPicked, MemoryLookup.Parse(Apps, "companion-unity-compass").Error, "the client id is not a Memory");
        }

        [Test]
        public void AnEmptyList_AMissingAddress_AndAnAnswerThatIsNotTheList_AreSaidSo()
        {
            StringAssert.Contains("no Memory", MemoryLookup.Parse(@"{""apps"":[]}", Audience).Error);
            MemoryLookupResult noUrl = MemoryLookup.Parse(@"{""apps"":[{""resource"":""urn:ci:device:dev-2"",""url"":null}]}", Audience);
            Assert.IsFalse(noUrl.Ok);
            StringAssert.Contains("no address", noUrl.Error);
            Assert.IsFalse(MemoryLookup.Parse(@"{""apps"":[{""resource"":""urn:ci:device:dev-2"",""url"":""ftp://x.example""}]}", Audience).Ok);
            Assert.IsFalse(MemoryLookup.Parse("<html>", Audience).Ok);
            Assert.IsFalse(MemoryLookup.Parse(@"{""error"":""Unauthorized""}", Audience).Ok);
        }

        [Test]
        public void ARefusalSaysWhy_And401MeansSignInAgain()
        {
            MemoryLookupResult expired = MemoryLookup.Refused(401, @"{""error"":""Invalid or expired access token"",""code"":""INVALID_TOKEN""}", null);
            Assert.IsTrue(expired.Unauthorized);
            StringAssert.Contains("Sign in again", expired.Error);
            MemoryLookupResult bad = MemoryLookup.Refused(400, @"{""error"":""slug is required""}", null);
            Assert.IsFalse(bad.Unauthorized);
            StringAssert.Contains("HTTP 400 (slug is required)", bad.Error);
            StringAssert.Contains("Could not reach the CI Portal: timed out", MemoryLookup.Refused(0, null, "timed out").Error);
            StringAssert.Contains("HTTP 502.", MemoryLookup.Refused(502, "<html>bad gateway</html>", null).Error);
        }
    }
}

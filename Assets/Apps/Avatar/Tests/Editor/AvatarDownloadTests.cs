using System;
using System.Linq;
using Companion.AI.Avatar;
using NUnit.Framework;

namespace Companion.Avatar.Tests
{
    /// <summary>
    /// The avatars that Settings offers for download. Nothing here asks the server: whether each file is still there has to
    /// be tried before a release.
    /// </summary>
    public class AvatarDownloadTests
    {
        [Test]
        public void TheList_NamesEachModelOnce_WithAnAddressThatTheAppTakes()
        {
            var models = AvatarSettingsPanel.SharedAvatarCatalog;
            CollectionAssert.IsNotEmpty(models);
            CollectionAssert.AllItemsAreUnique(models.Select(m => m.Name.ToLowerInvariant()).ToArray());
            CollectionAssert.AllItemsAreUnique(models.Select(m => m.Path.ToLowerInvariant()).ToArray());
            foreach (var model in models)
            {
                Assert.AreEqual(model.Name.Trim(), model.Name);
                Assert.IsNotEmpty(model.Name);
                StringAssert.IsMatch(@"^([A-Za-z0-9_-]+/)*[A-Za-z0-9_-]+\.(glb|vrm)$", model.Path, model.Name);
                string url = AvatarSettingsPanel.CatalogUrl(model.Path);
                Assert.IsTrue(AvatarModelSourcePreference.TryValidateUrl(url, false, out _, out string problem), url + ": " + problem);
                Assert.AreEqual("avatar.ci.computer", new Uri(url).Host);
            }
        }
    }
}

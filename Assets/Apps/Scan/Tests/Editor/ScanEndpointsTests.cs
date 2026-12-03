using Companion.Core.Settings;
using NUnit.Framework;
using UnityEditor;

namespace Companion.Apps.Scan.Tests
{
    /// <summary>The Scan app's committed endpoints. The repository is public, so they name no Scan server.</summary>
    public class ScanEndpointsTests
    {
        [Test]
        public void TheCommittedAsset_NamesNoScanServer()
        {
            var endpoints = AssetDatabase.LoadAssetAtPath<ServiceEndpoints>("Assets/Apps/Scan/Settings/ScanEndpoints.asset");
            Assert.IsNotNull(endpoints, "the Scan app's endpoints asset");
            Assert.IsEmpty(endpoints.AssetValue(CompanionService.ScanServer));
        }
    }
}

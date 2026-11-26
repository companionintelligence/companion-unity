using Companion.Core.Settings;
using UnityEngine;

namespace Companion.Apps.Compass
{
    /// <summary>
    /// Compass's own settings asset, referenced from its scene. Addresses and switches only: an API key or a password is
    /// a runtime setting (PlayerPrefs, an environment variable or a launch option) and never goes in an asset.
    /// </summary>
    [CreateAssetMenu(fileName = "CompassSettings", menuName = "Companion/Compass Settings")]
    public sealed class CompassSettings : ScriptableObject
    {
        [Tooltip("The app's server addresses (core). Compass uses CompanionService.Memory, the user's CI-Server.")]
        public ServiceEndpoints endpoints;

        [Header("Where the Editor and the macOS build stand")]
        [Tooltip("A public place: San Francisco's Marina Green, where Compass's own tests stand.")]
        public double simulatedLatitude = 37.8047;
        public double simulatedLongitude = -122.443;

        [Header("Places")]
        [Tooltip("The radius asked of OpenStreetMap and CI-Server, metres (Wikipedia's is at most 10 km).")]
        public float placeRadiusM = 5000;
        public int maxLabels = 30;
        public float maxLabelDistanceM = 20000;
        public bool wikipedia = true;
        public bool openStreetMap = true;
        public bool memories = true;

        [Header("Labels")]
        [Tooltip("Labels further than this are drawn at this distance, scaled to the same size: inside the camera's far plane.")]
        public float labelRenderDistanceM = 60;
    }
}

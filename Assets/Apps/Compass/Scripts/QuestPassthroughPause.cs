using Unity.XR.CompositionLayers.Services;
using UnityEngine;
using UnityEngine.XR.OpenXR.CompositionLayers;

namespace Companion.Apps.Compass
{
    internal sealed class QuestPassthroughPause : MonoBehaviour
    {
        // A Quest session can end before Unity sends OnApplicationPause.
        // OpenXR 1.19 signals Stopped on both teardown paths, after disposing
        // its handlers and before another provider can submit a frame.
        private void OnEnable() => OpenXRLayerProvider.Stopped += DequeuePassthrough;
        private void OnDisable() => OpenXRLayerProvider.Stopped -= DequeuePassthrough;

        private static void DequeuePassthrough()
        {
            var type = CompositionLayerManager.PassthroughLayerType;
            if (type == null) return;
            var layers = CompositionLayerManager.Instance?.CompositionLayers;
            if (layers == null) return;
            foreach (var layer in layers)
            {
                if (layer == null || !layer.OrderInitialized || !type.IsInstanceOfType(layer.LayerData)) continue;
                // Normal RemoveLayer dequeues by order. Provider disposal frees
                // the backing arrays without removing their native frame entries.
                // Only Meta owns and recreates the passthrough handles.
                OpenXRLayerUtility.RemoveActiveLayer(layer.Order);
                Debug.Log("[CompassResume] Dequeued passthrough order " + layer.Order);
            }
        }
    }
}

using Unity.XR.CompositionLayers.Services;
using UnityEngine;
using UnityEngine.XR.OpenXR.CompositionLayers;

namespace Companion.Apps.Compass
{
    // Run before the OpenXR composition feature's default-order pause hook.
    [DefaultExecutionOrder(-1000)]
    internal sealed class QuestPassthroughPause : MonoBehaviour
    {
        private void OnApplicationPause(bool paused)
        {
            if (!paused) return;
            var type = CompositionLayerManager.PassthroughLayerType;
            if (type == null) return;
            var manager = CompositionLayerManager.Instance;
            if (manager?.LayerProvider == null) return;
            // In OpenXR 1.19 the usual RemoveLayer path dequeues by order. Pause
            // disposes the backing native arrays directly, leaving a stale entry
            // for the first frame of the next session. Leave recreation to Meta.
            foreach (var layer in manager.CompositionLayers)
            {
                if (layer == null || !layer.OrderInitialized || !type.IsInstanceOfType(layer.LayerData)) continue;
                OpenXRLayerUtility.RemoveActiveLayer(layer.Order);
                Debug.Log("[CompassResume] Dequeued passthrough order " + layer.Order);
            }
        }
    }
}

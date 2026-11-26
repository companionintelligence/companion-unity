using Companion.Core.Devices;
using Companion.Core.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Core.XR
{
    /// <summary>
    /// The minimal scenes' panel: a world-space card with the product name and what the device and XR runtime
    /// report, refreshed every second, and a button that moves it back in front of the viewer.
    /// </summary>
    public sealed class ProductInfoPanel : MonoBehaviour
    {
        [Tooltip("The product this scene belongs to. Player builds made by the builder also know it from their defines.")]
        public CompanionProduct product = CompanionProduct.Unknown;

        public WorldPanel Panel { get; private set; }

        private float _nextRefresh;

        private void Start()
        {
            var rig = CompanionRig.Instance;
            var traits = rig != null ? rig.Traits : BuildIdentity.Traits;
            var viewer = rig != null ? rig.Camera : Camera.main;
            var name = DeviceCatalog.ProductName(product != CompanionProduct.Unknown ? product : BuildIdentity.Product);

            Panel = WorldPanel.Create(name, new Vector2(760f, 520f), traits.Display, viewer);
            Panel.transform.SetParent(transform, false);
            Panel.distance = traits.IsHeadset ? 1.3f : 0.9f;

            var recenter = WorldUi.AddButton(Panel.Content, "Recenter", "Recenter", Panel.Theme, 26);
            WorldUi.Stretch((RectTransform)recenter.transform, new Vector2(1, 0), new Vector2(1, 0), new Vector2(-200, 0), new Vector2(0, 56));
            WorldUi.Stretch(Panel.Body.rectTransform, Vector2.zero, Vector2.one, new Vector2(0, 72), Vector2.zero);
            recenter.onClick.AddListener(Panel.PlaceInFront);

            Refresh();
            Debug.Log("[ProductInfoPanel] " + BuildIdentity.Describe());
        }

        private void Update()
        {
            if (Time.unscaledTime < _nextRefresh) return;
            Refresh();
        }

        private void Refresh()
        {
            _nextRefresh = Time.unscaledTime + 1f;
            if (Panel != null) Panel.Body.text = XrRuntimeInfo.Describe(CompanionRig.Instance);
        }
    }
}

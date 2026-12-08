using System.Collections;
using Companion.Core.Devices;
using Companion.Core.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace Companion.Core.Tests.PlayMode
{
    /// <summary>
    /// A mouse and a touchscreen on world panels. The UI's pointer actions (<see cref="WorldUi.UsePointerActions"/>) read
    /// the pointers there are when an event system is made, whatever an earlier one read. A test outside
    /// <see cref="InputTestFixture"/> runs on the machine's own devices, and actions kept from one of those stayed wired to
    /// its mouse and pen in the tests after it: a phone's taps reached no button there, and the Input System threw an
    /// IndexOutOfRangeException. A panel placed in front also takes their clicks and taps: uGUI's raycaster ignores a
    /// canvas seen from behind, so one turned the wrong way takes none.
    /// </summary>
    public class WorldUiPointerTests : InputTestFixture
    {
        private GameObject _viewer;
        private WorldPanel _panel;
        private RectTransform _button;
        private int _clicks;

        public override void TearDown()
        {
            if (_panel != null) Object.DestroyImmediate(_panel.gameObject);
            if (_viewer != null) Object.DestroyImmediate(_viewer);
            QuestInputDriver.DestroyEventSystems();
            base.TearDown();
        }

        [UnityTest]
        public IEnumerator ANewEventSystem_ReadsThePointersThereAreNow_AfterTheInputSystemIsReset()
        {
            // A keyboard first, so that the mouse's place among the devices is one the reset system does not have.
            InputSystem.AddDevice<Keyboard>();
            var mouse = InputSystem.AddDevice<Mouse>();
            var first = WorldUi.EnsureEventSystem().GetComponent<XRUIInputModule>();
            yield return null;
            CollectionAssert.AreEqual(new InputControl[] { mouse.position }, first.pointAction.action.controls);
            QuestInputDriver.DestroyEventSystems();

            var reset = new InputTestFixture();
            reset.Setup();
            try
            {
                var touch = InputSystem.AddDevice<Touchscreen>();
                var second = WorldUi.EnsureEventSystem().GetComponent<XRUIInputModule>();
                yield return null;
                CollectionAssert.AreEqual(new InputControl[] { touch.position }, second.pointAction.action.controls);
                CollectionAssert.AreEqual(new InputControl[] { touch.press }, second.leftClickAction.action.controls);
            }
            finally
            {
                QuestInputDriver.DestroyEventSystems();
                reset.TearDown();
            }
        }

        [UnityTest]
        public IEnumerator AMouseClick_PressesAButton_OnAPanelPlacedInFront()
        {
            var mouse = InputSystem.AddDevice<Mouse>();
            yield return PlaceAPanelInFront();
            Set(mouse.position, OnScreen(_button));
            yield return null;
            Press(mouse.leftButton);
            yield return null;
            Release(mouse.leftButton);
            yield return null;
            Assert.AreEqual(1, _clicks);
        }

        [UnityTest]
        public IEnumerator ATap_PressesAButton_OnAPanelPlacedInFront()
        {
            var touch = InputSystem.AddDevice<Touchscreen>();
            yield return PlaceAPanelInFront();
            Vector2 point = OnScreen(_button);
            BeginTouch(1, point, screen: touch);
            yield return null;
            EndTouch(1, point, screen: touch);
            yield return null;
            yield return null;
            Assert.AreEqual(1, _clicks);
        }

        /// A card with one button, in front of a camera, as Scan's session list on a Mac and Compass on a phone have it.
        private IEnumerator PlaceAPanelInFront()
        {
            _clicks = 0;
            _viewer = new GameObject("Viewer", typeof(Camera));
            _viewer.transform.position = new Vector3(0f, 1.6f, 0f);
            WorldUi.EnsureEventSystem();
            _panel = WorldPanel.Create("Companion Scan: sessions", new Vector2(600f, 400f), DisplayKind.Screen, _viewer.GetComponent<Camera>());
            var button = WorldUi.AddButton(_panel.Content, "Refresh", "Refresh", _panel.Theme, 26);
            _button = (RectTransform)button.transform;
            WorldUi.Stretch(_button, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            button.onClick.AddListener(() => _clicks++);
            // The panel places itself in LateUpdate, and the canvas lays itself out the frame after.
            yield return null;
            yield return null;
        }

        private Vector2 OnScreen(RectTransform rect) => _viewer.GetComponent<Camera>().WorldToScreenPoint(rect.TransformPoint(rect.rect.center));
    }
}

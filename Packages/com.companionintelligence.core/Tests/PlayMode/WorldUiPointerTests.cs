using System.Collections;
using Companion.Core.UI;
using NUnit.Framework;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace Companion.Core.Tests.PlayMode
{
    /// <summary>
    /// The UI's pointer actions (<see cref="WorldUi.UsePointerActions"/>) read the pointers there are when an event system
    /// is made, whatever an earlier one read. A test outside <see cref="InputTestFixture"/> runs on the machine's own
    /// devices, and actions kept from one of those stayed wired to its mouse and pen in the tests after it: a phone's taps
    /// reached no button there, and the Input System threw an IndexOutOfRangeException.
    /// </summary>
    public class WorldUiPointerTests : InputTestFixture
    {
        public override void TearDown()
        {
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
    }
}

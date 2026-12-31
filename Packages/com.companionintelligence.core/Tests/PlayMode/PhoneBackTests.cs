using System.Collections;
using Companion.Core.Devices;
using Companion.Core.XR;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;

namespace Companion.Core.Tests.PlayMode
{
    /// <summary>Android's Back, as Scan, Avatar and Compass read it.</summary>
    public class PhoneBackTests : InputTestFixture
    {
        private PhoneBack _back;
        private Keyboard _keys;

        public override void Setup()
        {
            base.Setup();
            PhoneBack.DeviceForTests = CompanionDevice.AndroidPhone;
            _keys = InputSystem.AddDevice<Keyboard>();
            _back = new PhoneBack();
        }

        public override void TearDown()
        {
            _back.Dispose();
            PhoneBack.DeviceForTests = null;
            base.TearDown();
        }

        [Test]
        public void APress_CountsOnce()
        {
            PressBack();
            Assert.IsTrue(_back.TakePress());
            Assert.IsFalse(_back.TakePress(), "one press closes one thing");
        }

        [Test]
        public void OnAnotherDevice_Escape_IsNotBack()
        {
            PhoneBack.DeviceForTests = CompanionDevice.IPhone;
            PressBack();
            Assert.IsFalse(_back.TakePress());
        }

        [Test]
        public void TheBackThatClosesTheSystemsKeyboard_ClosesNothingElse()
        {
            PressBack();
            Assert.IsFalse(_back.TakePress(typing: true), "the keyboard is open");
            PressBack();
            Assert.IsFalse(_back.TakePress(), "the keyboard has only just closed");
        }

        [UnityTest]
        public IEnumerator ABackAWhileAfterTheKeyboardClosed_IsTheApps()
        {
            _back.TakePress(typing: true);
            float until = Time.unscaledTime + 0.35f;
            while (Time.unscaledTime < until) yield return null;
            PressBack(); // in a test over several frames it arrives with the next one
            yield return null;
            Assert.IsTrue(_back.TakePress());
        }

        private void PressBack()
        {
            Press(_keys.escapeKey);
            Release(_keys.escapeKey);
        }
    }
}

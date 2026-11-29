using System.Collections;
using Companion.Core.Devices;
using Companion.Core.XR;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace Companion.Apps.Scan.Tests.PlayMode
{
    /// <summary>
    /// The scan app's own scene, started as on an Android phone or tablet (ARCore rig, camera feed behind a world-space
    /// panel), driven by a simulated touchscreen: a tap reaches the panel through the XR UI input module's touch input
    /// and the canvas's graphic raycaster. Only panel buttons are pressed (Settings, Back), so nothing is sent anywhere.
    /// </summary>
    public class ScanPanelPhoneTouchTests : InputTestFixture
    {
        private Touchscreen _touch;

        public override void TearDown()
        {
            ScanTestScene.Unload();
            base.TearDown();
        }

        private IEnumerator Tap(string name)
        {
            Button button = ScanTestScene.FindButton(name);
            Assert.IsNotNull(button, name + " is not on the panel");
            Camera camera = CompanionRig.Instance.Camera;
            Vector2 screen = RectTransformUtility.WorldToScreenPoint(camera, button.transform.position);
            Assert.IsTrue(camera.pixelRect.Contains(screen), name + " is off screen at " + screen + " in " + camera.pixelRect);
            BeginTouch(1, screen, screen: _touch);
            for (int i = 0; i < 2; i++) yield return null;
            EndTouch(1, screen, screen: _touch);
            for (int i = 0; i < 2; i++) yield return null;
        }

        [UnityTest]
        public IEnumerator Tap_OpensSettings_AndComesBack()
        {
            _touch = InputSystem.AddDevice<Touchscreen>();
            yield return ScanTestScene.Load(CompanionDevice.AndroidPhone);
            Assert.IsNull(CompanionRig.Instance.RightRay, "phones have no rays; touch drives the panel");
            yield return ScanTestScene.WaitForButton("Settings");

            yield return Tap("Settings");
            Assert.IsNotNull(ScanTestScene.FindButton("Back"), "a tap on Settings did not open it");
            yield return Tap("Back");
            Assert.IsNotNull(ScanTestScene.FindButton("Start"), "a tap on Back did not return to the main panel");
        }
    }
}

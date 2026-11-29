using Companion.Core.Devices;
using Companion.Core.UI;
using Companion.Core.XR;
using NUnit.Framework;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.XR;
using UnityEngine.UI;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Readers;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace Companion.Core.Tests
{
    /// <summary>Builds each kind of rig in edit mode (no lifecycle runs) and checks what it is made of.</summary>
    public class RigAndUiTests
    {
        private GameObject _root;

        [SetUp]
        public void SetUp() => _root = new GameObject("Rig under test");

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_root);
            foreach (var system in Object.FindObjectsByType<EventSystem>(FindObjectsInactive.Include))
                Object.DestroyImmediate(system.gameObject);
        }

        private CompanionRig Build(CompanionDevice device)
        {
            var rig = _root.AddComponent<CompanionRig>();
            rig.Build(DeviceCatalog.Traits(device));
            return rig;
        }

        [Test]
        public void Quest_HasAFloorOriginATrackedCameraPassthroughAndTwoUiRays()
        {
            var rig = Build(CompanionDevice.Quest3);
            Assert.IsNotNull(rig.Origin);
            Assert.AreEqual(XROrigin.TrackingOriginMode.Floor, rig.Origin.RequestedTrackingOriginMode);
            Assert.AreSame(rig.Camera, rig.Origin.Camera);
            Assert.IsNotNull(rig.Camera.GetComponent<TrackedPoseDriver>());
            Assert.IsNotNull(rig.CameraManager, "an AR Camera Manager turns Meta passthrough on");
            Assert.IsNull(rig.Camera.GetComponent<ARCameraBackground>(), "Meta passthrough needs no camera background");
            Assert.AreEqual(0f, rig.Camera.backgroundColor.a, "passthrough needs a transparent clear colour");
            foreach (var ray in new[] { rig.LeftRay, rig.RightRay })
            {
                Assert.IsNotNull(ray);
                Assert.IsTrue(ray.enableUIInteraction);
                Assert.AreEqual(XRInputButtonReader.InputSourceMode.InputAction, ray.selectInput.inputSourceMode);
                Assert.IsNotNull(ray.selectInput.inputActionPerformed);
                Assert.IsNotNull(ray.GetComponent<TrackedPoseDriver>());
            }
            Assert.IsNotNull(rig.Session);
            Assert.IsNotNull(Object.FindAnyObjectByType<XRUIInputModule>());
        }

        [Test]
        public void Aura_ClearsToBlack_AndHasNoPassthroughCamera()
        {
            var rig = Build(CompanionDevice.XrealAura);
            Assert.IsNull(rig.CameraManager, "see-through glasses need no camera feed");
            Assert.AreEqual(new Color(0, 0, 0, 0), rig.Camera.backgroundColor);
            Assert.IsNotNull(rig.RightRay);
        }

        [TestCase(CompanionDevice.AndroidPhone)]
        [TestCase(CompanionDevice.IPhone)]
        public void Phones_DrawTheCameraFeed_AndHaveNoRays(CompanionDevice device)
        {
            var rig = Build(device);
            Assert.IsNotNull(rig.Camera.GetComponent<ARCameraBackground>());
            Assert.IsNotNull(rig.CameraManager);
            Assert.AreEqual(XROrigin.TrackingOriginMode.NotSpecified, rig.Origin.RequestedTrackingOriginMode);
            Assert.IsNull(rig.LeftRay);
            Assert.IsNull(rig.RightRay);
            Assert.IsNotNull(rig.Fallback, "a phone without AR tracking drops to 3DoF");
        }

        [TestCase(ARSessionState.Unsupported, true)]
        [TestCase(ARSessionState.None, true)]
        [TestCase(ARSessionState.Ready, false)]
        [TestCase(ARSessionState.SessionTracking, false)]
        public void PhoneFallback_OnlyWithoutArTracking(ARSessionState state, bool fallback)
        {
            Assert.AreEqual(fallback, PhoneTrackingFallback.NeedsFallback(state));
        }

        [Test]
        public void PhoneFallback_HeadsetsDoNotGetIt()
        {
            Assert.IsNull(Build(CompanionDevice.Quest3).Fallback);
        }

        [Test]
        public void Desktop_IsAPlainCameraWithMouseLook()
        {
            var rig = Build(CompanionDevice.MacOS);
            Assert.IsNull(rig.Origin);
            Assert.IsNull(rig.Session);
            Assert.IsNotNull(rig.Camera.GetComponent<DesktopLook>());
            Assert.AreEqual(rig.desktopEyeHeight, rig.Camera.transform.position.y, 1e-4f);
        }

        [Test]
        public void EventSystem_HasOnlyTheXrUiModule()
        {
            var go = new GameObject("Old EventSystem", typeof(EventSystem), typeof(StandaloneInputModule));
            go.transform.SetParent(_root.transform, false);
            var system = WorldUi.EnsureEventSystem();
            Assert.AreSame(go.GetComponent<EventSystem>(), system);
            Assert.IsNotNull(system.GetComponent<XRUIInputModule>());
        }

        [Test]
        public void EventSystem_ReadsTapsAsPresses()
        {
            // XRI's built-in fallback takes "pressed" only from a mouse; the pointer actions make a tap a press.
            var module = WorldUi.EnsureEventSystem().GetComponent<XRUIInputModule>();
            Assert.IsNotNull(module.pointAction);
            Assert.IsNotNull(module.leftClickAction);
            StringAssert.Contains("<Pointer>/press", module.leftClickAction.action.bindings[0].path);
            StringAssert.Contains("<Pointer>/position", module.pointAction.action.bindings[0].path);
        }

        [Test]
        public void WorldPanel_IsAWorldSpaceCanvasThatRaysTouchAndMouseReach()
        {
            var camera = new GameObject("Camera", typeof(Camera)).GetComponent<Camera>();
            camera.transform.SetParent(_root.transform, false);
            var panel = WorldPanel.Create("Companion Scan", new Vector2(760, 520), DisplayKind.VideoPassthrough, camera);
            panel.transform.SetParent(_root.transform, false);

            Assert.AreEqual(RenderMode.WorldSpace, panel.Canvas.renderMode);
            Assert.AreSame(camera, panel.Canvas.worldCamera);
            Assert.IsNotNull(panel.GetComponent<TrackedDeviceGraphicRaycaster>(), "controller and hand rays");
            Assert.IsNotNull(panel.GetComponent<GraphicRaycaster>(), "touch and mouse");
            Assert.AreEqual(WorldUi.MetresPerUnit, panel.transform.localScale.x, 1e-6f);
            Assert.AreEqual("Companion Scan", panel.Title.text);
            Assert.IsNotNull(panel.Title.font, "the built-in font loads without imported assets");
        }

        [Test]
        public void Theme_IsBrightOnAdditiveDisplays()
        {
            var additive = UiTheme.For(DisplayKind.OpticalSeeThrough);
            var card = UiTheme.For(DisplayKind.Screen);
            Assert.Greater(additive.Frame.grayscale, card.Frame.grayscale);
            Assert.Greater(additive.Body.grayscale, 0.9f);
        }
    }
}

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
        public void Quest_HasAGripPosePerHand_AndHaptics_FromTheSameMapAsTheRay()
        {
            var rig = Build(CompanionDevice.Quest3);
            Assert.IsNotNull(rig.Haptics, "headsets vibrate the controllers");
            Assert.IsNotNull(rig.Sounds, "every rig plays interface sounds");
            Assert.IsNotNull(rig.Feedback);
            foreach (bool left in new[] { true, false })
            {
                Transform grip = rig.Grip(left);
                Assert.IsNotNull(grip, "a hand panel hovers above the grip pose");
                var pose = grip.GetComponent<TrackedPoseDriver>();
                Assert.IsNotNull(pose);
                HandDeviceSelector selector = rig.Selector(left);
                Assert.IsNotNull(selector);
                // The grip pose's actions belong to the hand's map, so the selector holds them on the ray's device.
                Assert.AreSame(selector.Map, pose.positionInput.action.actionMap);
                Assert.AreSame(selector.Map, rig.Ray(left).GetComponent<TrackedPoseDriver>().positionInput.action.actionMap);
                StringAssert.Contains("/devicePosition", pose.positionInput.action.bindings[0].path);
            }
        }

        [Test]
        public void Phones_HaveNoGripsAndNoHaptics_ButSounds()
        {
            var rig = Build(CompanionDevice.AndroidPhone);
            Assert.IsNull(rig.Grip(true));
            Assert.IsNull(rig.Haptics);
            Assert.IsNotNull(rig.Sounds);
            Assert.IsFalse(rig.IsHandTracked(true));
        }

        [Test]
        public void HandMap_BindsTheGripMenuAndMotor_OfOneHand()
        {
            var map = RigInput.HandMap(left: true);
            Assert.AreEqual("<XRController>{LeftHand}/gripPressed", map.FindAction(RigInput.HandAction.Grip).bindings[0].path);
            Assert.AreEqual("<XRController>{LeftHand}/menu", map.FindAction(RigInput.HandAction.Menu).bindings[0].path);
            Assert.AreEqual("<XRController>{LeftHand}/haptic", map.FindAction(RigInput.HandAction.Haptic).bindings[0].path);
            Assert.AreEqual("<XRController>{LeftHand}/deviceRotation", map.FindAction(RigInput.HandAction.GripRotation).bindings[0].path);
            var right = RigInput.HandMap(left: false);
            StringAssert.Contains("{RightHand}", right.FindAction(RigInput.HandAction.Grip).bindings[0].path);
            map.Dispose();
            right.Dispose();
        }

        [Test]
        public void MenuGesture_ReadsTheMetaAimMenuBit_OfThatHand()
        {
            using (var gesture = RigInput.MenuGesture(left: true))
                Assert.AreEqual("<MetaAimHand>{LeftHand}/aimFlags", gesture.bindings[0].path);
            Assert.AreEqual(256, RigInput.MetaAimMenuPressed, "XR Hands' MetaAimFlags.MenuPressed is 1 << 8");
        }

        [Test]
        public void HandPanel_SitsAboveTheHand_FacingTheEyes_NeverRolled()
        {
            var hand = new Vector3(-0.2f, 1.1f, 0.4f);
            var head = new Vector3(0f, 1.6f, 0f);
            Pose pose = HandPanelPlacement.AboveHand(hand, head, 0.215f, 0.07f, 0.02f);
            Assert.AreEqual(hand.y + 0.07f + 0.1075f, pose.position.y, 1e-4f, "its lower edge is 7 cm above the grip");
            Vector3 flat = new Vector3(pose.position.x - hand.x, 0f, pose.position.z - hand.z);
            Assert.AreEqual(0.02f, flat.magnitude, 1e-4f, "pulled 2 cm towards the head");
            Assert.Less(Vector3.Distance(pose.position + flat, head), Vector3.Distance(pose.position - flat, head));
            // The canvas faces away from the viewer (+Z), so the viewer sees its front; up stays in the vertical plane.
            Assert.Greater(Vector3.Dot(pose.rotation * Vector3.forward, (pose.position - head).normalized), 0.999f);
            Assert.AreEqual(0f, Vector3.Dot(pose.rotation * Vector3.right, Vector3.up), 1e-4f, "no roll");
        }

        [Test]
        public void HandPanel_InFront_IsOutAlongTheFloorAndBelowTheEyes()
        {
            Pose pose = HandPanelPlacement.InFront(new Vector3(0f, 1.6f, 0f), new Vector3(0f, -0.6f, 0.8f), 0.55f, 0.2f);
            Assert.AreEqual(1.4f, pose.position.y, 1e-4f);
            Assert.AreEqual(0.55f, pose.position.z, 1e-4f, "looking down does not pull the panel closer");
        }

        [Test]
        public void HandPanelStyle_DrawsMillimetreText_AtTheDensityItIsReadAt()
        {
            PanelStyle style = PanelStyle.Handheld;
            Assert.AreEqual(7, style.BodySize, "7 mm is about 0.9 degrees at 45 cm");
            Assert.AreEqual(WorldUi.PixelsPerMm(0.45f), style.PixelsPerMm, 1e-4f);
            Assert.AreEqual(4f, style.PixelsPerMm, 0.05f);
            // A far panel or a pin draws its text less densely: no shimmer from glyphs shrunk without mipmaps.
            Assert.Less(WorldUi.PixelsPerMm(1.2f), WorldUi.PixelsPerMm(0.45f));
            Assert.AreEqual(1f, WorldUi.PixelsPerMm(10f), 1e-4f, "never below one pixel per millimetre");
        }

        [Test]
        public void HandheldPanel_HidesItsContent_ButKeepsItsObject()
        {
            var camera = new GameObject("Camera", typeof(Camera)).GetComponent<Camera>();
            camera.transform.SetParent(_root.transform, false);
            var panel = WorldPanel.Create("Companion Scan", new Vector2(260, 215), DisplayKind.VideoPassthrough, camera, PanelStyle.Handheld);
            panel.transform.SetParent(_root.transform, false);
            var button = WorldUi.AddButton(panel.Content, "Settings", "Settings", panel.Theme, 7);
            Assert.AreEqual(PanelStyle.Handheld.PixelsPerMm, panel.GetComponent<CanvasScaler>().dynamicPixelsPerUnit, 1e-4f);
            panel.SetContentVisible(false);
            Assert.IsFalse(panel.ContentVisible);
            Assert.IsFalse(button.gameObject.activeInHierarchy, "a hidden panel's buttons cannot be pressed or found");
            Assert.IsTrue(panel.gameObject.activeSelf, "its anchor keeps running");
            panel.SetContentVisible(true);
            Assert.IsTrue(button.gameObject.activeInHierarchy);
        }

        [Test]
        public void Haptics_SkipAHandWithoutADevice()
        {
            var rig = Build(CompanionDevice.Quest3);
            Assert.IsFalse(rig.Haptics.Pulse(true, 0.5f, 0.05f), "no controller in the left hand");
            Assert.AreEqual(0, rig.Haptics.Sent);
            Assert.AreEqual(1, rig.Haptics.Skipped);
        }

        [TestCase(UiSound.Click)]
        [TestCase(UiSound.Start)]
        [TestCase(UiSound.Tick)]
        [TestCase(UiSound.Found)]
        [TestCase(UiSound.Success)]
        [TestCase(UiSound.Error)]
        public void Sounds_AreShort_Soft_AndStartAndEndInSilence(UiSound sound)
        {
            float[] samples = UiSounds.Synthesize(sound, UiSounds.SampleRate);
            float seconds = samples.Length / (float)UiSounds.SampleRate;
            Assert.Greater(seconds, 0.02f);
            Assert.Less(seconds, 0.75f, "interface sounds stay short");
            float peak = 0f;
            foreach (float s in samples) peak = Mathf.Max(peak, Mathf.Abs(s));
            Assert.Greater(peak, 0.05f, "audible");
            Assert.LessOrEqual(peak, 0.9001f, "never clips");
            Assert.Less(Mathf.Abs(samples[0]), 0.01f, "a soft attack: no click at the start");
            Assert.Less(Mathf.Abs(samples[samples.Length - 1]), 0.01f, "it rings out to silence");
        }

        [Test]
        public void Sounds_KeyframeTicksCannotPileUp()
        {
            Assert.GreaterOrEqual(UiSounds.MinGap(UiSound.Tick), 0.2f);
            Assert.Less(UiSounds.MinGap(UiSound.Click), 0.1f, "quick presses each get their click");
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

using Inputs = UnityEngine.InputSystem.InputSystem;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Companion.Core.Devices;
using Companion.Core.UI;
using Companion.Core.XR;
using NUnit.Framework;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.XR;
using UnityEngine.TestTools;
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

        [TestCase("K")]
        [TestCase("Private destination")]
        public void ReleaseDiagnosticsDoNotLogHoveredOrPressedLabels(string label)
        {
            var button = new GameObject(label);
            button.transform.SetParent(_root.transform);
            Assert.AreEqual("UI", XrInputDiagnostics.UiTarget(button, path: false, development: false));
            Assert.AreEqual("UI", XrInputDiagnostics.UiTarget(button, path: true, development: false));
            Assert.AreEqual("-", XrInputDiagnostics.UiTarget(null, path: false, development: false));
            Assert.AreEqual("?", XrInputDiagnostics.UiTarget(null, path: true, development: false));
        }

        [Test]
        public void DevelopmentDiagnosticsKeepThePathForQuestOperator()
        {
            var button = new GameObject("Test button");
            button.transform.SetParent(_root.transform);
            Assert.AreEqual("Test button", XrInputDiagnostics.UiTarget(button, path: false, development: true));
            Assert.AreEqual("Rig under test/Test button", XrInputDiagnostics.UiTarget(button, path: true, development: true));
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
        public void PhoneFallback_DoesNotWaitForASessionThatFailedToStart()
        {
            // AR Foundation switches off a session whose subsystem did not start; its state stays None.
            ARSession session = Build(CompanionDevice.AndroidPhone).Session;
            Assert.IsTrue(PhoneTrackingFallback.IsUndecided(ARSessionState.None, session), "still starting");
            session.enabled = false;
            Assert.IsFalse(PhoneTrackingFallback.IsUndecided(ARSessionState.None, session));
            Assert.IsFalse(PhoneTrackingFallback.IsUndecided(ARSessionState.Unsupported, null));
        }

        [TestCase(1080, 2400, 1280, 960, 90, Description = "upright: the camera's picture lies on its side")]
        [TestCase(1080, 2400, 1280, 960, 270)]
        [TestCase(2400, 1080, 1280, 960, 0)]
        [TestCase(2400, 1080, 1280, 960, 180)]
        [TestCase(1536, 2048, 1920, 1080, 90, Description = "a tablet with a wide camera picture")]
        [TestCase(1080, 1920, 1080, 1920, 0)]
        public void PhoneFallback_CameraPictureCoversTheScreen_InItsOwnProportions(int width, int height, int cameraWidth, int cameraHeight, int degrees)
        {
            Vector2 size = PhoneTrackingFallback.CoveringSize(new Vector2(width, height), new Vector2(cameraWidth, cameraHeight), degrees);
            Assert.AreEqual((float)cameraWidth / cameraHeight, size.x / size.y, 1e-3f, "not stretched");
            Vector2 seen = degrees % 180 != 0 ? new Vector2(size.y, size.x) : size;
            Assert.GreaterOrEqual(seen.x, width - 0.01f);
            Assert.GreaterOrEqual(seen.y, height - 0.01f);
            Assert.IsTrue(Mathf.Abs(seen.x - width) < 0.01f || Mathf.Abs(seen.y - height) < 0.01f, "no larger than it has to be");
        }

        [TestCase(CompanionDevice.XrealAura)]
        [TestCase(CompanionDevice.Pico4Pro)]
        public void AHeadsetWhoseXrDidNotStart_SaysSo_AndDoesNotReportARig(CompanionDevice device)
        {
            XrStart.StartedForTests = false;
            try
            {
                LogAssert.Expect(LogType.Error, new Regex("OpenXR did not start"));
                var logged = new List<string>();
                void Note(string text, string stack, LogType type) => logged.Add(text);
                Application.logMessageReceived += Note;
                try { Build(device); }
                finally { Application.logMessageReceived -= Note; }
                Assert.IsFalse(logged.Any(l => l.Contains("[CompanionRig] Built")), "no rig is reported where nobody can see one");
            }
            finally
            {
                XrStart.StartedForTests = null;
            }
            StringAssert.Contains("restart the headset", XrStart.Message);
        }

        [Test]
        public void APhoneNeedsNoOpenXr()
        {
            XrStart.StartedForTests = false;
            try { Assert.IsFalse(XrStart.Failed(DeviceCatalog.Traits(CompanionDevice.AndroidPhone))); }
            finally { XrStart.StartedForTests = null; }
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
        public void WorldPanel_PlacedInFront_FacesTheViewer()
        {
            var camera = new GameObject("Camera", typeof(Camera)).GetComponent<Camera>();
            camera.transform.SetParent(_root.transform, false);
            // Turned away from the world's axes, so the panel has to follow the viewer's own heading.
            camera.transform.SetPositionAndRotation(new Vector3(0f, 1.6f, 0f), Quaternion.Euler(0f, 130f, 0f));
            var panel = WorldPanel.Create("Companion Avatar", new Vector2(760, 520), DisplayKind.VideoPassthrough, camera);
            panel.transform.SetParent(_root.transform, false);

            panel.PlaceInFront();

            // A world-space canvas is read from its -Z side, as HandPanelPlacement.Facing has it. Turned round it still
            // draws, since the UI shader draws both sides, but its text is mirrored.
            Vector3 away = (panel.transform.position - camera.transform.position).normalized;
            Assert.Greater(Vector3.Dot(panel.transform.forward, away), 0.999f, "the canvas's +Z points away from the viewer");
            var corners = new Vector3[4]; // lower left, upper left, upper right, lower right, as the canvas lays them out
            ((RectTransform)panel.transform).GetWorldCorners(corners);
            Assert.Less(camera.WorldToViewportPoint(corners[0]).x, camera.WorldToViewportPoint(corners[3]).x,
                "the canvas's left edge is on the viewer's left");
            Assert.Less(camera.WorldToViewportPoint(corners[0]).y, camera.WorldToViewportPoint(corners[1]).y,
                "the canvas's lower edge is below its upper one");
        }

        [Test]
        public void WorldPanel_PlacedBeforeTheViewerHasAPose_IsPlacedAgainWhenItArrives()
        {
            var camera = new GameObject("Camera", typeof(Camera)).GetComponent<Camera>();
            camera.transform.SetParent(_root.transform, false);
            var panel = WorldPanel.Create("Settings", new Vector2(760, 520), DisplayKind.VideoPassthrough, camera);
            panel.transform.SetParent(_root.transform, false);
            panel.follow = false;
            // Edit mode runs no lifecycle, so the test makes the frame's call itself.
            var frame = typeof(WorldPanel).GetMethod("LateUpdate", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

            // A headset's camera is at its parent's origin until its first tracked pose: the panel lands at the floor.
            panel.PlaceInFront();
            Assert.AreEqual(-panel.drop, panel.transform.position.y, 1e-4f);

            camera.transform.localPosition = new Vector3(0f, 1.7f, 0f);
            frame.Invoke(panel, null);
            Assert.AreEqual(1.7f - panel.drop, panel.transform.position.y, 1e-4f, "placed again, in front of the head");

            camera.transform.localPosition = new Vector3(0f, 1.2f, 0f);
            frame.Invoke(panel, null);
            Assert.AreEqual(1.7f - panel.drop, panel.transform.position.y, 1e-4f, "once only: a panel that does not follow stays");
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
        public void Quest_HasATouchPointPerHand_AheadOfItsRay_AndAHandOutline()
        {
            var rig = Build(CompanionDevice.Quest3);
            Assert.IsNotNull(rig.Outline, "headsets draw the tracked hands' outlines");
            foreach (bool left in new[] { true, false })
            {
                var poke = rig.Poke(left);
                PokePoint point = rig.PokePointOf(left);
                Assert.IsNotNull(poke, "every hand can touch UI");
                Assert.IsNotNull(point);
                Assert.AreSame(poke, point.Interactor);
                Assert.IsTrue(poke.enableUIInteraction, "a touch presses uGUI buttons");
                Assert.AreSame(point.transform, poke.attachTransform, "the touch point is where the poke presses");
                Assert.AreEqual(CompanionRig.PokeReach, poke.pokeDepth, 1e-6f);
                Assert.AreSame(rig.Origin.CameraFloorOffsetObject.transform, point.transform.parent, "in tracking space, like the hands");
                var group = rig.Ray(left).GetComponent<UnityEngine.XR.Interaction.Toolkit.Interactors.XRInteractionGroup>();
                Assert.IsNotNull(group, "the touch and the ray of a hand share an interaction group");
                CollectionAssert.AreEqual(new Object[] { poke, rig.Ray(left) }, group.startingGroupMembers, "the touch comes first: it stands the ray down");
                Assert.AreEqual(PokePoint.Source.None, point.Current, "nothing tracked yet: the touch is off");
                Assert.IsFalse(poke.enabled);
            }
            var map = RigInput.HandMap(left: true);
            Assert.AreEqual("<XRController>{LeftHand}/pokePosition", map.FindAction(RigInput.HandAction.PokePosition).bindings[0].path);
            Assert.AreEqual("<XRController>{LeftHand}/pokeRotation", map.FindAction(RigInput.HandAction.PokeRotation).bindings[0].path);
            map.Dispose();
        }

        [Test]
        public void Phones_HaveNoTouchPointsOrHandOutline()
        {
            var rig = Build(CompanionDevice.AndroidPhone);
            Assert.IsNull(rig.LeftPoke);
            Assert.IsNull(rig.RightPokePoint);
            Assert.IsNull(rig.Outline);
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

        [TestCase(true, "{LeftHand}")]
        [TestCase(false, "{RightHand}")]
        public void Aim_BindsDevicePoseOnlyForPicoIntegration(bool left, string hand)
        {
            using var map = RigInput.HandMap(left);
            using var position = RigInput.AimPosition(left);
            using var rotation = RigInput.AimRotation(left);
            void Check(UnityEngine.InputSystem.InputAction action, string part)
            {
                Assert.AreEqual(2, action.bindings.Count);
                Assert.AreEqual("<XRController>" + hand + "/pointer" + part, action.bindings[0].path);
                Assert.AreEqual("<PXR_Controller>" + hand + "/device" + part, action.bindings[1].path);
            }
            Check(map.FindAction(RigInput.HandAction.AimPosition), "Position");
            Check(map.FindAction(RigInput.HandAction.AimRotation), "Rotation");
            Check(position, "Position");
            Check(rotation, "Rotation");
        }

        [TestCase(true)]
        [TestCase(false)]
        public void PicoIntegration_ResolvesPoseOnDerivedControllerLayout(bool left)
        {
            // Unity creates a layout derived from the SDK layout for each tracked device.
            // Exercise actual control resolution even in a project without the vendor package.
            const string profile = "PXR_Controller";
            const string testLayout = "CompanionPicoRayTest";
            bool stub = !System.Linq.Enumerable.Contains(Inputs.ListLayouts(), profile);
            UnityEngine.InputSystem.InputDevice device = null;
            if (stub) Inputs.RegisterLayout(@"{""name"":""PXR_Controller"",""extend"":""XRController""}");
            try
            {
                Inputs.RegisterLayout(@"{""name"":""CompanionPicoRayTest"",""extend"":""PXR_Controller""}");
                device = Inputs.AddDevice(testLayout);
                Inputs.SetDeviceUsage(device, left ? "LeftHand" : "RightHand");
                using var map = RigInput.HandMap(left);
                map.devices = new[] { device };
                map.Enable();
                var positions = map.FindAction(RigInput.HandAction.AimPosition).controls;
                var rotations = map.FindAction(RigInput.HandAction.AimRotation).controls;
                Assert.AreEqual(1, positions.Count);
                Assert.AreEqual(1, rotations.Count);
                Assert.AreSame(device["devicePosition"], positions[0]);
                Assert.AreSame(device["deviceRotation"], rotations[0]);
            }
            finally
            {
                if (device != null) Inputs.RemoveDevice(device);
                Inputs.RemoveLayout(testLayout);
                if (stub) Inputs.RemoveLayout(profile);
            }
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
            Pose pose = HandPanelPlacement.AboveHand(hand, head, 0.26f, 0.07f, HandPanelPlacement.DefaultOutward);
            Assert.AreEqual(hand.y + 0.07f + 0.13f, pose.position.y, 1e-4f, "its lower edge is 7 cm above the grip");
            Vector3 flat = new Vector3(pose.position.x - hand.x, 0f, pose.position.z - hand.z);
            Assert.AreEqual(0.08f, flat.magnitude, 1e-4f, "8 cm beyond the hand along the floor");
            Assert.Greater(Vector3.Distance(pose.position + flat, head), Vector3.Distance(pose.position - flat, head), "away from the head");
            // The canvas faces away from the viewer (+Z), so the viewer sees its front; up stays in the vertical plane.
            Assert.Greater(Vector3.Dot(pose.rotation * Vector3.forward, (pose.position - head).normalized), 0.999f);
            Assert.AreEqual(0f, Vector3.Dot(pose.rotation * Vector3.right, Vector3.up), 1e-4f, "no roll");
        }

        /// The owner's request of 2026-11-29: the menu 10 cm farther from the body. For hands held anywhere in front, the
        /// panel's centre is now 10 cm farther out along the floor than the old 2 cm-towards-the-head placement put it.
        [TestCase(-0.2f, 1.1f, 0.4f)]
        [TestCase(-0.1f, 1.25f, 0.3f)]
        [TestCase(-0.35f, 1.0f, 0.25f)]
        [TestCase(0.05f, 1.2f, 0.45f)]
        public void HandPanel_IsTenCentimetresFartherFromTheBody_ThanBefore(float x, float y, float z)
        {
            var hand = new Vector3(x, y, z);
            var head = new Vector3(0f, 1.6f, 0f);
            Pose before = HandPanelPlacement.AboveHand(hand, head, 0.215f, 0.07f, HandPanelPlacement.FormerOutward);
            Pose now = HandPanelPlacement.AboveHand(hand, head, 0.215f, 0.07f, HandPanelPlacement.DefaultOutward);
            float Flat(Vector3 p) => new Vector2(p.x - head.x, p.z - head.z).magnitude;
            Assert.AreEqual(0.10f, Flat(now.position) - Flat(before.position), 1e-4f, "10 cm farther out along the floor");
            Assert.AreEqual(0.10f, HandPanelPlacement.PushedOut, 1e-6f);
            Assert.Greater(Vector3.Distance(head, now.position), Vector3.Distance(head, before.position), "and farther from the eyes");
            Assert.AreEqual(before.position.y, now.position.y, 1e-5f, "at the same height");
            TestContext.WriteLine("hand at {0}: eyes to panel centre {1:0.000} m before, {2:0.000} m now",
                                  hand.ToString("F2"), Vector3.Distance(head, before.position), Vector3.Distance(head, now.position));
        }

        [Test]
        public void HandPanel_Anchor_UsesTheNewDistances()
        {
            var go = new GameObject("Anchor", typeof(RectTransform));
            go.transform.SetParent(_root.transform, false);
            var anchor = go.AddComponent<HandPanelAnchor>();
            Assert.AreEqual(HandPanelPlacement.DefaultOutward, anchor.outward, 1e-6f);
            Assert.AreEqual(0.08f, anchor.outward, 1e-6f, "8 cm beyond the hand: it was 2 cm towards the head");
            Assert.AreEqual(0.65f, anchor.frontDistance, 1e-6f, "the panel shown before a hand is tracked: 65 cm out, it was 55");
        }

        [Test]
        public void HandPanel_InFront_IsOutAlongTheFloorAndBelowTheEyes()
        {
            Pose pose = HandPanelPlacement.InFront(new Vector3(0f, 1.6f, 0f), new Vector3(0f, -0.6f, 0.8f), HandPanelPlacement.DefaultFrontDistance, 0.2f);
            Assert.AreEqual(1.4f, pose.position.y, 1e-4f);
            Assert.AreEqual(0.65f, pose.position.z, 1e-4f, "looking down does not pull the panel closer");
        }

        [Test]
        public void HandPanelStyle_DrawsMillimetreText_AtTheDensityItIsReadAt()
        {
            PanelStyle style = PanelStyle.Handheld;
            Assert.AreEqual(0.55f, style.ReadingDistance, 1e-6f, "read from 55 cm, 10 cm farther than before");
            Assert.AreEqual(9, style.BodySize, "9 mm is about 0.94 degrees at 55 cm");
            float degrees = 2f * Mathf.Atan(style.BodySize * 0.001f * 0.5f / style.ReadingDistance) * Mathf.Rad2Deg;
            Assert.Greater(degrees, 0.9f, "body text above Meta's minimum");
            Assert.AreEqual(WorldUi.PixelsPerMm(0.55f), style.PixelsPerMm, 1e-4f);
            // A far panel or a pin draws its text less densely: no shimmer from glyphs shrunk without mipmaps.
            Assert.Less(WorldUi.PixelsPerMm(1.2f), WorldUi.PixelsPerMm(0.55f));
            Assert.AreEqual(1f, WorldUi.PixelsPerMm(10f), 1e-4f, "never below one pixel per millimetre");
        }

        [Test]
        public void PanelPlacement_IsNear_KnowsInFrontFromBehind()
        {
            var go = new GameObject("Canvas", typeof(RectTransform));
            go.transform.SetParent(_root.transform, false);
            var rect = (RectTransform)go.transform;
            rect.sizeDelta = new Vector2(300f, 260f);
            rect.localScale = Vector3.one * WorldUi.MetresPerUnit;
            go.transform.position = new Vector3(0f, 1.3f, 0.5f);
            // The canvas faces the viewer along -Z: in front is towards -Z.
            Assert.IsTrue(HandPanelAnchor.IsNear(rect, new Vector3(0f, 1.3f, 0.45f), 0.15f, 0.04f), "5 cm in front, over the middle");
            Assert.IsTrue(HandPanelAnchor.IsNear(rect, new Vector3(0.17f, 1.3f, 0.45f), 0.15f, 0.04f), "just past an edge");
            Assert.IsFalse(HandPanelAnchor.IsNear(rect, new Vector3(0.3f, 1.3f, 0.45f), 0.15f, 0.04f), "well past an edge");
            Assert.IsFalse(HandPanelAnchor.IsNear(rect, new Vector3(0f, 1.3f, 0.3f), 0.15f, 0.04f), "20 cm in front");
            Assert.IsFalse(HandPanelAnchor.IsNear(rect, new Vector3(0f, 1.3f, 0.6f), 0.15f, 0.04f), "behind it");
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

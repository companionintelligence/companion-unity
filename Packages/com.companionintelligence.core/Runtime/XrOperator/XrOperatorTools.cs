using System.Globalization;
using System.Text;
using Companion.Core.XR;
using Meta.XR;
using UnityEngine;
using UnityEngine.Scripting;
using UnityEngine.UI;

namespace Companion.Core.XrOperator
{
    /// <summary>
    /// Agent tools for Meta XR Operator, in Quest development builds only: this assembly compiles when the Meta XR Core
    /// SDK is installed, which only a Quest development build does (Companion.Build adds it, and the builder fails a
    /// release build that carries the XR Operator layer).
    /// <list type="bullet">
    /// <item>Meta's Unity scene tools (<c>unity_find_canvases</c>, <c>unity_find_interactables</c>, <c>unity_get_world_pose</c>,
    /// <c>convert_unity_position_to_openxr</c> and the rest). The SDK registers them from <c>OVRManager</c>, which this
    /// app does not use, so they are registered here.</item>
    /// <item><c>Companion_InputState</c>: the rig's input state line (focus, each ray's device, tracking, aim, what it is
    /// over), the same text as the <c>[xr-input]</c> log.</item>
    /// <item><c>Companion_Buttons</c>: every active button with its label, icon, whether it can be pressed, and where it is
    /// in OpenXR space, with a right- and left-hand controller pose that aims at it, and two more per hand that touch it:
    /// the controller's aim pose with its tip 5 cm in front of the button's face (<c>pokeFrom</c>) and 1 cm through it
    /// (<c>pokeTo</c>), ready for <c>openxr_set_controller_pose</c>.</item>
    /// <item><c>Companion_Panel</c>: the hand panel's state (shown, hand, placement, held, distance from the eyes) and
    /// the eye buffers' render settings; with <c>toggle</c>, does what that hand's grip does.</item>
    /// <item><c>Companion_Hands</c>: per hand, whether it is tracked, whether its outline (or its controller's touch
    /// point) is drawn, what its touch point follows and where it is, and whether it is touching or pressing UI.</item>
    /// </list>
    /// Tools are registered once, from Start, as Meta's API asks.
    /// </summary>
    public sealed class XrOperatorTools : MonoBehaviour
    {
        private static bool s_installed;

        [Preserve]
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if (s_installed || !Debug.isDebugBuild) return;
            s_installed = true;
            var go = new GameObject("XR Operator tools");
            DontDestroyOnLoad(go);
            go.AddComponent<XrOperatorTools>();
        }

        private void Start()
        {
            MetaXROperatorDefaultTools.RegisterAll();
            _ = MetaXROperatorExternalTool.RegisterAgenticTool(
                "Companion_InputState",
                "Companion rig input state: whether the app has focus, and for each hand ray the device driving it, its tracking " +
                "state, position, aim direction, the UI element it is over and whether select is down. Same text as the [xr-input] log.",
                null,
                _ => InputState());
            _ = MetaXROperatorExternalTool.RegisterAgenticTool(
                "Companion_Buttons",
                "Every active uGUI button: its path, label, icon and whether it is interactable, its centre in OpenXR space " +
                "(metres, right-handed, -Z forward), a right- and left-hand controller aim pose (position and x,y,z,w " +
                "orientation in the same space) that points the hand's ray at it (aimRight, aimLeft; then press the trigger), " +
                "and per hand two aim poses that touch it with the controller's tip: pokeFrom (the tip 5 cm in front of the " +
                "button's face) and pokeTo (1 cm through it). Move from pokeFrom to pokeTo in small steps, then back: that is a press.",
                null,
                _ => Buttons());
            _ = MetaXROperatorExternalTool.RegisterAgenticTool(
                "Companion_Hands",
                "The rig's hands: for each, whether hand tracking sees it, whether its outline is drawn (outline) or its " +
                "controller's touch point (tip), what its touch point follows (hand_joint, hand_profile, controller, none), " +
                "where that point is in OpenXR space, whether touch is allowed (off for the hand holding the panel), and " +
                "whether it is touching or pressing UI now.",
                null,
                _ => Hands());
            _ = MetaXROperatorExternalTool.RegisterAgenticTool(
                "Companion_Panel",
                "The hand panel: whether it is shown, which hand holds it, where it is (on_hand, in_front, parked: its hand is not " +
                "tracked, hidden), whether a ray holds it still, how often it was toggled, and the eye buffers' render settings. " +
                "Pass toggle=left or toggle=right to do what that hand's grip does (show it there, hide it, or move it over).",
                new[]
                {
                    new AgenticToolParameter
                    {
                        Name = "toggle",
                        Description = "Optional: left or right, to toggle the panel as that hand's grip would.",
                        ParamType = XrAgenticExternalToolParameterTypeMETAX1.String,
                        IsRequired = false,
                    },
                },
                Panel);
            Debug.Log(XrInputDiagnostics.Tag + " XR Operator tools registered: Meta's Unity scene tools, Companion_InputState, Companion_Buttons, Companion_Panel, Companion_Hands");
        }

        private static string Hands()
        {
            var rig = CompanionRig.Instance;
            if (rig == null || rig.LeftPokePoint == null) return "Error: no headset rig with hands in the scene.";
            Transform space = rig.Origin != null && rig.Origin.CameraFloorOffsetObject != null ? rig.Origin.CameraFloorOffsetObject.transform : null;
            var json = new StringBuilder("{");
            for (int h = 0; h < 2; h++)
            {
                bool left = h == 0;
                PokePoint point = rig.PokePointOf(left);
                var poke = point.Interactor;
                bool touching = poke != null && poke.isActiveAndEnabled && UnityEngine.XR.Interaction.Toolkit.UI.TrackedDeviceGraphicRaycaster.IsPokeInteractingWithUI(poke);
                bool pressing = touching && UnityEngine.XR.Interaction.Toolkit.UI.TrackedDeviceGraphicRaycaster.IsPokeSelectingWithUI(poke);
                if (h > 0) json.Append(',');
                json.Append(Quote(left ? "left" : "right")).Append(":{")
                    .Append("\"tracked\":").Append(rig.IsHandTracked(left) ? "true" : "false")
                    .Append(",\"outline\":").Append(rig.Outline != null && rig.Outline.IsShown(left) ? "true" : "false")
                    .Append(",\"tip\":").Append(rig.Outline != null && rig.Outline.IsTipShown(left) ? "true" : "false")
                    .Append(",\"touch\":").Append(Quote(SourceName(point.Current)))
                    .Append(",\"touchAllowed\":").Append(point.Allowed ? "true" : "false")
                    .Append(",\"touchAt\":").Append(Vector(ToOpenXr(Local(space, point.transform.position))))
                    .Append(",\"touching\":").Append(touching ? "true" : "false")
                    .Append(",\"pressing\":").Append(pressing ? "true" : "false")
                    .Append('}');
            }
            json.Append(",\"outlineShader\":").Append(rig.Outline != null && rig.Outline.OutlineShaderSupported ? "true" : "false").Append('}');
            return json.ToString();
        }

        private static string SourceName(PokePoint.Source source)
        {
            switch (source)
            {
                case PokePoint.Source.HandJoint: return "hand_joint";
                case PokePoint.Source.HandProfile: return "hand_profile";
                case PokePoint.Source.Controller: return "controller";
                default: return "none";
            }
        }

        private static string Panel(string parameters)
        {
            HandPanelAnchor anchor = HandPanelAnchor.Active;
            if (anchor == null) return "Error: no hand panel in the scene (phones and desktops keep the panel in front).";
            string args = parameters ?? "";
            if (args.Contains("\"left\"")) anchor.Toggle(PanelHand.Left);
            else if (args.Contains("\"right\"")) anchor.Toggle(PanelHand.Right);
            var json = new StringBuilder("{");
            json.Append("\"shown\":").Append(anchor.Shown ? "true" : "false")
                .Append(",\"hand\":").Append(Quote(anchor.Hand.ToString().ToLowerInvariant()))
                .Append(",\"state\":").Append(Quote(StateName(anchor.State)))
                .Append(",\"visible\":").Append(anchor.Visible ? "true" : "false")
                .Append(",\"held\":").Append(anchor.Held ? "true" : "false")
                .Append(",\"toggles\":").Append(anchor.Toggles)
                .Append(",\"distance\":").Append(F(anchor.DistanceFromHead))
                .Append(",\"outward\":").Append(F(anchor.outward))
                .Append(",\"render\":").Append(Quote(XrInputDiagnostics.RenderSummary()))
                .Append('}');
            return json.ToString();
        }

        private static string StateName(HandPanelAnchor.Placement state)
        {
            switch (state)
            {
                case HandPanelAnchor.Placement.OnHand: return "on_hand";
                case HandPanelAnchor.Placement.InFront: return "in_front";
                case HandPanelAnchor.Placement.Parked: return "parked";
                default: return "hidden";
            }
        }

        private static string InputState()
        {
            var rig = CompanionRig.Instance;
            if (rig == null || rig.Diagnostics == null) return "Error: no Companion rig with input diagnostics in the scene.";
            return "Data: " + rig.Diagnostics.DescribeState() + "; clicks so far " + rig.Diagnostics.Clicks;
        }

        private static string Buttons()
        {
            var rig = CompanionRig.Instance;
            Transform space = rig != null && rig.Origin != null && rig.Origin.CameraFloorOffsetObject != null
                ? rig.Origin.CameraFloorOffsetObject.transform
                : null;
            Vector3 head = rig != null && rig.Head != null ? Local(space, rig.Head.position) : new Vector3(0f, 1.6f, 0f);
            var json = new StringBuilder("{\"buttons\":[");
            bool first = true;
            foreach (Button button in FindObjectsByType<Button>(FindObjectsInactive.Exclude))
            {
                if (!button.isActiveAndEnabled) continue;
                var rect = (RectTransform)button.transform;
                Vector3 centreWorld = rect.TransformPoint(rect.rect.center);
                Vector3 centre = Local(space, centreWorld);
                // Into the button: a canvas faces the viewer along its -Z, so +Z goes through its face.
                Vector3 into = space != null ? space.InverseTransformDirection(rect.forward) : rect.forward;
                var icon = button.GetComponent<Companion.Core.UI.IconButton>();
                if (!first) json.Append(',');
                first = false;
                json.Append("{\"path\":").Append(Quote(PathOf(button.transform)))
                    .Append(",\"label\":").Append(Quote(Label(button)))
                    .Append(",\"icon\":").Append(Quote(icon != null ? icon.IconId.ToString() : "None"))
                    .Append(",\"interactable\":").Append(button.IsInteractable() ? "true" : "false")
                    .Append(",\"position\":").Append(Vector(ToOpenXr(centre)))
                    .Append(",\"aimRight\":").Append(Aim(head, centre, true))
                    .Append(",\"aimLeft\":").Append(Aim(head, centre, false))
                    .Append(",\"pokeRight\":").Append(PokePath(centre, into))
                    .Append(",\"pokeLeft\":").Append(PokePath(centre, into))
                    .Append('}');
            }
            json.Append("],\"head\":").Append(Vector(ToOpenXr(head))).Append('}');
            return json.ToString();
        }

        /// <summary>
        /// A controller aim pose pointing into the button, placed so the rig's touch point (PokePoint.ControllerTip ahead of
        /// the aim pose) is 5 cm in front of the button's face (from) and 1 cm through it (to), in OpenXR space.
        /// </summary>
        private static string PokePath(Vector3 centre, Vector3 into)
        {
            Quaternion look = Quaternion.LookRotation(into, Vector3.up);
            Vector3 tip = look * PokePoint.ControllerTip;
            Vector3 from = centre - into * 0.05f - tip, to = centre + into * 0.01f - tip;
            string orientation = Quat(ToOpenXr(look));
            return "{\"from\":{\"position\":" + Vector(ToOpenXr(from)) + ",\"orientation\":" + orientation + "}," +
                   "\"to\":{\"position\":" + Vector(ToOpenXr(to)) + ",\"orientation\":" + orientation + "}}";
        }

        private static Vector3 Local(Transform space, Vector3 world) => space != null ? space.InverseTransformPoint(world) : world;

        /// <summary>A hand held at chest height to one side, pointing at the target, in OpenXR space.</summary>
        private static string Aim(Vector3 head, Vector3 target, bool right)
        {
            Vector3 from = head + new Vector3(right ? 0.2f : -0.2f, -0.35f, 0f);
            Quaternion look = Quaternion.LookRotation(target - from, Vector3.up);
            return "{\"position\":" + Vector(ToOpenXr(from)) + ",\"orientation\":" + Quat(ToOpenXr(look)) + "}";
        }

        // Unity is left-handed with +Z forward; OpenXR is right-handed with -Z forward.
        private static Vector3 ToOpenXr(Vector3 v) => new Vector3(v.x, v.y, -v.z);
        private static Quaternion ToOpenXr(Quaternion q) => new Quaternion(-q.x, -q.y, q.z, q.w);

        private static string Vector(Vector3 v) =>
            "[" + F(v.x) + "," + F(v.y) + "," + F(v.z) + "]";

        private static string Quat(Quaternion q) =>
            "[" + F(q.x) + "," + F(q.y) + "," + F(q.z) + "," + F(q.w) + "]";

        private static string F(float value) => value.ToString("0.####", CultureInfo.InvariantCulture);

        private static string Label(Button button)
        {
            var text = button.GetComponentInChildren<Text>(true);
            return text != null ? text.text : button.name;
        }

        private static string PathOf(Transform t)
        {
            var path = t.name;
            for (Transform p = t.parent; p != null; p = p.parent) path = p.name + "/" + path;
            return path;
        }

        private static string Quote(string s)
        {
            var b = new StringBuilder("\"");
            foreach (char c in s ?? "")
            {
                switch (c)
                {
                    case '"': b.Append("\\\""); break;
                    case '\\': b.Append("\\\\"); break;
                    case '\n': b.Append("\\n"); break;
                    case '\r': break;
                    case '\t': b.Append("\\t"); break;
                    default:
                        if (c < 0x20) b.Append("\\u").Append(((int)c).ToString("x4"));
                        else b.Append(c);
                        break;
                }
            }
            return b.Append('"').ToString();
        }
    }
}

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
    /// <item><c>Companion_Buttons</c>: every active button with its label, whether it can be pressed, and where it is in
    /// OpenXR space, with a right- and left-hand controller pose that aims at it, ready for
    /// <c>openxr_set_controller_pose</c>.</item>
    /// <item><c>Companion_Panel</c>: the hand panel's state (shown, hand, placement, held) and the eye buffers' render
    /// settings; with <c>toggle</c>, does what that hand's grip does.</item>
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
                "Every active uGUI button: its path, label and whether it is interactable, its centre in OpenXR space (metres, " +
                "right-handed, -Z forward), and a right- and left-hand controller pose (position and x,y,z,w orientation in the " +
                "same space) that points the hand's ray at it. Pass those poses to openxr_set_controller_pose, then press the trigger.",
                null,
                _ => Buttons());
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
            Debug.Log(XrInputDiagnostics.Tag + " XR Operator tools registered: Meta's Unity scene tools, Companion_InputState, Companion_Buttons, Companion_Panel");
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
                Vector3 centre = Local(space, ((RectTransform)button.transform).TransformPoint(((RectTransform)button.transform).rect.center));
                if (!first) json.Append(',');
                first = false;
                json.Append("{\"path\":").Append(Quote(PathOf(button.transform)))
                    .Append(",\"label\":").Append(Quote(Label(button)))
                    .Append(",\"interactable\":").Append(button.IsInteractable() ? "true" : "false")
                    .Append(",\"position\":").Append(Vector(ToOpenXr(centre)))
                    .Append(",\"aimRight\":").Append(Aim(head, centre, true))
                    .Append(",\"aimLeft\":").Append(Aim(head, centre, false))
                    .Append('}');
            }
            json.Append("],\"head\":").Append(Vector(ToOpenXr(head))).Append('}');
            return json.ToString();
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

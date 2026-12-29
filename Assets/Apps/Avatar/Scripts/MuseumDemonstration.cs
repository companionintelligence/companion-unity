using System;
using Companion.AI.Avatar;
using UnityEngine;

namespace Companion.Avatar
{
    public sealed partial class MuseumGuide
    {
        public GameObject[] guests;
        public TextAsset walkCycle;
        public static readonly string[] GuestNames = { "Alma", "Vern", "Des", "Pia" };
        public string GuestName => GuestNames[Era];
        public bool Invited => visit != null && visit.Invited;
        public bool Walking => visit?.Pending != null;
        public string MachineLabel => Era == 0 ? "tape drive" : Current.things[Current.Demo].label;
        public bool GuestAnswer { get; private set; }
        internal MuseumVisit Visit => visit;

        MuseumVisit visit;
        GameObject partner;
        AvatarBodyMotion listener;
        GazeController gaze;
        MuseumStride stride;
        Vector3 home, target, mark;
        Vector3[] partPositions;
        float walked, turning, reaching;
        Transform shoulder, elbow, wrist;
        Transform actor;
        GameObject invitedBody;

        void SetupVisitors()
        {
            home = june.transform.position;
            gaze = june.GetComponent<GazeController>();
            stride = JsonUtility.FromJson<MuseumStride>(walkCycle.text);
            stride.Bind(june.transform);
        }

        Vector3 Machine()
        {
            var p = Current.things[Current.Demo].use.hand;
            return rooms[Era].transform.TransformPoint(new Vector3(-p[0], p[1], p[2]));
        }

        Vector3 StandingPoint()
        {
            var p = Current.things[Current.Demo].stand;
            return rooms[Era].transform.TransformPoint(new Vector3(-p.x, 0, p.z));
        }

        // Two linked segments, each with its original length. Keep the elbow below the
        // hand and on the outside of the body, even when the wrist is beyond full reach.
        void Reach(float blend)
        {
            if (!shoulder || !elbow || !wrist) return;
            Vector3 a = shoulder.position, b = elbow.position, c = wrist.position;
            float upper = Vector3.Distance(a,b), lower = Vector3.Distance(b,c);
            Vector3 desired = Vector3.Lerp(c,target,blend) - a;
            if (desired.sqrMagnitude < .0001f || upper < .001f || lower < .001f) return;
            float distance = Mathf.Clamp(desired.magnitude,Mathf.Abs(upper-lower)+.001f,upper+lower-.001f);
            Vector3 direction = desired.normalized;
            float along = (upper*upper + distance*distance - lower*lower) / (2*distance);
            Vector3 outwards = actor.right * Mathf.Sign(Vector3.Dot(a-actor.position, actor.right));
            Vector3 bend = Vector3.ProjectOnPlane(Vector3.down + .45f*outwards, direction).normalized;
            Vector3 joint = direction * along + bend * Mathf.Sqrt(Mathf.Max(0, upper*upper - along*along));
            shoulder.rotation = Quaternion.FromToRotation(b-a,joint) * shoulder.rotation;
            elbow.rotation = Quaternion.FromToRotation(wrist.position - elbow.position,
                a + direction * distance - elbow.position) * elbow.rotation;
        }

        void ResetVisit()
        {
            if (partner)
            {
                partner.SetActive(false);
                Destroy(partner);
            }
            partner = null;
            listener = null;
            GuestAnswer = false;
            june.transform.position = home;
            gaze.LookAtUser();
            visit = new MuseumVisit(session, GuestName, Current.things[Current.Demo].id);
        }

        // Only explicit, final visitor commands may change the room. Never parse generated answers.
        bool LocalCommand(string question)
        {
            string text = question.Trim().TrimEnd('.','?','!').ToLowerInvariant();
            if (text.StartsWith("june, ", StringComparison.Ordinal)) text = text.Substring(6);
            if (text == "stop" || text == "stop action" || text == "cancel") { Stop(); return true; }
            string name = GuestName.ToLowerInvariant();
            if (text == "invite " + name) { if (!Invited) ToggleGuest(); return true; }
            if (!Invited) return false;
            if (text == "dismiss " + name) { ToggleGuest(); return true; }
            if (text == name + ", what did you see" || text == "ask " + name) { AskGuest(); return true; }
            string pronoun = Era == 0 || Era == 3 ? "her" : "him";
            foreach (string recipient in new[] { name, pronoun, "them" })
            {
                string start = "show " + recipient;
                if (text == start + " how this works" && Selected != Current.Demo)
                {
                    Stop();
                    GuestAnswer = LastLive = LastSafety = false;
                    Caption = "Select the " + Current.things[Current.Demo].name + " first.";
                    return true;
                }
                if (text == start || text == start + " how this works" ||
                    text == start + " how the " + Current.things[Current.Demo].label.ToLowerInvariant() + " works")
                {
                    ShowGuest();
                    return true;
                }
            }
            return false;
        }

        public void ToggleGuest()
        {
            Stop();
            LastLive = LastSafety = GuestAnswer = false;
            if (Invited)
            {
                visit.Invite(false);
                if (partner) partner.SetActive(false);
                Caption = GuestName + " has left the tour.";
            }
            else
            {
                if (!partner)
                {
                    partner = Instantiate(guests[Era]);
                    partner.name = GuestName;
                    var rig = partner.AddComponent<AvatarRig>();
                    rig.Configure(null, partner.transform);
                    listener = partner.AddComponent<AvatarBodyMotion>();
                    listener.Configure(rig, null);
                    listener.enabled = false;
                    if (rig.Face) partner.AddComponent<BlinkController>().Configure(rig.Face);
                }
                // Wait on the visitor side of the active machine, clear of June's aisle.
                partner.transform.position = Era == 3 ? new Vector3(.54f,0,.58f) :
                    new Vector3(-1.96f,0,-1.54f);
                partner.transform.LookAt(june.transform.position);
                partner.SetActive(true);
                visit.Invite(true);
                Caption = GuestName + " joined the tour. Choose Show " + GuestName + ".";
            }
            View(-1);
        }

        public void AskGuest()
        {
            if (!Invited || Walking) return;
            Stop();
            View(-1);
            GuestAnswer = true;
            LastLive = LastSafety = false;
            Caption = visit.LastSeen == null ? "I didn’t see a demonstration here." :
                "I saw it. June started the " + MachineLabel + ".";
            if (listener) listener.TriggerGreeting();
        }

        public void ShowGuest()
        {
            if (!Invited || Walking) return;
            Stop();
            View(-1);
            LastLive = LastSafety = GuestAnswer = false;
            if (Running)
            {
                Caption = "It’s already running. Switch it off to start a new demonstration.";
                return;
            }
            string id = Guid.NewGuid().ToString("N");
            var result = visit.Start(session, visit.Revision, id, id, "June", GuestName,
                Current.things[Current.Demo].id, partner && partner.activeInHierarchy && june && rooms[Era].activeInHierarchy);
            if (result.Status != MuseumVisit.Outcome.Walking)
            {
                Caption = "Please invite a guest to this room first.";
                return;
            }
            target = Machine();
            actor = june.transform;
            invitedBody = partner;
            partPositions = drives.ConvertAll(t => t ? t.position : Vector3.zero).ToArray();
            mark = StandingPoint();
            string side = Era == 3 ? "Right" : "Left";
            shoulder = AvatarRig.FindBone(june.AvatarRoot, side + "Arm");
            elbow = AvatarRig.FindBone(june.AvatarRoot, side + "Forearm");
            wrist = AvatarRig.FindBone(june.AvatarRoot, side + "Hand");
            reaching = 0;
            walked = 0;
            turning = motion ? .32f : 0;
            Caption = "June is approaching the " + MachineLabel + ".";
            gaze.LookAt(mark + Vector3.up * 1.45f, 6f);
        }

        bool DisplayReady()
        {
            if (!june || june.transform != actor || !actor.gameObject.activeInHierarchy ||
                !partner || invitedBody != partner || !partner.activeInHierarchy ||
                !rooms[Era].activeInHierarchy || session != visit.Id || Running ||
                visit.Pending.Target != Current.things[Current.Demo].id ||
                (Machine() - target).sqrMagnitude > .0001f || (StandingPoint() - mark).sqrMagnitude > .0001f ||
                drives.Count != Current.parts.Length) return false;
            for (int i = 0; i < drives.Count; i++)
            {
                Transform part = drives[i];
                if (!part || !part.IsChildOf(rooms[Era].transform) ||
                    (part.position - partPositions[i]).sqrMagnitude > .0001f ||
                    Array.IndexOf(Current.parts, part.name) < 0) return false;
            }
            return true;
        }

        void CancelWalk()
        {
            if (!Walking) return;
            visit.Cancel();
            stride.Sample(0,0);
            gaze.LookAtUser();
            Caption = "Demonstration cancelled.";
        }

        void TickVisit(float dt)
        {
            if (partner && partner.activeInHierarchy && june)
            {
                Vector3 to = june.transform.position - partner.transform.position;
                if (to.sqrMagnitude > .001f)
                    partner.transform.rotation = Quaternion.RotateTowards(partner.transform.rotation,
                        Quaternion.LookRotation(to), 185f * dt);
                listener.Tick(dt, AvatarMotionState.Listening);
            }
            if (!Walking) return;
            var pending = visit.Pending;
            if (!DisplayReady() || Physics.Linecast(actor.position + Vector3.up * .85f,
                mark + Vector3.up * .85f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            {
                visit.Contact(pending, false, false);
                stride.Sample(0,0);
                gaze.LookAtUser();
                Caption = "I couldn’t reach the controls. Please check the exhibit.";
                return;
            }
            if ((turning -= dt) > 0) return;
            float step = motion ? Mathf.Min(dt, .08f) * 1.16f : float.PositiveInfinity;
            Vector3 next = Vector3.MoveTowards(actor.position, mark, step);
            walked += Vector3.Distance(actor.position, next);
            actor.position = next;
            float left = Vector3.Distance(mark, next);
            stride.Sample(walked, Mathf.Clamp01(Mathf.Min(left, walked) / .19f));
            if (left > .001f) return;
            gaze.LookAt(target, 1.2f);
            reaching = motion ? Mathf.Clamp01(reaching + dt / .36f) : 1f;
            Reach(Mathf.SmoothStep(0, 1, reaching));
            if (reaching < 1f) return;
            Running = true;
            ApplyMotion(0);
            bool switched = drives.Exists(t => t.name.Contains("_on_") && t.gameObject.activeInHierarchy) &&
                !drives.Exists(t => t.name.Contains("_off_") && t.gameObject.activeInHierarchy);
            Vector3 witness = partner.transform.position + Vector3.up * 1.5f;
            bool visible = Vector3.Distance(partner.transform.position, actor.position) <= 4f &&
                !Physics.Linecast(witness, target, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            visit.Contact(pending, switched, visible);
            if (!switched)
            {
                Running = false;
                ApplyMotion(0);
                Caption = "The exhibit didn’t start.";
                return;
            }
            Play(5);
        }
    }
}

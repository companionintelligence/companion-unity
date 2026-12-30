using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.Hands;

namespace Companion.Core.XR
{
    /// <summary>
    /// The tracked hands' 26 joints from XR Hands (the OpenXR hand tracking subsystem a Quest build turns on), in tracking
    /// space: the space of the XR Origin's camera offset, where the rig's hands, grips and poke points live. The hand
    /// outline (<see cref="HandOutline"/>) draws them, and a hand's poke point (<see cref="PokePoint"/>) is its index
    /// fingertip. Joint indices follow <c>XRHandJointID</c> minus one: 0 is the wrist, 10 the index tip.
    /// </summary>
    public static class HandJoints
    {
        public const int Count = 26;
        public const int Wrist = 0, Palm = 1, ThumbMetacarpal = 2, ThumbTip = 5, IndexMetacarpal = 6, IndexProximal = 7, IndexDistal = 9, IndexTip = 10;
        public const int MiddleMetacarpal = 11, MiddleProximal = 12, RingMetacarpal = 16, RingProximal = 17, LittleMetacarpal = 21, LittleProximal = 22;

        /// <summary>A source of joints in tracking space; false when that hand is not tracked.</summary>
        public interface ISource
        {
            bool TryGet(bool left, Pose[] poses, float[] radii);
        }

        /// <summary>Tests only: joints to use in place of the hand tracking subsystem's. Null in apps.</summary>
        internal static ISource OverrideForTests;

        /// <summary>
        /// A joint's radius where the runtime gives none, in metres: about an adult's, wrist to fingertips. Quest gives
        /// every joint's radius.
        /// </summary>
        public static readonly float[] DefaultRadii =
        {
            0.024f, 0.022f,                          // wrist, palm
            0.017f, 0.013f, 0.011f, 0.0095f,         // thumb: metacarpal, proximal, distal, tip
            0.014f, 0.0115f, 0.0095f, 0.0085f, 0.0075f, // index: metacarpal, proximal, intermediate, distal, tip
            0.014f, 0.0115f, 0.0095f, 0.0085f, 0.0075f, // middle
            0.013f, 0.011f, 0.009f, 0.008f, 0.007f,  // ring
            0.012f, 0.0095f, 0.008f, 0.0072f, 0.0065f, // little
        };

        private static readonly List<XRHandSubsystem> s_subsystems = new List<XRHandSubsystem>();
        private static readonly Pose[] s_scratchPoses = new Pose[Count];
        private static readonly float[] s_scratchRadii = new float[Count];

        /// <summary>The running hand tracking subsystem, or null (desktop, phones, a headset without hand tracking).</summary>
        public static XRHandSubsystem Running()
        {
            s_subsystems.Clear();
            SubsystemManager.GetSubsystems(s_subsystems);
            foreach (XRHandSubsystem subsystem in s_subsystems)
                if (subsystem != null && subsystem.running) return subsystem;
            return null;
        }

        /// <summary>Fills <paramref name="poses"/> and <paramref name="radii"/> (26 each) for one hand; false when it is not tracked.</summary>
        public static bool TryGet(bool left, Pose[] poses, float[] radii)
        {
            if (OverrideForTests != null) return OverrideForTests.TryGet(left, poses, radii);
            XRHandSubsystem subsystem = Running();
            if (subsystem == null) return false;
            XRHand hand = left ? subsystem.leftHand : subsystem.rightHand;
            if (!hand.isTracked) return false;
            for (int i = 0; i < Count; i++)
            {
                XRHandJoint joint = hand.GetJoint(XRHandJointIDUtility.FromIndex(i));
                if (!joint.TryGetPose(out Pose pose)) return false;
                poses[i] = pose;
                radii[i] = joint.TryGetRadius(out float radius) && radius > 0.001f ? radius : DefaultRadii[i];
            }
            return true;
        }

        /// <summary>The index fingertip of a tracked hand (its pose points along the finger), in tracking space.</summary>
        public static bool TryGetIndexTip(bool left, out Pose tip)
        {
            tip = Pose.identity;
            if (OverrideForTests != null)
            {
                if (!OverrideForTests.TryGet(left, s_scratchPoses, s_scratchRadii)) return false;
                tip = s_scratchPoses[IndexTip];
                OrientTip(ref tip, s_scratchPoses[IndexDistal]);
                return true;
            }
            XRHandSubsystem subsystem = Running();
            if (subsystem == null) return false;
            XRHand hand = left ? subsystem.leftHand : subsystem.rightHand;
            return hand.isTracked && TryIndexPose(hand.GetJoint(XRHandJointID.IndexTip),
                                                  hand.GetJoint(XRHandJointID.IndexDistal), out tip);
        }

        // An occluded finger can interrupt the outline without interrupting a touch.
        // Use the tip's own orientation until the joint behind it is visible again.
        internal static bool TryIndexPose(XRHandJoint indexTip, XRHandJoint indexDistal, out Pose tip)
        {
            if (!indexTip.TryGetPose(out tip)) return false;
            if (indexDistal.TryGetPose(out Pose distal)) OrientTip(ref tip, distal);
            return true;
        }

        private static void OrientTip(ref Pose tip, Pose distal)
        {
            Vector3 along = tip.position - distal.position;
            if (along.sqrMagnitude > 1e-8f) tip.rotation = Quaternion.LookRotation(along, tip.rotation * Vector3.up);
        }
    }
}

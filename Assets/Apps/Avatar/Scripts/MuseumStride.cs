using System;
using UnityEngine;

namespace Companion.Avatar
{
    // The same Rocketbox walk cycle as the web guide. Advance by ground distance so a slow
    // render frame cannot make June's feet march in place. The mixer keeps the face and neck.
    [Serializable]
    internal sealed class MuseumStride
    {
        [Serializable]
        public sealed class Track
        {
            public string bone;
            public int[] keys;
            [NonSerialized] public Transform joint;
            [NonSerialized] public Quaternion rest;

            public Quaternion Pose(int frame)
            {
                int k = frame * 4;
                return Quaternion.Normalize(new Quaternion(keys[k],keys[k+1],keys[k+2],keys[k+3]));
            }
        }

        public Track[] tracks;
        public float stride;
        public float[] height;
        Transform hips;
        Vector3 origin;

        public void Bind(Transform root)
        {
            var bones = root.GetComponentsInChildren<Transform>(true);
            foreach (var track in tracks)
            {
                track.joint = Array.Find(bones, joint => joint.name == track.bone);
                if (!track.joint) continue;
                track.rest = track.joint.localRotation;
                if (track.bone == "Pelvis")
                {
                    hips = track.joint;
                    origin = hips.localPosition;
                }
            }
        }

        public void Sample(float distance, float weight)
        {
            float t = Mathf.Repeat(distance / stride, 1f) * (height.Length - 1);
            int a = Mathf.FloorToInt(t), b = Mathf.Min(a + 1, height.Length - 1);
            if (hips) hips.localPosition = Vector3.Lerp(origin,
                new Vector3(origin.x, Mathf.Lerp(height[a], height[b], t - a), origin.z), weight);
            foreach (var tr in tracks)
            {
                if (!tr.joint) continue;
                var pose = Quaternion.Slerp(tr.Pose(a), tr.Pose(b), t - a);
                tr.joint.localRotation = Quaternion.Slerp(tr.rest, pose, weight);
            }
        }
    }
}

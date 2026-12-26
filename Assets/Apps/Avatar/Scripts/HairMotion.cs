using System;
using UnityEngine;

namespace Companion.Avatar
{
    // Metres in the head frame. One particle per card cross-section, two edge vertices per particle.
    internal sealed class HairMotion
    {
        const int Stations = 16;
        readonly Vector3[] rest, mids, offset, speed;
        readonly float[] weight, lengths;
        public readonly Vector3[] Output;
        Pose previous;
        bool ready;

        public HairMotion(Vector3[] positions, float[] weights)
        {
            if (positions.Length == 0 || positions.Length % (2*Stations) != 0 || positions.Length != weights.Length)
                throw new ArgumentException("Expected 16 paired stations per June card.");
            rest = positions;
            Output = (Vector3[])rest.Clone();
            var count = rest.Length / 2;
            mids = new Vector3[count];
            offset = new Vector3[count];
            speed = new Vector3[count];
            weight = new float[count];
            lengths = new float[count];
            for (int i=0; i<count; i++)
            {
                mids[i] = (rest[2*i] + rest[2*i+1]) * .5f;
                if (i % Stations == 0) continue;
                weight[i] = Mathf.Clamp01(weights[2*i]);
                lengths[i] = (mids[i] - mids[i-1]).magnitude;
            }
        }

        public void Reset()
        {
            ready = false;
            Array.Clear(offset,0,offset.Length);
            Array.Clear(speed,0,speed.Length);
            Array.Copy(rest,Output,rest.Length);
        }

        public void Step(Pose head, Pose body, Vector3 wind, float elapsed)
        {
            // Reset inertia after a pause, teleport or a camera cut.
            if (elapsed <= 0 || elapsed > .12f ||
                (previous.position - head.position).sqrMagnitude > .04f ||
                Mathf.Abs(Quaternion.Dot(previous.rotation,head.rotation)) < .7f) Reset();
            if (!ready) previous = head;
            ready = true;
            var inv = Quaternion.Inverse(head.rotation);
            var turn = inv * previous.rotation;
            var move = inv * (previous.position - head.position);
            var toBody = Quaternion.Inverse(body.rotation) * head.rotation;
            var fromBody = Quaternion.Inverse(toBody);
            var neck = Quaternion.Inverse(body.rotation) * (head.position - body.position);
            // The resting guides already include gravity. Respond only to a change in head tilt.
            var force = inv * wind + (inv * Vector3.down - Vector3.down) * 4f;
            var dt = Mathf.Clamp(elapsed, 0, .12f);
            int steps = Mathf.Max(1,Mathf.CeilToInt(dt * 90));
            float h = dt / steps, drag = Mathf.Exp(-13*h);
            previous = head;
            for (int i=0; i<mids.Length; i++)
            {
                float w = weight[i];
                if (w <= .001f) continue;
                var restPoint = mids[i];
                var d = turn * offset[i] + (turn * restPoint + move - restPoint) * w;
                var v = turn * speed[i];
                var stiffness = Mathf.Lerp(370, 96, w);
                for (int j=0; j<steps; j++)
                {
                    v = (v + h * (force*w - stiffness*d)) * drag;
                    d += h * v;
                }
                var point = restPoint + Vector3.ClampMagnitude(d, .072f * w);
                // Follow the upstream point without straightening the authored curls.
                var prev = mids[i-1] + offset[i-1];
                var edge = point - prev;
                point = Vector3.Lerp(point,prev + edge.normalized * lengths[i],.72f);
                if (w > .08f)
                {
                    point = OutsideHead(point);
                    if (point.y < .055f)
                        point = fromBody * (OutsideCollar(neck + toBody * point) - neck);
                }
                offset[i] = point - restPoint;
                speed[i] = v;
                Output[2*i] = rest[2*i] + offset[i];
                Output[2*i+1] = rest[2*i+1] + offset[i];
            }
        }

        internal static Vector3 OutsideHead(Vector3 p)
        {
            // Skull and cheeks, fitted to June's neutral rig.
            var c = new Vector3(0,.09f,0);
            var q = p - c;
            var d = new Vector3(q.x/.08f,q.y/.105f,q.z/.096f).sqrMagnitude;
            return d >= 1 ? p : c + q / Mathf.Sqrt(Mathf.Max(.0001f,d));
        }

        internal static Vector3 OutsideCollar(Vector3 p)
        {
            // In June's body frame. Keep the silhouette of the jacket as the head turns.
            float x = p.x / .204f, y = Mathf.Max(0,p.y-1.335f)/.153f, z = (p.z+.049f)/.122f;
            float radius = 1 - y*y;
            if (radius > 0 && x*x + z*z < radius)
            {
                var scale = Mathf.Sqrt(radius/Mathf.Max(.0001f,x*x + z*z));
                p.x *= scale;
                p.z = (p.z+.049f)*scale-.049f;
            }
            var neck = new Vector3(p.x, 0, p.z+.05f);
            if (neck.sqrMagnitude < .064f*.064f)
                p += neck.normalized * (.064f-neck.magnitude);
            return p;
        }
    }
}

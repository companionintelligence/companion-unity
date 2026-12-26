using System;
using System.Collections.Generic;
using Companion.AI.Avatar;
using UnityEngine;

namespace Companion.Avatar
{
    /// <summary>Hair strips in the neutral June head frame. Shared character assets stay untouched.</summary>
    public sealed class JuneHair : MonoBehaviour
    {
        [Serializable]
        internal sealed class Style
        {
            public string label;
            public float[] positions, normals, uv, weights;
            public int[] indices;
        }

        public int Index { get; private set; }
        public string Label { get; private set; } = "Original";
        public bool Breeze { get; set; } = true;
        public int Count => assets.Length + 1;
        TextAsset[] assets;
        MeshRenderer display;
        MeshFilter filter;
        SkinnedMeshRenderer face, lashes;
        Mesh head, opacity, cropped, eyes, cards;
        Material paint;
        Transform frame;
        AvatarRig rig;
        HairMotion solver;
        HairRibbon ribbon;
        Transform spine;
        Pose bodyFromSpine;
        bool atRest;
        float gust;
        int left, right, lashLeft, lashRight;

        public void Configure(AvatarRig avatar, TextAsset[] options, Texture2D atlas, Shader finish = null)
        {
            assets = options;
            rig = avatar;
            face = rig.Face;
            spine = AvatarRig.FindBone(avatar.AvatarRoot,"Spine2");
            if (!spine) spine = rig.transform;
            bodyFromSpine = new Pose(spine.InverseTransformPoint(rig.transform.position),
                Quaternion.Inverse(spine.rotation)*rig.transform.rotation);
            lashes = Array.Find(rig.GetComponentsInChildren<SkinnedMeshRenderer>(),
                m => m.sharedMaterial.name == "f007_opacity");
            if (!lashes || !face || !atlas) throw new InvalidOperationException("Missing June model or hair finish.");
            head = face.sharedMesh;
            opacity = lashes.sharedMesh;
            left = head.GetBlendShapeIndex("eyeBlinkLeft");
            right = head.GetBlendShapeIndex("eyeBlinkRight");
            lashLeft = opacity.GetBlendShapeIndex("eyeBlinkLeft");
            lashRight = opacity.GetBlendShapeIndex("eyeBlinkRight");
            var root = new GameObject("June hair");
            frame = root.transform;
            frame.SetParent(rig.Head,false);
            frame.rotation = rig.transform.rotation;
            // Bake in the neutral pose. The hair bun shares a face mesh, the other locks share lashes.
            cropped = RemoveRear(face,frame,-.12f);
            eyes = RemoveRear(lashes,frame,0);
            filter = root.AddComponent<MeshFilter>();
            display = root.AddComponent<MeshRenderer>();
            paint = finish ? new Material(finish) : new Material(lashes.sharedMaterial);
            paint.name="June silk";
            paint.SetTexture("_BaseMap",atlas);
            paint.SetFloat("_Cutoff",.29f);
            display.sharedMaterial = paint;
            display.enabled = false;
        }

        // A complete island that reaches the bun is removable. Cutting by a single plane leaves stubs.
        internal static Mesh RemoveRear(SkinnedMeshRenderer renderer,Transform headFrame,float cutoff)
        {
            var source = renderer.sharedMesh;
            var baked = new Mesh();
            renderer.BakeMesh(baked);
            var vertices = baked.vertices;
            Release(baked);
            var parent = new int[vertices.Length];
            for (int i=0;i<parent.Length;i++) parent[i]=i;
            int Root(int i)
            {
                while (i!=parent[i]) i=parent[i]=parent[parent[i]];
                return i;
            }
            var triangles = source.triangles;
            for(int i=0;i<triangles.Length;i+=3)
            {
                int a = Root(triangles[i]);
                parent[Root(triangles[i+1])]=a;
                parent[Root(triangles[i+2])]=a;
            }
            var remove = new bool[vertices.Length];
            var toFrame = headFrame.worldToLocalMatrix * renderer.localToWorldMatrix;
            for(int i=0;i<vertices.Length;i++)
                if (toFrame.MultiplyPoint3x4(vertices[i]).z<cutoff) remove[Root(i)]=true;
            var kept = new List<int>(triangles.Length);
            foreach (int i in triangles) if (!remove[Root(i)]) kept.Add(i);
            if (kept.Count==0 || kept.Count==triangles.Length)
                throw new InvalidOperationException("Unexpected June mesh layout on "+renderer.name);
            var result = Instantiate(source);
            result.SetTriangles(kept,0,false);
            return result;
        }

        public void Select(int index)
        {
            if (index == Index || index < 0 || index >= Count) return;
            filter.sharedMesh = null;
            Release(cards);
            cards = null;
            solver = null;
            gust = 0;
            ribbon = null;
            atRest = false;
            Index = index;
            Label = "Original";
            display.enabled = index > 0;
            face.sharedMesh = index > 0 ? cropped : head;
            lashes.sharedMesh = index > 0 ? eyes : opacity;
            if (index==0) return;
            var data = JsonUtility.FromJson<Style>(assets[index-1].text);
            Label = data.label;
            int n = data.weights.Length;
            var positions = new Vector3[n];
            var normals = new Vector3[n];
            var uv = new Vector2[n];
            Vector3 Mirror(float[] v,int i) => new Vector3(-v[3*i],v[3*i+1],v[3*i+2]);
            for(int i=0;i<n;i++)
            {
                positions[i]=Mirror(data.positions,i);
                normals[i]=Mirror(data.normals,i);
                uv[i]=new Vector2(data.uv[2*i],1-data.uv[2*i+1]);
            }
            var indices = data.indices;
            for (int i=0;i<indices.Length;i+=3)
                (indices[i],indices[i+2]) = (indices[i+2],indices[i]);
            cards = new Mesh {name = Label};
            cards.MarkDynamic();
            ribbon = new HairRibbon(cards,positions,normals,uv,indices);
            cards.bounds=new Bounds(Vector3.zero,Vector3.one*.85f);
            filter.sharedMesh=cards;
            solver = new HairMotion(positions,data.weights);
        }

        public void Tick(float dt,bool motion,bool visible)
        {
            if (!display) return;
            display.enabled = visible && Index != 0;
            if (visible && left >= 0 && right >= 0 && lashLeft >= 0 && lashRight >= 0)
            {
                lashes.SetBlendShapeWeight(lashLeft,face.GetBlendShapeWeight(left));
                lashes.SetBlendShapeWeight(lashRight,face.GetBlendShapeWeight(right));
            }
            if (solver == null) return;
            if (!visible)
            {
                if (!atRest) solver.Reset();
                atRest = true;
                return;
            }
            atRest = false;
            float t = gust += Mathf.Clamp(dt,0,.12f);
            var wind = motion && Breeze ? new Vector3(1.1f + 1.9f*Mathf.Sin(2.7f*t)+.63f*Mathf.Sin(7.3f*t),
                .14f+.3f*Mathf.Sin(3.1f*t), .69f*Mathf.Sin(1.4f*t)) : Vector3.zero;
            // Reduced motion still needs a static collision fit at the current head angle.
            solver.Step(new Pose(frame.position,frame.rotation),
                new Pose(spine.TransformPoint(bodyFromSpine.position),spine.rotation*bodyFromSpine.rotation),
                wind,motion ? dt : 0);
            ribbon.Update(cards,solver.Output);
        }

        static void Release(UnityEngine.Object item)
        {
            if (!item) return;
            if (Application.isPlaying) Destroy(item); else DestroyImmediate(item);
        }

        void OnDestroy()
        {
            if(face && head) face.sharedMesh = head;
            if(lashes && opacity) lashes.sharedMesh = opacity;
            if (frame) Release(frame.gameObject);
            Release(cards);
            Release(paint);
            Release(cropped);
            Release(eyes);
        }
    }
}

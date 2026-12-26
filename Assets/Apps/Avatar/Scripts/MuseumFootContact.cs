using Companion.AI.Avatar;
using UnityEngine;

namespace Companion.Avatar
{
    // Three soft footprints in one draw. Lighting fades independently as each boot lifts.
    internal sealed class MuseumFootContact
    {
        readonly Vector3[] positions=new Vector3[12];
        readonly Color[] tint=new Color[12];
        readonly Transform[] heel=new Transform[2], toe=new Transform[2];
        readonly Mesh mesh;
        readonly Material paint;
        readonly MeshRenderer renderer;
        readonly Texture2D shade;
        readonly Transform root;

        public MuseumFootContact(AvatarRig rig, Shader shader)
        {
            root=rig.transform;
            var holder=new GameObject("Contact light");
            holder.transform.SetParent(root,false);
            var uv=new Vector2[12];
            var triangles=new int[18];
            var corners=new[]{Vector2.zero,Vector2.up,Vector2.one,Vector2.right};
            int[] pattern={0,1,2,0,2,3};
            for(int i=0;i<3;i++)
            {
                for(int j=0;j<4;j++) uv[4*i+j]=corners[j];
                for(int j=0;j<6;j++) triangles[i*6+j]=i*4 + pattern[j];
            }
            mesh=new Mesh { name="June shadows" };
            mesh.MarkDynamic();
            mesh.vertices=positions;
            mesh.normals=System.Array.ConvertAll(positions,_=>Vector3.up);
            mesh.uv=uv;
            mesh.triangles=triangles;
            holder.AddComponent<MeshFilter>().sharedMesh=mesh;
            shade=new Texture2D(64,64,TextureFormat.RGBA32,false) { wrapMode=TextureWrapMode.Clamp };
            for(int y=0;y<64;y++) for(int x=0;x<64;x++)
            {
                float r=new Vector2(x-31.5f,y-31.5f).sqrMagnitude/950;
                float a=Mathf.Max(0,1-r);
                shade.SetPixel(x,y,new Color(.015f,.012f,.012f,a*a));
            }
            shade.Apply(false,true);
            paint=new Material(shader){ name="Contact",renderQueue=3000 };
            paint.SetInt("_ZWrite",0);
            paint.SetFloat("_VertexColor",1);
            paint.SetTexture("_MainTex",shade);
            renderer=holder.AddComponent<MeshRenderer>();
            renderer.sharedMaterial=paint;
            for(int i=0;i<2;i++)
            {
                string leg=i==0?"Left":"Right";
                heel[i]=AvatarRig.FindBone(rig.AvatarRoot,leg+"Foot");
                toe[i]=AvatarRig.FindBone(rig.AvatarRoot,leg+"Toe0");
            }
        }

        public void Update(bool visible)
        {
            renderer.enabled=visible;
            if(!visible) return;
            Quad(0,Vector3.back*.06f,Vector3.forward*.59f,.52f,.26f);
            for(int i=0;i<2;i++)
            {
                var a=root.InverseTransformPoint(heel[i].position);
                var b=root.InverseTransformPoint(toe[i].position);
                float lift=Mathf.Clamp01((Mathf.Min(b.y,a.y-.046f)-.028f)*11);
                var axis=Vector3.ProjectOnPlane(b-a,Vector3.up).normalized;
                Quad(i+1,(a+b)*.5f,axis*(.215f+.09f*lift),.106f+.052f*lift,.68f-.54f*lift);
            }
            mesh.SetVertices(positions);
            mesh.SetColors(tint);
        }

        void Quad(int i, Vector3 center, Vector3 axis, float width, float alpha)
        {
            center.y=.004f;
            var side=Vector3.Cross(Vector3.up,axis.normalized)*width;
            positions[i*4]=center-axis-side;
            positions[i*4+1]=center+axis-side;
            positions[i*4+2]=center+axis+side;
            positions[i*4+3]=center-axis+side;
            for(int j=0;j<4;j++) tint[i*4+j]=new Color(1,1,1,alpha);
        }

        public void Release()
        {
            if(renderer) Object.Destroy(renderer.gameObject);
            Object.Destroy(mesh);
            Object.Destroy(shade);
            Object.Destroy(paint);
        }
    }
}

using UnityEngine;

namespace Companion.Avatar
{
    // Insert a Catmull-Rom midpoint between each pair of guide stations. Preserve the
    // authored roots, tips and UV seams. Tangents follow the animated fibre axis.
    internal sealed class HairRibbon
    {
        const int Points = 16;
        const int Row = Points*2;
        const int Vertices = (2*Points-1)*2;
        readonly Vector3[] smooth;
        readonly Vector4[] axis;

        public HairRibbon(Mesh mesh, Vector3[] original, Vector3[] normals, Vector2[] uv, int[] indices)
        {
            int count=original.Length/Row;
            smooth=new Vector3[count*Vertices];
            axis=new Vector4[smooth.Length];
            var shading=new Vector3[smooth.Length];
            var stripes=new Vector2[smooth.Length];
            var tint=new Vector2[smooth.Length];
            var faces=new int[indices.Length*2];
            for(int c=0;c<count;c++)
            {
                float tone=Mathf.Repeat((c+1)*.618034f,1f);
                for(int k=0;k<Vertices;k++)
                {
                    int dest=c*Vertices+k;
                    int src=c*Row+(k/4)*2+k%2;
                    stripes[dest]=k%4<2 ? uv[src] : (uv[src]+uv[src+2])*.5f;
                    shading[dest]=k%4<2 ? normals[src] : (normals[src]+normals[src+2]).normalized;
                    tint[dest]=new Vector2((k/2)/30f,tone);
                }
                for(int segment=0;segment<Points-1;segment++)
                    for(int i=0;i<6;i++)
                    {
                        int tri=(c*(Points-1)+segment)*6;
                        int vertex=indices[tri+i]+(Vertices-Row)*c+segment*2;
                        faces[tri*2+i]=vertex;
                        faces[tri*2+i+6]=vertex+2;
                    }
            }
            Update(mesh,original);
            mesh.normals=shading;
            mesh.uv=stripes;
            mesh.uv2=tint;
            mesh.triangles=faces;
        }

        public void Update(Mesh mesh, Vector3[] raw)
        {
            for(int baseIndex=0, dst=0;baseIndex<raw.Length;baseIndex+=Row,dst+=Vertices)
            {
                for(int i=0;i<Row;i++)
                {
                    int k=dst+(i/2)*4+i%2;
                    int j=baseIndex+i;
                    smooth[k]=raw[j];
                    if(i>=Row-2) continue;
                    var before=raw[i<2 ? j : j-2];
                    var after=raw[i>=Row-4 ? j+2 : j+4];
                    smooth[k+2]=(9*(raw[j]+raw[j+2])-before-after)*.0625f;
                }
                for(int i=0;i<Vertices;i+=2)
                {
                    int a=dst+Mathf.Max(0,i-2), b=dst+Mathf.Min(Vertices-2,i+2);
                    Vector3 t=(smooth[b]+smooth[b+1]-smooth[a]-smooth[a+1]).normalized;
                    axis[dst+i]=axis[dst+i+1]=new Vector4(t.x,t.y,t.z,1);
                }
            }
            mesh.SetVertices(smooth);
            mesh.SetTangents(axis);
        }
    }
}

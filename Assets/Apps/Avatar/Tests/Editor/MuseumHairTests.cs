using System.Linq;
using Companion.AI.Avatar;
using Companion.Avatar.EditorTools;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Companion.Avatar.Tests
{
    public class MuseumHairTests
    {
        const string Root = AvatarSceneBuilder.AppFolder + "/";
        const string Folder = Root + "Museum/Hair/";
        static readonly Pose Neutral = new Pose(new Vector3(0,1.52238f,-.05614f), Quaternion.identity);
        static TextAsset[] Styles => new[] { "bob","pony","waves" }
            .Select(id=>AssetDatabase.LoadAssetAtPath<TextAsset>(Folder + id + ".json")).ToArray();

        [Test]
        public void HairstylesPreserveLashesAndMorphsAndCanBeRemoved()
        {
            var root = new GameObject("June test");
            try
            {
                var model = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(Root+"Bay07/June.glb"),
                    root.transform);
                var rig = root.AddComponent<AvatarRig>();
                rig.Configure(null,model.transform);
                var lashes = model.GetComponentsInChildren<SkinnedMeshRenderer>()
                    .Single(m=>m.sharedMaterial.name == "f007_opacity");
                var head = rig.Face.sharedMesh;
                var original = lashes.sharedMesh;
                var hair = root.AddComponent<JuneHair>();
                hair.Configure(rig,Styles,AssetDatabase.LoadAssetAtPath<Texture2D>(Folder + "silk.png"));
                for (int style=1;style<=3;style++)
                {
                    hair.Select(style);
                    Assert.AreEqual(208,lashes.sharedMesh.triangles.Length/3);
                    Assert.AreEqual(original.blendShapeCount,lashes.sharedMesh.blendShapeCount);
                    Assert.AreEqual(head.blendShapeCount,rig.Face.sharedMesh.blendShapeCount);
                    Assert.Less(rig.Face.sharedMesh.triangles.Length,head.triangles.Length);
                    hair.Tick(1/60f,true,true);
                    hair.Tick(1/60f,false,true);
                    var mesh = rig.Head.Find("June hair").GetComponent<MeshFilter>().sharedMesh;
                    Assert.Greater(mesh.vertexCount,0);
                    Assert.AreEqual(mesh.vertexCount*90/32, mesh.triangles.Length);
                }
                hair.Select(0);
                Assert.AreSame(head,rig.Face.sharedMesh);
                Assert.AreSame(original,lashes.sharedMesh);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [TestCase(24)]
        [TestCase(60)]
        [TestCase(90)]
        public void TurnWindAndRecoveryPinRootsPreserveWidthsAndStayBounded(int fps)
        {
            var vertices = new Vector3[32];
            var weights = new float[32];
            for (int i=0;i<32;i++)
            {
                float t = (i/2)/15f;
                vertices[i] = new Vector3(i%2 == 0 ? -.01f : .01f,.17f-.21f*t,-.176f);
                weights[i] = t*t;
            }
            var solver = new HairMotion(vertices,weights);
            var pose = Neutral;
            float dt = 1f/fps;
            solver.Step(pose,Pose.identity,Vector3.zero,dt);
            for(int i=1;i<=fps;i++)
            {
                pose.rotation = Quaternion.Euler(0, 55*i/(float)fps,0);
                solver.Step(pose,Pose.identity,Vector3.zero,dt);
                Assert.AreEqual(vertices[0],solver.Output[0]);
                Assert.AreEqual(.02f,Vector3.Distance(solver.Output[30],solver.Output[31]),.0001f);
                Assert.Less(Vector3.Distance(vertices[30],solver.Output[30]),.08f);
            }
            Assert.Greater(Vector3.Distance(vertices[30],solver.Output[30]),.002f);
            for(int i=0;i<fps*2;i++) solver.Step(pose,Pose.identity,Vector3.zero,dt);
            Assert.Less(Vector3.Distance(vertices[30],solver.Output[30]),.0001f);
            for(int i=0;i<fps;i++) solver.Step(pose,Pose.identity,Vector3.right*3,dt);
            Assert.Greater(Vector3.Distance(vertices[30],solver.Output[30]),.007f);
            solver.Step(Neutral,Pose.identity,Vector3.zero,1);
            Assert.Less(Vector3.Distance(vertices[30],solver.Output[30]),.0001f);
        }

        [Test]
        public void HeadAndJacketDeflectFreeTips()
        {
            var temple = new Vector3(.064f,.09f,0);
            var shoulder = new Vector3(.14f,1.426f,-.077f);
            Assert.AreEqual(.08f,HairMotion.OutsideHead(temple).x,.00001f);
            var tip = HairMotion.OutsideCollar(shoulder);
            Assert.Greater(tip.x, shoulder.x);
            Assert.Less(tip.z,shoulder.z);
            Assert.Less((HairMotion.OutsideCollar(tip)-tip).magnitude,.00001f);
        }
    }
}

using System.Linq;
using Companion.AI;
using Companion.AI.Avatar;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Companion.Avatar.Tests
{
    public class AvatarFacePlayerTests
    {
        private GameObject _host;
        private AvatarRig _rig;
        private Mesh _mesh;

        [SetUp]
        public void SetUp()
        {
            _host = new GameObject("Avatar face player");
            _rig = _host.AddComponent<AvatarRig>();
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_host);
            if (_mesh) Object.DestroyImmediate(_mesh);
        }

        private const string Pose = "{\"schema\":\"ci.face.v1\",\"generation\":1,\"sample\":0,\"state\":\"pose\",\"weights\":";
        private const string Stop = "{\"schema\":\"ci.face.v1\",\"generation\":1,\"sample\":1,\"state\":\"stop\",\"weights\":{}}";

        private SkinnedMeshRenderer MakeFace(float full)
        {
            var child = new GameObject("Face");
            child.transform.SetParent(_host.transform);
            var face = child.AddComponent<SkinnedMeshRenderer>();
            _mesh = new Mesh { vertices = new[] { Vector3.zero } };
            foreach (string name in new[] { "viseme_aa", "AK_browInnerUp", "xeyeBlinkLeft", "Head.EyeBlinkLeft",
                                           "jawOpen", "Hair:jawOpen", "jawLeft" })
                _mesh.AddBlendShapeFrame(name, full, new[] { Vector3.down }, null, null);
            face.sharedMesh = _mesh;
            _rig.Configure(null, child.transform);
            return face;
        }

        [TestCase(1f)]
        [TestCase(100f)]
        public void NamedLayerPreservesOtherWritersAndReleasesMissingKeys(float full)
        {
            var face = MakeFace(full);
            var layer = _rig.Expressions;
            Assert.AreEqual(4, layer.BoundChannels);
            face.SetBlendShapeWeight(0, full * .7f);
            face.SetBlendShapeWeight(1, full * .1f);
            face.SetBlendShapeWeight(3, full * .9f);
            Assert.IsTrue(layer.TryApply(Pose + "{\"browInnerUp\":0.5,\"eyeBlinkLeft\":0.2,\"jawOpen\":0.8}}"));
            Assert.AreEqual(full * .7f, face.GetBlendShapeWeight(0), .0001f);
            Assert.AreEqual(full * .5f, face.GetBlendShapeWeight(1), .0001f);
            Assert.AreEqual(0f, face.GetBlendShapeWeight(2));
            Assert.AreEqual(full * .9f, face.GetBlendShapeWeight(3), .0001f);
            Assert.AreEqual(full * .8f, face.GetBlendShapeWeight(4), .0001f);
            Assert.AreEqual(0f, face.GetBlendShapeWeight(5));
            Assert.IsFalse(layer.TryApply(Pose.Replace(":0", ":1") + "{\"jawOpen\":1,\"unknown\":0}}"));
            Assert.AreEqual(full * .8f, face.GetBlendShapeWeight(4), .0001f);
            Assert.IsTrue(layer.TryApply(Pose.Replace(":0", ":1") + "{\"jawOpen\":0.25}}"));
            Assert.AreEqual(full * .1f, face.GetBlendShapeWeight(1), .0001f);
            face.SetBlendShapeWeight(4, full * .3f);
            Assert.IsTrue(layer.TryApply(Stop));
            Assert.AreEqual(full * .3f, face.GetBlendShapeWeight(4), .0001f);
        }

        [Test]
        public void ChangingModelsReleasesTheOldRigAndDoesNotReorderTheStream()
        {
            var old = MakeFace(1);
            string first = Pose + "{\"browInnerUp\":0.7}}";
            Assert.IsTrue(_rig.Expressions.TryApply(first));
            var next = new GameObject("Another face");
            next.transform.SetParent(_host.transform);
            var face = next.AddComponent<SkinnedMeshRenderer>();
            face.sharedMesh = _mesh;
            _rig.Configure(null, next.transform);
            Assert.AreEqual(0f, old.GetBlendShapeWeight(1));
            Assert.IsFalse(_rig.Expressions.TryApply(Pose.Replace(":0", ":1") + "{\"browInnerUp\":0.8}}"));
            _rig.Expressions.ResetSession();
            Assert.IsTrue(_rig.Expressions.TryApply(first));
            Assert.AreEqual(.7f, face.GetBlendShapeWeight(1), .0001f);
        }

        [Test]
        public void JuneBindsEveryChannelAndTourFollowsTheClipClockUntilAnExternalPose()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Apps/Avatar/Bay07/June.glb");
            var model = Object.Instantiate(prefab, _host.transform);
            _rig.Configure(null, model.transform);
            var guide = _host.AddComponent<MuseumGuide>();
            guide.june = _rig;
            var face = _rig.Face;
            var layer = _rig.Expressions;
            Assert.AreEqual(52, layer.BoundChannels);
            int brow = face.sharedMesh.GetBlendShapeIndex("browInnerUp");
            int viseme = face.sharedMesh.GetBlendShapeIndex("viseme_aa");
            float full = AvatarLipSync.PercentScale(face.sharedMesh, brow) * 100f;
            face.SetBlendShapeWeight(viseme, .22f);
            guide.SampleNarration(12000, 96000, 24000);
            float opening = face.GetBlendShapeWeight(brow);
            Assert.Greater(opening, .05f * full);
            guide.SampleNarration(24000, 192000, 48000);
            Assert.AreEqual(opening, face.GetBlendShapeWeight(brow), .0001f);

            var weights = string.Join(",", FaceFrameReceiver.Channels.Select(n => "\"" + n + "\":0.5"));
            Assert.IsTrue(layer.TryApply(Pose + "{" + weights + "}}"));
            guide.SampleNarration(48000, 96000, 24000);
            foreach (var name in FaceFrameReceiver.Channels)
            {
                int index = face.sharedMesh.GetBlendShapeIndex(name);
                Assert.AreEqual(50f * AvatarLipSync.PercentScale(face.sharedMesh, index),
                    face.GetBlendShapeWeight(index), .0001f, name);
            }
            Assert.IsTrue(layer.TryApply(Stop));
            Assert.AreEqual(0f, face.GetBlendShapeWeight(brow), .0001f);
            guide.SampleNarration(12000, 96000, 24000);
            Assert.AreEqual(opening, face.GetBlendShapeWeight(brow), .0001f);
            guide.Stop();
            Assert.AreEqual(0f, face.GetBlendShapeWeight(brow), .0001f);
            Assert.AreEqual(.22f, face.GetBlendShapeWeight(viseme), .0001f);
        }
    }
}

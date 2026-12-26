using System.Linq;
using Companion.Avatar.EditorTools;
using NUnit.Framework;
using UnityEditor;
using Companion.AI.Avatar;
using UnityEngine;

namespace Companion.Avatar.Tests
{
    public class MuseumTests
    {
        [Test]
        public void GalleriesHaveAuthoredPlayAndStopTargetsAndAllSpokenLines()
        {
            var text = AssetDatabase.LoadAssetAtPath<TextAsset>(AvatarSceneBuilder.AppFolder+"/Museum/museum.json");
            var rooms = JsonUtility.FromJson<MuseumCatalogue>(text.text).rooms;
            Assert.AreEqual(4,rooms.Length);
            for (int i=0; i<rooms.Length; i++)
            {
                var room = rooms[i];
                Assert.AreEqual("museum-"+(1960+10*i)+"s",room.id);
                Assert.AreEqual(4, room.things.Length);
                Assert.AreEqual(new[] { "tape","altair","amiga","imac" }[i],room.things[room.Demo].id);
                Assert.IsNotEmpty(room.things[room.Demo].use.off);
                string root = AvatarSceneBuilder.AppFolder + "/Museum/";
                var shell = AssetDatabase.LoadAssetAtPath<GameObject>(root+room.id+".glb");
                var names = shell.GetComponentsInChildren<Transform>(true).Select(t => t.name).ToArray();
                foreach (string part in room.parts) CollectionAssert.Contains(names,part);
                for (int j=0; j<MuseumGuide.ClipsPerRoom;j++)
                {
                    var line = room.Line(j);
                    Assert.IsNotEmpty(line);
                    StringAssert.DoesNotContain("{name}",line);
                    var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(root+"Narration/"+room.id+"-"+j+".mp3");
                    Assert.Greater(clip.length,.35f);
                }
            }
        }

        [TestCase(1f, .01f)]
        [TestCase(100f, 1f)]
        public void FullBlinksAndSpeechRespectImportedMorphRange(float full, float expected)
        {
            var mesh = new Mesh { vertices = new[] { Vector3.zero } };
            try
            {
                mesh.AddBlendShapeFrame("jawOpen", full, new[] { Vector3.down }, null, null);
                Assert.AreEqual(expected, AvatarLipSync.PercentScale(mesh,0), .00001f);
                Assert.AreEqual(full, 100f*AvatarLipSync.PercentScale(mesh,0), .00001f);
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        const string Safety = "{\"answer\":\"Local help.\",\"live\":false,\"served\":\"local-safety\",\"model\":\"\",\"inferenceMs\":0}";

        [Test]
        public void LocalSafetyTextSurvivesWithoutSpeechOrLiveAttribution()
        {
            var host = new GameObject("Local guide test");
            try
            {
                var guide = host.AddComponent<MuseumGuide>();
                guide.ApplyReply(Safety);
                Assert.IsTrue(guide.LastSafety);
                Assert.IsFalse(guide.LastLive);
                Assert.AreEqual("Local help.",guide.Caption);
                Assert.AreEqual("",guide.LastQuestion);
            }
            finally { Object.DestroyImmediate(host); }
        }

        [Test]
        public void NoMisroutedOrMalformedLocalSafetyMessages()
        {
            foreach (string invalid in new[] {
                Safety.Replace("local-safety","beta-max"),
                Safety.Replace("false","true"),
                Safety.Replace("\"live\":false,",""),
                Safety.Replace("false","null"),
                Safety.Replace("false","\"false\""),
                Safety.Replace("false","true,\"live\":false"),
                Safety.Replace("\"model\":\"\"","\"model\":\"qwen4:35b-a3b\""),
                Safety.Replace("\"inferenceMs\":0","\"inferenceMs\":1"),
                Safety.Replace("}",",\"audio\":\"unexpected\"}"),
                Safety.Replace("Local help.","")
            }) Assert.IsNull(MuseumGuide.Reply.LocalSafety(invalid),invalid);
        }

        [Test]
        public void NoSilentFallbackToAnotherWorkerOrAnExternalServer()
        {
            Assert.IsTrue(MuseumGuide.PrivateBridge("http://127.0.0.1:53967/museum"));
            foreach (string url in new[] { null, "", "https://example.org/museum", "http://127.0.0.1/museum?token=hidden",
                "http://127.0.0.1@example.org/museum", "http://localhost:53967/museum", "http://127.0.0.1/other" })
                Assert.IsFalse(MuseumGuide.PrivateBridge(url));
            var reply = new MuseumGuide.Reply { answer = "Welcome.", model="qwen4:35b-a3b", served="beta-max", connection="hub", live = true };
            Assert.IsTrue(reply.Valid);
            reply.served = "unknown";
            Assert.IsFalse(reply.Valid);
            reply.served = "beta-max";
            reply.live = false;
            Assert.IsFalse(reply.Valid);
            reply.live = true;
            reply.connection = "safety";
            Assert.IsFalse(reply.Valid);
            reply.connection = "hub";
            reply.model = "qwen4:other";
            Assert.IsFalse(reply.Valid);
            reply.model = "other";
            Assert.IsFalse(reply.Valid);
        }
    }
}

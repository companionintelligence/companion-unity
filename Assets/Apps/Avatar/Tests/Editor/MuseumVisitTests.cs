using System.Linq;
using Companion.Avatar.EditorTools;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Companion.Avatar.Tests
{
    public class MuseumVisitTests
    {
        static MuseumVisit Invite()
        {
            var visit = new MuseumVisit("visit", "Alma", "tape");
            visit.Invite(true);
            return visit;
        }

        static MuseumVisit.Receipt Start(MuseumVisit visit, string request = "r") =>
            visit.Start(visit.Id, visit.Revision, request, "t", "June", "Alma", "tape", true);

        [TestCase(0,"Alma","tape")]
        [TestCase(1,"Vern","altair")]
        [TestCase(2,"Des","amiga")]
        [TestCase(3,"Pia","imac")]
        public void PerformerAndSwitchMatchTheAuthoredRoom(int era, string name, string machine)
        {
            string root = AvatarSceneBuilder.AppFolder + "/Museum/";
            var rooms = JsonUtility.FromJson<MuseumCatalogue>(
                AssetDatabase.LoadAssetAtPath<TextAsset>(root + "museum.json").text).rooms;
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(root + "Guests/" + name + ".glb");
            Assert.AreEqual(name, MuseumGuide.GuestNames[era]);
            Assert.IsTrue(model.GetComponentsInChildren<SkinnedMeshRenderer>(true).Any(r => r.sharedMesh));
            var room = rooms[era];
            Assert.AreEqual(machine, room.things[room.Demo].id);
            var visit = new MuseumVisit(room.id,name,machine);
            visit.Invite(true);
            var result = visit.Start(room.id, visit.Revision,"r","t","June", name, machine,true);
            Assert.IsNull(visit.LastSeen);
            visit.Contact(result, true,true);
            Assert.AreSame(result,visit.LastSeen);
            Assert.AreEqual(MuseumVisit.Outcome.Completed,result.Status);
            visit.Invite(false);
            visit.Invite(true);
            Assert.AreSame(result,visit.LastSeen);
        }

        [Test]
        public void WalkClipUsesTheActualJuneSkeleton()
        {
            string root = AvatarSceneBuilder.AppFolder;
            var actor = AssetDatabase.LoadAssetAtPath<GameObject>(root + "/Bay07/June.glb");
            var motion = AssetDatabase.LoadAssetAtPath<TextAsset>(root + "/Museum/Guests/Stride.json");
            var stride = JsonUtility.FromJson<MuseumStride>(motion.text);
            stride.Bind(actor.transform);
            Assert.Greater(stride.stride,1);
            Assert.Greater(stride.tracks.Length,12);
            foreach (var track in stride.tracks)
            {
                Assert.IsTrue(track.joint,track.bone);
                Assert.AreEqual(stride.height.Length*4,track.keys.Length);
            }
        }

        [Test]
        public void OnlyTheOriginalRequestCanSettleAndOnlyOnce()
        {
            var v = Invite();
            int revision = v.Revision;
            var original = Start(v);
            for (int i = 0; i < 150; i++) Assert.AreEqual(MuseumVisit.Outcome.Refused,Start(v, "busy-" + i).Status);
            Assert.AreSame(original,v.Start(v.Id,revision,"r","t","June","Alma","tape",true));
            Assert.IsNull(v.Start(v.Id,revision,"r","different","June","Alma","tape",true));
            v.Contact(original,true,true);
            v.Cancel();
            v.Contact(original,false,false);
            Assert.AreSame(original,v.Start(v.Id,revision,"r","t","June","Alma","tape",true));
            Assert.AreSame(original,v.LastSeen);
            Assert.AreEqual(MuseumVisit.Outcome.Completed,original.Status);
        }

        [Test]
        public void NoCreditForCancellationDepartureOrMissingSightline()
        {
            var v = Invite();
            var stopped = Start(v);
            v.Cancel();
            v.Contact(stopped,true,true);
            Assert.AreEqual(MuseumVisit.Outcome.Cancelled,stopped.Status);
            var left = Start(v,"r2");
            v.Invite(false);
            v.Contact(left,true,true);
            Assert.AreEqual(MuseumVisit.Outcome.Cancelled,left.Status);
            v.Invite(true);
            var blocked = Start(v,"r3");
            v.Contact(blocked,false,true);
            Assert.AreEqual(MuseumVisit.Outcome.Failed,blocked.Status);
            var away = Start(v,"r4");
            v.Contact(away,true,false);
            Assert.AreEqual(MuseumVisit.Outcome.Completed,away.Status);
            Assert.IsFalse(away.Witnessed);
            Assert.IsNull(v.LastSeen);
        }

        [Test]
        public void StaleVisitsAndWrongIdentitiesCannotStartTheDrive()
        {
            var v = Invite();
            Assert.AreEqual(MuseumVisit.Outcome.Refused,v.Start("elsewhere",v.Revision,"1","t","June","Alma","tape",true).Status);
            Assert.AreEqual(MuseumVisit.Outcome.Refused,v.Start(v.Id,v.Revision-1,"2","t","June","Alma","tape",true).Status);
            Assert.AreEqual(MuseumVisit.Outcome.Refused,v.Start(v.Id,v.Revision,"3","t","Alma","June","tape",true).Status);
            Assert.AreEqual(MuseumVisit.Outcome.Refused,v.Start(v.Id,v.Revision,"4","t","June","Pia","tape",true).Status);
            Assert.AreEqual(MuseumVisit.Outcome.Refused,v.Start(v.Id,v.Revision,"5","t","June","Alma","imac",true).Status);
            Assert.AreEqual(MuseumVisit.Outcome.Refused,v.Start(v.Id,v.Revision,"6","t","June","Alma","tape",false).Status);
            Assert.IsNull(v.Pending);
        }
    }
}

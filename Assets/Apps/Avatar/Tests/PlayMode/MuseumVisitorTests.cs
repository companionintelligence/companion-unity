#if UNITY_EDITOR
using System.Collections;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace Companion.Avatar.Tests.PlayMode
{
    public class MuseumVisitorTests
    {
        [UnityTest]
        public IEnumerator TheNamedGuestRemembersOnlyCompletedDemonstrationsInThisVisit()
        {
            yield return EditorSceneManager.LoadSceneAsyncInPlayMode(MuseumRoute.Museum,
                new LoadSceneParameters(LoadSceneMode.Single));
            yield return null;
            var guide = Object.FindAnyObjectByType<MuseumGuide>();
            var panel = guide.GetComponent<MuseumControls>().Display.transform.Find("Selection");
            void Click(string control) => panel.Find(control).GetComponent<Button>().onClick.Invoke();
            for (int i = 0; i < 4; i++)
            {
                guide.OpenRoom(i);
                Assert.IsFalse(guide.Invited);
                Click("Invite guest");
                yield return null;
                Assert.IsTrue(guide.Invited);
                var actor = GameObject.Find(guide.GuestName);
                Assert.IsNotNull(actor);
                Assert.IsNotEmpty(actor.GetComponentsInChildren<SkinnedMeshRenderer>());
                guide.View(guide.Current.Demo);
                guide.Ask("June, show " + (i == 0 || i == 3 ? "her" : "him") + " how this works.");
                var pending = guide.Visit.Pending;
                Assert.IsNotNull(pending);
                Click("Stop");
                Assert.AreEqual(MuseumVisit.Outcome.Cancelled, pending.Status);
                Assert.IsFalse(guide.Running);
                Click("Ask guest");
                Assert.AreEqual("I didn’t see a demonstration here.", guide.Caption);
                Click("Show guest");
                var moved = guide.Visit.Pending;
                var display = guide.rooms[i].transform;
                display.position += Vector3.right;
                yield return null;
                Assert.AreEqual(MuseumVisit.Outcome.Failed, moved.Status);
                Assert.IsFalse(guide.Running);
                display.position -= Vector3.right;
                guide.motion = false;
                Click("Show guest");
                yield return null;
                Assert.IsTrue(guide.Running);
                Assert.AreEqual(guide.Current.Line(5), guide.Caption);
                Assert.IsNotNull(guide.speech.clip);
                Click("Stop");
                Assert.IsTrue(guide.Running);
                Click("Invite guest");
                Click("Invite guest");
                guide.Ask(guide.GuestName + ", what did you see?");
                Assert.IsTrue(guide.GuestAnswer);
                Assert.AreEqual("I saw it. June started the " +
                    guide.MachineLabel + ".", guide.Caption);
                guide.motion = true;
                guide.OpenRoom(i);
                Assert.IsNull(guide.Visit.LastSeen);
                guide.ToggleGuest();
                guide.ShowGuest();
                var interrupted = guide.Visit.Pending;
                guide.OpenRoom((i+1)%4);
                Assert.AreEqual(MuseumVisit.Outcome.Cancelled, interrupted.Status);
                Assert.IsFalse(guide.Running);
                yield return null;
            }
        }
    }
}
#endif

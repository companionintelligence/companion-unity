using Companion.Core.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace Companion.Avatar.Tests.PlayMode
{
    public class PocketLocalChatTests
    {
        // No Update frame, network traffic, camera capture or hardware needed.
        [Test]
        public void LocalChatChecksPhaseAndReadOnlyModeBeforePosting()
        {
            var host = new GameObject("Pocket test");
            try
            {
                var client = host.AddComponent<PocketAvatarClient>();
                const string origin = "http://127.0.0.1:61773";
                const string idle = "{\"phase\":\"idle\",\"localChat\":true}";
                Assert.IsTrue(client.Connect(origin, readOnly: true));
                client.ApplyState(idle);
                Assert.IsFalse(client.AskLocal("Hello"));
                Assert.IsFalse(client.ResetChat());
                Assert.IsTrue(client.Connect(origin));
                client.ApplyState("{\"phase\":\"idle\"}");
                Assert.IsFalse(client.AskLocal("Hello"));
                Assert.IsFalse(client.ResetChat());
                client.ApplyState(idle);
                Assert.IsTrue(client.CanAskLocal);
                Assert.IsTrue(client.CanResetChat);
                Assert.IsFalse(client.AskLocal(" "));
                Assert.IsFalse(client.AskLocal(new string('a', 321)));
                foreach (var phase in new[] { "thinking", "speaking", "loading" })
                {
                    client.ApplyState("{\"phase\":\"" + phase + "\",\"localChat\":true}");
                    Assert.IsFalse(client.CanAskLocal);
                    Assert.AreEqual(phase != "loading", client.CanResetChat);
                }
                client.ApplyState("{\"phase\":\"updating\",\"localChat\":true}");
                Assert.IsFalse(client.CanAskLocal);
                client.ApplyState("{\"phase\":\"error\",\"localChat\":true}");
                Assert.IsTrue(client.CanAskLocal);
                Assert.IsTrue(client.CanResetChat);
                Assert.IsFalse(client.CommandPending);
                client.Disconnect();
                Assert.IsFalse(client.LocalChat);
            }
            finally { Object.Destroy(host); }
        }

        [Test]
        public void WorldPanelHasTrackedRaycasterAndDraftsDoNotSend()
        {
            var host = new GameObject("World portrait");
            host.SetActive(false);
            try
            {
                var panel = host.AddComponent<PocketAvatarPanel>();
                panel.worldCamera = host.AddComponent<Camera>();
                host.SetActive(true);
                var canvas = host.GetComponentInChildren<Canvas>();
                Assert.AreEqual(RenderMode.WorldSpace, canvas.renderMode);
                Assert.AreSame(panel.worldCamera, canvas.worldCamera);
                Assert.IsNotNull(canvas.GetComponent<TrackedDeviceGraphicRaycaster>());
                Assert.IsNotNull(canvas.GetComponent<GraphicRaycaster>());
                Assert.AreEqual(WorldUi.MetresPerUnit, canvas.transform.localScale.x);
                var field = host.GetComponentInChildren<InputField>();
                Assert.AreEqual(PocketAvatarClient.TextLimit, field.characterLimit);
                Assert.IsTrue(System.Array.Exists(canvas.GetComponentsInChildren<Text>(),
                    t => t.text.Contains("Steve Darlow") && t.text.Contains("darlow.me")));
                foreach (string draft in new[] { "What can you do?", "Give me an example." })
                {
                    var button = canvas.transform.Find("Gallery/Portrait/" + draft).GetComponent<Button>();
                    button.onClick.Invoke();
                    Assert.AreEqual(draft, field.text);
                }
                var client = host.GetComponent<PocketAvatarClient>();
                Assert.IsFalse(client.Connected);
                Assert.IsFalse(client.CommandPending);
                Assert.IsFalse(host.GetComponent<PocketStillCamera>().Busy);
            }
            finally { Object.Destroy(host); }
        }
    }
}

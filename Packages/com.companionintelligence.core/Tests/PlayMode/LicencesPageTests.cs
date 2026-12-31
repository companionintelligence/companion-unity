using System.Collections;
using System.Linq;
using Companion.Core.Devices;
using Companion.Core.Settings;
using Companion.Core.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace Companion.Core.Tests.PlayMode
{
    /// <summary>Settings > Licences: every word of the app's notices is on the page, and a drag brings up the end of them.</summary>
    public class LicencesPageTests : InputTestFixture
    {
        private GameObject _viewer;
        private WorldPanel _panel;
        private LicencesPage _page;

        public override void TearDown()
        {
            ThirdPartyNotices.TextForTests = null;
            if (_panel != null) Object.DestroyImmediate(_panel.gameObject);
            if (_viewer != null) Object.DestroyImmediate(_viewer);
            QuestInputDriver.DestroyEventSystems();
            base.TearDown();
        }

        [UnityTest]
        public IEnumerator EveryNotice_IsThereWhole_AndADragBringsUpItsEnd()
        {
            // Longer than uGUI draws in one text, in lines broken for a wide page, with a line drawn across it.
            string licence = string.Join("\n\n", Enumerable.Range(1, 200).Select(i =>
                "Paragraph " + i + " of the licence, whose lines\n   are broken for a page of eighty letters\n   and which ends at " + i + "."));
            ThirdPartyNotices.TextForTests = "==== First\n\nCopyright (c) One\nCopyright (c) Two\n----------\n\n" + licence + "\n\n==== Second\r\n\r\nMIT License\r\n";
            var mouse = InputSystem.AddDevice<Mouse>();
            yield return Open();

            Text[] texts = _page.Scroll.content.GetComponentsInChildren<Text>();
            string all = string.Join("\n", texts.Select(t => t.text));
            StringAssert.StartsWith("First\nCopyright (c) One\nCopyright (c) Two\n\n" +
                                    "Paragraph 1 of the licence, whose lines are broken for a page of eighty letters and which ends at 1.\n\nParagraph 2 ", all);
            StringAssert.EndsWith("which ends at 200.\nSecond\nMIT License", all);
            Assert.Greater(all.Length, 65000 / 4);
            Canvas.ForceUpdateCanvases();
            float above = 0f;
            foreach (Text text in texts)
            {
                Assert.Less(text.text.Length, 65000 / 4, "more than uGUI draws in one text");
                Assert.GreaterOrEqual(text.rectTransform.rect.height + 0.5f, text.preferredHeight, "cut: " + text.text);
                Assert.LessOrEqual(text.rectTransform.offsetMax.y, above + 0.5f, "over the text above it: " + text.text);
                above = text.rectTransform.offsetMin.y;
            }

            RectTransform content = _page.Scroll.content, view = _page.Scroll.viewport;
            Assert.Greater(content.rect.height, view.rect.height * 3f, "a long page");
            Assert.AreEqual(0f, content.anchoredPosition.y, "from the top");
            Vector2 from = OnScreen(view, 0.2f), to = OnScreen(view, 0.8f);
            Set(mouse.position, from);
            yield return null;
            Press(mouse.leftButton);
            yield return null;
            for (int i = 1; i <= 10; i++)
            {
                Set(mouse.position, Vector2.Lerp(from, to, i / 10f));
                yield return null;
            }
            Release(mouse.leftButton);
            yield return null;
            Assert.Greater(content.anchoredPosition.y, view.rect.height * 0.3f, "the text followed the drag");

            bool closed = false;
            _page.Closed += () => closed = true;
            Set(mouse.position, OnScreen((RectTransform)_page.BackButton.transform, 0.5f));
            yield return null;
            Press(mouse.leftButton);
            yield return null;
            Release(mouse.leftButton);
            yield return null;
            Assert.IsTrue(closed, "Back");

            _page.SetVisible(false);
            _page.Open();
            yield return null;
            Assert.AreEqual(0f, content.anchoredPosition.y, "from the top each time");
            Assert.AreEqual(texts.Length, content.GetComponentsInChildren<Text>().Length, "and once");
        }

        [UnityTest]
        public IEnumerator WithoutTheFile_ItSaysSo()
        {
            yield return Open(); // the Editor has none: the builder writes it into the package
            Assert.AreEqual(LicencesPage.NoFile, _page.Scroll.content.GetComponentsInChildren<Text>().Single().text);
        }

        private IEnumerator Open()
        {
            _viewer = new GameObject("Viewer", typeof(Camera));
            WorldUi.EnsureEventSystem();
            _panel = WorldPanel.Create(LicencesPage.Title, new Vector2(560f, 420f), DisplayKind.Screen, _viewer.GetComponent<Camera>());
            _page = LicencesPage.Create(_panel.Content, _panel.Theme, new AccountPage.Metrics(46f, 8f, 22, 30f, 0f, 17, 30, 60));
            Assert.IsFalse(_page.Visible, "hidden until it is opened");
            _page.Open();
            // The panel places itself in LateUpdate, and the canvas lays itself out the frame after.
            yield return null;
            yield return null;
            yield return null;
        }

        private Vector2 OnScreen(RectTransform rect, float up) =>
            _viewer.GetComponent<Camera>().WorldToScreenPoint(rect.TransformPoint(new Vector2(rect.rect.center.x, Mathf.Lerp(rect.rect.yMin, rect.rect.yMax, up))));
    }
}

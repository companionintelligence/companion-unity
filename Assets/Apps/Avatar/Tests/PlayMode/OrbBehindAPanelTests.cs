using Companion.AI;
using Companion.AI.Avatar;
using Companion.Core.Tests.PlayMode;
using Companion.Core.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace Companion.Avatar.Tests.PlayMode
{
    /// <summary>
    /// The Green Orb stands 1.6 m away and the app's panels about 1 m, so a panel hides the part of the orb behind it. On a
    /// Quest 3 on 2026-12-30 the orb was painted over the first-run notice and over Settings. Drawn by the GPU, and skipped
    /// where there is none.
    /// </summary>
    public class OrbBehindAPanelTests
    {
        private static readonly Vector3 Eye = new Vector3(0f, 1.6f, 0f);

        [Test]
        public void APanel_HidesTheOrbBehindIt()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("no graphics device here (batch mode without graphics)");
            var host = new GameObject("Orb under test");
            Canvas panel = WorldUi.CreateCanvas("Panel under test", new Vector2(500f, 500f), null);
            try
            {
                host.transform.position = Eye + 1.6f * Vector3.forward;
                var orb = host.AddComponent<OrbAvatar>();
                orb.Configure(Shader.Find("Companion/Orb"), null);
                orb.EnsureBuilt();
                for (int i = 0; i < 120; i++) orb.Tick(new OrbInput { Status = OrbMood.Speaking, Speaking = true, Energy = 0.8f }, 1f / 60f);

                panel.transform.position = Eye + 1.0f * Vector3.forward;
                Image card = WorldUi.AddImage(panel.transform, "Card", Color.blue); // all of the canvas
                Canvas.ForceUpdateCanvases();

                Color hidden = MiddleOf(panel);
                card.enabled = false;
                Color orbAlone = MiddleOf(panel);
                Assert.Greater(orbAlone.g, 0.2f, "without the card the picture's middle shows the orb: " + orbAlone);
                Assert.Less(hidden.g, 0.02f, "with it, the card, which is blue and solid: " + hidden);
                Assert.Greater(hidden.b, 0.98f);
            }
            finally
            {
                Object.DestroyImmediate(panel.gameObject);
                Object.DestroyImmediate(host);
            }
        }

        private static Color MiddleOf(Canvas panel)
        {
            Texture2D picture = PanelPictures.RenderPanel(panel, Eye, 200, 200);
            Color middle = picture.GetPixel(100, 100);
            Object.DestroyImmediate(picture);
            return middle;
        }
    }
}

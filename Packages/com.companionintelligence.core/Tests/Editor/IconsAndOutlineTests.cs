using System.Collections.Generic;
using System.Linq;
using Companion.Core.Devices;
using Companion.Core.UI;
using Companion.Core.XR;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Core.Tests
{
    /// <summary>The kit's own icons and buttons, and the hand outline's shapes and shader, in edit mode.</summary>
    public class IconsAndOutlineTests
    {
        private GameObject _root;

        [SetUp]
        public void SetUp() => _root = new GameObject("UI under test");

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_root);

        private static float[] Coverage(UiIcon icon, int size = 24)
        {
            var values = new float[size * size];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
                values[y * size + x] = UiIcons.Coverage(UiIcons.Distance(icon, new Vector2((x + 0.5f) * 24f / size, (y + 0.5f) * 24f / size)));
            return values;
        }

        [Test]
        public void EveryIcon_IsAFilledShape_InsideMetasLiveArea()
        {
            foreach (UiIcon icon in UiIcons.All)
            {
                float[] cover = Coverage(icon, 48);
                float filled = cover.Sum() / cover.Length;
                Assert.Greater(filled, 0.06f, icon + " draws too little to read at 13 mm");
                Assert.Less(filled, 0.85f, icon + " is a solid block");
                // The 24-unit grid keeps a margin: nothing reaches the artboard's edge.
                for (int i = 0; i < 48; i++)
                {
                    Assert.Less(cover[i], 0.5f, icon + " touches the bottom edge");
                    Assert.Less(cover[47 * 48 + i], 0.5f, icon + " touches the top edge");
                    Assert.Less(cover[i * 48], 0.5f, icon + " touches the left edge");
                    Assert.Less(cover[i * 48 + 47], 0.5f, icon + " touches the right edge");
                }
            }
        }

        [Test]
        public void NoTwoIcons_LookAlike()
        {
            var shapes = UiIcons.All.ToDictionary(i => i, i => Coverage(i));
            foreach (UiIcon a in UiIcons.All)
            foreach (UiIcon b in UiIcons.All)
            {
                if (a >= b) continue;
                float differ = shapes[a].Zip(shapes[b], (x, y) => Mathf.Abs(x - y)).Sum() / shapes[a].Length;
                Assert.Greater(differ, 0.03f, a + " and " + b + " are nearly the same picture");
            }
        }

        [Test]
        public void TheAtlas_HoldsEveryIcon_AsAMipmappedSprite()
        {
            Texture2D atlas = UiIcons.Atlas;
            Assert.IsNotNull(atlas);
            Assert.Greater(atlas.mipmapCount, 1, "mipmaps keep small icons from shimmering");
            Assert.AreEqual(FilterMode.Trilinear, atlas.filterMode);
            var rects = new HashSet<Rect>();
            foreach (UiIcon icon in UiIcons.All)
            {
                Sprite sprite = UiIcons.Get(icon);
                Assert.IsNotNull(sprite, icon.ToString());
                Assert.AreSame(atlas, sprite.texture, "one texture: one batch per panel");
                Assert.AreEqual(UiIcons.Cell, sprite.rect.width);
                Assert.IsTrue(rects.Add(sprite.rect), icon + " shares a cell");
            }
            Assert.IsNull(UiIcons.Get(UiIcon.None));
            Assert.IsNotNull(UiIcons.RoundedRect);
            Assert.Greater(UiIcons.RoundedRect.border.x, 0f, "nine-sliced");
        }

        [TestCase("chair", UiIcon.Chair)]
        [TestCase("Couch", UiIcon.Sofa)]
        [TestCase("tv", UiIcon.Tv)]
        [TestCase("monitor", UiIcon.Tv)]
        [TestCase("window", UiIcon.Window)]
        [TestCase("other", UiIcon.Other)]
        [TestCase(" Vase ", UiIcon.Vase)]
        [TestCase("stool", UiIcon.Stool)]
        [TestCase("dresser", UiIcon.Dresser)]
        [TestCase("cabinet", UiIcon.Cabinet)]
        [TestCase("bookcase", UiIcon.Shelf)]
        [TestCase("wall art", UiIcon.Picture)]
        [TestCase("washer", UiIcon.Laundry)]
        [TestCase("dryer", UiIcon.Laundry)]
        [TestCase("camera", UiIcon.Keyframes)]
        [TestCase("trash can", UiIcon.Delete)]
        [TestCase("wall", UiIcon.Room)]
        [TestCase("hat stand", UiIcon.Tag)]
        [TestCase("", UiIcon.Tag)]
        [TestCase(null, UiIcon.Tag)]
        public void ALabel_GetsItsKindsIcon(string label, UiIcon expected)
        {
            Assert.AreEqual(expected, UiIcons.ForLabel(label));
        }

        [Test]
        public void EveryWordTheIconsKnow_DrawsSomethingOfItsOwn()
        {
            Assert.Greater(UiIcons.LabelWords.Count, 80);
            foreach (KeyValuePair<string, UiIcon> word in UiIcons.LabelWords)
            {
                Assert.AreEqual(word.Key.Trim().ToLowerInvariant(), word.Key, "\"" + word.Key + "\" is looked up trimmed and in lower case");
                Assert.AreNotEqual(UiIcon.Tag, word.Value, word.Key + " would show the plain tag anyway");
                Assert.IsTrue(UiIcons.All.Contains(word.Value), word.Key + " has no icon");
            }
        }

        [Test]
        public void TheAtlas_DrawsEachIcon_AsItsShapeSays()
        {
            // The atlas skips the blocks of a cell its shape is far from (UiIcons.Draw): every pixel is still the one the
            // shape's distance gives, edges and all.
            Texture2D atlas = UiIcons.Atlas;
            Color32[] pixels = atlas.GetPixels32();
            foreach (UiIcon icon in UiIcons.All)
            {
                Rect cell = UiIcons.Get(icon).rect;
                for (int y = 0; y < UiIcons.Cell; y += 3)
                for (int x = 0; x < UiIcons.Cell; x += 3)
                {
                    var p = new Vector2((x + 0.5f) * UiIcons.GridUnits / UiIcons.Cell, (y + 0.5f) * UiIcons.GridUnits / UiIcons.Cell);
                    int expected = Mathf.RoundToInt(UiIcons.Coverage(UiIcons.Distance(icon, p)) * 255f);
                    int drawn = pixels[((int)cell.y + y) * atlas.width + (int)cell.x + x].a;
                    Assert.AreEqual(expected, drawn, icon + " at (" + x + ", " + y + ")");
                }
            }
        }

        [Test]
        public void AnIconButton_CentresItsIconAndLabel_AndFollowsItsTone()
        {
            var camera = new GameObject("Camera", typeof(Camera)).GetComponent<Camera>();
            camera.transform.SetParent(_root.transform, false);
            var panel = WorldPanel.Create("Companion Scan", new Vector2(300f, 260f), DisplayKind.VideoPassthrough, camera, PanelStyle.Handheld);
            panel.transform.SetParent(_root.transform, false);
            Button button = WorldUi.AddButton(panel.Content, "Start", "Start scan", panel.Theme, 9, UiIcon.Record, ButtonTone.Primary, 13f, 6f);
            WorldUi.Stretch((RectTransform)button.transform, Vector2.zero, new Vector2(0f, 0f), Vector2.zero, new Vector2(84f, 30f));
            var icon = button.GetComponent<IconButton>();
            Assert.IsNotNull(icon);
            icon.Layout();
            Assert.AreEqual(UiIcon.Record, icon.IconId);
            Assert.AreSame(UiIcons.Get(UiIcon.Record), icon.Icon.sprite);
            Assert.AreEqual(13f, icon.Icon.rectTransform.rect.width, 1e-3f);
            Assert.AreEqual(panel.Theme.Accent, button.colors.normalColor, "a primary button has the accent fill");
            Assert.AreEqual(panel.Theme.PrimaryText, icon.Icon.color, "and dark ink");
            Assert.AreEqual(panel.Theme.PrimaryText, icon.Label.color);
            Assert.AreEqual(Image.Type.Sliced, icon.Background.type, "rounded corners");
            // The icon and the label sit side by side, centred together in the button.
            float left = icon.Icon.rectTransform.anchoredPosition.x;
            float right = icon.Label.rectTransform.anchoredPosition.x + icon.Label.rectTransform.rect.width;
            Assert.Greater(icon.Label.rectTransform.anchoredPosition.x, left + 13f, "the label is right of the icon");
            Assert.AreEqual(84f - right, left, 1.5f, "centred as a group");
            float before = left;
            icon.SetLabel("Connecting…");
            Assert.Less(icon.Icon.rectTransform.anchoredPosition.x, before, "a longer label moves the group out");
        }

        [Test]
        public void AnIconButton_SaysWhetherALabelStaysOnOneLine_AsItsLayoutDoes()
        {
            var camera = new GameObject("Camera", typeof(Camera)).GetComponent<Camera>();
            camera.transform.SetParent(_root.transform, false);
            var panel = WorldPanel.Create("Companion Scan", new Vector2(300f, 260f), DisplayKind.VideoPassthrough, camera, PanelStyle.Handheld);
            panel.transform.SetParent(_root.transform, false);
            Button button = WorldUi.AddButton(panel.Content, "Type", "bed", panel.Theme, 9, UiIcon.Tag, ButtonTone.Normal, 13f, 6f);
            WorldUi.Stretch((RectTransform)button.transform, Vector2.zero, Vector2.zero, Vector2.zero, new Vector2(60f, 26f));
            var icon = button.GetComponent<IconButton>();
            icon.Layout();
            Assert.IsTrue(icon.FitsOnOneLine("bed"));
            Assert.IsTrue(icon.FitsOnOneLine(""), "no text is no second line");
            Assert.IsFalse(icon.FitsOnOneLine("refrigerators and dishwashers"), "far too long for the button");
            // What it says is what Layout does with the label: one line (a size smaller if need be), or wrapped.
            foreach (string text in new[] { "bed", "lamp", "nightstand", "refrigerator", "air conditioner", "refrigerators and dishwashers" })
            {
                bool fits = icon.FitsOnOneLine(text);
                icon.SetLabel(text);
                Assert.AreEqual(fits, icon.Label.horizontalOverflow == HorizontalWrapMode.Overflow, "\"" + text + "\"");
            }
            Assert.AreEqual(HorizontalWrapMode.Wrap, icon.Label.horizontalOverflow, "the long label wraps");
            // The room is the button's as it is now: a wider one keeps more on one line.
            WorldUi.Stretch((RectTransform)button.transform, Vector2.zero, Vector2.zero, Vector2.zero, new Vector2(300f, 26f));
            Assert.IsTrue(icon.FitsOnOneLine("refrigerator"));
        }

        [Test]
        public void HandOutlineShader_IsInAResourcesFolder_AndCompiles()
        {
            Shader shader = Shader.Find(HandOutline.ShaderName);
            Assert.IsNotNull(shader, HandOutline.ShaderName + " must be findable: player builds include Resources shaders");
            Assert.AreEqual(shader, Resources.Load<Shader>("CompanionHandOutline"));
            // Without a graphics device (-nographics) no shader is "supported"; with one, this one must compile.
            if (SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.IsTrue(shader.isSupported, "the outline shader compiles for " + SystemInfo.graphicsDeviceType);
            Assert.AreEqual(1, shader.passCount, "one pass; the three materials set its render state");
        }

        [Test]
        public void HandOutlineGeometry_HasAShapeForEveryJointButThePalm()
        {
            CollectionAssert.DoesNotContain(HandOutlineGeometry.SphereJoints, HandJoints.Palm);
            Assert.AreEqual(HandJoints.Count - 1, HandOutlineGeometry.SphereJoints.Length);
            var boned = new HashSet<int>(HandOutlineGeometry.Bones);
            for (int i = 0; i < HandJoints.Count; i++)
                if (i != HandJoints.Palm) Assert.IsTrue(boned.Contains(i), "joint " + i + " is on no bone: its finger would show gaps");
            int[] indices = HandOutlineGeometry.HandIndices();
            Assert.AreEqual(0, indices.Length % 3);
            Assert.Less(indices.Max(), HandOutlineGeometry.HandVertexCount);
            Assert.Less(HandOutlineGeometry.HandVertexCount, 65535, "16-bit indices");
        }

        [Test]
        public void HandOutlineGeometry_WrapsEachJoint_AtItsRadius()
        {
            var joints = new Pose[HandJoints.Count];
            var radii = new float[HandJoints.Count];
            for (int i = 0; i < HandJoints.Count; i++)
            {
                joints[i] = new Pose(new Vector3(i * 0.01f, 1.2f, 0.4f + (i % 5) * 0.02f), Quaternion.identity);
                radii[i] = HandJoints.DefaultRadii[i];
            }
            var vertices = new Vector3[HandOutlineGeometry.HandVertexCount];
            var normals = new Vector3[HandOutlineGeometry.HandVertexCount];
            HandOutlineGeometry.WriteHand(joints, radii, vertices, normals);
            int tip = System.Array.IndexOf(HandOutlineGeometry.SphereJoints, HandJoints.IndexTip);
            for (int v = 0; v < HandOutlineGeometry.SphereVertices; v++)
            {
                Vector3 p = vertices[tip * HandOutlineGeometry.SphereVertices + v];
                Assert.AreEqual(radii[HandJoints.IndexTip], Vector3.Distance(p, joints[HandJoints.IndexTip].position), 1e-5f);
            }
            foreach (Vector3 n in normals) Assert.AreEqual(1f, n.magnitude, 1e-3f, "unit normals: the rim grows evenly");
            var bounds = new Bounds(vertices[0], Vector3.zero);
            foreach (Vector3 p in vertices) bounds.Encapsulate(p);
            foreach (Pose joint in joints) Assert.IsTrue(bounds.Contains(joint.position));
        }

        [Test]
        public void TheDefaultJointRadii_AreAnAdultsHand()
        {
            Assert.AreEqual(HandJoints.Count, HandJoints.DefaultRadii.Length);
            foreach (float r in HandJoints.DefaultRadii) Assert.That(r, Is.InRange(0.005f, 0.03f));
        }
    }
}

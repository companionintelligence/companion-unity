using Companion.Core.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Apps.Compass
{
    /// <summary>The north pointer on Home. An unaligned compass shows only the dial.</summary>
    internal sealed class BearingDial : MaskableGraphic
    {
        private int _bearing = -1;

        public static BearingDial Create(RectTransform parent)
        {
            var dial = new GameObject("Bearing dial", typeof(RectTransform), typeof(CanvasRenderer), typeof(BearingDial))
                .GetComponent<BearingDial>();
            dial.transform.SetParent(parent, false);
            WorldUi.Stretch(dial.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            dial.raycastTarget = false;
            return dial;
        }

        public void PointNorth(int angle)
        {
            _bearing = angle;
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            Rect rect = rectTransform.rect;
            float radius = Mathf.Min(rect.width, rect.height) * .5f;
            Vector2 centre = rect.center;
            Vector2 Point(float angle, float length)
            {
                float a = angle * Mathf.Deg2Rad;
                return centre + new Vector2(Mathf.Sin(a), Mathf.Cos(a)) * (length * radius);
            }
            void Triangle(Vector2 a, Vector2 b, Vector2 c, Color32 ink)
            {
                int i = mesh.currentVertCount;
                mesh.AddVert(a, ink, Vector2.zero);
                mesh.AddVert(b, ink, Vector2.zero);
                mesh.AddVert(c, ink, Vector2.zero);
                mesh.AddTriangle(i, i + 1, i + 2);
            }

            for (int i = 0; i < 32; ++i)
            {
                float a = i * 11.25f;
                Color ink = i % 8 == 0 ? UiTheme.Hex(0xf1fff7) : UiTheme.Hex(0x77b6b2);
                Triangle(Point(a - 3, 1), Point(a + 3, 1), Point(a, i % 8 == 0 ? .72f : .84f), ink);
            }
            if (_bearing < 0) return;
            float north = -_bearing;
            Vector2 left = Point(north - 90, .21f), right = Point(north + 90, .21f);
            Triangle(left, Point(north, .82f), right, UiTheme.Hex(0xff966c));
            Triangle(right, Point(north + 180, .70f), left, UiTheme.Hex(0x83f8d5));
        }
    }
}

using UnityEngine;
using UnityEngine.UI;

namespace Companion.Apps.Compass
{
    public enum CompassIconKind
    {
        Target,
        Sun,
        Pin,
        Refresh,
        Check,
        Back,
        Clear,
        North,
        East,
        South,
        West,
        Account,
        Crosshair,
    }

    /// <summary>Small vector icons drawn by uGUI, so the controls need no external sprite assets.</summary>
    [DisallowMultipleComponent]
    public sealed class CompassIconGraphic : MaskableGraphic
    {
        public CompassIconKind Kind { get; private set; } = CompassIconKind.Target;

        public void SetKind(CompassIconKind kind)
        {
            Kind = kind;
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            Rect rect = rectTransform.rect;
            float size = Mathf.Min(rect.width, rect.height);
            float stroke = Mathf.Max(1.6f, size * 0.075f);
            Vector2 c = rect.center;
            Vector2 up = Vector2.up;
            Vector2 right = Vector2.right;

            switch (Kind)
            {
                case CompassIconKind.Sun:
                    Circle(vh, c, size * 0.18f, stroke, 24);
                    foreach (Vector2 d in Directions8())
                        Line(vh, c + d * size * 0.28f, c + d * size * 0.43f, stroke);
                    break;
                case CompassIconKind.Pin:
                    Pin(vh, c, size, stroke);
                    break;
                case CompassIconKind.Refresh:
                    Arc(vh, c, size * 0.31f, 45f, 320f, stroke, 24);
                    ArrowHead(vh, c + Direction(320f) * size * 0.31f, Direction(320f), size * 0.18f, stroke);
                    break;
                case CompassIconKind.Check:
                    Line(vh, c + new Vector2(-0.34f, -0.02f) * size, c + new Vector2(-0.10f, -0.27f) * size, stroke);
                    Line(vh, c + new Vector2(-0.10f, -0.27f) * size, c + new Vector2(0.36f, 0.30f) * size, stroke);
                    break;
                case CompassIconKind.Back:
                    Arrow(vh, c, -right, size * 0.38f, stroke);
                    break;
                case CompassIconKind.Clear:
                    Line(vh, c + new Vector2(-0.28f, -0.28f) * size, c + new Vector2(0.28f, 0.28f) * size, stroke);
                    Line(vh, c + new Vector2(-0.28f, 0.28f) * size, c + new Vector2(0.28f, -0.28f) * size, stroke);
                    break;
                case CompassIconKind.North:
                    Arrow(vh, c, up, size * 0.39f, stroke);
                    break;
                case CompassIconKind.East:
                    Arrow(vh, c, right, size * 0.39f, stroke);
                    break;
                case CompassIconKind.South:
                    Arrow(vh, c, -up, size * 0.39f, stroke);
                    break;
                case CompassIconKind.West:
                    Arrow(vh, c, -right, size * 0.39f, stroke);
                    break;
                case CompassIconKind.Account:
                    Circle(vh, c + Vector2.up * size * 0.19f, size * 0.14f, stroke, 20);
                    Arc(vh, c + Vector2.down * size * 0.30f, size * 0.36f, 18f, 162f, stroke, 20);
                    break;
                case CompassIconKind.Crosshair:
                    Circle(vh, c, size * 0.12f, stroke, 20);
                    Line(vh, c + Vector2.up * size * 0.22f, c + Vector2.up * size * 0.42f, stroke);
                    Line(vh, c + Vector2.down * size * 0.22f, c + Vector2.down * size * 0.42f, stroke);
                    Line(vh, c + Vector2.left * size * 0.22f, c + Vector2.left * size * 0.42f, stroke);
                    Line(vh, c + Vector2.right * size * 0.22f, c + Vector2.right * size * 0.42f, stroke);
                    break;
                default:
                    Circle(vh, c, size * 0.36f, stroke, 28);
                    Circle(vh, c, size * 0.12f, stroke, 20);
                    Line(vh, c + new Vector2(0f, size * 0.10f), c + new Vector2(size * 0.38f, size * 0.40f), stroke);
                    ArrowHead(vh, c + new Vector2(size * 0.38f, size * 0.40f), new Vector2(0.72f, 0.69f), size * 0.19f, stroke);
                    break;
            }
        }

        private void Pin(VertexHelper vh, Vector2 c, float size, float stroke)
        {
            Vector2 top = c + Vector2.up * size * 0.29f;
            Vector2 left = c + new Vector2(-0.26f, 0.09f) * size;
            Vector2 right = c + new Vector2(0.26f, 0.09f) * size;
            Vector2 tip = c + Vector2.down * size * 0.40f;
            Arc(vh, c + Vector2.up * size * 0.09f, size * 0.26f, 0f, 180f, stroke, 18);
            Line(vh, left, tip, stroke);
            Line(vh, tip, right, stroke);
            Line(vh, left, top, stroke);
            Line(vh, top, right, stroke);
            Circle(vh, c + Vector2.up * size * 0.09f, size * 0.08f, stroke, 16);
        }

        private void Arrow(VertexHelper vh, Vector2 c, Vector2 direction, float length, float stroke)
        {
            Vector2 d = direction.normalized;
            Line(vh, c - d * length * 0.52f, c + d * length * 0.40f, stroke);
            ArrowHead(vh, c + d * length * 0.43f, d, length * 0.53f, stroke);
        }

        private void ArrowHead(VertexHelper vh, Vector2 tip, Vector2 direction, float length, float stroke)
        {
            Vector2 d = direction.normalized;
            Vector2 side = new Vector2(-d.y, d.x);
            Line(vh, tip, tip - d * length + side * length * 0.43f, stroke);
            Line(vh, tip, tip - d * length - side * length * 0.43f, stroke);
        }

        private void Circle(VertexHelper vh, Vector2 center, float radius, float stroke, int segments)
        {
            Arc(vh, center, radius, 0f, 360f, stroke, segments);
        }

        private void Arc(VertexHelper vh, Vector2 center, float radius, float startDeg, float endDeg, float stroke, int segments)
        {
            Vector2 previous = center + Direction(startDeg) * radius;
            for (int i = 1; i <= segments; i++)
            {
                float t = i / (float)segments;
                Vector2 next = center + Direction(Mathf.Lerp(startDeg, endDeg, t)) * radius;
                Line(vh, previous, next, stroke);
                previous = next;
            }
        }

        private void Line(VertexHelper vh, Vector2 a, Vector2 b, float width)
        {
            Vector2 delta = b - a;
            if (delta.sqrMagnitude < 0.0001f) return;
            Vector2 n = new Vector2(-delta.y, delta.x).normalized * (width * 0.5f);
            int index = vh.currentVertCount;
            AddVertex(vh, a + n);
            AddVertex(vh, b + n);
            AddVertex(vh, b - n);
            AddVertex(vh, a - n);
            vh.AddTriangle(index, index + 1, index + 2);
            vh.AddTriangle(index, index + 2, index + 3);
        }

        private void AddVertex(VertexHelper vh, Vector2 position)
        {
            UIVertex vertex = UIVertex.simpleVert;
            vertex.color = color;
            vertex.position = position;
            vh.AddVert(vertex);
        }

        private static Vector2 Direction(float degrees)
        {
            float radians = degrees * Mathf.Deg2Rad;
            return new Vector2(Mathf.Cos(radians), Mathf.Sin(radians));
        }

        private static Vector2[] Directions8() => new[]
        {
            Vector2.up, Vector2.down, Vector2.left, Vector2.right,
            new Vector2(1f, 1f).normalized, new Vector2(1f, -1f).normalized,
            new Vector2(-1f, 1f).normalized, new Vector2(-1f, -1f).normalized,
        };
    }
}

using Companion.Core.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Apps.Scan
{
    // Draw on the existing rounded images. No second canvas, hit targets, textures
    // or per-frame updates. The detail follows the button's normal press tint.
    [DisallowMultipleComponent]
    internal sealed class ScanSurface : BaseMeshEffect
    {
        private enum FinishKind { Panel, Key, Well }
        private FinishKind _kind;

        internal static void Inset(Image map) => Apply(map, FinishKind.Well);

        internal static void Finish(WorldPanel panel)
        {
            Apply(panel.Fill, FinishKind.Panel);
            foreach (var key in panel.GetComponentsInChildren<IconButton>(true))
                Apply(key.GetComponent<Image>(), FinishKind.Key);
        }

        private static void Apply(Image face, FinishKind kind)
        {
            if (face == null || face.type != Image.Type.Sliced || face.sprite != UiIcons.RoundedRect) return;
            var surface = face.gameObject.AddComponent<ScanSurface>();
            surface._kind = kind;
            face.SetVerticesDirty();
        }

        public override void ModifyMesh(VertexHelper mesh)
        {
            if (!IsActive() || mesh.currentVertCount == 0) return;
            var r = graphic.rectTransform.rect;
            if (r.width < 21 || r.height < 18) return;
            // The centre of the sliced sprite is solid white, also when packed.
            var inner = UnityEngine.Sprites.DataUtility.GetInnerUV(((Image)graphic).sprite);
            var uv = new Vector2((inner.x + inner.z) * .5f, (inner.y + inner.w) * .5f);
            Color32 Light(byte alpha) => new Color32(195, 247, 239, alpha);
            Color32 Shade(byte alpha) => new Color32(0, 12, 22, alpha);
            void Band(float x, float width, float y, float height, Color32 bottom, Color32 top, float slant = 0)
            {
                int v = mesh.currentVertCount;
                mesh.AddVert(new Vector3(x, y), bottom, uv);
                mesh.AddVert(new Vector3(x + slant, y + height), top, uv);
                mesh.AddVert(new Vector3(x + slant + width, y + height), top, uv);
                mesh.AddVert(new Vector3(x + width, y), bottom, uv);
                mesh.AddTriangle(v, v + 1, v + 2);
                mesh.AddTriangle(v + 2, v + 3, v);
            }

            float x = r.xMin, w = r.width, top = r.yMax, bottom = r.yMin;
            if (_kind == FinishKind.Panel)
            {
                Band(x + w * .06f, w * .25f, bottom, r.height, new Color32(99,164,178,1), new Color32(116,172,188,11), w * .28f);
                Band(x + w * .59f, w * .09f, bottom, r.height, new Color32(78,156,176,6), Light(0), w * .28f);
                Band(x + 11, w - 22, top - 1, .6f, Light(38), Light(92));
                Band(x + w * .39f, w * .22f, bottom + 3.5f, .9f, Light(60), Light(92));
            }
            else
            {
                bool key = _kind == FinishKind.Key;
                Band(x + 2, w - 4, top - 8, 6, key ? Light(0) : Shade(0), key ? Light(20) : Shade(80));
                Band(x + 6, w - 12, top - 1, .8f, key ? Light(40) : Shade(85), key ? Light(116) : Shade(125));
                Band(x + 2, w - 4, bottom + 2, key ? 4 : 13, key ? Shade(34) : Light(21), key ? Shade(0) : Light(0));
                Band(x + 6, w - 12, bottom, .9f, key ? Shade(100) : Light(92), key ? Shade(50) : Light(38));
            }
        }
    }
}

using System;
using System.Collections.Generic;
using UnityEngine;

namespace Companion.Core.UI
{
    /// <summary>The icons the kit draws itself (<see cref="UiIcons"/>).</summary>
    public enum UiIcon
    {
        None = 0,
        // Actions
        Record,
        Stop,
        TagAdd,
        Detect,
        Room,
        Settings,
        Withdraw,
        Check,
        Close,
        Keyboard,
        Reset,
        Back,
        Swap,
        Delete,
        Confirm,
        // Status
        Server,
        Keyframes,
        Tagging,
        Upload,
        App,
        // Things in a room (the tag page's quick list)
        Chair,
        Table,
        Sofa,
        Bed,
        Lamp,
        Tv,
        Shelf,
        Desk,
        Plant,
        Door,
        Window,
        Other,
        Tag,
        // The Companion Account (added at the end: an icon's number is its cell in the atlas)
        Account,
        SignOut,
    }

    /// <summary>
    /// Icons drawn in code, so the kit carries no image assets (as <see cref="UiSounds"/> carries no sound files). Each icon
    /// is a filled shape on Meta's icon grid (24 units with a 2 unit margin, angles in 45 degree steps; Meta asks for
    /// filled icons in immersive apps), written as a signed distance function and rasterised once, at first use, into one
    /// mipmapped atlas: 96 pixels per icon, 4 per grid unit, with a one pixel smooth edge. Mipmaps keep a 13 mm icon from
    /// shimmering at half a metre, and one texture lets every icon on a panel draw in the same batch.
    /// <para><see cref="RoundedRect"/> is a white rounded square for nine-sliced buttons, panels and badges.</para>
    /// </summary>
    public static class UiIcons
    {
        /// <summary>Pixels per icon in the atlas.</summary>
        public const int Cell = 96;
        /// <summary>The design grid: an icon is drawn on a square of this many units.</summary>
        public const float GridUnits = 24f;
        private const int Columns = 8;

        /// <summary>The radius of <see cref="RoundedRect"/>'s corners, in its texture's pixels.</summary>
        public const float RoundedRadiusPixels = 32f;
        private const int RoundedSize = 72;
        private const int RoundedBorder = 34;

        private static Texture2D s_atlas;
        private static Sprite[] s_sprites;
        private static Sprite s_rounded;

        /// <summary>Every icon, in enum order (not <see cref="UiIcon.None"/>).</summary>
        public static IReadOnlyList<UiIcon> All { get; } = Array.AsReadOnly(BuildList());

        private static UiIcon[] BuildList()
        {
            var values = (UiIcon[])Enum.GetValues(typeof(UiIcon));
            var list = new List<UiIcon>(values.Length);
            foreach (UiIcon icon in values)
                if (icon != UiIcon.None) list.Add(icon);
            return list.ToArray();
        }

        /// <summary>The icon's sprite, or null for <see cref="UiIcon.None"/>.</summary>
        public static Sprite Get(UiIcon icon)
        {
            if (icon == UiIcon.None) return null;
            EnsureAtlas();
            int index = (int)icon;
            return index >= 0 && index < s_sprites.Length ? s_sprites[index] : null;
        }

        /// <summary>The texture every icon sprite is a part of.</summary>
        public static Texture2D Atlas
        {
            get
            {
                EnsureAtlas();
                return s_atlas;
            }
        }

        /// <summary>
        /// A white rounded square (corner radius <see cref="RoundedRadiusPixels"/> pixels) with borders for nine-slicing:
        /// set an Image to Sliced and its <c>pixelsPerUnitMultiplier</c> to <see cref="SliceMultiplier"/> of the radius.
        /// </summary>
        public static Sprite RoundedRect
        {
            get
            {
                if (s_rounded == null) BuildRounded();
                return s_rounded;
            }
        }

        /// <summary>The <c>pixelsPerUnitMultiplier</c> that gives <see cref="RoundedRect"/> corners of <paramref name="radius"/> canvas units.</summary>
        public static float SliceMultiplier(float radius) => RoundedRadiusPixels / Mathf.Max(0.01f, radius);

        /// <summary>The icon for an object's label: the tag page's quick list, a few common synonyms, else a plain tag.</summary>
        public static UiIcon ForLabel(string label)
        {
            switch ((label ?? "").Trim().ToLowerInvariant())
            {
                case "chair":
                case "armchair":
                case "stool":
                case "seat":
                    return UiIcon.Chair;
                case "table":
                case "coffee table":
                case "dining table":
                case "side table":
                    return UiIcon.Table;
                case "sofa":
                case "couch":
                    return UiIcon.Sofa;
                case "bed":
                    return UiIcon.Bed;
                case "lamp":
                case "light":
                case "chandelier":
                    return UiIcon.Lamp;
                case "tv":
                case "television":
                case "screen":
                case "monitor":
                    return UiIcon.Tv;
                case "shelf":
                case "shelves":
                case "bookshelf":
                case "cabinet":
                case "storage":
                    return UiIcon.Shelf;
                case "desk":
                    return UiIcon.Desk;
                case "plant":
                case "flower":
                    return UiIcon.Plant;
                case "door":
                    return UiIcon.Door;
                case "window":
                    return UiIcon.Window;
                case "other":
                    return UiIcon.Other;
                default:
                    return UiIcon.Tag;
            }
        }

        /// <summary>
        /// How much of a pixel the shape covers, from its signed distance in grid units (negative inside): a one pixel ramp
        /// at the atlas's resolution.
        /// </summary>
        public static float Coverage(float distanceUnits) => Mathf.Clamp01(0.5f - distanceUnits * (Cell / GridUnits));

        private static void EnsureAtlas()
        {
            if (s_atlas != null && s_sprites != null) return;
            int count = All.Count + 1; // cell 0 stays empty for None
            int rows = (count + Columns - 1) / Columns;
            var texture = new Texture2D(Columns * Cell, rows * Cell, TextureFormat.RGBA32, true, false)
            {
                name = "Companion UI icons",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 2,
                hideFlags = HideFlags.DontSave,
            };
            var pixels = new Color32[texture.width * texture.height];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = new Color32(255, 255, 255, 0);
            var sprites = new Sprite[count];
            foreach (UiIcon icon in All)
            {
                int index = (int)icon;
                int cx = index % Columns, cy = index / Columns;
                Draw(icon, pixels, texture.width, cx * Cell, cy * Cell);
                Sprite sprite = Sprite.Create(texture, new Rect(cx * Cell, cy * Cell, Cell, Cell), new Vector2(0.5f, 0.5f), 100f, 0,
                                              SpriteMeshType.FullRect);
                sprite.name = "Icon " + icon;
                sprite.hideFlags = HideFlags.DontSave;
                sprites[index] = sprite;
            }
            texture.SetPixels32(pixels);
            texture.Apply(true, false);
            s_atlas = texture;
            s_sprites = sprites;
        }

        private static void Draw(UiIcon icon, Color32[] pixels, int stride, int x0, int y0)
        {
            float unitsPerPixel = GridUnits / Cell;
            for (int y = 0; y < Cell; y++)
            {
                for (int x = 0; x < Cell; x++)
                {
                    var p = new Vector2((x + 0.5f) * unitsPerPixel, (y + 0.5f) * unitsPerPixel);
                    float a = Coverage(Distance(icon, p));
                    if (a <= 0f) continue;
                    pixels[(y0 + y) * stride + x0 + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(a * 255f));
                }
            }
        }

        private static void BuildRounded()
        {
            var texture = new Texture2D(RoundedSize, RoundedSize, TextureFormat.RGBA32, false, false)
            {
                name = "Companion rounded rect",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontSave,
            };
            var pixels = new Color32[RoundedSize * RoundedSize];
            float half = RoundedSize * 0.5f;
            for (int y = 0; y < RoundedSize; y++)
            {
                for (int x = 0; x < RoundedSize; x++)
                {
                    var p = new Vector2(x + 0.5f, y + 0.5f);
                    float d = Box(p, half, half, half - 1f, half - 1f, RoundedRadiusPixels);
                    float a = Mathf.Clamp01(0.5f - d);
                    pixels[y * RoundedSize + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(a * 255f));
                }
            }
            texture.SetPixels32(pixels);
            texture.Apply(false, false);
            s_rounded = Sprite.Create(texture, new Rect(0, 0, RoundedSize, RoundedSize), new Vector2(0.5f, 0.5f), 100f, 0,
                                      SpriteMeshType.FullRect, new Vector4(RoundedBorder, RoundedBorder, RoundedBorder, RoundedBorder));
            s_rounded.name = "Rounded rect";
            s_rounded.hideFlags = HideFlags.DontSave;
        }

        // ── The shapes ───────────────────────────────────────────────────────────────────────────────────────────────
        // Grid units, origin at the lower left, y up. Negative inside. min is a union, max(a, -b) cuts b out of a.

        private static readonly float[] PinTip = { 6.2f, 10.6f, 17.8f, 10.6f, 12f, 2f };
        private static readonly float[] Cube = { 12f, 22f, 20.66f, 17f, 20.66f, 7f, 12f, 2f, 3.34f, 7f, 3.34f, 17f };
        private static readonly float[] SmallCube = { 12f, 17f, 16.33f, 14.5f, 16.33f, 9.5f, 12f, 7f, 7.67f, 9.5f, 7.67f, 14.5f };
        private static readonly float[] CornerA = { 3f, 8.5f, 3f, 3f, 8.5f, 3f };
        private static readonly float[] CornerB = { 15.5f, 3f, 21f, 3f, 21f, 8.5f };
        private static readonly float[] CornerC = { 21f, 15.5f, 21f, 21f, 15.5f, 21f };
        private static readonly float[] CornerD = { 8.5f, 21f, 3f, 21f, 3f, 15.5f };
        private static readonly float[] CheckMark = { 4.5f, 12.5f, 9.5f, 7.5f, 19.5f, 17.5f };
        private static readonly float[] SmallCheck = { 6.8f, 12.3f, 10.4f, 8.7f, 17.4f, 15.7f };
        private static readonly float[] BackHead = { 12.5f, 18.5f, 6f, 12f, 12.5f, 5.5f };
        private static readonly float[] SwapTop = { 14.5f, 20f, 18.5f, 16f, 14.5f, 12f };
        private static readonly float[] SwapBottom = { 9.5f, 12f, 5.5f, 8f, 9.5f, 4f };
        private static readonly float[] ResetHead = { 3.8f, 17f, 9.5f, 21.6f, 9.5f, 12.4f };
        private static readonly float[] TrashBody = { 5.8f, 16.6f, 18.2f, 16.6f, 17f, 3f, 7f, 3f };
        private static readonly float[] UploadHead = { 9f, 11f, 12f, 14f, 15f, 11f };
        private static readonly float[] BigStar = { 11f, 21f, 13.2f, 13.2f, 21f, 11f, 13.2f, 8.8f, 11f, 1f, 8.8f, 8.8f, 1f, 11f, 8.8f, 13.2f };
        private static readonly float[] SmallStar = { 19f, 23f, 19.9f, 19.9f, 23f, 19f, 19.9f, 18.1f, 19f, 15f, 18.1f, 18.1f, 15f, 19f, 18.1f, 19.9f };
        private static readonly float[] LampShade = { 6.5f, 12.5f, 17.5f, 12.5f, 14.6f, 21f, 9.4f, 21f };
        private static readonly float[] PlantPot = { 7.3f, 9.2f, 16.7f, 9.2f, 15f, 2.2f, 9f, 2.2f };
        private static readonly float[] TagShape = { 2.5f, 12f, 8.5f, 18.5f, 21f, 18.5f, 21f, 5.5f, 8.5f, 5.5f };
        private static readonly float[] SignOutFrame = { 11f, 4f, 4.5f, 4f, 4.5f, 20f, 11f, 20f };
        private static readonly float[] SignOutHead = { 15f, 16.2f, 19.4f, 12f, 15f, 7.8f };
        private static readonly float[] GearCos = Angles(true);
        private static readonly float[] GearSin = Angles(false);

        private static float[] Angles(bool cos)
        {
            var values = new float[8];
            for (int k = 0; k < 8; k++) values[k] = cos ? Mathf.Cos(k * Mathf.PI / 4f) : Mathf.Sin(k * Mathf.PI / 4f);
            return values;
        }

        /// <summary>The icon's signed distance at <paramref name="p"/> (grid units; negative inside).</summary>
        public static float Distance(UiIcon icon, Vector2 p)
        {
            switch (icon)
            {
                case UiIcon.Record:
                    return Mathf.Min(Circle(p, 12f, 12f, 6.2f), Ring(p, 12f, 12f, 9.6f, 2f));
                case UiIcon.Stop:
                    return Box(p, 12f, 12f, 7f, 7f, 2f);
                case UiIcon.TagAdd:
                {
                    float pin = Mathf.Min(Circle(p, 12f, 14.5f, 7f), Polygon(p, PinTip));
                    float plus = Mathf.Min(Segment(p, 8.6f, 14.5f, 15.4f, 14.5f, 2.2f), Segment(p, 12f, 11.1f, 12f, 17.9f, 2.2f));
                    return Mathf.Max(pin, -plus);
                }
                case UiIcon.Detect:
                    return Mathf.Min(Corners(p, 2.2f), Circle(p, 12f, 12f, 4f));
                case UiIcon.Room:
                    return Mathf.Max(Polygon(p, Cube), -CubeEdges(p, 12f, 12f, 10f, 1.5f));
                case UiIcon.Settings:
                {
                    float gear = Circle(p, 12f, 12f, 7.3f);
                    for (int k = 0; k < 8; k++)
                        gear = Mathf.Min(gear, RotatedBox(p, 12f + 8.4f * GearCos[k], 12f + 8.4f * GearSin[k], 1.9f, 1.75f, 0.5f, GearCos[k], GearSin[k]));
                    return Mathf.Max(gear, -Circle(p, 12f, 12f, 3.1f));
                }
                case UiIcon.Withdraw:
                {
                    float x = Mathf.Min(Segment(p, 9.3f, 7.9f, 14.7f, 13.3f, 2f), Segment(p, 9.3f, 13.3f, 14.7f, 7.9f, 2f));
                    return Mathf.Max(Cloud(p), -x);
                }
                case UiIcon.Check:
                    return Polyline(p, CheckMark, 2.6f);
                case UiIcon.Close:
                    return Mathf.Min(Segment(p, 6f, 6f, 18f, 18f, 2.6f), Segment(p, 6f, 18f, 18f, 6f, 2.6f));
                case UiIcon.Keyboard:
                    return Mathf.Max(Box(p, 12f, 12f, 10f, 6.6f, 1.6f), -KeyboardKeys(p));
                case UiIcon.Reset:
                {
                    float path = Mathf.Min(Segment(p, 6.5f, 6f, 13.5f, 6f, 2.4f), Arc(p, 13.5f, 11.5f, 5.5f, -90f, 90f, 2.4f));
                    path = Mathf.Min(path, Segment(p, 13.5f, 17f, 8.5f, 17f, 2.4f));
                    return Mathf.Min(path, Polygon(p, ResetHead));
                }
                case UiIcon.Back:
                    return Mathf.Min(Segment(p, 19.5f, 12f, 6.5f, 12f, 2.6f), Polyline(p, BackHead, 2.6f));
                case UiIcon.Swap:
                {
                    float top = Mathf.Min(Segment(p, 4f, 16f, 18f, 16f, 2.2f), Polyline(p, SwapTop, 2.2f));
                    float bottom = Mathf.Min(Segment(p, 20f, 8f, 6f, 8f, 2.2f), Polyline(p, SwapBottom, 2.2f));
                    return Mathf.Min(top, bottom);
                }
                case UiIcon.Delete:
                {
                    float can = Mathf.Min(Box(p, 12f, 18.3f, 8.2f, 1.15f, 0.6f), Box(p, 12f, 20.3f, 2.6f, 1.3f, 0.7f));
                    can = Mathf.Min(can, Polygon(p, TrashBody));
                    float slots = Mathf.Min(Box(p, 9.9f, 9.6f, 0.8f, 4.3f, 0.8f), Box(p, 14.1f, 9.6f, 0.8f, 4.3f, 0.8f));
                    return Mathf.Max(can, -slots);
                }
                case UiIcon.Confirm:
                    return Mathf.Max(Circle(p, 12f, 12f, 10f), -Polyline(p, SmallCheck, 2.4f));
                case UiIcon.Server:
                {
                    float racks = Mathf.Min(Box(p, 12f, 16.5f, 9.5f, 4f, 1.6f), Box(p, 12f, 7.5f, 9.5f, 4f, 1.6f));
                    float lights = Mathf.Min(Circle(p, 7f, 16.5f, 1.3f), Circle(p, 7f, 7.5f, 1.3f));
                    return Mathf.Max(racks, -lights);
                }
                case UiIcon.Keyframes:
                {
                    float body = Mathf.Min(Box(p, 12f, 10.5f, 10f, 6.8f, 2f), Box(p, 12f, 18.2f, 3.6f, 1.6f, 0.8f));
                    return Mathf.Min(Mathf.Max(body, -Circle(p, 12f, 10.5f, 4.4f)), Circle(p, 12f, 10.5f, 2.6f));
                }
                case UiIcon.Tagging:
                    return Mathf.Min(Polygon(p, BigStar), Polygon(p, SmallStar));
                case UiIcon.Upload:
                {
                    float arrow = Mathf.Min(Segment(p, 12f, 6.5f, 12f, 13.5f, 2f), Polyline(p, UploadHead, 2f));
                    return Mathf.Max(Cloud(p), -arrow);
                }
                case UiIcon.App:
                    return Mathf.Min(Corners(p, 2f), Mathf.Max(Polygon(p, SmallCube), -CubeEdges(p, 12f, 12f, 5f, 1.1f)));
                case UiIcon.Chair:
                {
                    float chair = Mathf.Min(Box(p, 7.8f, 15f, 1.5f, 6.5f, 0.9f), Box(p, 12.3f, 10.2f, 5.8f, 1.4f, 0.7f));
                    return Mathf.Min(chair, Mathf.Min(Box(p, 16.8f, 5.4f, 1.1f, 3.8f, 0.5f), Box(p, 7.8f, 5.4f, 1.1f, 3.8f, 0.5f)));
                }
                case UiIcon.Table:
                    return Mathf.Min(Box(p, 12f, 15.3f, 10f, 1.5f, 0.8f), Mathf.Min(Box(p, 5.2f, 8.2f, 1.2f, 6f, 0.6f), Box(p, 18.8f, 8.2f, 1.2f, 6f, 0.6f)));
                case UiIcon.Sofa:
                {
                    float sofa = Mathf.Min(Box(p, 12f, 14.2f, 7f, 3.8f, 1.8f), Box(p, 12f, 8.9f, 9f, 2.4f, 1.1f));
                    sofa = Mathf.Min(sofa, Mathf.Min(Box(p, 3.6f, 10.5f, 1.9f, 4.6f, 1.6f), Box(p, 20.4f, 10.5f, 1.9f, 4.6f, 1.6f)));
                    sofa = Mathf.Min(sofa, Mathf.Min(Box(p, 5f, 4.6f, 1f, 1.4f, 0.4f), Box(p, 19f, 4.6f, 1f, 1.4f, 0.4f)));
                    return Mathf.Max(sofa, -Box(p, 12f, 11.55f, 6.6f, 0.45f, 0.2f));
                }
                case UiIcon.Bed:
                {
                    float bed = Mathf.Min(Box(p, 3.6f, 11.5f, 1.5f, 7.5f, 0.8f), Box(p, 13f, 9.8f, 9.2f, 2.6f, 1f));
                    return Mathf.Min(bed, Mathf.Min(Box(p, 8f, 14.4f, 2.9f, 1.5f, 1f), Box(p, 20.6f, 5.3f, 1f, 2f, 0.4f)));
                }
                case UiIcon.Lamp:
                    return Mathf.Min(Polygon(p, LampShade), Mathf.Min(Box(p, 12f, 7.8f, 0.9f, 4.8f, 0.4f), Box(p, 12f, 3.2f, 5f, 1.2f, 0.8f)));
                case UiIcon.Tv:
                    return Mathf.Min(Box(p, 12f, 13f, 10.2f, 7f, 1.4f), Mathf.Min(Box(p, 12f, 3.6f, 4.6f, 0.9f, 0.45f), Box(p, 12f, 5.2f, 0.9f, 1.2f, 0.3f)));
                case UiIcon.Shelf:
                {
                    float shelf = Mathf.Min(Ring(Box(p, 12f, 12f, 8f, 9.7f, 0.6f), 2f), Segment(p, 4f, 12.3f, 20f, 12.3f, 1.8f));
                    float books = Mathf.Min(Box(p, 8f, 16.3f, 0.95f, 2.8f, 0.3f), Box(p, 10.6f, 16f, 0.95f, 2.5f, 0.3f));
                    books = Mathf.Min(books, Mathf.Min(Box(p, 13.2f, 16.5f, 0.95f, 3f, 0.3f), Box(p, 9.6f, 7.6f, 3.2f, 2.6f, 0.4f)));
                    return Mathf.Min(shelf, Mathf.Min(books, Box(p, 16f, 7.9f, 0.95f, 2.9f, 0.3f)));
                }
                case UiIcon.Desk:
                {
                    float desk = Mathf.Min(Box(p, 12f, 15.6f, 10.2f, 1.3f, 0.7f), Box(p, 3.6f, 8.4f, 1.1f, 6f, 0.5f));
                    float drawers = Mathf.Max(Box(p, 16.6f, 8.5f, 4.6f, 5.9f, 0.6f),
                                              -Mathf.Min(Box(p, 16.6f, 11.2f, 1.8f, 0.5f, 0.25f), Box(p, 16.6f, 6.4f, 1.8f, 0.5f, 0.25f)));
                    return Mathf.Min(desk, drawers);
                }
                case UiIcon.Plant:
                {
                    float pot = Mathf.Min(Polygon(p, PlantPot), Box(p, 12f, 9.6f, 5.4f, 1f, 0.4f));
                    float leaves = Mathf.Min(Ellipse(p, 8.4f, 15.4f, 4.2f, 1.9f, 145f), Ellipse(p, 15.6f, 15.4f, 4.2f, 1.9f, 35f));
                    leaves = Mathf.Min(leaves, Ellipse(p, 12f, 18.6f, 4f, 1.9f, 90f));
                    return Mathf.Min(Mathf.Min(pot, Segment(p, 12f, 10.6f, 12f, 15.5f, 1.4f)), leaves);
                }
                case UiIcon.Door:
                    return Mathf.Max(Box(p, 12f, 12f, 6.6f, 10f, 0.8f), -Circle(p, 15.6f, 11.6f, 1.3f));
                case UiIcon.Window:
                {
                    float panes = Mathf.Min(Box(p, 8f, 8f, 3f, 3f, 0.4f), Box(p, 16f, 8f, 3f, 3f, 0.4f));
                    panes = Mathf.Min(panes, Mathf.Min(Box(p, 8f, 16f, 3f, 3f, 0.4f), Box(p, 16f, 16f, 3f, 3f, 0.4f)));
                    return Mathf.Max(Box(p, 12f, 12f, 9f, 9f, 1f), -panes);
                }
                case UiIcon.Other:
                    return Mathf.Min(Circle(p, 6f, 12f, 2.2f), Mathf.Min(Circle(p, 12f, 12f, 2.2f), Circle(p, 18f, 12f, 2.2f)));
                case UiIcon.Tag:
                    return Mathf.Max(Polygon(p, TagShape), -Circle(p, 8.4f, 12f, 1.7f));
                case UiIcon.Account:
                    // A person: a head over the dome of the shoulders, a unit apart.
                    return Mathf.Min(Circle(p, 12f, 15.6f, 4.3f), Mathf.Max(Circle(p, 12f, 2.5f, 7.8f), 2.5f - p.y));
                case UiIcon.SignOut:
                {
                    // An arrow leaving a door frame.
                    float arrow = Mathf.Min(Segment(p, 9.5f, 12f, 19f, 12f, 2.4f), Polyline(p, SignOutHead, 2.4f));
                    return Mathf.Min(Polyline(p, SignOutFrame, 2.4f), arrow);
                }
                default:
                    return float.MaxValue;
            }
        }

        private static float Cloud(Vector2 p)
        {
            float cloud = Mathf.Min(Circle(p, 9f, 12f, 4.5f), Circle(p, 14.5f, 13.5f, 5.5f));
            return Mathf.Min(cloud, Box(p, 12f, 9f, 8.5f, 3.5f, 3.5f));
        }

        private static float Corners(Vector2 p, float width) =>
            Mathf.Min(Mathf.Min(Polyline(p, CornerA, width), Polyline(p, CornerB, width)),
                      Mathf.Min(Polyline(p, CornerC, width), Polyline(p, CornerD, width)));

        /// <summary>A cube's three visible edges from its centre, the gaps between its faces.</summary>
        private static float CubeEdges(Vector2 p, float cx, float cy, float r, float width)
        {
            float down = Segment(p, cx, cy, cx, cy - r, width);
            float left = Segment(p, cx, cy, cx - r * 0.866f, cy + r * 0.5f, width);
            float right = Segment(p, cx, cy, cx + r * 0.866f, cy + r * 0.5f, width);
            return Mathf.Min(down, Mathf.Min(left, right));
        }

        private static float KeyboardKeys(Vector2 p)
        {
            float keys = Box(p, 12f, 8.3f, 4.6f, 0.95f, 0.5f);
            for (int i = 0; i < 5; i++)
            {
                float x = 5.6f + 3.2f * i;
                keys = Mathf.Min(keys, Mathf.Min(Box(p, x, 15.3f, 1.05f, 1.05f, 0.3f), Box(p, x, 12.1f, 1.05f, 1.05f, 0.3f)));
            }
            return keys;
        }

        // ── Distance functions ───────────────────────────────────────────────────────────────────────────────────────

        private static float Circle(Vector2 p, float cx, float cy, float r)
        {
            float dx = p.x - cx, dy = p.y - cy;
            return Mathf.Sqrt(dx * dx + dy * dy) - r;
        }

        private static float Ring(Vector2 p, float cx, float cy, float r, float width) => Mathf.Abs(Circle(p, cx, cy, r)) - width * 0.5f;

        /// <summary>An outline of <paramref name="width"/> along a shape's edge.</summary>
        private static float Ring(float distance, float width) => Mathf.Abs(distance) - width * 0.5f;

        /// <summary>A stroke from a to b with round ends.</summary>
        private static float Segment(Vector2 p, float ax, float ay, float bx, float by, float width)
        {
            float pax = p.x - ax, pay = p.y - ay, bax = bx - ax, bay = by - ay;
            float h = Mathf.Clamp01((pax * bax + pay * bay) / (bax * bax + bay * bay));
            float dx = pax - bax * h, dy = pay - bay * h;
            return Mathf.Sqrt(dx * dx + dy * dy) - width * 0.5f;
        }

        private static float Polyline(Vector2 p, float[] xy, float width)
        {
            float d = float.MaxValue;
            for (int i = 0; i + 3 < xy.Length; i += 2) d = Mathf.Min(d, Segment(p, xy[i], xy[i + 1], xy[i + 2], xy[i + 3], width));
            return d;
        }

        /// <summary>A rounded box centred at (cx, cy) with half sizes hx, hy and corner radius r.</summary>
        internal static float Box(Vector2 p, float cx, float cy, float hx, float hy, float r)
        {
            float qx = Mathf.Abs(p.x - cx) - hx + r, qy = Mathf.Abs(p.y - cy) - hy + r;
            float ox = Mathf.Max(qx, 0f), oy = Mathf.Max(qy, 0f);
            return Mathf.Sqrt(ox * ox + oy * oy) + Mathf.Min(Mathf.Max(qx, qy), 0f) - r;
        }

        /// <summary>A box turned so its x half size runs along (cos, sin).</summary>
        private static float RotatedBox(Vector2 p, float cx, float cy, float hx, float hy, float r, float cos, float sin)
        {
            float dx = p.x - cx, dy = p.y - cy;
            var q = new Vector2(cos * dx + sin * dy, -sin * dx + cos * dy);
            return Box(q, 0f, 0f, hx, hy, r);
        }

        /// <summary>An ellipse (radii rx along its axis, ry across it), its axis turned <paramref name="degrees"/> from +x. Close to a true distance near the edge.</summary>
        private static float Ellipse(Vector2 p, float cx, float cy, float rx, float ry, float degrees)
        {
            float a = degrees * Mathf.Deg2Rad, cos = Mathf.Cos(a), sin = Mathf.Sin(a);
            float dx = p.x - cx, dy = p.y - cy;
            float u = (cos * dx + sin * dy) / rx, v = (-sin * dx + cos * dy) / ry;
            return (Mathf.Sqrt(u * u + v * v) - 1f) * Mathf.Min(rx, ry);
        }

        /// <summary>A stroke along a circle from <paramref name="fromDegrees"/> to <paramref name="toDegrees"/> (anticlockwise), with round ends.</summary>
        private static float Arc(Vector2 p, float cx, float cy, float r, float fromDegrees, float toDegrees, float width)
        {
            float angle = Mathf.Atan2(p.y - cy, p.x - cx) * Mathf.Rad2Deg;
            float span = Mathf.Repeat(toDegrees - fromDegrees, 360f);
            if (Mathf.Repeat(angle - fromDegrees, 360f) <= span) return Ring(p, cx, cy, r, width);
            float a0 = fromDegrees * Mathf.Deg2Rad, a1 = toDegrees * Mathf.Deg2Rad;
            float d0 = Circle(p, cx + r * Mathf.Cos(a0), cy + r * Mathf.Sin(a0), 0f);
            float d1 = Circle(p, cx + r * Mathf.Cos(a1), cy + r * Mathf.Sin(a1), 0f);
            return Mathf.Min(d0, d1) - width * 0.5f;
        }

        /// <summary>A filled polygon (x, y pairs, either winding).</summary>
        private static float Polygon(Vector2 p, float[] xy)
        {
            int n = xy.Length / 2;
            float d = float.MaxValue;
            float sign = 1f;
            for (int i = 0, j = n - 1; i < n; j = i, i++)
            {
                float vix = xy[2 * i], viy = xy[2 * i + 1], vjx = xy[2 * j], vjy = xy[2 * j + 1];
                float ex = vjx - vix, ey = vjy - viy, wx = p.x - vix, wy = p.y - viy;
                float h = Mathf.Clamp01((wx * ex + wy * ey) / (ex * ex + ey * ey));
                float bx = wx - ex * h, by = wy - ey * h;
                d = Mathf.Min(d, bx * bx + by * by);
                bool c1 = p.y >= viy, c2 = p.y < vjy, c3 = ex * wy > ey * wx;
                if ((c1 && c2 && c3) || (!c1 && !c2 && !c3)) sign = -sign;
            }
            return sign * Mathf.Sqrt(d);
        }
    }
}

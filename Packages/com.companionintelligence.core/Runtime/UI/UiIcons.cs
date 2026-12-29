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
        // The types the tag page offers (TagGroups), by group, where the ones above do not draw them already
        Fireplace,
        Stairs,
        Sink,
        Cabinet,
        Counter,
        Toilet,
        Bathtub,
        Shower,
        Radiator,
        Dresser,
        Wardrobe,
        Nightstand,
        Stool,
        Bench,
        Ottoman,
        Vase,
        Picture,
        Rug,
        Clock,
        Mirror,
        Pillow,
        Curtain,
        Candle,
        Tree,
        Bush,
        Laptop,
        Mouse,
        Phone,
        Tablet,
        Computer,
        Printer,
        Speaker,
        Headphones,
        Projector,
        Gamepad,
        Router,
        Remote,
        Fridge,
        Stove,
        Laundry,
        Oven,
        Microwave,
        Dishwasher,
        Toaster,
        Kettle,
        CoffeeMaker,
        Blender,
        Fan,
        AirConditioner,
        Heater,
        Vacuum,
        HairDryer,
        Tools,
        Mug,
        Dish,
        Shirt,
        Towel,
        Cup,
        Bottle,
        Bowl,
        Book,
        Box,
        Bag,
        Basket,
        Toy,
        Shoe,
        Cable,
        // Places, for Compass's categories (after the shapes of its web app's poiIcons.ts); a park is a Tree and a
        // Wikipedia article a Book
        Pin,
        Mountain,
        Water,
        City,
        Monument,
        Hospital,
        Plane,
        Building,
        // A panel's own controls
        Minimise,
        Menu,
        Anchor,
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

        /// <summary>
        /// The icon for an object's label: its type's, for the scanner's tags and the words its tag page offers
        /// ("dresser", "bookcase", "tv") and a few more, else a plain tag. A detector's other words for a type ("sofa
        /// bed", "cell phone") are the vocabulary's to fold into their tag first (the perception package's TagIcons).
        /// </summary>
        public static UiIcon ForLabel(string label)
        {
            return s_byLabel.TryGetValue((label ?? "").Trim().ToLowerInvariant(), out UiIcon icon) ? icon : UiIcon.Tag;
        }

        // Each icon's words: the scanner's tags (DefaultTags) and the types its tag page offers (TagGroups), and a few
        // words of their own. Things that look alike share an icon: a washer and a dryer, a monitor and a TV.
        private static readonly Dictionary<string, UiIcon> s_byLabel = Words(
            (UiIcon.Chair, "chair, armchair, seat"),
            (UiIcon.Table, "table, coffee table, dining table, side table"),
            (UiIcon.Sofa, "couch, sofa"),
            (UiIcon.Bed, "bed"),
            (UiIcon.Lamp, "lamp, light, chandelier"),
            (UiIcon.Tv, "screen, tv, television, monitor"),
            (UiIcon.Shelf, "shelf, shelves, bookcase, bookshelf"),
            (UiIcon.Desk, "desk"),
            (UiIcon.Plant, "plant, flower"),
            (UiIcon.Door, "door"),
            (UiIcon.Window, "window"),
            (UiIcon.Other, "other"),
            (UiIcon.Room, "floor, ceiling, wall, invisible wall, global mesh"),
            (UiIcon.Fireplace, "fireplace"),
            (UiIcon.Stairs, "stairs"),
            (UiIcon.Sink, "sink"),
            (UiIcon.Cabinet, "cabinet, cupboard, storage"),
            (UiIcon.Counter, "counter"),
            (UiIcon.Toilet, "toilet"),
            (UiIcon.Bathtub, "bathtub"),
            (UiIcon.Shower, "shower"),
            (UiIcon.Radiator, "radiator"),
            (UiIcon.Dresser, "dresser, chest of drawers"),
            (UiIcon.Wardrobe, "wardrobe, closet"),
            (UiIcon.Nightstand, "nightstand"),
            (UiIcon.Stool, "stool"),
            (UiIcon.Bench, "bench"),
            (UiIcon.Ottoman, "ottoman"),
            (UiIcon.Vase, "vase"),
            (UiIcon.Picture, "wall art, picture, painting, poster"),
            (UiIcon.Rug, "rug, carpet"),
            (UiIcon.Clock, "clock"),
            (UiIcon.Mirror, "mirror"),
            (UiIcon.Pillow, "pillow, cushion"),
            (UiIcon.Curtain, "curtain, blind"),
            (UiIcon.Candle, "candle"),
            (UiIcon.Tree, "tree"),
            (UiIcon.Bush, "bush"),
            (UiIcon.Laptop, "laptop"),
            (UiIcon.Keyboard, "keyboard"),
            (UiIcon.Mouse, "mouse"),
            (UiIcon.Phone, "phone"),
            (UiIcon.Tablet, "tablet"),
            (UiIcon.Computer, "computer"),
            (UiIcon.Printer, "printer"),
            (UiIcon.Speaker, "speaker"),
            (UiIcon.Headphones, "headphones"),
            (UiIcon.Keyframes, "camera"),
            (UiIcon.Projector, "projector"),
            (UiIcon.Gamepad, "game console"),
            (UiIcon.Router, "router"),
            (UiIcon.Remote, "remote control"),
            (UiIcon.Fridge, "refrigerator"),
            (UiIcon.Stove, "stove"),
            (UiIcon.Laundry, "washer, dryer"),
            (UiIcon.Oven, "oven"),
            (UiIcon.Microwave, "microwave"),
            (UiIcon.Dishwasher, "dishwasher"),
            (UiIcon.Toaster, "toaster"),
            (UiIcon.Kettle, "kettle"),
            (UiIcon.CoffeeMaker, "coffee maker"),
            (UiIcon.Blender, "blender"),
            (UiIcon.Fan, "fan"),
            (UiIcon.AirConditioner, "air conditioner"),
            (UiIcon.Heater, "heater"),
            (UiIcon.Vacuum, "vacuum"),
            (UiIcon.HairDryer, "hair dryer"),
            (UiIcon.Tools, "tool, tools"),
            (UiIcon.Mug, "mug"),
            (UiIcon.Dish, "dish, dishes, plate"),
            (UiIcon.Shirt, "clothing, clothes"),
            (UiIcon.Towel, "towel, dishcloth"),
            (UiIcon.Cup, "cup"),
            (UiIcon.Bottle, "bottle"),
            (UiIcon.Bowl, "bowl"),
            (UiIcon.Book, "book"),
            (UiIcon.Box, "box"),
            (UiIcon.Bag, "bag"),
            (UiIcon.Basket, "basket"),
            (UiIcon.Toy, "toy"),
            (UiIcon.Shoe, "shoe"),
            (UiIcon.Delete, "trash can"),
            (UiIcon.Cable, "cable"));

        private static Dictionary<string, UiIcon> Words(params (UiIcon Icon, string Words)[] table)
        {
            var words = new Dictionary<string, UiIcon>(StringComparer.Ordinal);
            foreach ((UiIcon icon, string list) in table)
                foreach (string word in list.Split(','))
                    words[word.Trim()] = icon;
            return words;
        }

        /// <summary>Every word <see cref="ForLabel"/> knows, with its icon (tests read it).</summary>
        public static IReadOnlyDictionary<string, UiIcon> LabelWords => s_byLabel;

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

        /// <summary>The side of the square of pixels <see cref="Draw"/> measures at once, and its reach in grid units.</summary>
        private const int Block = 8;
        private static readonly float BlockReach = Block * 0.5f * 1.4143f * GridUnits / Cell + 0.5f * GridUnits / Cell;

        private static void Draw(UiIcon icon, Color32[] pixels, int stride, int x0, int y0)
        {
            // A shape's distance changes no faster than the point moves (its parts and their min and max keep that), so a
            // block whose centre is farther from the edge than its corners are, plus the smooth edge, is all clear or all
            // filled: most of a cell is one or the other, and only the blocks along an edge are measured pixel by pixel.
            float unitsPerPixel = GridUnits / Cell;
            for (int by = 0; by < Cell; by += Block)
            {
                for (int bx = 0; bx < Cell; bx += Block)
                {
                    float d = Distance(icon, new Vector2((bx + Block * 0.5f) * unitsPerPixel, (by + Block * 0.5f) * unitsPerPixel));
                    if (d > BlockReach) continue;
                    bool filled = d < -BlockReach;
                    for (int y = by; y < by + Block; y++)
                    {
                        for (int x = bx; x < bx + Block; x++)
                        {
                            float a = filled ? 1f : Coverage(Distance(icon, new Vector2((x + 0.5f) * unitsPerPixel, (y + 0.5f) * unitsPerPixel)));
                            if (a <= 0f) continue;
                            pixels[(y0 + y) * stride + x0 + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(a * 255f));
                        }
                    }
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
        // The places' shapes: a map pin's point (from its head's tangents), two peaks, a drop's point, a temple's roof,
        // an airliner seen from above, a snowline.
        private static readonly float[] PlacePinTip = { 6.06f, 10.18f, 17.94f, 10.18f, 12f, 2.2f };
        private static readonly float[] Peaks = { 2f, 4.5f, 9.2f, 18.5f, 13.6f, 11.4f, 16.2f, 15.2f, 22f, 4.5f };
        private static readonly float[] Snowline = { 5.6f, 12.4f, 7.4f, 13.6f, 9.2f, 12.4f, 11f, 13.6f, 12.9f, 12.4f };
        private static readonly float[] DropTip = { 6.45f, 12.97f, 17.55f, 12.97f, 12f, 21.6f };
        private static readonly float[] TempleRoof = { 2f, 14.2f, 22f, 14.2f, 22f, 16f, 12f, 21.5f, 2f, 16f };
        private static readonly float[] Airliner =
        {
            12f, 21.8f, 13.9f, 15.2f, 21.8f, 10.7f, 21.8f, 8.5f, 13.9f, 10.9f, 13.9f, 6.3f, 16.5f, 4.3f, 16.5f, 2.4f,
            12f, 3.7f, 7.5f, 2.4f, 7.5f, 4.3f, 10.1f, 6.3f, 10.1f, 10.9f, 2.2f, 8.5f, 2.2f, 10.7f, 10.1f, 15.2f,
        };
        private static readonly float[] ChevronDown = { 5.5f, 15f, 12f, 8.5f, 18.5f, 15f };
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
        private static readonly float[] Flame = { 10.1f, 5.9f, 13.9f, 5.9f, 13.2f, 10.8f };
        private static readonly float[] StairSteps = { 3.5f, 3.5f, 20.5f, 3.5f, 20.5f, 20.5f, 17f, 20.5f, 17f, 16f, 12.5f, 16f, 12.5f, 11.5f, 8f, 11.5f, 8f, 7f, 3.5f, 7f };
        private static readonly float[] BathTap = { 4.6f, 12.4f, 4.6f, 18.6f, 8.4f, 18.6f, 8.4f, 17f };
        private static readonly float[] SmallShade = { 9.4f, 18.4f, 14.6f, 18.4f, 13.6f, 21.4f, 10.4f, 21.4f };
        private static readonly float[] VaseOutline = { 9.8f, 3.6f, 14.2f, 3.6f, 16.2f, 6.4f, 17.2f, 9.6f, 16.8f, 12.6f, 15f, 15f, 13.6f, 16.6f, 13.6f, 18.2f, 15.8f, 20.6f, 8.2f, 20.6f, 10.4f, 18.2f, 10.4f, 16.6f, 9f, 15f, 7.2f, 12.6f, 6.8f, 9.6f, 7.8f, 6.4f };
        private static readonly float[] Mountains = { 4.3f, 5.9f, 9.6f, 13.2f, 12.4f, 9.8f, 14.6f, 12f, 19.7f, 5.9f };
        private static readonly float[] RugDiamond = { 12f, 15.2f, 16.8f, 12f, 12f, 8.8f, 7.2f, 12f };
        private static readonly float[] CurtainLeft = { 3.4f, 19.6f, 10.2f, 19.6f, 6.8f, 11f, 9.4f, 3f, 3.4f, 3f };
        private static readonly float[] CurtainRight = { 20.6f, 19.6f, 13.8f, 19.6f, 17.2f, 11f, 14.6f, 3f, 20.6f, 3f };
        private static readonly float[] CandleFlame = { 10.25f, 17.3f, 13.75f, 17.3f, 12f, 21.6f };
        private static readonly float[] MouseCord = { 12f, 16.8f, 12f, 18.6f, 14f, 20.2f, 17.6f, 20.2f };
        private static readonly float[] KettleBody = { 5.6f, 4.6f, 16.4f, 4.6f, 14.8f, 15.2f, 7.2f, 15.2f };
        private static readonly float[] KettleHandle = { 15.6f, 14.4f, 19.8f, 14.4f, 19.8f, 7f, 16.4f, 5.6f };
        private static readonly float[] BlenderJar = { 8f, 8.4f, 16f, 8.4f, 17.6f, 18.4f, 6.4f, 18.4f };
        private static readonly float[] BlenderHandle = { 17.2f, 16.6f, 20.2f, 16.6f, 20.2f, 10.6f, 16.6f, 10.6f };
        private static readonly float[] TShirt = { 9.4f, 20f, 10.6f, 18.8f, 12f, 18.4f, 13.4f, 18.8f, 14.6f, 20f, 21f, 17.2f, 19f, 13f, 17f, 14.2f, 17f, 3f, 7f, 3f, 7f, 14.2f, 5f, 13f, 3f, 17.2f };
        private static readonly float[] BottleShoulder = { 8.1f, 15.6f, 15.9f, 15.6f, 13.6f, 18.4f, 10.4f, 18.4f };
        private static readonly float[] BookRibbon = { 14.6f, 22f, 17.6f, 22f, 17.6f, 14.6f, 16.1f, 16.1f, 14.6f, 14.6f };
        private static readonly float[] FlapLeft = { 3.6f, 16f, 11.4f, 16f, 8.8f, 20.4f, 2.2f, 18.6f };
        private static readonly float[] FlapRight = { 12.6f, 16f, 20.4f, 16f, 21.8f, 18.6f, 15.2f, 20.4f };
        private static readonly float[] BagBody = { 5.4f, 3.8f, 18.6f, 3.8f, 17.4f, 13.4f, 6.6f, 13.4f };
        private static readonly float[] BasketBody = { 6.4f, 3.4f, 17.6f, 3.4f, 19.6f, 11.6f, 4.4f, 11.6f };
        private static readonly float[] ShoeUpper = { 3.4f, 6.4f, 3.6f, 15.6f, 8.6f, 15.6f, 10.4f, 13.4f, 15f, 11.4f, 19.2f, 10.2f, 20.9f, 8.4f, 20.9f, 6.4f };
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

                // ── Architecture
                case UiIcon.Fireplace:
                {
                    // A mantel over the chimney breast, a fire in its opening.
                    float breast = Mathf.Min(Box(p, 12f, 18.7f, 10f, 1.2f, 0.5f), Box(p, 12f, 9.45f, 8.2f, 7.15f, 0.6f));
                    float fire = Mathf.Min(Circle(p, 12f, 5.4f, 2f), Polygon(p, Flame));
                    return Mathf.Min(Mathf.Max(breast, -Box(p, 12f, 7f, 4.8f, 5.4f, 1.6f)), fire);
                }
                case UiIcon.Stairs:
                    // Four steps up to the right.
                    return Polygon(p, StairSteps) - 0.5f;
                case UiIcon.Sink:
                {
                    // A basin under the counter's edge, a swan-neck tap over it.
                    float basin = Mathf.Min(Box(p, 12f, 12.6f, 10f, 1.1f, 0.5f), Box(p, 12f, 8.4f, 6.6f, 3.9f, 2.8f));
                    float tap = Mathf.Min(Segment(p, 16f, 13.6f, 16f, 18f, 1.8f), Arc(p, 13.6f, 18f, 2.4f, 0f, 180f, 1.8f));
                    return Mathf.Min(basin, Mathf.Min(tap, Segment(p, 11.2f, 18f, 11.2f, 16.4f, 1.8f)));
                }
                case UiIcon.Cabinet:
                {
                    // Two doors, their handles by the gap between them.
                    float doors = Mathf.Max(Box(p, 12f, 12f, 8.6f, 8.6f, 0.8f), -Box(p, 12f, 12f, 0.45f, 9f, 0f));
                    return Mathf.Max(doors, -Mathf.Min(Box(p, 10f, 13.6f, 0.45f, 1.9f, 0.45f), Box(p, 14f, 13.6f, 0.45f, 1.9f, 0.45f)));
                }
                case UiIcon.Counter:
                {
                    // The worktop over its drawers and cupboards.
                    float units = Mathf.Max(Box(p, 12f, 8.3f, 9f, 5.2f, 0.6f), -Mathf.Min(Box(p, 12f, 8.3f, 0.4f, 5.4f, 0f), Box(p, 12f, 11.2f, 9.2f, 0.35f, 0f)));
                    float handles = Mathf.Min(Box(p, 9.5f, 9.2f, 0.4f, 1.1f, 0.4f), Box(p, 14.5f, 9.2f, 0.4f, 1.1f, 0.4f));
                    return Mathf.Min(Box(p, 12f, 15.4f, 10f, 1.2f, 0.5f), Mathf.Max(units, -handles));
                }
                case UiIcon.Toilet:
                {
                    // From the side: the cistern, the seat, the bowl on its foot.
                    float toilet = Mathf.Min(Box(p, 5.6f, 15.6f, 2.4f, 4.8f, 0.8f), Box(p, 13.4f, 11.6f, 7.4f, 1.2f, 0.6f));
                    float bowl = Mathf.Max(Ellipse(p, 13.4f, 9.6f, 7f, 5f, 0f), p.y - 9.6f);
                    return Mathf.Min(toilet, Mathf.Min(bowl, Box(p, 11.6f, 3.6f, 3.4f, 1.3f, 0.5f)));
                }
                case UiIcon.Bathtub:
                {
                    // A tub on feet, under its tap.
                    float tub = Mathf.Min(Box(p, 12f, 11.4f, 10f, 1f, 0.5f), Box(p, 12f, 8f, 8.6f, 3.8f, 3f));
                    tub = Mathf.Min(tub, Mathf.Min(Box(p, 6.2f, 3.4f, 1f, 1.3f, 0.4f), Box(p, 17.8f, 3.4f, 1f, 1.3f, 0.4f)));
                    return Mathf.Min(tub, Polyline(p, BathTap, 1.6f));
                }
                case UiIcon.Shower:
                {
                    // A shower head on its arm, and the water.
                    float head = Mathf.Min(Mathf.Max(Circle(p, 14.6f, 14.6f, 4.6f), 14.6f - p.y), Segment(p, 3.2f, 20f, 14.6f, 20f, 1.8f));
                    head = Mathf.Min(head, Segment(p, 3.2f, 20f, 3.2f, 16f, 1.8f));
                    for (int row = 0; row < 3; row++)
                    {
                        for (int col = 0; col < (row == 1 ? 2 : 3); col++)
                            head = Mathf.Min(head, Circle(p, (row == 1 ? 13.1f : 11.6f) + 3f * col, 11.4f - 3.2f * row, 0.9f));
                    }
                    return head;
                }
                case UiIcon.Radiator:
                {
                    // Columns joined at the top and the bottom, on feet.
                    float radiator = Mathf.Min(Box(p, 12f, 17.6f, 7.2f, 0.8f, 0.4f), Box(p, 12f, 7.2f, 7.2f, 0.8f, 0.4f));
                    for (int i = 0; i < 5; i++) radiator = Mathf.Min(radiator, Box(p, 4.8f + 3.6f * i, 12.4f, 1.3f, 7.6f, 1.3f));
                    return Mathf.Min(radiator, Mathf.Min(Box(p, 6.6f, 3.6f, 0.9f, 1.3f, 0.3f), Box(p, 17.4f, 3.6f, 0.9f, 1.3f, 0.3f)));
                }

                // ── Furniture
                case UiIcon.Dresser:
                {
                    // A chest of three drawers on short legs.
                    float chest = Mathf.Max(Box(p, 12f, 11.8f, 9f, 7.4f, 0.8f), -Mathf.Min(Box(p, 12f, 9.3f, 9.2f, 0.4f, 0f), Box(p, 12f, 14.3f, 9.2f, 0.4f, 0f)));
                    float handles = Mathf.Min(Box(p, 12f, 6.8f, 2f, 0.45f, 0.45f), Mathf.Min(Box(p, 12f, 11.8f, 2f, 0.45f, 0.45f), Box(p, 12f, 16.8f, 2f, 0.45f, 0.45f)));
                    return Mathf.Min(Mathf.Max(chest, -handles), Mathf.Min(Box(p, 5f, 3.4f, 0.9f, 1.2f, 0.3f), Box(p, 19f, 3.4f, 0.9f, 1.2f, 0.3f)));
                }
                case UiIcon.Wardrobe:
                {
                    // A tall cupboard of two doors under its cornice, on feet.
                    float body = Mathf.Max(Box(p, 12f, 11.8f, 7f, 8.4f, 0.6f), -Box(p, 12f, 11.8f, 0.45f, 8.6f, 0f));
                    float handles = Mathf.Min(Box(p, 10.3f, 12.4f, 0.45f, 2f, 0.45f), Box(p, 13.7f, 12.4f, 0.45f, 2f, 0.45f));
                    float wardrobe = Mathf.Min(Mathf.Max(body, -handles), Box(p, 12f, 21f, 8f, 0.9f, 0.45f));
                    return Mathf.Min(wardrobe, Mathf.Min(Box(p, 6.6f, 2.9f, 0.9f, 0.9f, 0.3f), Box(p, 17.4f, 2.9f, 0.9f, 0.9f, 0.3f)));
                }
                case UiIcon.Nightstand:
                {
                    // A bedside table, a drawer over an open shelf, a little lamp on it.
                    float table = Mathf.Max(Box(p, 12f, 10.6f, 6.6f, 4.6f, 0.6f), -Mathf.Min(Box(p, 12f, 8.6f, 5.2f, 2f, 0.4f), Box(p, 12f, 13f, 1.6f, 0.45f, 0.45f)));
                    table = Mathf.Min(table, Mathf.Min(Box(p, 6.4f, 4.4f, 0.8f, 2f, 0.3f), Box(p, 17.6f, 4.4f, 0.8f, 2f, 0.3f)));
                    float lamp = Mathf.Min(Polygon(p, SmallShade), Mathf.Min(Box(p, 12f, 17.4f, 0.45f, 1.2f, 0f), Box(p, 12f, 16f, 1.8f, 0.4f, 0.4f)));
                    return Mathf.Min(table, lamp);
                }
                case UiIcon.Stool:
                {
                    // A round seat on splayed legs, a footrest between them.
                    float stool = Mathf.Min(Box(p, 12f, 17f, 5.8f, 1.5f, 1.2f), Segment(p, 12f, 16f, 12f, 3f, 1.6f));
                    stool = Mathf.Min(stool, Mathf.Min(Segment(p, 8.2f, 16f, 5.6f, 3f, 1.6f), Segment(p, 15.8f, 16f, 18.4f, 3f, 1.6f)));
                    return Mathf.Min(stool, Segment(p, 6.8f, 9f, 17.2f, 9f, 1.2f));
                }
                case UiIcon.Bench:
                {
                    // A slatted back over a long seat.
                    float bench = Mathf.Min(Box(p, 12f, 10.4f, 10f, 1.2f, 0.6f), Mathf.Min(Box(p, 12f, 14.8f, 8.8f, 1f, 0.5f), Box(p, 12f, 18.4f, 8.8f, 1f, 0.5f)));
                    return Mathf.Min(bench, Mathf.Min(Box(p, 4.6f, 11.2f, 0.9f, 8.6f, 0.4f), Box(p, 19.4f, 11.2f, 0.9f, 8.6f, 0.4f)));
                }
                case UiIcon.Ottoman:
                    // A padded footstool, its cushion on top, on short feet.
                    return Mathf.Min(Mathf.Max(Box(p, 12f, 10.4f, 8f, 5f, 2.4f), -Box(p, 12f, 12.4f, 8.2f, 0.35f, 0f)),
                                     Mathf.Min(Box(p, 6.5f, 4f, 1f, 1.2f, 0.4f), Box(p, 17.5f, 4f, 1f, 1.2f, 0.4f)));

                // ── Decor
                case UiIcon.Vase:
                    // A vase: a narrow foot, a full belly, a neck and a flared lip.
                    return Polygon(p, VaseOutline) - 0.4f;
                case UiIcon.Picture:
                    // A framed landscape: mountains under the sun.
                    return Mathf.Min(Ring(Box(p, 12f, 12f, 8.6f, 7f, 0.8f), 1.8f), Mathf.Min(Polygon(p, Mountains), Circle(p, 15.8f, 14.8f, 1.6f)));
                case UiIcon.Rug:
                {
                    // A rug, a diamond woven in its middle, tassels at its ends.
                    float rug = Mathf.Max(Box(p, 12f, 12f, 7.2f, 4.8f, 0.4f), -Ring(Polygon(p, RugDiamond), 0.9f));
                    for (int i = 0; i < 6; i++)
                    {
                        float y = 8f + 1.6f * i;
                        rug = Mathf.Min(rug, Mathf.Min(Segment(p, 3.2f, y, 4.8f, y, 0.7f), Segment(p, 19.2f, y, 20.8f, y, 0.7f)));
                    }
                    return rug;
                }
                case UiIcon.Clock:
                    // A round face, its two hands.
                    return Mathf.Min(Ring(p, 12f, 12f, 8.8f, 2f), Mathf.Min(Segment(p, 12f, 12f, 12f, 17.4f, 2f), Segment(p, 12f, 12f, 15.6f, 10f, 2f)));
                case UiIcon.Mirror:
                    // An oval glass catching the light.
                    return Mathf.Max(Ellipse(p, 12f, 12f, 6.4f, 9.4f, 0f), -Mathf.Min(Segment(p, 8.6f, 12.4f, 11f, 15.8f, 1.1f), Segment(p, 9.2f, 8.8f, 13.8f, 15.4f, 1.1f)));
                case UiIcon.Pillow:
                {
                    // A plump cushion, its sides drawn in between its corners.
                    float sides = Mathf.Min(Mathf.Min(Circle(p, 12f, 31f, 13f), Circle(p, 12f, -7f, 13f)), Mathf.Min(Circle(p, -9f, 12f, 13f), Circle(p, 33f, 12f, 13f)));
                    return Mathf.Max(Box(p, 12f, 12f, 9f, 7f, 1.2f), -sides);
                }
                case UiIcon.Curtain:
                    // A rod, and a curtain either side, tied back.
                    return Mathf.Min(Segment(p, 2.6f, 20.4f, 21.4f, 20.4f, 1.4f), Mathf.Min(Polygon(p, CurtainLeft), Polygon(p, CurtainRight)));
                case UiIcon.Candle:
                {
                    // A candle in its holder, lit.
                    float candle = Mathf.Min(Box(p, 12f, 8.4f, 2.8f, 5f, 0.6f), Box(p, 12f, 3f, 5.4f, 0.8f, 0.4f));
                    float flame = Mathf.Min(Circle(p, 12f, 16.6f, 1.9f), Polygon(p, CandleFlame));
                    return Mathf.Min(candle, Mathf.Min(flame, Segment(p, 12f, 13.4f, 12f, 14.6f, 0.6f)));
                }
                case UiIcon.Tree:
                    // A full crown on its trunk.
                    return Mathf.Min(Mathf.Min(Circle(p, 12f, 16.2f, 5.4f), Mathf.Min(Circle(p, 7.8f, 12.6f, 4.2f), Circle(p, 16.2f, 12.6f, 4.2f))), Box(p, 12f, 5.4f, 1.3f, 3.2f, 0.3f));
                case UiIcon.Bush:
                {
                    // A low, round shrub on the ground.
                    float bush = Mathf.Min(Mathf.Min(Circle(p, 5.6f, 7.4f, 3f), Circle(p, 18.4f, 7.4f, 3f)), Mathf.Min(Circle(p, 9.4f, 10.2f, 3.8f), Circle(p, 14.6f, 10.2f, 3.8f)));
                    bush = Mathf.Min(bush, Circle(p, 12f, 13.6f, 3.2f));
                    return Mathf.Min(Mathf.Max(bush, 4.4f - p.y), Segment(p, 3f, 2.8f, 21f, 2.8f, 1.2f));
                }

                // ── Devices
                case UiIcon.Laptop:
                    // An open laptop: the screen in its bezel over the keyboard deck.
                    return Mathf.Min(Mathf.Max(Box(p, 12f, 13.4f, 7.4f, 5.6f, 1f), -Box(p, 12f, 13.6f, 5.8f, 4f, 0.3f)), Box(p, 12f, 6.2f, 10f, 1.1f, 0.6f));
                case UiIcon.Mouse:
                {
                    // A mouse, its two buttons, its cord.
                    float body = Mathf.Max(Box(p, 12f, 9.6f, 5.2f, 7.2f, 5f), -Mathf.Min(Box(p, 12f, 14.6f, 0.4f, 2.4f, 0f), Box(p, 12f, 12.4f, 5.4f, 0.4f, 0f)));
                    return Mathf.Min(body, Polyline(p, MouseCord, 1.2f));
                }
                case UiIcon.Phone:
                    // A phone: its screen in a slim bezel, the home bar under it.
                    return Mathf.Max(Box(p, 12f, 12f, 5.6f, 9.6f, 1.6f), -Mathf.Min(Box(p, 12f, 12.8f, 4.2f, 7.2f, 0.4f), Box(p, 12f, 4.1f, 1.6f, 0.35f, 0.35f)));
                case UiIcon.Tablet:
                    // A tablet on its side: a wide screen, a button in the bezel.
                    return Mathf.Max(Box(p, 12f, 12f, 9.8f, 7f, 1.4f), -Mathf.Min(Box(p, 12.9f, 12f, 7.5f, 5.6f, 0.4f), Circle(p, 3.7f, 12f, 0.75f)));
                case UiIcon.Computer:
                {
                    // A desktop computer: the screen on its stand, the tower beside it.
                    float screen = Mathf.Min(Box(p, 8.9f, 13.8f, 6.5f, 4.8f, 1f), Mathf.Min(Box(p, 8.9f, 7.4f, 0.9f, 1.8f, 0.3f), Box(p, 8.9f, 4.6f, 3.4f, 0.8f, 0.4f)));
                    float tower = Mathf.Max(Box(p, 19.3f, 11.2f, 2.3f, 7.4f, 0.7f), -Mathf.Min(Box(p, 19.3f, 16.1f, 1.2f, 0.4f, 0.2f), Circle(p, 19.3f, 6.4f, 0.8f)));
                    return Mathf.Min(screen, tower);
                }
                case UiIcon.Printer:
                {
                    // A printer: paper in at the top, a page out of the front.
                    float body = Mathf.Max(Box(p, 12f, 11.4f, 9.6f, 4f, 1.4f), -Mathf.Min(Box(p, 12f, 7.4f, 6.6f, 1.1f, 0.3f), Circle(p, 18.2f, 13f, 0.8f)));
                    return Mathf.Min(body, Mathf.Min(Box(p, 12f, 18.6f, 5.4f, 2.6f, 0.3f), Box(p, 12f, 5.5f, 5.4f, 2.7f, 0.3f)));
                }
                case UiIcon.Speaker:
                {
                    // A speaker cabinet: a tweeter over a woofer.
                    float cabinet = Mathf.Max(Box(p, 12f, 12f, 6.2f, 9.6f, 1.2f), -Mathf.Min(Circle(p, 12f, 8.2f, 4f), Circle(p, 12f, 16.6f, 2.2f)));
                    return Mathf.Min(cabinet, Mathf.Min(Circle(p, 12f, 8.2f, 2f), Circle(p, 12f, 16.6f, 0.9f)));
                }
                case UiIcon.Headphones:
                    // A headband over two ear cups.
                    return Mathf.Min(Arc(p, 12f, 11.6f, 8f, 0f, 180f, 2f), Mathf.Min(Box(p, 5.4f, 8.6f, 2.4f, 4f, 1.2f), Box(p, 18.6f, 8.6f, 2.4f, 4f, 1.2f)));
                case UiIcon.Projector:
                {
                    // A projector: its lens, its vents, its light.
                    float vents = Mathf.Min(Box(p, 16.4f, 11.8f, 3f, 0.4f, 0.2f), Mathf.Min(Box(p, 16.4f, 9.6f, 3f, 0.4f, 0.2f), Box(p, 16.4f, 7.4f, 3f, 0.4f, 0.2f)));
                    float body = Mathf.Min(Mathf.Max(Box(p, 12f, 9.6f, 9.6f, 4.8f, 1.6f), -Mathf.Min(Circle(p, 7.4f, 9.6f, 3.2f), vents)), Circle(p, 7.4f, 9.6f, 1.9f));
                    body = Mathf.Min(body, Mathf.Min(Box(p, 5.6f, 3.8f, 1.1f, 1f, 0.4f), Box(p, 18.4f, 3.8f, 1.1f, 1f, 0.4f)));
                    float light = Mathf.Min(Segment(p, 7.4f, 16f, 7.4f, 19.6f, 1.4f), Mathf.Min(Segment(p, 4.2f, 15.6f, 2.8f, 18.6f, 1.4f), Segment(p, 10.6f, 15.6f, 12f, 18.6f, 1.4f)));
                    return Mathf.Min(body, light);
                }
                case UiIcon.Gamepad:
                {
                    // A game controller: its pad of arrows, its buttons.
                    float pad = Mathf.Min(Box(p, 12f, 12.4f, 8.6f, 4f, 4f), Mathf.Min(Circle(p, 6.6f, 9.8f, 3.8f), Circle(p, 17.4f, 9.8f, 3.8f)));
                    float keys = Mathf.Min(Box(p, 7.2f, 12.4f, 2.3f, 0.7f, 0.3f), Box(p, 7.2f, 12.4f, 0.7f, 2.3f, 0.3f));
                    return Mathf.Max(pad, -Mathf.Min(keys, Mathf.Min(Circle(p, 16.2f, 13.8f, 1f), Circle(p, 18.4f, 11.6f, 1f))));
                }
                case UiIcon.Router:
                {
                    // A router: two aerials, a row of lights.
                    float lights = Mathf.Min(Mathf.Min(Circle(p, 7.4f, 7.6f, 0.9f), Circle(p, 10.4f, 7.6f, 0.9f)), Circle(p, 13.4f, 7.6f, 0.9f));
                    return Mathf.Min(Mathf.Max(Box(p, 12f, 7.6f, 9.4f, 3.6f, 1.4f), -lights), Mathf.Min(Segment(p, 6.6f, 11f, 5f, 20f, 1.6f), Segment(p, 17.4f, 11f, 19f, 20f, 1.6f)));
                }
                case UiIcon.Remote:
                {
                    // A remote control: power at the top, a ring of arrows, buttons below.
                    float keys = Mathf.Min(Circle(p, 12f, 18.6f, 1.2f), Ring(p, 12f, 13.2f, 1.9f, 1f));
                    keys = Mathf.Min(keys, Mathf.Min(Mathf.Min(Circle(p, 10.4f, 8.4f, 0.75f), Circle(p, 13.6f, 8.4f, 0.75f)), Mathf.Min(Circle(p, 10.4f, 5.4f, 0.75f), Circle(p, 13.6f, 5.4f, 0.75f))));
                    return Mathf.Max(Box(p, 12f, 12f, 3.8f, 9.6f, 1.8f), -keys);
                }

                // ── Appliances
                case UiIcon.Fridge:
                {
                    // A fridge-freezer: two doors, their handles.
                    float fridge = Mathf.Max(Box(p, 12f, 12f, 7f, 9.6f, 1.4f), -Box(p, 12f, 14.6f, 7.2f, 0.45f, 0f));
                    return Mathf.Max(fridge, -Mathf.Min(Box(p, 7.8f, 17.6f, 0.45f, 1.6f, 0.45f), Box(p, 7.8f, 11f, 0.45f, 2.6f, 0.45f)));
                }
                case UiIcon.Stove:
                {
                    // A hob from above: four burners.
                    float rings = float.MaxValue, centres = float.MaxValue;
                    for (int k = 0; k < 4; k++)
                    {
                        float x = k % 2 == 0 ? 7.6f : 16.4f, y = k < 2 ? 7.6f : 16.4f;
                        rings = Mathf.Min(rings, Circle(p, x, y, 3f));
                        centres = Mathf.Min(centres, Circle(p, x, y, 1.4f));
                    }
                    return Mathf.Min(Mathf.Max(Box(p, 12f, 12f, 9.2f, 9.2f, 1.6f), -rings), centres);
                }
                case UiIcon.Laundry:
                {
                    // A front-loading washer or dryer: its controls, its round door.
                    float body = Mathf.Max(Box(p, 12f, 12f, 8f, 9.6f, 1.2f), -Box(p, 12f, 17.1f, 8.2f, 0.4f, 0f));
                    return Mathf.Max(body, -Mathf.Min(Ring(p, 12f, 9.4f, 4.6f, 1.4f), Mathf.Min(Circle(p, 7f, 19.4f, 0.9f), Box(p, 14.6f, 19.4f, 3f, 0.45f, 0.45f))));
                }
                case UiIcon.Oven:
                {
                    // An oven: its knobs over a door with a window and a handle.
                    float body = Mathf.Max(Box(p, 12f, 12f, 8.6f, 9.2f, 1f), -Box(p, 12f, 17.2f, 8.8f, 0.4f, 0f));
                    float cut = Mathf.Min(Box(p, 12f, 8.6f, 5.8f, 3.6f, 0.6f), Box(p, 12f, 14.4f, 5f, 0.45f, 0.45f));
                    for (int k = 0; k < 4; k++) cut = Mathf.Min(cut, Circle(p, 6.9f + 3.4f * k, 19.4f, 0.9f));
                    return Mathf.Max(body, -cut);
                }
                case UiIcon.Microwave:
                {
                    // A microwave: the window in its door, the keypad beside it.
                    float cut = Box(p, 9.2f, 12f, 5.4f, 3.8f, 0.6f);
                    for (int k = 0; k < 3; k++) cut = Mathf.Min(cut, Box(p, 18.3f, 14.6f - 2.6f * k, 1.6f, 0.5f, 0.25f));
                    return Mathf.Max(Box(p, 12f, 12f, 9.8f, 6.4f, 1f), -cut);
                }
                case UiIcon.Dishwasher:
                {
                    // A dishwasher: its controls over a door, plates in its rack.
                    float body = Mathf.Max(Box(p, 12f, 12f, 8f, 9.6f, 1f), -Box(p, 12f, 17.8f, 8.2f, 0.4f, 0f));
                    float cut = Mathf.Min(Box(p, 12f, 15.4f, 3.8f, 0.45f, 0.45f), Mathf.Min(Circle(p, 8f, 19.8f, 0.8f), Circle(p, 11f, 19.8f, 0.8f)));
                    for (int k = 0; k < 3; k++) cut = Mathf.Min(cut, Ellipse(p, 8.4f + 3.6f * k, 8.6f, 1.2f, 3.8f, 0f));
                    return Mathf.Max(body, -cut);
                }
                case UiIcon.Toaster:
                {
                    // A toaster, two slices up, its lever at the side.
                    float toaster = Mathf.Min(Box(p, 11.6f, 8.6f, 8.4f, 5.8f, 2.6f), Box(p, 20.6f, 9.6f, 1.2f, 0.6f, 0.3f));
                    return Mathf.Min(toaster, Mathf.Min(Box(p, 8.6f, 17.2f, 2.4f, 2.4f, 1.2f), Box(p, 14.6f, 17.2f, 2.4f, 2.4f, 1.2f)));
                }
                case UiIcon.Kettle:
                {
                    // A kettle on its base: the spout, the lid's knob, the handle.
                    float kettle = Mathf.Min(Polygon(p, KettleBody) - 0.6f, Box(p, 11f, 3.1f, 7f, 0.9f, 0.45f));
                    kettle = Mathf.Min(kettle, Mathf.Min(Segment(p, 6.6f, 12.2f, 3.2f, 16.2f, 2.2f), Circle(p, 11f, 16.9f, 1.3f)));
                    return Mathf.Min(kettle, Polyline(p, KettleHandle, 1.8f));
                }
                case UiIcon.CoffeeMaker:
                {
                    // A coffee machine: the head over a cup, its column, its base.
                    float machine = Mathf.Min(Box(p, 17.6f, 12f, 3f, 9.4f, 1f), Mathf.Min(Box(p, 12.4f, 18.8f, 8f, 2.6f, 1f), Box(p, 12.4f, 3.6f, 8f, 1f, 0.5f)));
                    float cup = Mathf.Min(Box(p, 9.4f, 8.4f, 3.2f, 3f, 0.8f), Arc(p, 6.2f, 8.6f, 1.8f, 90f, 270f, 1.2f));
                    return Mathf.Min(Mathf.Min(machine, Box(p, 9.4f, 15.4f, 1.2f, 0.9f, 0.3f)), cup);
                }
                case UiIcon.Blender:
                {
                    // A blender: the jar and its lid on the motor.
                    float jar = Mathf.Min(Polygon(p, BlenderJar) - 0.4f, Box(p, 12f, 20.1f, 5.6f, 0.9f, 0.45f));
                    float motor = Mathf.Max(Box(p, 12f, 4.8f, 5.6f, 2.6f, 1f), -Circle(p, 12f, 4.8f, 1.2f));
                    return Mathf.Min(Mathf.Min(jar, Polyline(p, BlenderHandle, 1.6f)), motor);
                }
                case UiIcon.Fan:
                {
                    // A desk fan: three blades in their guard, on a stand.
                    float fan = Mathf.Min(Ring(p, 12f, 13.6f, 7.2f, 1.2f), Circle(p, 12f, 13.6f, 1.6f));
                    for (int k = 0; k < 3; k++)
                    {
                        float degrees = 90f + 120f * k, a = degrees * Mathf.Deg2Rad;
                        fan = Mathf.Min(fan, Ellipse(p, 12f + 3.3f * Mathf.Cos(a), 13.6f + 3.3f * Mathf.Sin(a), 2.7f, 1.7f, degrees));
                    }
                    return Mathf.Min(fan, Mathf.Min(Box(p, 12f, 4.8f, 0.8f, 1.6f, 0.3f), Box(p, 12f, 2.9f, 4.4f, 0.7f, 0.35f)));
                }
                case UiIcon.AirConditioner:
                {
                    // A wall unit, its vent, the cool air out of it.
                    float unit = Mathf.Max(Box(p, 12f, 16.4f, 9.6f, 4f, 1.6f), -Mathf.Min(Box(p, 12f, 14f, 7.4f, 0.45f, 0.3f), Circle(p, 18.6f, 18.2f, 0.8f)));
                    float air = Mathf.Min(Segment(p, 7.4f, 10.4f, 6f, 4.6f, 1.4f), Mathf.Min(Segment(p, 12f, 10.4f, 12f, 4.2f, 1.4f), Segment(p, 16.6f, 10.4f, 18f, 4.6f, 1.4f)));
                    return Mathf.Min(unit, air);
                }
                case UiIcon.Heater:
                {
                    // A heater, its grille, the heat rising off it.
                    float grille = Mathf.Min(Box(p, 12f, 9.8f, 5.6f, 0.45f, 0.3f), Mathf.Min(Box(p, 12f, 7.4f, 5.6f, 0.45f, 0.3f), Box(p, 12f, 5f, 5.6f, 0.45f, 0.3f)));
                    float heater = Mathf.Max(Box(p, 12f, 7.4f, 7.6f, 4.8f, 1.4f), -grille);
                    for (int k = 0; k < 3; k++)
                    {
                        float x = 8f + 4f * k;
                        heater = Mathf.Min(heater, Mathf.Min(Arc(p, x, 15.6f, 1.5f, -90f, 90f, 1.4f), Arc(p, x, 18.6f, 1.5f, 90f, 270f, 1.4f)));
                    }
                    return heater;
                }
                case UiIcon.Vacuum:
                {
                    // A cylinder vacuum: the body on its wheel, the hose up to the wand, the floor head.
                    float body = Mathf.Min(Mathf.Max(Box(p, 7.4f, 7.4f, 4.8f, 4.2f, 3f), -Circle(p, 7.4f, 5.6f, 1.8f)), Circle(p, 7.4f, 5.6f, 1f));
                    float hose = Mathf.Min(Arc(p, 11.6f, 11.6f, 4.6f, 45f, 180f, 1.4f), Segment(p, 14.9f, 14.9f, 18.6f, 4.4f, 1.8f));
                    return Mathf.Min(Mathf.Min(body, hose), Box(p, 18.8f, 3.4f, 2.8f, 1f, 0.5f));
                }
                case UiIcon.HairDryer:
                {
                    // A hair dryer from the side: the nozzle, the barrel, the handle.
                    float dryer = Mathf.Min(Box(p, 14f, 15f, 6.6f, 3.6f, 3f), Box(p, 5.2f, 15f, 2.4f, 2.4f, 0.5f));
                    return Mathf.Max(Mathf.Min(dryer, Segment(p, 15f, 12f, 17.4f, 4f, 3.4f)), -Circle(p, 17.4f, 15.4f, 1.3f));
                }

                // ── Stuff
                case UiIcon.Tools:
                    // A hammer.
                    return Mathf.Min(RotatedBox(p, 15.4f, 15.4f, 5.4f, 1.9f, 0.6f, -0.7071f, 0.7071f), Segment(p, 4.6f, 4.6f, 14.4f, 14.4f, 2.4f));
                case UiIcon.Mug:
                {
                    // A mug, steaming.
                    float mug = Mathf.Min(Box(p, 10.4f, 8.6f, 5.6f, 5.8f, 1.2f), Arc(p, 16f, 9f, 3f, -90f, 90f, 2f));
                    float steam = Mathf.Min(Mathf.Min(Arc(p, 8.4f, 16.8f, 1.2f, -90f, 90f, 1.2f), Arc(p, 8.4f, 19.2f, 1.2f, 90f, 270f, 1.2f)),
                                            Mathf.Min(Arc(p, 12.4f, 16.8f, 1.2f, -90f, 90f, 1.2f), Arc(p, 12.4f, 19.2f, 1.2f, 90f, 270f, 1.2f)));
                    return Mathf.Min(mug, steam);
                }
                case UiIcon.Dish:
                {
                    // A plate between a fork and a knife.
                    float plate = Mathf.Max(Circle(p, 12f, 12f, 6.4f), -Ring(p, 12f, 12f, 4.4f, 0.9f));
                    float fork = Mathf.Max(Box(p, 3.6f, 16.6f, 1.4f, 3.2f, 0.6f), -Mathf.Min(Box(p, 3.1f, 18.4f, 0.28f, 1.6f, 0f), Box(p, 4.1f, 18.4f, 0.28f, 1.6f, 0f)));
                    fork = Mathf.Min(fork, Segment(p, 3.6f, 4f, 3.6f, 14f, 1.4f));
                    float knife = Mathf.Min(Segment(p, 20.4f, 4f, 20.4f, 12f, 1.4f), Box(p, 20.4f, 16.4f, 1.3f, 4.6f, 1.3f));
                    return Mathf.Min(plate, Mathf.Min(fork, knife));
                }
                case UiIcon.Shirt:
                    // A T-shirt.
                    return Polygon(p, TShirt) - 0.4f;
                case UiIcon.Towel:
                {
                    // A towel over its rail, striped at the hem.
                    float towel = Mathf.Max(Box(p, 12f, 11.4f, 6.4f, 8f, 0.6f), -Mathf.Min(Box(p, 12f, 6.4f, 6.6f, 0.4f, 0f), Box(p, 12f, 8.4f, 6.6f, 0.4f, 0f)));
                    return Mathf.Min(towel, Segment(p, 2.8f, 19.6f, 21.2f, 19.6f, 1.6f));
                }
                case UiIcon.Cup:
                {
                    // A teacup on its saucer.
                    float cup = Mathf.Min(Box(p, 11f, 13f, 6f, 2.4f, 0.4f), Mathf.Max(Circle(p, 11f, 13f, 6f), p.y - 13f));
                    cup = Mathf.Min(cup, Arc(p, 17.2f, 12.4f, 2.2f, -90f, 90f, 1.6f));
                    return Mathf.Min(cup, Box(p, 11.4f, 5.3f, 8.6f, 0.9f, 0.9f));
                }
                case UiIcon.Bottle:
                {
                    // A bottle: its cap, its neck, its label.
                    float bottle = Mathf.Min(Box(p, 12f, 9.6f, 3.9f, 7.2f, 1.2f), Polygon(p, BottleShoulder));
                    bottle = Mathf.Min(bottle, Mathf.Min(Box(p, 12f, 18.8f, 1.6f, 1.4f, 0.3f), Box(p, 12f, 20.8f, 2f, 1f, 0.4f)));
                    return Mathf.Max(bottle, -Box(p, 12f, 9.4f, 2.6f, 2.4f, 0.4f));
                }
                case UiIcon.Bowl:
                    // A bowl on its foot.
                    return Mathf.Min(Mathf.Max(Circle(p, 12f, 13f, 9f), p.y - 12.4f), Mathf.Min(Box(p, 12f, 13.2f, 9.8f, 0.9f, 0.45f), Box(p, 12f, 3.4f, 3.6f, 0.9f, 0.4f)));
                case UiIcon.Book:
                    // A closed book, its spine and its ribbon.
                    return Mathf.Min(Mathf.Max(Box(p, 13.2f, 12f, 6.6f, 9.6f, 0.8f), -Polygon(p, BookRibbon)), Box(p, 4.8f, 12f, 1.2f, 9.6f, 0.6f));
                case UiIcon.Box:
                    // A carton, its flaps open.
                    return Mathf.Min(Box(p, 12f, 8.8f, 8.4f, 6.4f, 0.6f), Mathf.Min(Polygon(p, FlapLeft), Polygon(p, FlapRight)));
                case UiIcon.Bag:
                    // A handbag.
                    return Mathf.Min(Polygon(p, BagBody) - 0.8f, Arc(p, 12f, 14.6f, 3.8f, 0f, 180f, 1.8f));
                case UiIcon.Basket:
                {
                    // A woven basket and its handle.
                    float basket = Mathf.Min(Polygon(p, BasketBody) - 0.5f, Box(p, 12f, 12.4f, 9.6f, 1f, 0.5f));
                    float weave = Mathf.Min(Box(p, 8.6f, 7.6f, 0.4f, 3f, 0.3f), Mathf.Min(Box(p, 12f, 7.6f, 0.4f, 3f, 0.3f), Box(p, 15.4f, 7.6f, 0.4f, 3f, 0.3f)));
                    return Mathf.Min(Mathf.Max(basket, -weave), Arc(p, 12f, 12.4f, 7f, 0f, 180f, 1.6f));
                }
                case UiIcon.Toy:
                {
                    // A teddy bear.
                    float bear = Mathf.Min(Circle(p, 12f, 15.4f, 4.2f), Mathf.Min(Circle(p, 8.3f, 18.8f, 1.9f), Circle(p, 15.7f, 18.8f, 1.9f)));
                    bear = Mathf.Min(bear, Mathf.Min(Ellipse(p, 12f, 7.6f, 4.4f, 4.6f, 0f), Mathf.Min(Circle(p, 7.4f, 9.6f, 1.8f), Circle(p, 16.6f, 9.6f, 1.8f))));
                    bear = Mathf.Min(bear, Mathf.Min(Circle(p, 8.6f, 4f, 1.9f), Circle(p, 15.4f, 4f, 1.9f)));
                    float face = Mathf.Min(Mathf.Min(Circle(p, 10.4f, 16.2f, 0.6f), Circle(p, 13.6f, 16.2f, 0.6f)), Ellipse(p, 12f, 13.9f, 1.2f, 0.8f, 0f));
                    return Mathf.Max(bear, -face);
                }
                case UiIcon.Shoe:
                {
                    // A trainer from the side: the upper, laced, over its sole.
                    float laces = Mathf.Min(Segment(p, 11.2f, 12.4f, 12.4f, 14.2f, 0.7f), Segment(p, 13.6f, 11.6f, 14.8f, 13.4f, 0.7f));
                    float upper = Mathf.Max(Mathf.Max(Polygon(p, ShoeUpper) - 0.4f, 6.6f - p.y), -laces);
                    return Mathf.Min(upper, Box(p, 12.1f, 4.7f, 9.2f, 1.1f, 0.6f));
                }
                case UiIcon.Cable:
                {
                    // A plug on its cord.
                    float plug = Mathf.Min(Box(p, 12f, 13.4f, 3.6f, 3.2f, 1f), Mathf.Min(Box(p, 10.4f, 18.6f, 0.7f, 2.2f, 0.3f), Box(p, 13.6f, 18.6f, 0.7f, 2.2f, 0.3f)));
                    float cord = Mathf.Min(Segment(p, 12f, 10.2f, 12f, 7.4f, 1.6f), Arc(p, 9f, 7.4f, 3f, 270f, 360f, 1.6f));
                    return Mathf.Min(plug, Mathf.Min(cord, Segment(p, 9f, 4.4f, 3.6f, 4.4f, 1.6f)));
                }

                // ── Places
                case UiIcon.Pin:
                    // A map pin with an open head.
                    return Mathf.Max(Mathf.Min(Circle(p, 12f, 14.6f, 7.4f), Polygon(p, PlacePinTip)), -Circle(p, 12f, 14.6f, 3.2f));
                case UiIcon.Mountain:
                    // Two peaks, the nearer one taller, a snowline across it.
                    return Mathf.Max(Polygon(p, Peaks), -Polyline(p, Snowline, 1f));
                case UiIcon.Water:
                    // A drop, a glint inside its lower left.
                    return Mathf.Max(Mathf.Min(Circle(p, 12f, 9.4f, 6.6f), Polygon(p, DropTip)), -Arc(p, 12f, 9.4f, 3.9f, 190f, 250f, 1.3f));
                case UiIcon.City:
                {
                    // Three buildings of different heights, their windows lit.
                    float blocks = Mathf.Min(Box(p, 5.5f, 8.1f, 2.9f, 5.1f, 0.4f), Mathf.Min(Box(p, 12.5f, 11.75f, 2.6f, 8.75f, 0.4f), Box(p, 19f, 6.8f, 2.4f, 3.8f, 0.4f)));
                    float windows = Mathf.Min(Mathf.Min(Box(p, 12.5f, 17.2f, 1.1f, 1.1f, 0.2f), Box(p, 12.5f, 13.4f, 1.1f, 1.1f, 0.2f)), Box(p, 12.5f, 9.6f, 1.1f, 1.1f, 0.2f));
                    windows = Mathf.Min(windows, Mathf.Min(Mathf.Min(Box(p, 5.5f, 10.2f, 1.1f, 1.1f, 0.2f), Box(p, 5.5f, 6.6f, 1.1f, 1.1f, 0.2f)), Box(p, 19f, 7.6f, 1.1f, 1.1f, 0.2f)));
                    return Mathf.Max(blocks, -windows);
                }
                case UiIcon.Monument:
                {
                    // A temple: its roof, three columns and the steps they stand on.
                    float columns = Mathf.Min(Box(p, 5.8f, 9.45f, 1.3f, 3.85f, 0.3f), Mathf.Min(Box(p, 12f, 9.45f, 1.3f, 3.85f, 0.3f), Box(p, 18.2f, 9.45f, 1.3f, 3.85f, 0.3f)));
                    return Mathf.Min(Polygon(p, TempleRoof), Mathf.Min(columns, Box(p, 12f, 3.6f, 9.5f, 1.1f, 0.3f)));
                }
                case UiIcon.Hospital:
                    // A cross.
                    return Mathf.Min(Box(p, 12f, 12f, 2.7f, 9f, 0.9f), Box(p, 12f, 12f, 9f, 2.7f, 0.9f));
                case UiIcon.Plane:
                    // An airliner seen from above, nose up.
                    return Polygon(p, Airliner) - 0.25f;
                case UiIcon.Building:
                {
                    // A tower: four windows and a door.
                    float windows = Mathf.Min(Mathf.Min(Box(p, 9.6f, 17f, 1.6f, 1.5f, 0.3f), Box(p, 14.4f, 17f, 1.6f, 1.5f, 0.3f)),
                                              Mathf.Min(Box(p, 9.6f, 12f, 1.6f, 1.5f, 0.3f), Box(p, 14.4f, 12f, 1.6f, 1.5f, 0.3f)));
                    return Mathf.Max(Box(p, 12f, 12.25f, 6.5f, 9.25f, 0.6f), -Mathf.Min(windows, Box(p, 12f, 5.2f, 1.6f, 2.5f, 0.3f)));
                }

                // ── A panel's controls
                case UiIcon.Anchor:
                {
                    // Eye, crossbar and flukes. Fold the shank's two arms onto the same half of the grid.
                    var q = new Vector2(Mathf.Abs(p.x - 12f), p.y);
                    float eye = Ring(p, 12f, 18.6f, 2.55f, 2.1f);
                    float stock = Mathf.Min(Segment(p, 7.6f, 12.9f, 16.4f, 12.9f, 2.1f),
                                            Segment(p, 12f, 3.1f, 12f, 16f, 2.4f));
                    float arm = Mathf.Max(Ring(p, 12f, 11.2f, 7.9f, 2.4f), p.y - 10f);
                    float tip = Mathf.Min(Segment(q, 5.6f, 8.1f, 8.1f, 10.6f, 2.1f),
                                          Segment(q, 8.1f, 10.6f, 10.1f, 7.9f, 2.1f));
                    return Mathf.Min(Mathf.Min(eye, stock), Mathf.Min(arm, tip));
                }
                case UiIcon.Minimise:
                    // A chevron pointing down: the panel goes down out of the way.
                    return Polyline(p, ChevronDown, 3f);
                case UiIcon.Menu:
                    // Three bars.
                    return Mathf.Min(Segment(p, 5f, 17f, 19f, 17f, 2.6f), Mathf.Min(Segment(p, 5f, 12f, 19f, 12f, 2.6f), Segment(p, 5f, 7f, 19f, 7f, 2.6f)));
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

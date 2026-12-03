using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Companion.Perception.Scene
{
    /// <summary>
    /// The bits of AR Foundation 6's <c>BoundingBoxClassifications</c> (UnityEngine.XR.ARSubsystems), restated so the
    /// engine-free core can read them: the engine passes <c>(uint)box.classifications</c>.
    /// </summary>
    public static class BoxClasses
    {
        public const uint Couch = 1u << 0;
        public const uint Table = 1u << 1;
        public const uint Bed = 1u << 2;
        public const uint Lamp = 1u << 3;
        public const uint Plant = 1u << 4;
        public const uint Screen = 1u << 5;
        public const uint Storage = 1u << 6;
        public const uint Bathtub = 1u << 7;
        public const uint Chair = 1u << 8;
        public const uint Dishwasher = 1u << 9;
        public const uint Fireplace = 1u << 10;
        public const uint Oven = 1u << 11;
        public const uint Refrigerator = 1u << 12;
        public const uint Sink = 1u << 13;
        public const uint Stairs = 1u << 14;
        public const uint Stove = 1u << 15;
        public const uint Toilet = 1u << 16;
        public const uint WasherDryer = 1u << 17;
        public const uint Keyboard = 1u << 18;
        public const uint Mouse = 1u << 19;
        public const uint Laptop = 1u << 20;
        public const uint Other = 1u << 31;
    }

    /// <summary>
    /// The runtimes' names for room structure and furniture, folded onto the Spatial Editor's tag words: a port of
    /// Companion-Scan's src/shared/scene-labels.ts (<c>normalizeSceneLabel</c>, <c>isStructuralTag</c>,
    /// <c>defaultCategoryForTag</c>), so a Unity scan names a Space Setup couch "sofa" and a screen "tv" as the web
    /// scanner does. This is the export's vocabulary; <see cref="Vocabulary.TagVocabulary"/> stays the tracker's (it folds
    /// sofa into couch so one object stays one track).
    /// </summary>
    public static class SceneLabels
    {
        /// <summary>Runtime label (lowercase, single spaces) to tag. A null tag means structure without a usable class.</summary>
        private static readonly Dictionary<string, string> TagByKey = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "floor", "floor" },
            { "ceiling", "ceiling" },
            { "wall", "wall" },
            { "wall face", "wall" },
            { "invisible wall face", "wall" },
            { "inner wall face", "wall" },
            { "door", "door" },
            { "door frame", "door" },
            { "window", "window" },
            { "window frame", "window" },
            { "opening", "door" },
            { "stairs", "stair" },
            { "stair", "stair" },
            { "table", "table" },
            { "desk", "desk" },
            { "couch", "sofa" },
            { "sofa", "sofa" },
            { "seat", "chair" },
            { "chair", "chair" },
            { "bed", "bed" },
            { "shelf", "shelf" },
            { "storage", "cabinet" },
            { "cabinet", "cabinet" },
            { "wardrobe", "wardrobe" },
            { "screen", "tv" },
            { "tv", "tv" },
            { "monitor", "monitor" },
            { "laptop", "laptop" },
            { "lamp", "lamp" },
            { "plant", "plant" },
            { "wall art", "picture" },
            { "picture", "picture" },
            { "refrigerator", "appliance" },
            { "fridge", "appliance" },
            { "oven", "appliance" },
            { "stove", "appliance" },
            { "washer", "appliance" },
            { "dryer", "appliance" },
            { "dishwasher", "appliance" },
            { "sink", "sink" },
            { "toilet", "toilet" },
            { "bathtub", "tub" },
            { "tub", "tub" },
            { "shower", "shower" },
            { "counter", "countertop" },
            { "countertop", "countertop" },
            { "fireplace", "structural" },
            { "column", "column" },
            { "global mesh", null },
            { "room mesh", null },
            { "other", "unknown" },
            { "none", null },
        };

        /// <summary>Tags that are room structure rather than objects: drawn as walls, floors and openings on the map.</summary>
        public static readonly IReadOnlyList<string> StructuralTags = Array.AsReadOnly(new[]
        {
            "wall", "floor", "ceiling", "door", "window", "stair", "column", "ramp", "structural",
        });

        /// <summary>
        /// The short list a person picks a label from in the headset: the Spatial Editor's own headset list
        /// (<c>LABEL_CHOICES</c>, src/viewer/xr-world-model.ts), in its order. "other" is for anything else.
        /// </summary>
        public static readonly IReadOnlyList<string> QuickLabels = Array.AsReadOnly(new[]
        {
            "chair", "table", "sofa", "bed", "lamp", "tv", "shelf", "desk", "plant", "door", "window", "other",
        });

        /// <summary>
        /// The general nouns the Scan server's vision model is asked to name things with (<c>CORE_LABELS</c> of its
        /// <c>/infer</c> prompt), in its order. The model may also answer with another single general noun.
        /// </summary>
        public static readonly IReadOnlyList<string> VisionLabels = Array.AsReadOnly(new[]
        {
            "sofa", "chair", "table", "desk", "tv", "monitor", "lamp", "plant", "bed", "shelf", "cabinet", "door", "window",
            "rug", "sink", "counter", "picture", "pillow", "tree", "bush",
        });

        private static readonly Regex Separators = new Regex("[_-]+");
        private static readonly Regex Spaces = new Regex(@"\s+");
        private static readonly Regex SingleWord = new Regex("^[a-z]+$", RegexOptions.ECMAScript);

        /// <summary>A runtime's label in the key form of the table: lowercase, <c>_</c> and <c>-</c> as spaces, single spaces (<c>sceneLabelKey</c>).</summary>
        public static string Key(string raw)
        {
            if (raw == null) return string.Empty;
            return Spaces.Replace(Separators.Replace(raw.Trim().ToLowerInvariant(), " "), " ");
        }

        /// <summary>
        /// The tag for a runtime's scene label (<c>normalizeSceneLabel</c>). An unknown label keeps its key form as the tag
        /// when it is a single word, so nothing is lost; empty or missing gives null. The raw label is the caller's to keep.
        /// </summary>
        public static string Normalize(string raw)
        {
            if (raw == null || raw.Trim().Length == 0) return null;
            string key = Key(raw);
            if (TagByKey.TryGetValue(key, out string tag)) return tag;
            return SingleWord.IsMatch(key) ? key : null;
        }

        /// <summary>True for room structure (<c>isStructuralTag</c>).</summary>
        public static bool IsStructural(string tag)
        {
            if (tag == null) return false;
            foreach (string structural in StructuralTags)
            {
                if (string.Equals(structural, tag, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        /// <summary>
        /// Memory's broad category for a tag, for an object's <c>category</c> fact when nothing better is known
        /// (<c>defaultCategoryForTag</c>). Null for structure and unknowns.
        /// </summary>
        public static string DefaultCategory(string tag)
        {
            switch (tag)
            {
                case "chair":
                case "table":
                case "sofa":
                case "bed":
                case "desk":
                case "shelf":
                case "wardrobe":
                case "cabinet":
                    return "furniture";
                case "monitor":
                case "tv":
                case "laptop":
                    return "electronics";
                case "lamp":
                case "light-fixture":
                    return "lighting";
                case "appliance":
                    return "appliance";
                case "sink":
                case "toilet":
                case "tub":
                case "shower":
                case "countertop":
                case "outlet":
                case "switch":
                case "vent":
                case "radiator":
                    return "fixture";
                case "plant":
                    return "plant";
                case "picture":
                case "rug":
                case "pillow":
                    return "decor";
                default:
                    return null;
            }
        }

        /// <summary>
        /// Meta's own label for a plane's AR Foundation classification bits, most specific first (a wall with art on it is
        /// WALL_ART): the names of Meta's scene model that Meta OpenXR maps to <c>PlaneClassifications</c>. Null when no bit
        /// is set.
        /// </summary>
        public static string MetaPlaneLabel(uint classifications)
        {
            if ((classifications & PlaneClasses.Floor) != 0) return "FLOOR";
            if ((classifications & PlaneClasses.Ceiling) != 0) return "CEILING";
            if ((classifications & PlaneClasses.DoorFrame) != 0) return "DOOR_FRAME";
            if ((classifications & PlaneClasses.WindowFrame) != 0) return "WINDOW_FRAME";
            if ((classifications & PlaneClasses.WallArt) != 0) return "WALL_ART";
            if ((classifications & PlaneClasses.InvisibleWallFace) != 0) return "INVISIBLE_WALL_FACE";
            if ((classifications & PlaneClasses.InnerWallFace) != 0) return "INNER_WALL_FACE";
            if ((classifications & PlaneClasses.WallFace) != 0) return "WALL_FACE";
            if ((classifications & PlaneClasses.Table) != 0) return "TABLE";
            if ((classifications & PlaneClasses.Couch) != 0) return "COUCH";
            if ((classifications & PlaneClasses.Seat) != 0) return "SEAT";
            if ((classifications & PlaneClasses.Other) != 0) return "OTHER";
            return null;
        }

        /// <summary>
        /// Meta's own label for a bounding box's classification bits, in the order Meta lists them, as the upper-case
        /// name of AR Foundation's <c>BoundingBoxClassifications</c> value (WASHER_DRYER for WasherDryer). Null when none.
        /// </summary>
        public static string MetaBoxLabel(uint classifications)
        {
            if ((classifications & BoxClasses.Couch) != 0) return "COUCH";
            if ((classifications & BoxClasses.Table) != 0) return "TABLE";
            if ((classifications & BoxClasses.Bed) != 0) return "BED";
            if ((classifications & BoxClasses.Lamp) != 0) return "LAMP";
            if ((classifications & BoxClasses.Plant) != 0) return "PLANT";
            if ((classifications & BoxClasses.Screen) != 0) return "SCREEN";
            if ((classifications & BoxClasses.Storage) != 0) return "STORAGE";
            if ((classifications & BoxClasses.Bathtub) != 0) return "BATHTUB";
            if ((classifications & BoxClasses.Chair) != 0) return "CHAIR";
            if ((classifications & BoxClasses.Dishwasher) != 0) return "DISHWASHER";
            if ((classifications & BoxClasses.Fireplace) != 0) return "FIREPLACE";
            if ((classifications & BoxClasses.Oven) != 0) return "OVEN";
            if ((classifications & BoxClasses.Refrigerator) != 0) return "REFRIGERATOR";
            if ((classifications & BoxClasses.Sink) != 0) return "SINK";
            if ((classifications & BoxClasses.Stairs) != 0) return "STAIRS";
            if ((classifications & BoxClasses.Stove) != 0) return "STOVE";
            if ((classifications & BoxClasses.Toilet) != 0) return "TOILET";
            if ((classifications & BoxClasses.WasherDryer) != 0) return "WASHER_DRYER";
            if ((classifications & BoxClasses.Keyboard) != 0) return "KEYBOARD";
            if ((classifications & BoxClasses.Mouse) != 0) return "MOUSE";
            if ((classifications & BoxClasses.Laptop) != 0) return "LAPTOP";
            if ((classifications & BoxClasses.Other) != 0) return "OTHER";
            return null;
        }

        /// <summary>
        /// The label an object from the scene gets in the export (a detection's <c>label</c> must not be empty): its tag,
        /// else the key form of the runtime's words ("washer dryer"), else "object". A tag of "unknown" (Meta's OTHER)
        /// becomes "object" too: it names nothing.
        /// </summary>
        public static string ObjectLabel(string tag, string raw)
        {
            if (!string.IsNullOrEmpty(tag) && tag != "unknown") return tag;
            string key = Key(raw);
            if (key.Length > 0 && key != "other" && key != "none") return key;
            return "object";
        }

        /// <summary>
        /// True when two labels can name the same object, for adopting a detection onto a scene volume: equal after
        /// folding through the scene table, or in one of the families Companion-Scan's scene raycast pairs (sofa and
        /// couch, tv and monitor and screen, cabinet and shelf and storage, table and desk).
        /// </summary>
        public static bool SameThing(string a, string b)
        {
            string ta = Normalize(a);
            string tb = Normalize(b);
            if (ta == null || tb == null || ta == "unknown" || tb == "unknown") return false;
            if (ta == tb) return true;
            return Family(ta) != null && Family(ta) == Family(tb);
        }

        private static string Family(string tag)
        {
            switch (tag)
            {
                case "tv":
                case "monitor":
                    return "screen";
                case "cabinet":
                case "shelf":
                case "wardrobe":
                    return "storage";
                case "table":
                case "desk":
                    return "table";
                default:
                    return null;
            }
        }
    }
}

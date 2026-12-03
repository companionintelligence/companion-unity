using System;
using System.Collections.Generic;

namespace Companion.Perception.Vocabulary
{
    /// <summary>
    /// The default tag table: the one place where the scanner's words are decided. One row per canonical tag, and the
    /// types a person picks from in each group (<see cref="TagGroups"/>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// To add a synonym, add the phrase (singular, any case) to the row of the tag it means. To add a tag, add a row
    /// with the Meta label it stands for (<see cref="MetaLabels.Other"/> when Meta has no label) and its group, and offer
    /// it in that group's choices. The tests check the whole table: every tag is canonical, every synonym normalizes to
    /// its row's tag, no phrase is in two rows, and every choice is a phrase of its own group.
    /// </para>
    /// <para>
    /// The choices behind the rows: a tag is the lower-case word the web Scan app and Meta's own label share ("couch",
    /// "screen", "wall art"), so one name covers the headset's label, the scanner's detector class and the web app.
    /// Synonyms that detectors swap for each other share a tag so one object stays one track (sofa and couch; TV,
    /// television and monitor are all a "screen"). A distinct class that Meta lumps into one label keeps its own tag
    /// (shelf and cabinet are both STORAGE, desk and table are both TABLE). Meta has no label for a chair, a cup or a
    /// laptop, so those are OTHER, but each is a tag, so tracking can tell a cup from a chair.
    /// </para>
    /// <para>
    /// A group is where a person looks for a type, so a synonym can be in another group than its tag
    /// (<see cref="TagEntry.With"/>): a bookcase is furniture and a wall shelf part of the room, but detectors call one
    /// thing either, so both stay a "shelf" to tracking.
    /// </para>
    /// </remarks>
    internal static class DefaultTags
    {
        private static readonly TagEntry[] Rows =
        {
            // Meta's room structure and furniture labels.
            new TagEntry("floor", MetaLabels.Floor, TagGroup.Architecture, "flooring"),
            new TagEntry("ceiling", MetaLabels.Ceiling, TagGroup.Architecture),
            new TagEntry("wall", MetaLabels.WallFace, TagGroup.Architecture, "wall face"),
            new TagEntry("invisible wall", MetaLabels.InvisibleWallFace, TagGroup.Architecture, "invisible wall face"),
            new TagEntry("door", MetaLabels.DoorFrame, TagGroup.Architecture, "door frame", "doorframe", "doorway", "door way"),
            new TagEntry("window", MetaLabels.WindowFrame, TagGroup.Architecture, "window frame", "windowframe"),
            new TagEntry("wall art", MetaLabels.WallArt, TagGroup.Decor, "picture frame", "picture", "painting", "poster", "artwork", "photo frame", "framed picture", "wall picture"),
            new TagEntry("couch", MetaLabels.Couch, TagGroup.Furniture, "sofa", "sofa bed", "sofabed", "loveseat", "love seat", "settee", "sectional", "sectional sofa"),
            new TagEntry("table", MetaLabels.Table, TagGroup.Furniture, "coffee table", "dining table", "side table", "end table", "kitchen table", "dinner table"),
            new TagEntry("desk", MetaLabels.Table, TagGroup.Furniture, "writing desk", "office desk", "computer desk"),
            new TagEntry("bed", MetaLabels.Bed, TagGroup.Furniture, "bed frame", "bunk bed", "double bed", "mattress"),
            new TagEntry("lamp", MetaLabels.Lamp, TagGroup.Decor, "floor lamp", "table lamp", "desk lamp", "reading lamp", "standing lamp"),
            new TagEntry("plant", MetaLabels.Plant, TagGroup.Decor, "houseplant", "house plant", "potted plant", "indoor plant"),
            new TagEntry("screen", MetaLabels.Screen, TagGroup.Devices, "tv", "tv screen", "tv set", "television", "television set", "monitor", "computer monitor", "computer screen", "display", "flat screen", "flatscreen"),
            new TagEntry("shelf", MetaLabels.Storage, TagGroup.Architecture, "shelving", "shelving unit")
                .With(TagGroup.Furniture, "bookshelf", "book shelf", "bookcase"),
            new TagEntry("cabinet", MetaLabels.Storage, TagGroup.Architecture, "cupboard", "closet")
                .With(TagGroup.Furniture, "wardrobe", "dresser", "chest of drawers", "sideboard"),
            new TagEntry("storage", MetaLabels.Storage, TagGroup.Furniture, "storage unit"),
            new TagEntry("global mesh", MetaLabels.GlobalMesh, TagGroup.Other),
            new TagEntry("other", MetaLabels.Other, TagGroup.Other),

            // Things detectors find that Meta has no label for: OTHER, but valid tags.
            new TagEntry("chair", MetaLabels.Other, TagGroup.Furniture, "armchair", "office chair", "desk chair", "dining chair"),
            new TagEntry("cup", MetaLabels.Other, TagGroup.Stuff, "coffee cup", "tea cup", "teacup"),
            new TagEntry("mug", MetaLabels.Other, TagGroup.Stuff, "coffee mug"),
            new TagEntry("bottle", MetaLabels.Other, TagGroup.Stuff, "water bottle"),
            new TagEntry("bowl", MetaLabels.Other, TagGroup.Stuff),
            new TagEntry("book", MetaLabels.Other, TagGroup.Stuff),
            new TagEntry("laptop", MetaLabels.Other, TagGroup.Devices, "laptop computer", "notebook computer"),
            new TagEntry("keyboard", MetaLabels.Other, TagGroup.Devices),
            new TagEntry("phone", MetaLabels.Other, TagGroup.Devices, "cell phone", "cellphone", "mobile phone", "smartphone", "telephone"),
            new TagEntry("remote control", MetaLabels.Other, TagGroup.Devices, "remote", "tv remote", "remote controller"),
            new TagEntry("vase", MetaLabels.Other, TagGroup.Decor),
            new TagEntry("clock", MetaLabels.Other, TagGroup.Decor, "wall clock", "alarm clock"),
            new TagEntry("box", MetaLabels.Other, TagGroup.Stuff, "cardboard box"),
            new TagEntry("bag", MetaLabels.Other, TagGroup.Stuff),
            new TagEntry("pillow", MetaLabels.Other, TagGroup.Decor, "cushion", "throw pillow"),

            // The rest of the Scan server's vision prompt (CORE_LABELS): a tree and a bush are plants to Meta, but their own tags.
            new TagEntry("rug", MetaLabels.Other, TagGroup.Decor, "carpet", "area rug"),
            new TagEntry("sink", MetaLabels.Other, TagGroup.Architecture, "basin", "washbasin", "kitchen sink", "bathroom sink"),
            new TagEntry("counter", MetaLabels.Other, TagGroup.Architecture, "countertop", "kitchen counter", "worktop"),
            new TagEntry("tree", MetaLabels.Plant, TagGroup.Decor),
            new TagEntry("bush", MetaLabels.Plant, TagGroup.Decor, "shrub", "hedge"),

            // The rest of what a person finds in the groups (TagGroups): a home's rooms, its furniture and its things.
            new TagEntry("fireplace", MetaLabels.Other, TagGroup.Architecture, "fire place", "hearth", "mantel", "mantelpiece"),
            new TagEntry("stairs", MetaLabels.Other, TagGroup.Architecture, "stair", "staircase", "stairway", "stairwell", "steps", "flight of stairs"),
            new TagEntry("toilet", MetaLabels.Other, TagGroup.Architecture, "wc", "lavatory", "commode"),
            new TagEntry("bathtub", MetaLabels.Other, TagGroup.Architecture, "bath tub", "bath", "tub"),
            new TagEntry("shower", MetaLabels.Other, TagGroup.Architecture, "shower stall", "shower cubicle", "shower enclosure"),
            new TagEntry("radiator", MetaLabels.Other, TagGroup.Architecture),

            new TagEntry("nightstand", MetaLabels.Table, TagGroup.Furniture, "night stand", "bedside table", "bedside cabinet", "night table"),
            new TagEntry("stool", MetaLabels.Other, TagGroup.Furniture, "bar stool", "barstool", "step stool", "kitchen stool"),
            new TagEntry("bench", MetaLabels.Other, TagGroup.Furniture, "bench seat", "garden bench", "park bench"),
            new TagEntry("ottoman", MetaLabels.Other, TagGroup.Furniture, "footstool", "foot stool", "pouf", "pouffe", "footrest", "foot rest"),

            new TagEntry("mirror", MetaLabels.Other, TagGroup.Decor, "wall mirror", "floor mirror", "vanity mirror"),
            new TagEntry("curtain", MetaLabels.Other, TagGroup.Decor, "drape", "drapery", "window curtain", "blind", "window blind"),
            new TagEntry("candle", MetaLabels.Other, TagGroup.Decor),

            new TagEntry("mouse", MetaLabels.Other, TagGroup.Devices, "computer mouse", "wireless mouse"),
            new TagEntry("tablet", MetaLabels.Other, TagGroup.Devices, "tablet computer"),
            new TagEntry("computer", MetaLabels.Other, TagGroup.Devices, "desktop computer", "pc", "computer tower", "personal computer"),
            new TagEntry("printer", MetaLabels.Other, TagGroup.Devices, "inkjet printer", "laser printer"),
            new TagEntry("speaker", MetaLabels.Other, TagGroup.Devices, "loudspeaker", "smart speaker", "bluetooth speaker", "sound bar", "soundbar"),
            new TagEntry("game console", MetaLabels.Other, TagGroup.Devices, "games console", "video game console", "gaming console"),
            new TagEntry("router", MetaLabels.Other, TagGroup.Devices, "wifi router", "wi fi router", "wireless router", "modem"),
            new TagEntry("camera", MetaLabels.Other, TagGroup.Devices, "digital camera", "webcam", "web cam", "web camera", "security camera", "video camera", "camcorder"),
            // A pair by name, as "stairs" is: its tag keeps the "s" (TagText).
            new TagEntry("headphones", MetaLabels.Other, TagGroup.Devices, "headphone", "headset", "gaming headset", "earphones", "earphone", "earbud"),
            new TagEntry("projector", MetaLabels.Other, TagGroup.Devices, "video projector", "beamer"),

            // "refridgerator" is a common misspelling, and what a person may type.
            new TagEntry("refrigerator", MetaLabels.Other, TagGroup.Appliances, "fridge", "refridgerator", "fridge freezer", "freezer", "refrigerator freezer", "mini fridge", "minifridge"),
            new TagEntry("stove", MetaLabels.Other, TagGroup.Appliances, "cooktop", "cook top", "stovetop", "stove top", "cooker", "hob", "range cooker", "kitchen range", "gas stove", "electric stove"),
            new TagEntry("oven", MetaLabels.Other, TagGroup.Appliances, "wall oven", "toaster oven"),
            new TagEntry("microwave", MetaLabels.Other, TagGroup.Appliances, "microwave oven"),
            new TagEntry("dishwasher", MetaLabels.Other, TagGroup.Appliances, "dish washer"),
            new TagEntry("dryer", MetaLabels.Other, TagGroup.Appliances, "clothes dryer", "tumble dryer", "tumble drier", "clothes drier"),
            new TagEntry("washer", MetaLabels.Other, TagGroup.Appliances, "washing machine", "clothes washer", "laundry machine", "washer dryer"),
            new TagEntry("toaster", MetaLabels.Other, TagGroup.Appliances),
            new TagEntry("kettle", MetaLabels.Other, TagGroup.Appliances, "electric kettle", "tea kettle"),
            new TagEntry("coffee maker", MetaLabels.Other, TagGroup.Appliances, "coffee machine", "coffeemaker", "espresso machine"),
            new TagEntry("fan", MetaLabels.Other, TagGroup.Appliances, "ceiling fan", "desk fan", "floor fan", "electric fan"),
            new TagEntry("air conditioner", MetaLabels.Other, TagGroup.Appliances, "air conditioning", "air conditioning unit", "aircon", "ac unit"),
            new TagEntry("heater", MetaLabels.Other, TagGroup.Appliances, "space heater", "electric heater", "portable heater"),
            new TagEntry("vacuum", MetaLabels.Other, TagGroup.Appliances, "vacuum cleaner", "hoover", "robot vacuum"),
            new TagEntry("blender", MetaLabels.Other, TagGroup.Appliances, "food processor", "smoothie maker", "hand blender", "immersion blender"),
            // "hair drier" is how COCO-trained detectors spell it.
            new TagEntry("hair dryer", MetaLabels.Other, TagGroup.Appliances, "hair drier", "hairdryer", "blow dryer", "blow drier", "blowdryer"),

            // A dishcloth and a towel are one thing to tracking; "dish clothes" is how it is often written.
            new TagEntry("tool", MetaLabels.Other, TagGroup.Stuff, "hand tool", "power tool", "toolbox", "tool box", "toolkit", "tool kit", "hammer", "screwdriver", "wrench", "spanner", "drill", "pliers", "saw"),
            new TagEntry("dish", MetaLabels.Other, TagGroup.Stuff, "plate", "dinner plate", "saucer", "dishware", "crockery", "tableware"),
            // Plural-only words ("pants", "jeans") stay their own tags: the vocabulary's tests use them for its plural rules.
            new TagEntry("clothing", MetaLabels.Other, TagGroup.Stuff, "clothes", "garment", "laundry", "shirt", "t shirt", "jacket", "coat", "sweater", "jumper", "hoodie", "dress", "skirt"),
            new TagEntry("towel", MetaLabels.Other, TagGroup.Stuff, "dishcloth", "dish cloth", "dishclothes", "dish clothes", "dish towel", "tea towel", "kitchen towel", "hand towel", "bath towel", "washcloth", "wash cloth"),
            new TagEntry("basket", MetaLabels.Other, TagGroup.Stuff, "laundry basket", "wicker basket", "hamper", "laundry hamper"),
            new TagEntry("toy", MetaLabels.Other, TagGroup.Stuff, "stuffed animal", "teddy bear", "plush toy", "soft toy"),
            new TagEntry("shoe", MetaLabels.Other, TagGroup.Stuff, "sneaker", "boot", "sandal", "slipper"),
            new TagEntry("trash can", MetaLabels.Other, TagGroup.Stuff, "trash", "trash bin", "garbage can", "garbage bin", "waste bin", "wastebasket", "waste basket", "rubbish bin", "dustbin", "recycling bin", "bin"),
            new TagEntry("cable", MetaLabels.Other, TagGroup.Stuff, "cord", "wire", "power cord", "power cable", "charging cable", "extension cord"),
        };

        // The types a person picks from in each group, in the type page's order: the ones asked for first, then
        // more of the same kind. "dishes", "clothes" and "dishcloth" all stand for the "DishClothes" asked for.
        private static readonly Dictionary<TagGroup, IReadOnlyList<string>> Choices = new Dictionary<TagGroup, IReadOnlyList<string>>
        {
            { TagGroup.Architecture, Array.AsReadOnly(new[] { "door", "window", "shelf", "fireplace", "stairs", "sink", "cabinet", "counter", "toilet", "bathtub", "shower", "radiator" }) },
            { TagGroup.Furniture, Array.AsReadOnly(new[] { "table", "chair", "couch", "bed", "bookcase", "desk", "dresser", "wardrobe", "nightstand", "stool", "bench", "ottoman" }) },
            { TagGroup.Decor, Array.AsReadOnly(new[] { "lamp", "vase", "picture", "rug", "clock", "plant", "mirror", "pillow", "curtain", "candle", "tree", "bush" }) },
            { TagGroup.Devices, Array.AsReadOnly(new[] { "laptop", "keyboard", "mouse", "monitor", "tv", "phone", "tablet", "computer", "printer", "speaker", "headphones", "camera", "projector", "game console", "router", "remote control" }) },
            { TagGroup.Appliances, Array.AsReadOnly(new[] { "refrigerator", "stove", "dryer", "washer", "oven", "microwave", "dishwasher", "toaster", "kettle", "coffee maker", "blender", "fan", "air conditioner", "heater", "vacuum", "hair dryer" }) },
            { TagGroup.Stuff, Array.AsReadOnly(new[] { "tools", "mug", "dishes", "clothes", "dishcloth", "towel", "cup", "bottle", "bowl", "book", "box", "bag", "basket", "toy", "shoe", "trash can", "cable" }) },
            { TagGroup.Other, Array.AsReadOnly(new string[0]) },
        };

        /// <summary>The rows, in table order (a read-only view).</summary>
        internal static IReadOnlyList<TagEntry> Entries { get; } = Array.AsReadOnly(Rows);

        /// <summary>The types a person picks from in <paramref name="group"/>, in order; none for an unknown group.</summary>
        internal static IReadOnlyList<string> ChoicesIn(TagGroup group)
        {
            return Choices.TryGetValue(group, out IReadOnlyList<string> choices) ? choices : Array.Empty<string>();
        }
    }
}

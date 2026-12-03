using System;
using System.Collections.Generic;

namespace Companion.Perception.Vocabulary
{
    /// <summary>
    /// The groups a person finds a tag's type in, in the order the type page shows them. A group is a person's way of
    /// finding a type, not tracking's: a bookcase is furniture to a person and a shelf to tracking, so one object stays one
    /// track whichever word a detector used (<see cref="TagVocabulary.GroupOf"/>).
    /// </summary>
    public enum TagGroup
    {
        /// <summary>The room and what is built into it: doors, windows, shelves, a fireplace, stairs, sinks, cabinets, counters.</summary>
        Architecture,

        /// <summary>Tables, chairs, couches, beds, bookcases.</summary>
        Furniture,

        /// <summary>Lamps, vases, pictures, rugs, clocks, plants.</summary>
        Decor,

        /// <summary>Laptops, keyboards, mice, monitors, TVs.</summary>
        Devices,

        /// <summary>Refrigerators, stoves, dryers, washers.</summary>
        Appliances,

        /// <summary>The small things: tools, mugs, dishes, clothes.</summary>
        Stuff,

        /// <summary>Anything else, and every word the vocabulary does not know.</summary>
        Other,
    }

    /// <summary>The groups in order, and the types a person picks from in each (the default vocabulary's words).</summary>
    public static class TagGroups
    {
        /// <summary>Every group, in the type page's order; <see cref="TagGroup.Other"/> last.</summary>
        public static IReadOnlyList<TagGroup> All { get; } = Array.AsReadOnly(new[]
        {
            TagGroup.Architecture, TagGroup.Furniture, TagGroup.Decor, TagGroup.Devices, TagGroup.Appliances, TagGroup.Stuff, TagGroup.Other,
        });

        /// <summary>The group's name as a person reads it: "Architecture".</summary>
        public static string Name(TagGroup group)
        {
            return group.ToString();
        }

        /// <summary>
        /// The types a person picks from in <paramref name="group"/>, in the type page's order: the ones asked for first,
        /// then more of the same kind. Each is a phrase of <see cref="TagVocabulary.Default"/> in that group, and no phrase
        /// is in two groups (the tests check both). <see cref="TagGroup.Other"/> has none: a person names the type.
        /// </summary>
        public static IReadOnlyList<string> Choices(TagGroup group)
        {
            return DefaultTags.ChoicesIn(group);
        }
    }
}

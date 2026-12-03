using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace Companion.Perception.Vocabulary
{
    /// <summary>
    /// One row of the vocabulary: a canonical tag, the Meta label it stands for, the group a person finds it in, and the
    /// other phrases that mean the same thing. A row is plain data; <see cref="TagVocabulary"/> checks it when the table
    /// is built.
    /// </summary>
    public sealed class TagEntry
    {
        private static readonly IReadOnlyDictionary<string, TagGroup> NoSynonymGroups =
            new ReadOnlyDictionary<string, TagGroup>(new Dictionary<string, TagGroup>());

        /// <summary>Creates a row in <see cref="TagGroup.Other"/>.</summary>
        /// <param name="tag">The canonical tag: lower case, singular, words separated by single spaces ("wall art").</param>
        /// <param name="semantic">One of the 16 <see cref="MetaLabels"/>; <see cref="MetaLabels.Other"/> when Meta has no label.</param>
        /// <param name="synonyms">Other phrases for the same thing, written singular; plurals, case, articles and punctuation are handled for them.</param>
        public TagEntry(string tag, string semantic, params string[] synonyms)
            : this(tag, semantic, TagGroup.Other, synonyms)
        {
        }

        /// <summary>Creates a row a person finds in <paramref name="group"/>.</summary>
        /// <param name="tag">The canonical tag: lower case, singular, words separated by single spaces ("wall art").</param>
        /// <param name="semantic">One of the 16 <see cref="MetaLabels"/>; <see cref="MetaLabels.Other"/> when Meta has no label.</param>
        /// <param name="group">The group of the tag and its synonyms (<see cref="With"/> files a synonym in another).</param>
        /// <param name="synonyms">Other phrases for the same thing, written singular; plurals, case, articles and punctuation are handled for them.</param>
        public TagEntry(string tag, string semantic, TagGroup group, params string[] synonyms)
            : this(tag, semantic, group, synonyms == null ? Array.Empty<string>() : (string[])synonyms.Clone(), NoSynonymGroups)
        {
        }

        private TagEntry(string tag, string semantic, TagGroup group, string[] synonyms, IReadOnlyDictionary<string, TagGroup> synonymGroups)
        {
            Tag = tag;
            Semantic = semantic;
            Group = group;
            Synonyms = Array.AsReadOnly(synonyms);
            SynonymGroups = synonymGroups;
        }

        /// <summary>The canonical tag.</summary>
        public string Tag { get; }

        /// <summary>The Meta label of the tag, one of <see cref="MetaLabels.All"/>.</summary>
        public string Semantic { get; }

        /// <summary>The group a person finds the tag in.</summary>
        public TagGroup Group { get; }

        /// <summary>The other phrases that normalize to <see cref="Tag"/>, those <see cref="With"/> added included.</summary>
        public IReadOnlyList<string> Synonyms { get; }

        /// <summary>The synonyms a person finds in another group than <see cref="Group"/>, as written (<see cref="With"/>).</summary>
        public IReadOnlyDictionary<string, TagGroup> SynonymGroups { get; }

        /// <summary>
        /// This row with more synonyms, which a person finds in <paramref name="group"/>. They still normalize to
        /// <see cref="Tag"/>, so one object stays one track whichever word a detector used (a "bookcase" is a "shelf" to
        /// tracking), but a person finds them where they belong (a bookcase is furniture; a shelf is part of the room).
        /// </summary>
        /// <param name="group">The group of the phrases.</param>
        /// <param name="synonyms">The phrases, written singular.</param>
        public TagEntry With(TagGroup group, params string[] synonyms)
        {
            if (synonyms == null || synonyms.Length == 0)
            {
                return this;
            }

            var groups = SynonymGroups.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            foreach (string synonym in synonyms)
            {
                // A phrase written twice is the vocabulary's to refuse, with the rest of the table's duplicates.
                if (synonym != null && !groups.ContainsKey(synonym))
                {
                    groups.Add(synonym, group);
                }
            }

            return new TagEntry(Tag, Semantic, Group, Synonyms.Concat(synonyms).ToArray(), new ReadOnlyDictionary<string, TagGroup>(groups));
        }
    }
}

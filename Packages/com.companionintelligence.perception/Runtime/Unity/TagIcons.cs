using Companion.Core.UI;
using Companion.Perception.Vocabulary;

namespace Companion.Perception
{
    /// <summary>
    /// The icon of an object's type, for a pin's card and the scan app's tag pages: the icon of the word itself where
    /// core's icons know it ("dresser", "bookcase"), else of its tag, as the vocabulary folds a detector's words into one
    /// ("sofa bed" is a couch, "cell phones" a phone, "hair drier" a hair dryer), else a plain tag.
    /// </summary>
    public static class TagIcons
    {
        /// <summary>The icon for <paramref name="label"/>, an object's type as a person or a detector gave it.</summary>
        public static UiIcon For(string label)
        {
            UiIcon icon = UiIcons.ForLabel(label);
            return icon != UiIcon.Tag ? icon : UiIcons.ForLabel(TagVocabulary.Default.Normalize(label));
        }
    }
}

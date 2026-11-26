using System;

namespace Companion.AI
{
    /// <summary>How the companion appears: the CI Companion model, or the Green Orb (<c>OrbAvatar</c>).</summary>
    public enum AvatarStyle
    {
        Model,
        GreenOrb
    }

    /// <summary>
    /// The avatar choice in Settings: its labels, its order, and how it is stored. The stored value of the orb is
    /// <c>orb:green</c>, the source companion-avatar's web app selects the same orb by.
    /// </summary>
    public static class AvatarStyles
    {
        /// <summary>The PlayerPrefs key the choice is stored under.</summary>
        public const string PreferenceKey = "companion.avatar.style";

        public const string ModelValue = "model";
        public const string GreenOrbValue = "orb:green";

        private static readonly AvatarStyle[] Order = { AvatarStyle.Model, AvatarStyle.GreenOrb };

        public static string Label(AvatarStyle style) => style == AvatarStyle.GreenOrb ? "Green Orb" : "CI Companion";

        public static string Detail(AvatarStyle style) => style == AvatarStyle.GreenOrb
            ? "A floating ball of light that glows and sends out rings as it speaks."
            : "The CI Companion model, with lip sync, gaze and blinks.";

        /// <summary>The next choice, <paramref name="step"/> places along (negative goes back), wrapping round.</summary>
        public static AvatarStyle Cycle(AvatarStyle style, int step)
        {
            int index = Array.IndexOf(Order, style);
            if (index < 0) index = 0;
            int n = Order.Length;
            return Order[((index + step) % n + n) % n];
        }

        public static string Store(AvatarStyle style) => style == AvatarStyle.GreenOrb ? GreenOrbValue : ModelValue;

        /// <summary>
        /// A stored or typed choice: <c>orb:green</c>, <c>orb</c> or <c>green orb</c> (any case) is the orb; anything else,
        /// including nothing, is the model.
        /// </summary>
        public static AvatarStyle Parse(string value)
        {
            string text = (value ?? string.Empty).Trim().ToLowerInvariant();
            return text == GreenOrbValue || text == "orb" || text == "green orb" ? AvatarStyle.GreenOrb : AvatarStyle.Model;
        }
    }
}

using Companion.Core.Devices;
using UnityEngine;

namespace Companion.Core.UI
{
    /// <summary>How a button reads: what it does to the scan or the data, at a glance.</summary>
    public enum ButtonTone
    {
        /// <summary>Most buttons: the theme's button fill and light ink.</summary>
        Normal,
        /// <summary>The page's main action (Start scan, Allow): the accent fill with dark ink.</summary>
        Primary,
        /// <summary>Stops something that is running (Stop scan): a red fill.</summary>
        Danger,
        /// <summary>Deletes or takes back (Withdraw, Delete): the normal fill with red ink, so it stands apart without shouting.</summary>
        Caution,
    }

    /// <summary>
    /// Colours for world-space panels, per kind of display. The brand colours are the CI canon
    /// (<c>@companionintelligence/tokens</c> v0.3: phthalo <c>#0a6358</c>, sage <c>#c5e8dc</c>).
    /// <para>On see-through glasses (an additive display) black draws as transparent and dark colours fade, so the
    /// panel there is a bright frame with bright text over a nearly invisible fill. On passthrough headsets, phones
    /// and desktops the panel is a dark phthalo card.</para>
    /// </summary>
    public readonly struct UiTheme
    {
        public Color Panel { get; }
        public Color Frame { get; }
        public Color Title { get; }
        public Color Body { get; }
        public Color Accent { get; }
        public Color Button { get; }
        public Color ButtonText { get; }
        /// <summary>Ink on the accent fill of a primary button.</summary>
        public Color PrimaryText { get; }
        /// <summary>The fill of a danger button, and the ink of a caution one.</summary>
        public Color Danger { get; }
        public Color DangerText { get; }
        public Color CautionText { get; }

        public UiTheme(Color panel, Color frame, Color title, Color body, Color accent, Color button, Color buttonText)
            : this(panel, frame, title, body, accent, button, buttonText, Hex(0x06201c), Hex(0xc4413c), Hex(0xfff4f3), Hex(0xffaba6))
        {
        }

        public UiTheme(Color panel, Color frame, Color title, Color body, Color accent, Color button, Color buttonText,
                       Color primaryText, Color danger, Color dangerText, Color cautionText)
        {
            Panel = panel;
            Frame = frame;
            Title = title;
            Body = body;
            Accent = accent;
            Button = button;
            ButtonText = buttonText;
            PrimaryText = primaryText;
            Danger = danger;
            DangerText = dangerText;
            CautionText = cautionText;
        }

        public static readonly Color Phthalo = Hex(0x0a6358);
        public static readonly Color Sage = Hex(0xc5e8dc);

        /// <summary>Dark card for opaque and passthrough displays.</summary>
        public static UiTheme Card => new UiTheme(
            panel: Hex(0x0a221f, 0.92f), frame: Phthalo, title: Sage, body: Hex(0xe8f4ef), accent: Hex(0x4fd1b5),
            button: Phthalo, buttonText: Hex(0xf2fbf7),
            primaryText: Hex(0x06201c), danger: Hex(0xc4413c), dangerText: Hex(0xfff4f3), cautionText: Hex(0xffaba6));

        /// <summary>Bright frame and text for additive see-through displays.</summary>
        public static UiTheme Additive => new UiTheme(
            panel: Hex(0x0c2a25, 0.55f), frame: Hex(0x8ff0d4), title: Hex(0xeafff7), body: Hex(0xffffff), accent: Hex(0x8ff0d4),
            button: Hex(0x1f7f70), buttonText: Hex(0xffffff),
            primaryText: Hex(0x06201c), danger: Hex(0xd8534e), dangerText: Hex(0xffffff), cautionText: Hex(0xffc4c0));

        public static UiTheme For(DisplayKind display) => display == DisplayKind.OpticalSeeThrough ? Additive : Card;

        /// <summary>A button's fill for <paramref name="tone"/>.</summary>
        public Color FillFor(ButtonTone tone)
        {
            switch (tone)
            {
                case ButtonTone.Primary: return Accent;
                case ButtonTone.Danger: return Danger;
                default: return Button;
            }
        }

        /// <summary>A button's ink (its icon and label) for <paramref name="tone"/>.</summary>
        public Color InkFor(ButtonTone tone)
        {
            switch (tone)
            {
                case ButtonTone.Primary: return PrimaryText;
                case ButtonTone.Danger: return DangerText;
                case ButtonTone.Caution: return CautionText;
                default: return ButtonText;
            }
        }

        public static Color Hex(int rgb, float alpha = 1f) =>
            new Color(((rgb >> 16) & 0xff) / 255f, ((rgb >> 8) & 0xff) / 255f, (rgb & 0xff) / 255f, alpha);
    }
}

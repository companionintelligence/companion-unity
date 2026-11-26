using Companion.Core.Devices;
using UnityEngine;

namespace Companion.Core.UI
{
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

        public UiTheme(Color panel, Color frame, Color title, Color body, Color accent, Color button, Color buttonText)
        {
            Panel = panel;
            Frame = frame;
            Title = title;
            Body = body;
            Accent = accent;
            Button = button;
            ButtonText = buttonText;
        }

        public static readonly Color Phthalo = Hex(0x0a6358);
        public static readonly Color Sage = Hex(0xc5e8dc);

        /// <summary>Dark card for opaque and passthrough displays.</summary>
        public static UiTheme Card => new UiTheme(
            panel: Hex(0x0a221f, 0.92f), frame: Phthalo, title: Sage, body: Hex(0xe8f4ef), accent: Hex(0x4fd1b5),
            button: Phthalo, buttonText: Hex(0xf2fbf7));

        /// <summary>Bright frame and text for additive see-through displays.</summary>
        public static UiTheme Additive => new UiTheme(
            panel: Hex(0x0c2a25, 0.55f), frame: Hex(0x8ff0d4), title: Hex(0xeafff7), body: Hex(0xffffff), accent: Hex(0x8ff0d4),
            button: Hex(0x1f7f70), buttonText: Hex(0xffffff));

        public static UiTheme For(DisplayKind display) => display == DisplayKind.OpticalSeeThrough ? Additive : Card;

        public static Color Hex(int rgb, float alpha = 1f) =>
            new Color(((rgb >> 16) & 0xff) / 255f, ((rgb >> 8) & 0xff) / 255f, (rgb & 0xff) / 255f, alpha);
    }
}

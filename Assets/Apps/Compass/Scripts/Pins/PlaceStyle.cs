using Companion.Core.UI;
using Companion.Geo.Places;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Apps.Compass
{
    /// <summary>
    /// What a place's category looks like: a colour and an icon, the same on its pin, its card, the place card and the
    /// Categories filter. The colours are data, like the web app's dataPalette.ts, not the theme's. They are ten hues far
    /// enough apart to tell at a glance: at least 18.9 apart (CIEDE2000) for any two, and 16 from the theme's accent, so a
    /// category never looks like a selected or hovered card. Each is light enough that <see cref="Ink"/> reads on it at
    /// 5:1 or better. The palette Compass had until 2026-12-08 had two tans 6.2 apart (Peaks and Historic), and gave your
    /// memories the theme's own mint. Memories take canon's gold, as they do in the web app. The icon carries the category
    /// for anyone who can't tell the colours apart.
    /// </summary>
    public static class PlaceStyle
    {
        /// <summary>An icon's colour on a category's colour: the panel's dark green.</summary>
        public static readonly Color Ink = UiTheme.Hex(0x0a221f);

        // Keep services under the Buildings filter while using a distinct marker on the pin, list and card.
        internal static string Marker(Place place) => place.AmenityLabel == null ? place.Category : place.Amenity;

        /// <summary>A category's colour; an unknown one gets the buildings' grey.</summary>
        public static Color Colour(string category)
        {
            switch (category)
            {
                case "drinking_water": return UiTheme.Hex(0x69d9ff);
                case "toilets": return UiTheme.Hex(0xc6b8ff);
                case "pharmacy": return UiTheme.Hex(0x92e2b2);
                case PlaceCategories.Memories: return UiTheme.Hex(0xf6ac38);
                case PlaceCategories.Wikipedia: return UiTheme.Hex(0xf4f1f0);
                case PlaceCategories.Mountains: return UiTheme.Hex(0xb78663);
                case PlaceCategories.Lakes: return UiTheme.Hex(0x1c96d6);
                case PlaceCategories.Cities: return UiTheme.Hex(0xf3a0cb);
                case PlaceCategories.Parks: return UiTheme.Hex(0x98d385);
                case PlaceCategories.History: return UiTheme.Hex(0xaf9eef);
                case PlaceCategories.Medical: return UiTheme.Hex(0xfb6158);
                case PlaceCategories.Airports: return UiTheme.Hex(0x5ed9fe);
                default: return UiTheme.Hex(0xa5b7b3);
            }
        }

        /// <summary>A category's icon; an unknown one gets a map pin.</summary>
        public static UiIcon Icon(string category)
        {
            switch (category)
            {
                case "drinking_water": return UiIcon.Water;
                case "toilets": return UiIcon.Toilet;
                case "pharmacy": return UiIcon.Hospital;
                case PlaceCategories.Memories: return UiIcon.Pin;
                case PlaceCategories.Wikipedia: return UiIcon.Book;
                case PlaceCategories.Mountains: return UiIcon.Mountain;
                case PlaceCategories.Lakes: return UiIcon.Water;
                case PlaceCategories.Cities: return UiIcon.City;
                case PlaceCategories.Parks: return UiIcon.Tree;
                case PlaceCategories.History: return UiIcon.Monument;
                case PlaceCategories.Medical: return UiIcon.Hospital;
                case PlaceCategories.Airports: return UiIcon.Plane;
                case PlaceCategories.Buildings: return UiIcon.Building;
                default: return UiIcon.Pin;
            }
        }

        /// <summary>
        /// A rounded square of the category's colour, <paramref name="sideMm"/> on a side, with its icon in <see cref="Ink"/>
        /// in the middle. It stops no ray. The caller places it (it is centred in <paramref name="parent"/> until then).
        /// </summary>
        public static Image AddTile(Transform parent, string category, float sideMm)
        {
            Image tile = WorldUi.AddImage(parent, "Category", Colour(category));
            WorldUi.MakeRounded(tile, sideMm * 0.2f);
            tile.raycastTarget = false;
            RectTransform rect = tile.rectTransform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = new Vector2(sideMm, sideMm);
            WorldUi.AddIcon(tile.transform, "Icon", Icon(category), Ink, sideMm * 0.72f);
            return tile;
        }
    }
}

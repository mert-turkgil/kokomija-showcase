using System.Globalization;
using System.Text.RegularExpressions;
using Kokomija.Entity;
using Kokomija.Models.ViewModels;

namespace Kokomija.Services
{
    /// <summary>
    /// A colour from the database as a swatch: its name, a validated #hex (anything else is dropped, so a stored
    /// value can never break out of the CSS custom property it rides in) and whether it is light enough to need a
    /// ring on white. Used by the product card and the product page.
    /// </summary>
    public static partial class SwatchColours
    {
        [GeneratedRegex("^#(?:[0-9a-fA-F]{3}|[0-9a-fA-F]{6})$")]
        private static partial Regex HexColour();

        public static ProductCardOption ToOption(Color colour) => ToOption(colour, null);

        /// <summary>
        /// The swatch with its name in the shopper's language: resx "Colour_{Name}" (Colour_Black → Czarny), else
        /// the name stored in the database. Colours have no translation table, and the stored names are English.
        /// </summary>
        public static ProductCardOption ToOption(Color colour, ILocalizationService? localizer)
        {
            var hex = colour.HexCode != null && HexColour().IsMatch(colour.HexCode) ? colour.HexCode : null;
            return new ProductCardOption
            {
                Id = colour.Id,
                Name = LocalName(colour, localizer),
                Hex = hex,
                IsLight = hex != null && RelativeLuminance(hex) > 0.8
            };
        }

        public static string LocalName(Color colour, ILocalizationService? localizer)
        {
            // What staff typed on the Sizes & Colours page comes first
            var own = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "pl" ? colour.NamePl : colour.NameEn;
            if (!string.IsNullOrWhiteSpace(own))
                return own;

            if (localizer != null)
            {
                var key = "Colour_" + new string(colour.Name.Where(char.IsLetterOrDigit).ToArray());
                var translated = localizer.GetKey(key);
                if (!translated.ResourceNotFound && translated.Value != key)
                    return translated.Value;
            }
            return colour.DisplayName ?? colour.Name;
        }

        /// <summary>The name customers read in one language, whatever the reader's own (the admin shows both).</summary>
        public static string NameIn(Color colour, ILocalizationService localizer, string culture)
        {
            var polish = culture.StartsWith("pl", StringComparison.OrdinalIgnoreCase);
            var own = polish ? colour.NamePl : colour.NameEn;
            if (!string.IsNullOrWhiteSpace(own))
                return own;

            var key = "Colour_" + new string(colour.Name.Where(char.IsLetterOrDigit).ToArray());
            return localizer.GetStringIn(key, CultureInfo.GetCultureInfo(culture)) ?? colour.DisplayName ?? colour.Name;
        }

        // WCAG relative luminance of a #rgb / #rrggbb colour (0 = black, 1 = white)
        private static double RelativeLuminance(string hex)
        {
            var h = hex.TrimStart('#');
            if (h.Length == 3)
                h = string.Concat(h.Select(c => $"{c}{c}"));

            static double Channel(string part)
            {
                var c = int.Parse(part, NumberStyles.HexNumber) / 255.0;
                return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            }

            return 0.2126 * Channel(h[..2]) + 0.7152 * Channel(h[2..4]) + 0.0722 * Channel(h[4..6]);
        }
    }
}

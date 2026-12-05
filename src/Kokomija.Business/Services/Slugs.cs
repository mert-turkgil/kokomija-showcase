using System.Text;
using System.Text.RegularExpressions;

namespace Kokomija.Services
{
    /// <summary>
    /// Web addresses from names: "Majtki damskie bawełniane – 6 szt." → "majtki-damskie-bawelniane-6-szt".
    /// Polish letters become their plain forms (ProductRepository.NormalizeSlug reads them the same way).
    /// </summary>
    public static class Slugs
    {
        private static readonly Dictionary<char, string> Letters = new()
        {
            ['ą'] = "a", ['ć'] = "c", ['ę'] = "e", ['ł'] = "l", ['ń'] = "n", ['ó'] = "o", ['ś'] = "s", ['ź'] = "z", ['ż'] = "z",
        };

        public static string From(string? text, int maxLength = 120)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;

            var lower = text.ToLowerInvariant();
            var plain = new StringBuilder(lower.Length);
            foreach (var c in lower)
                plain.Append(Letters.TryGetValue(c, out var replacement) ? replacement : c.ToString());

            var slug = Regex.Replace(plain.ToString(), "[^a-z0-9]+", "-").Trim('-');
            return slug.Length <= maxLength ? slug : slug[..maxLength].TrimEnd('-');
        }

        /// <summary>The slug itself, or with "-2", "-3"… when <paramref name="taken"/> says it is in use.</summary>
        public static async Task<string> UniqueAsync(string slug, Func<string, Task<bool>> taken)
        {
            var candidate = slug;
            for (var n = 2; await taken(candidate); n++)
                candidate = $"{slug}-{n}";
            return candidate;
        }
    }
}

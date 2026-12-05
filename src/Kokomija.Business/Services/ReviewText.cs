using System.Net;
using System.Text.RegularExpressions;

namespace Kokomija.Services
{
    /// <summary>
    /// Review text is plain text, as on most shops: stored without markup and shown HTML-encoded with its line
    /// breaks. Older reviews were written in a rich-text editor (sanitized HTML); <see cref="ToPlain"/> turns those
    /// into the same plain text. Nothing a shopper writes is ever rendered as HTML.
    /// </summary>
    public static partial class ReviewText
    {
        public const int MaxLength = 2000;

        [GeneratedRegex(@"<\s*br\s*/?\s*>|</\s*(p|div|li|h[1-6]|blockquote)\s*>", RegexOptions.IgnoreCase)]
        private static partial Regex LineBreakTags();

        [GeneratedRegex("<[^>]*>")]
        private static partial Regex AnyTag();

        [GeneratedRegex(@"[ \t]+\n")]
        private static partial Regex TrailingSpaces();

        [GeneratedRegex(@"\n{3,}")]
        private static partial Regex ExtraBlankLines();

        public static string ToPlain(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;

            var plain = text.Replace("\r\n", "\n");
            if (plain.Contains('<') || plain.Contains('&'))
            {
                plain = LineBreakTags().Replace(plain, "\n");
                plain = AnyTag().Replace(plain, string.Empty);
                plain = WebUtility.HtmlDecode(plain);
            }
            plain = TrailingSpaces().Replace(plain, "\n");
            plain = ExtraBlankLines().Replace(plain, "\n\n").Trim();
            return plain.Length > MaxLength ? plain[..MaxLength].TrimEnd() : plain;
        }
    }
}

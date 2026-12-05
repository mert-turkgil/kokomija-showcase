using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Kokomija.Services
{
    /// <summary>
    /// What the blog reads out of an article apart from showing it: its plain words, how long it takes to read, the
    /// short lead under a title, its tags, and whether it answers a search. Articles are HTML from the editor, so
    /// everything here works on the words, never on the markup: a search for "div" must not find every article.
    /// </summary>
    public static partial class BlogText
    {
        public const int WordsPerMinute = 200;
        public const int LeadLength = 200;

        [GeneratedRegex("<[^>]*>")]
        private static partial Regex AnyTag();

        [GeneratedRegex(@"\s+")]
        private static partial Regex Whitespace();

        /// <summary>The article's words on one line: tags out, entities decoded, runs of space collapsed.</summary>
        public static string ToPlain(string? html)
        {
            if (string.IsNullOrWhiteSpace(html))
                return string.Empty;

            // A space where a tag was, so "…end.</p><p>Next" doesn't become "end.Next"
            var text = WebUtility.HtmlDecode(AnyTag().Replace(html, " ")).Replace(' ', ' ');
            return Whitespace().Replace(text, " ").Trim();
        }

        public static int WordCount(string? html)
        {
            var plain = ToPlain(html);
            return plain.Length == 0 ? 0 : plain.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        }

        /// <summary>Minutes to read, never less than one.</summary>
        public static int ReadingMinutes(string? html) =>
            Math.Max(1, (int)Math.Ceiling(WordCount(html) / (double)WordsPerMinute));

        /// <summary>The line under a title: the excerpt staff wrote, or the article's own start cut at a word.</summary>
        public static string Lead(string? excerpt, string? html, int length = LeadLength)
        {
            if (!string.IsNullOrWhiteSpace(excerpt))
                return excerpt.Trim();

            var plain = ToPlain(html);
            if (plain.Length <= length)
                return plain;

            var cut = plain.LastIndexOf(' ', length);
            return plain[..(cut > length / 2 ? cut : length)].TrimEnd(' ', ',', ';', ':', '-', '–') + "…";
        }

        /// <summary>Tags as staff typed them ("moda, #styl, Moda"): trimmed, without the hash, each once.</summary>
        public static IReadOnlyList<string> Tags(string? tags)
        {
            if (string.IsNullOrWhiteSpace(tags))
                return Array.Empty<string>();

            return tags.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(tag => tag.Trim().TrimStart('#').Trim())
                .Where(tag => tag.Length > 0)
                .DistinctBy(Fold)
                .ToList();
        }

        /// <summary>The whole tag, not a part of one: "styl" is not "lifestyle".</summary>
        public static bool HasTag(string? tags, string? tag)
        {
            var wanted = Fold(tag?.Trim().TrimStart('#'));
            return wanted.Length > 0 && Tags(tags).Any(own => Fold(own) == wanted);
        }

        /// <summary>
        /// True when every word of the search is somewhere in the texts. Case and Polish letters don't matter, so
        /// "bawelna" finds "Bawełna". Pass plain text (<see cref="ToPlain"/>), not HTML.
        /// </summary>
        public static bool Matches(string? query, params string?[] texts)
        {
            var words = Fold(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0)
                return false;

            var haystack = Fold(string.Join(' ', texts.Where(text => !string.IsNullOrEmpty(text))));
            return words.All(haystack.Contains);
        }

        /// <summary>Lower case without accents, for comparing only. "ł" has no accent to strip, so it is named.</summary>
        public static string Fold(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;

            var builder = new StringBuilder(text.Length);
            foreach (var letter in text.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD))
            {
                if (CharUnicodeInfo.GetUnicodeCategory(letter) == UnicodeCategory.NonSpacingMark)
                    continue;
                builder.Append(letter == 'ł' ? 'l' : letter);
            }
            return Whitespace().Replace(builder.ToString().Normalize(NormalizationForm.FormC), " ");
        }
    }
}

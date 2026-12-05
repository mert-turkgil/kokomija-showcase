using System.Text;
using System.Text.RegularExpressions;
using Kokomija.Data.Abstract;
using Kokomija.Entity;

namespace Kokomija.Services
{
    public enum ReviewProblem
    {
        Profanity,
        Link,
        ContactDetails
    }

    /// <summary>
    /// Stops vulgar words, links and contact details before a review is saved, however they're disguised. It judges words,
    /// never opinions: "tragiczna jakość, nie polecam" passes, because hiding bad reviews is an unfair practice. Everything
    /// else is decided by staff, who see every review before it's published.
    /// </summary>
    public static partial class ReviewContentFilter
    {
        // Vulgar in every form and with any prefix, so these match anywhere in a word: zajebisty, wypierdalac, skurwiel
        private static readonly string[] Stems =
        {
            "kurw", "chuj", "huj", "jeb", "pierdol", "pierdal", "pizd", "skurw", "dziwk", "cwel", "kutas", "debil", "kretyn", "idiot",
            "fuck", "shit", "bitch", "cunt", "asshole", "nigger", "faggot", "whore", "motherf"
        };

        // Short words that hide inside innocent ones (sukienka, ciotka, duplikat, cipka is listed in full): whole words only
        private static readonly HashSet<string> Words = new(StringComparer.Ordinal)
        {
            "suka", "suki", "suko", "suke", "dupa", "dupy", "dupe", "dupie", "dupek", "dupka", "cipa", "cipy", "cipe", "cipie",
            "cipka", "cipki", "ciota", "cioty", "cioto", "ciote", "pedal", "pedale", "pedaly", "dick", "cock", "arse", "pussy"
        };

        // Real words a stem would catch
        private static readonly HashSet<string> Allowed = new(StringComparer.Ordinal)
        {
            "shitake", "shiitake", "scunthorpe"
        };

        private static readonly Dictionary<char, char> Lookalikes = new()
        {
            ['0'] = 'o', ['1'] = 'i', ['3'] = 'e', ['4'] = 'a', ['5'] = 's', ['7'] = 't', ['@'] = 'a', ['$'] = 's',
            ['ą'] = 'a', ['ć'] = 'c', ['ę'] = 'e', ['ł'] = 'l', ['ń'] = 'n', ['ó'] = 'o', ['ś'] = 's', ['ź'] = 'z', ['ż'] = 'z'
        };

        [GeneratedRegex(@"https?://|www\.|\b[\p{L}0-9-]+\.(?:pl|com|net|org|eu|info|shop|store|de|uk|io|biz)\b", RegexOptions.IgnoreCase)]
        private static partial Regex Link();

        [GeneratedRegex(@"[\w.+-]+@[\w-]+\.[a-z]{2,}", RegexOptions.IgnoreCase)]
        private static partial Regex Email();

        [GeneratedRegex(@"(?<!\d)(?:\+?\d[\s-]?){9,}(?!\d)")]
        private static partial Regex Phone();

        /// <summary>Null when the text may go to staff. <paramref name="extraWords"/> come from the panel.</summary>
        public static ReviewProblem? Check(string? text, IEnumerable<string>? extraWords = null)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;

            if (Email().IsMatch(text) || Phone().IsMatch(text)) return ReviewProblem.ContactDetails;
            if (Link().IsMatch(text)) return ReviewProblem.Link;

            var extra = (extraWords ?? Array.Empty<string>()).Select(Plain).Where(w => w.Length >= 3).ToList();
            foreach (var word in Tokens(text))
            {
                if (IsVulgar(word, extra)) return ReviewProblem.Profanity;
            }
            return null;
        }

        private static bool IsVulgar(string word, List<string> extra)
        {
            if (Allowed.Contains(word)) return false;

            foreach (var candidate in new[] { word, Squeeze(word) })
            {
                if (Words.Contains(candidate)) return true;
                if (Stems.Concat(extra).Any(stem => ContainsMasked(candidate, stem))) return true;
            }
            return false;
        }

        // "*" and "#" stand for one hidden letter: k*rwa, ch#j
        private static bool ContainsMasked(string word, string stem)
        {
            for (var start = 0; start + stem.Length <= word.Length; start++)
            {
                var match = true;
                for (var i = 0; i < stem.Length && match; i++)
                {
                    var c = word[start + i];
                    match = c == stem[i] || c is '*' or '#';
                }
                if (match && word.AsSpan(start, stem.Length).IndexOfAnyExcept('*', '#') >= 0) return true;
            }
            return false;
        }

        /// <summary>
        /// Plain lower-case words, with single letters joined back up: "k u r w a" and "k.u.r.w.a" both come out whole.
        /// </summary>
        private static IEnumerable<string> Tokens(string text)
        {
            var pending = new StringBuilder();
            foreach (var raw in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                foreach (var piece in raw.Split(new[] { ',', ';', ':', '?', '(', ')', '"', '\'' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var word = Plain(piece);
                    if (word.Length == 0) continue;

                    if (word.Length == 1)
                    {
                        pending.Append(word);
                        continue;
                    }

                    if (pending.Length > 1) yield return pending.ToString();
                    pending.Clear();
                    yield return word;
                }
            }
            if (pending.Length > 1) yield return pending.ToString();
        }

        private static string Plain(string text)
        {
            var plain = new StringBuilder(text.Length);
            var lower = text.ToLowerInvariant();
            for (var i = 0; i < lower.Length; i++)
            {
                var c = lower[i];
                if (Lookalikes.TryGetValue(c, out var replacement)) plain.Append(replacement);
                else if (c == '!' && i > 0 && i < lower.Length - 1 && char.IsLetter(lower[i - 1])) plain.Append('i');
                else if (char.IsLetter(c) || c is '*' or '#') plain.Append(c);
            }
            return plain.ToString();
        }

        // kuuuurwa, kurrrwa
        private static string Squeeze(string word)
        {
            var squeezed = new StringBuilder(word.Length);
            foreach (var c in word)
            {
                if (squeezed.Length == 0 || squeezed[^1] != c) squeezed.Append(c);
            }
            return squeezed.ToString();
        }
    }

    public static class ReviewRules
    {
        /// <summary>
        /// The only reasons a review can be turned down. Being negative isn't one of them, on purpose: staff can't pick it.
        /// Each has a text in resx as Review_Reason_{value}.
        /// </summary>
        public static readonly IReadOnlyList<string> RejectReasons = new[] { "vulgar", "personal", "advert", "offtopic", "fake" };
    }

    public interface IReviewWordList
    {
        Task<IReadOnlyList<string>> GetAsync();
        Task SaveAsync(string? words);
    }

    /// <summary>Extra words staff add in the panel, one per line.</summary>
    public class ReviewWordList : IReviewWordList
    {
        private const string Key = "Reviews.BlockedWords";

        private readonly IUnitOfWork _unitOfWork;

        public ReviewWordList(IUnitOfWork unitOfWork)
        {
            _unitOfWork = unitOfWork;
        }

        public async Task<IReadOnlyList<string>> GetAsync()
        {
            var row = (await _unitOfWork.SiteSettings.FindAsync(s => s.Key == Key)).FirstOrDefault();
            return row == null
                ? Array.Empty<string>()
                : row.Value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }

        public async Task SaveAsync(string? words)
        {
            var value = string.Join('\n', (words ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct());
            var row = (await _unitOfWork.SiteSettings.FindAsync(s => s.Key == Key)).FirstOrDefault();
            if (row == null)
                await _unitOfWork.SiteSettings.AddAsync(new SiteSetting { Key = Key, Value = value, Category = "Reviews" });
            else
                row.Value = value;
            await _unitOfWork.SaveChangesAsync();
        }
    }
}

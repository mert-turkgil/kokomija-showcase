using System.Globalization;

namespace Kokomija.Services
{
    /// <summary>
    /// The language for a visitor who hasn't chosen one, from the languages their browser asks for (Accept-Language).
    /// Polish when Polish comes before every other language; English when the browser prefers another language; and
    /// Polish, the shop's own, when no language is named at all, which is how search engines ask.
    /// </summary>
    public static class BrowserLanguage
    {
        public const string Polish = "pl-PL";
        public const string English = "en-US";

        public static string Pick(string? acceptLanguage)
        {
            if (string.IsNullOrWhiteSpace(acceptLanguage))
                return Polish;

            string? best = null;
            var bestWeight = 0.0;
            foreach (var part in acceptLanguage.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var pieces = part.Split(';', StringSplitOptions.TrimEntries);
                var tag = pieces[0];
                if (tag.Length == 0 || tag == "*")
                    continue;

                var weight = 1.0;
                var q = pieces.Skip(1).FirstOrDefault(p => p.StartsWith("q=", StringComparison.OrdinalIgnoreCase));
                if (q != null && !double.TryParse(q[2..], NumberStyles.Float, CultureInfo.InvariantCulture, out weight))
                    continue;

                // The first of equally wanted languages wins, as browsers list them in order
                if (weight > bestWeight)
                {
                    best = tag;
                    bestWeight = weight;
                }
            }

            if (best == null)
                return Polish;
            return best.StartsWith("pl", StringComparison.OrdinalIgnoreCase) ? Polish : English;
        }
    }
}

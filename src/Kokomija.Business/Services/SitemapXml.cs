using System.Globalization;
using System.Xml.Linq;

namespace Kokomija.Services
{
    /// <summary>One page of the shop in both languages, as site-relative addresses (/pl/…, /en/…), with its photos
    /// (site-relative too) so image search finds them.</summary>
    public record SitemapPage(string Pl, string En, DateTime? Changed = null, IReadOnlyList<string>? Images = null);

    /// <summary>
    /// The sitemap search engines read: every public page once per language, each entry naming the same page in the
    /// other language, so the Polish page is shown to Polish searches and the English one to the rest, and the page's
    /// photos (Google's image extension, at most <see cref="ImagesPerPage"/>).
    /// </summary>
    public static class SitemapXml
    {
        private static readonly XNamespace Sitemap = "http://www.sitemaps.org/schemas/sitemap/0.9";
        private static readonly XNamespace Xhtml = "http://www.w3.org/1999/xhtml";
        private static readonly XNamespace Image = "http://www.google.com/schemas/sitemap-image/1.1";

        public const int ImagesPerPage = 10;

        /// <param name="origin">Scheme and host with no slash at the end: https://kokomija.com</param>
        public static string Build(string origin, IEnumerable<SitemapPage> pages)
        {
            origin = origin.TrimEnd('/');
            var root = new XElement(Sitemap + "urlset", new XAttribute(XNamespace.Xmlns + "xhtml", Xhtml), new XAttribute(XNamespace.Xmlns + "image", Image));

            // The same address twice would only make a search engine doubt the file
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var page in pages)
            {
                if (!IsLocal(page.Pl) || !IsLocal(page.En) || !seen.Add(page.Pl))
                    continue;

                foreach (var address in new[] { page.Pl, page.En }.Distinct())
                {
                    var url = new XElement(Sitemap + "url", new XElement(Sitemap + "loc", origin + address));
                    if (page.Changed.HasValue)
                        url.Add(new XElement(Sitemap + "lastmod", page.Changed.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
                    url.Add(Alternate("pl", origin + page.Pl), Alternate("en", origin + page.En), Alternate("x-default", origin + page.Pl));
                    foreach (var photo in (page.Images ?? Array.Empty<string>()).Where(IsLocal).Distinct().Take(ImagesPerPage))
                        url.Add(new XElement(Image + "image", new XElement(Image + "loc", origin + photo)));
                    root.Add(url);
                }
            }

            return new XDeclaration("1.0", "utf-8", null) + Environment.NewLine + root;
        }

        private static XElement Alternate(string language, string address) =>
            new(Xhtml + "link", new XAttribute("rel", "alternate"), new XAttribute("hreflang", language), new XAttribute("href", address));

        // Only addresses on this site: a slug can never turn an entry into a link elsewhere
        private static bool IsLocal(string? address) =>
            !string.IsNullOrWhiteSpace(address) && address.StartsWith('/') && !address.StartsWith("//") && !address.Contains('\\');
    }
}

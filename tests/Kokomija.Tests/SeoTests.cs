using System.Xml.Linq;
using Kokomija.Services;
using Xunit;

namespace Kokomija.Tests
{
    public class SeoTests
    {
        private static readonly XNamespace Sitemap = "http://www.sitemaps.org/schemas/sitemap/0.9";
        private static readonly XNamespace Xhtml = "http://www.w3.org/1999/xhtml";

        [Theory]
        [InlineData(null, BrowserLanguage.Polish)]              // a search engine names no language
        [InlineData("", BrowserLanguage.Polish)]
        [InlineData("*", BrowserLanguage.Polish)]
        [InlineData("pl-PL,pl;q=0.9,en;q=0.8", BrowserLanguage.Polish)]
        [InlineData("pl", BrowserLanguage.Polish)]
        [InlineData("en-US,en;q=0.9", BrowserLanguage.English)]
        [InlineData("de-DE,de;q=0.9", BrowserLanguage.English)]
        [InlineData("en-GB,en;q=0.9,pl;q=0.8", BrowserLanguage.English)]  // Polish is known, but not preferred
        [InlineData("en;q=0.5, pl;q=0.9", BrowserLanguage.Polish)]
        [InlineData("tr;q=abc, pl;q=0.3", BrowserLanguage.Polish)]        // a broken weight is skipped, not guessed
        public void A_visitor_without_a_choice_gets_the_browsers_language_and_Polish_when_it_names_none(string? header, string expected)
        {
            Assert.Equal(expected, BrowserLanguage.Pick(header));
        }

        [Fact]
        public void Every_page_is_listed_in_both_languages_and_each_names_the_other()
        {
            var xml = SitemapXml.Build("https://kokomija.com/", new[]
            {
                new SitemapPage("/pl/produkt/majtki", "/en/product/briefs", new DateTime(2026, 11, 2, 8, 0, 0, DateTimeKind.Utc)),
            });

            var urls = XDocument.Parse(xml).Root!.Elements(Sitemap + "url").ToList();
            Assert.Equal(new[] { "https://kokomija.com/pl/produkt/majtki", "https://kokomija.com/en/product/briefs" },
                urls.Select(u => u.Element(Sitemap + "loc")!.Value));
            foreach (var url in urls)
            {
                Assert.Equal("2026-11-02", url.Element(Sitemap + "lastmod")!.Value);
                var alternates = url.Elements(Xhtml + "link").ToDictionary(l => l.Attribute("hreflang")!.Value, l => l.Attribute("href")!.Value);
                Assert.Equal("https://kokomija.com/pl/produkt/majtki", alternates["pl"]);
                Assert.Equal("https://kokomija.com/en/product/briefs", alternates["en"]);
                Assert.Equal("https://kokomija.com/pl/produkt/majtki", alternates["x-default"]);
            }
        }

        [Fact]
        public void A_page_is_listed_once_and_never_an_address_on_another_site()
        {
            var xml = SitemapXml.Build("https://kokomija.com", new[]
            {
                new SitemapPage("/pl/faq", "/en/faq"),
                new SitemapPage("/pl/faq", "/en/faq"),
                new SitemapPage("//evil.example/pl", "/en/x"),
                new SitemapPage("https://evil.example", "/en/y"),
                new SitemapPage("/pl/z", ""),
            });

            var locations = XDocument.Parse(xml).Root!.Elements(Sitemap + "url").Select(u => u.Element(Sitemap + "loc")!.Value).ToList();
            Assert.Equal(new[] { "https://kokomija.com/pl/faq", "https://kokomija.com/en/faq" }, locations);
        }

        [Fact]
        public void A_name_with_special_characters_stays_valid_xml()
        {
            var xml = SitemapXml.Build("https://kokomija.com", new[] { new SitemapPage("/pl/produkt/a&b", "/en/product/a&b") });
            Assert.Contains("a&amp;b", xml);
            Assert.Equal(2, XDocument.Parse(xml).Root!.Elements(Sitemap + "url").Count());
        }
    }
}

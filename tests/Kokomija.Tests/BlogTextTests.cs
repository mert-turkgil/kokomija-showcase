using Kokomija.Services;
using Xunit;

namespace Kokomija.Tests
{
    public class BlogTextTests
    {
        [Fact]
        public void Plain_text_keeps_the_words_and_drops_the_markup()
        {
            const string html = "<h2>Bawełna&nbsp;czesana</h2><p>Miękka &amp; trwała.</p><figure class=\"image\"><img src=\"/a.jpg\" alt=\"x\"></figure><p>Koniec</p>";

            Assert.Equal("Bawełna czesana Miękka & trwała. Koniec", BlogText.ToPlain(html));
            Assert.Equal(string.Empty, BlogText.ToPlain(null));
            Assert.Equal(string.Empty, BlogText.ToPlain("<p>&nbsp;</p>"));
        }

        [Theory]
        [InlineData(0, 1)]      // an empty article still says one minute
        [InlineData(1, 1)]
        [InlineData(200, 1)]
        [InlineData(201, 2)]
        [InlineData(1000, 5)]
        public void Reading_time_counts_words_not_markup(int words, int minutes)
        {
            var html = "<p class=\"very long class name that is not read\">" + string.Join(' ', Enumerable.Repeat("słowo", words)) + "</p>";

            Assert.Equal(words, BlogText.WordCount(html));
            Assert.Equal(minutes, BlogText.ReadingMinutes(html));
        }

        [Fact]
        public void The_lead_is_the_excerpt_or_the_articles_start_cut_at_a_word()
        {
            Assert.Equal("Krótki wstęp.", BlogText.Lead("  Krótki wstęp. ", "<p>Cała treść</p>"));
            Assert.Equal("Cała treść", BlogText.Lead(null, "<p>Cała treść</p>"));

            var lead = BlogText.Lead("", "<p>" + string.Join(' ', Enumerable.Repeat("bawełna,", 60)) + "</p>");
            Assert.True(lead.Length <= BlogText.LeadLength + 1);
            Assert.EndsWith("bawełna…", lead);   // no half word, no comma before the dots
        }

        [Fact]
        public void Tags_are_trimmed_lose_the_hash_and_come_once()
        {
            Assert.Equal(new[] { "moda", "styl", "lato 2026" }, BlogText.Tags(" moda, #styl ,Moda,, lato 2026 ,#"));
            Assert.Empty(BlogText.Tags(null));
        }

        [Theory]
        [InlineData("styl, moda", "styl", true)]
        [InlineData("styl, moda", "#Styl", true)]
        [InlineData("lifestyle, moda", "styl", false)]   // the whole tag, not a part of one
        [InlineData("bawełna", "bawelna", true)]
        [InlineData("styl", "", false)]
        [InlineData(null, "styl", false)]
        public void A_tag_matches_whole_whatever_its_case_or_accents(string? tags, string tag, bool expected)
        {
            Assert.Equal(expected, BlogText.HasTag(tags, tag));
        }

        [Theory]
        [InlineData("bawelna", true)]              // typed without Polish letters
        [InlineData("BAWEŁNA czesana", true)]
        [InlineData("czesana bawełna", true)]      // every word, in any order
        [InlineData("bawełna len", false)]         // one word missing
        [InlineData("div", false)]                 // markup is not text
        [InlineData("   ", false)]
        public void A_search_finds_words_not_markup(string query, bool expected)
        {
            var body = BlogText.ToPlain("<div class=\"div\"><p>Miękka bawełna <strong>czesana</strong>.</p></div>");

            Assert.Equal(expected, BlogText.Matches(query, "Jak dbać o tkaniny", body));
        }
    }
}

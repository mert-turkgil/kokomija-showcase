using Kokomija.Services;
using Xunit;

namespace Kokomija.Tests;

/// <summary>
/// The HTML cleaner (SafeHtml, HtmlSanitizer underneath): an article keeps everything the blog editor makes, and nothing a
/// script could use survives. Written when HtmlSanitizer moved from 9 to 10, so a library update can't change either quietly.
/// </summary>
public class SafeHtmlTests
{
    private const string EditorArticle = """
        <h2>Nagłówek</h2><h3>Podtytuł</h3>
        <p>Tekst z <strong>pogrubieniem</strong>, <em>kursywą</em>, <u>podkreśleniem</u>, <s>skreśleniem</s>, <sub>dolnym</sub>, <sup>górnym</sup>
           i <a href="https://kokomija.com/pl/produkty">odnośnikiem</a>, <code>kodem</code> oraz <mark class="marker-yellow">zakreśleniem</mark>.</p>
        <p style="text-align:center;">Wyśrodkowany akapit</p>
        <ul><li>punkt</li><li>drugi<ul><li>zagnieżdżony</li></ul></li></ul>
        <ol><li>pierwszy</li><li>drugi</li></ol>
        <blockquote><p>Cytat</p></blockquote>
        <figure class="image image-style-side"><img src="/img/Blog/a.jpg" alt="Zdjęcie" width="800" height="600"><figcaption>Podpis</figcaption></figure>
        <figure class="table"><table><thead><tr><th>Rozmiar</th><th>Talia</th></tr></thead><tbody><tr><td>S</td><td>64–68</td></tr></tbody></table></figure>
        <figure class="media"><oembed url="https://www.youtube.com/watch?v=dQw4w9WgXcQ"></oembed></figure>
        <hr>
        <pre><code class="language-plaintext">kod</code></pre>
        """;

    [Theory]
    [InlineData("<h2>Nagłówek</h2>")]
    [InlineData("<strong>pogrubieniem</strong>")]
    [InlineData("<em>kursywą</em>")]
    [InlineData("<u>podkreśleniem</u>")]
    [InlineData("<s>skreśleniem</s>")]
    [InlineData("<sub>dolnym</sub>")]
    [InlineData("<sup>górnym</sup>")]
    [InlineData("href=\"https://kokomija.com/pl/produkty\"")]
    [InlineData("<code>kodem</code>")]
    [InlineData("text-align")]
    [InlineData("<li>zagnieżdżony</li>")]
    [InlineData("<ol>")]
    [InlineData("<blockquote>")]
    [InlineData("<figcaption>Podpis</figcaption>")]
    [InlineData("src=\"/img/Blog/a.jpg\"")]
    [InlineData("alt=\"Zdjęcie\"")]
    [InlineData("<th>Rozmiar</th>")]
    [InlineData("<td>64–68</td>")]
    [InlineData("<hr>")]
    [InlineData("<pre>")]
    public void An_article_keeps_what_the_editor_makes(string expected)
    {
        Assert.Contains(expected, SafeHtml.CleanArticle(EditorArticle));
    }

    [Fact]
    public void A_youtube_link_becomes_the_privacy_friendly_player()
    {
        Assert.Contains("youtube-nocookie.com/embed/dQw4w9WgXcQ", SafeHtml.CleanArticle(EditorArticle));
    }

    [Theory]
    [InlineData("<script>alert(1)</script><p>tekst</p>", "<script")]
    [InlineData("<img src=x onerror=\"alert(1)\">", "onerror")]
    [InlineData("<a href=\"javascript:alert(1)\">x</a>", "javascript:")]
    [InlineData("<iframe src=\"https://evil.example/\"></iframe>", "evil.example")]
    [InlineData("<p style=\"background:url(javascript:alert(1))\">x</p>", "javascript:")]
    [InlineData("<svg><script>alert(1)</script></svg>", "<script")]
    [InlineData("<form action=\"https://evil.example\"><input name=p></form>", "<form")]
    public void Nothing_a_script_could_use_survives(string html, string forbidden)
    {
        Assert.DoesNotContain(forbidden, SafeHtml.CleanArticle(html), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(forbidden, SafeHtml.Clean(html), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_return_description_keeps_its_plain_formatting()
    {
        var clean = SafeHtml.Clean("<p><strong>Powód:</strong> za mały</p><br><em>uwaga</em>");
        Assert.Contains("<strong>Powód:</strong>", clean);
        Assert.Contains("<em>uwaga</em>", clean);
    }
}

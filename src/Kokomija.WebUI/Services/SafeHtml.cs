using Ganss.Xss;

namespace Kokomija.Services
{
    /// <summary>
    /// HTML written by shoppers (older return-request descriptions came from a rich-text editor) made safe to render:
    /// scripts, event handlers, styles that can hide content, and javascript: links are removed; text, paragraphs,
    /// lists, links and images stay. Use it wherever such HTML goes through Html.Raw.
    /// </summary>
    public static class SafeHtml
    {
        private static readonly HtmlSanitizer Sanitizer = Create();
        private static readonly HtmlSanitizer ArticleSanitizer = CreateArticle();

        public static string Clean(string? html) => string.IsNullOrWhiteSpace(html) ? string.Empty : Sanitizer.Sanitize(html);

        /// <summary>
        /// A blog article: written by staff, or by a translation service, and shown to everyone. Keeps the blog editor's
        /// images and videos; a stolen staff account or a translated page can't run a script in a reader's browser.
        /// </summary>
        public static string CleanArticle(string? html) => string.IsNullOrWhiteSpace(html) ? string.Empty : ArticleSanitizer.Sanitize(html);

        private static HtmlSanitizer CreateArticle()
        {
            var sanitizer = Create();
            sanitizer.AllowedTags.Add("oembed");
            foreach (var attribute in new[] { "url", "data-oembed-url" })
            {
                sanitizer.AllowedAttributes.Add(attribute);
                sanitizer.UriAttributes.Add(attribute);  // their addresses are checked like any link
            }
            sanitizer.AllowedAttributes.Add("class");  // the editor's image and table layouts rely on them
            sanitizer.AllowedAttributes.Add("srcset");
            sanitizer.AllowedAttributes.Add("sizes");
            // Once the article is safe: video links become players, tables get their scrolling frame (ArticleDom)
            sanitizer.PostProcessDom += (_, e) => ArticleDom.Finish(e.Document);
            return sanitizer;
        }

        private static HtmlSanitizer Create()
        {
            var sanitizer = new HtmlSanitizer();
            // Nothing that collects what a reader types: HtmlSanitizer allows forms by default, and a form in an article or a
            // description could post it anywhere. The editor never makes one (SafeHtmlTests).
            foreach (var tag in new[] { "form", "input", "button", "textarea", "select", "option", "optgroup", "fieldset", "legend", "label", "datalist", "output" })
                sanitizer.AllowedTags.Remove(tag);
            sanitizer.AllowedAttributes.Add("target");
            sanitizer.AllowedAttributes.Add("rel");
            sanitizer.AllowedSchemes.Clear();
            sanitizer.AllowedSchemes.Add("https");
            sanitizer.AllowedSchemes.Add("http");
            return sanitizer;
        }
    }
}

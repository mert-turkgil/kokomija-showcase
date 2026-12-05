using System.Text;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Kokomija.Controllers
{
    /// <summary>
    /// What search engines ask for before anything else: which addresses to leave alone (robots.txt) and which pages
    /// exist (sitemap.xml). Both are built from the live site, so nothing has to be kept up by hand.
    /// </summary>
    [AllowAnonymous]
    public class SeoController : Controller
    {
        // Pages that are a person's own, or a step in a task: nothing a search result should lead to
        private static readonly string[] Private =
        {
            "/Admin", "/Account", "/Cart", "/Checkout", "/Wishlist", "/Support", "/api/", "/q/", "/r/", "/assistant/",
            "/Product/Search", "/Home/SetLanguage",
        };

        private readonly ISitemapService _sitemap;

        public SeoController(ISitemapService sitemap)
        {
            _sitemap = sitemap;
        }

        private string Origin => $"{Request.Scheme}://{Request.Host}";

        [HttpGet("/robots.txt")]
        [ResponseCache(Duration = 3600)]
        public IActionResult Robots()
        {
            var text = new StringBuilder("User-agent: *\n");
            foreach (var path in Private)
                text.Append("Disallow: ").Append(path).Append('\n');
            text.Append("\nSitemap: ").Append(Origin).Append("/sitemap.xml\n");
            return Content(text.ToString(), "text/plain", Encoding.UTF8);
        }

        [HttpGet("/sitemap.xml")]
        [ResponseCache(Duration = 3600)]
        public async Task<IActionResult> Sitemap()
        {
            return Content(SitemapXml.Build(Origin, await _sitemap.PagesAsync()), "application/xml", Encoding.UTF8);
        }
    }
}

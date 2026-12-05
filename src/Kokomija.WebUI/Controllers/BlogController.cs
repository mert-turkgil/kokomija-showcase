using Kokomija.Data.Abstract;
using Kokomija.Services;
using Microsoft.AspNetCore.Mvc;

namespace Kokomija.Controllers
{
    /// <summary>The blog's two pages. What they show is decided in <see cref="IBlogPageService"/>.</summary>
    public class BlogController : Controller
    {
        private readonly IBlogPageService _pages;
        private readonly IUnitOfWork _unitOfWork;
        private readonly ILocalizedUrlService _urls;
        private readonly ILogger<BlogController> _logger;

        public BlogController(IBlogPageService pages, IUnitOfWork unitOfWork, ILocalizedUrlService urls, ILogger<BlogController> logger)
        {
            _pages = pages;
            _unitOfWork = unitOfWork;
            _urls = urls;
            _logger = logger;
        }

        // GET /pl/blog, /en/blog. A topic is ?category={slug} (older links carry ?categoryId=), a tag ?tag=, a search ?search=
        public async Task<IActionResult> Index(string? category, int? categoryId, string? tag, string? search, int page = 1)
        {
            var model = await _pages.ListAsync(new BlogListQuery(category, categoryId, tag, search, page));
            return model.TopicMissing ? NotFound() : View(model);
        }

        // GET /pl/artykul/{slug}, /en/blog/{slug}; Blog/Post/{slug} is the old address
        [Route("Blog/Post/{slug}")]
        [Route("{culture}/blog/{slug}")]
        [Route("{culture}/artykul/{slug}")]
        public async Task<IActionResult> Details(string slug, string? culture = null)
        {
            var model = await _pages.ArticleAsync(slug);
            if (model == null)
                return NotFound();

            // A slug of the other language still opens the article: send the visitor to this language's address
            if (!string.Equals(model.Slug, slug, StringComparison.OrdinalIgnoreCase) && culture != null)
                return RedirectPermanent(_urls.GetBlogPostUrl(model.Slug));

            try
            {
                await _unitOfWork.Blogs.IncrementViewsAsync(model.Id);
            }
            catch (Exception ex)
            {
                // The counter is for staff; a shopper still gets the article
                _logger.LogWarning(ex, "Could not count a view of article {Id}", model.Id);
            }

            return View(model);
        }

        // Old addresses, kept so links from outside keep working
        [Route("Blog/Category/{slug}")]
        public IActionResult Category(string slug) => RedirectPermanent(Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(_urls.GetBlogUrl(), "category", slug));

        [Route("Blog/Tag/{tag}")]
        public IActionResult Tag(string tag) => RedirectPermanent(Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(_urls.GetBlogUrl(), "tag", tag));

        [Route("Blog/Search")]
        public IActionResult Search(string? q) => string.IsNullOrWhiteSpace(q)
            ? Redirect(_urls.GetBlogUrl())
            : Redirect(Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(_urls.GetBlogUrl(), "search", q.Trim()));
    }
}

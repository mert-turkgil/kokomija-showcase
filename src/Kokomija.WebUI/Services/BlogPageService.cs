using System.Globalization;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Models.ViewModels.Blog;

namespace Kokomija.Services
{
    /// <summary>What a blog list asks for. All optional; the first that is set narrows the list.</summary>
    public record BlogListQuery(string? Category = null, int? CategoryId = null, string? Tag = null, string? Search = null, int Page = 1);

    /// <summary>
    /// The blog as shoppers see it: the list (narrowed by a topic, a tag or a search) and one article. Everything public
    /// starts from the same list of live articles (published, not deleted, their date reached), so a topic, a tag, a
    /// search and "read next" can never show an article the main list wouldn't.
    /// </summary>
    public interface IBlogPageService
    {
        Task<BlogIndexViewModel> ListAsync(BlogListQuery query);

        /// <summary>A live article by the slug of any of its languages, or null.</summary>
        Task<BlogDetailsViewModel?> ArticleAsync(string slug);

        /// <summary>Any article, published or not, as it will look. For staff only.</summary>
        BlogDetailsViewModel Preview(Blog blog);
    }

    public class BlogPageService : IBlogPageService
    {
        public const int PageSize = 9;
        private const int RelatedCount = 3;
        private const int TagCount = 12;

        private readonly IUnitOfWork _unitOfWork;
        private readonly ILocalizationService _localization;
        private readonly ILocalizedUrlService _urls;
        private readonly IPhotoCatalog _photos;
        private readonly IHttpContextAccessor _http;

        public BlogPageService(IUnitOfWork unitOfWork, ILocalizationService localization, ILocalizedUrlService urls,
            IPhotoCatalog photos, IHttpContextAccessor http)
        {
            _unitOfWork = unitOfWork;
            _localization = localization;
            _urls = urls;
            _photos = photos;
            _http = http;
        }

        public async Task<BlogIndexViewModel> ListAsync(BlogListQuery query)
        {
            var blogUrl = _urls.GetBlogUrl();
            // Newest first; only articles that have words in a language we can show
            var live = (await _unitOfWork.Blogs.GetPublishedBlogsAsync()).Where(blog => TextOf(blog) != null).ToList();
            var categories = (await _unitOfWork.BlogCategories.GetActiveCategoriesAsync()).ToList();
            var topics = Topics(live, categories);

            var model = new BlogIndexViewModel
            {
                BlogUrl = blogUrl,
                Topics = topics,
                HasArticles = live.Count > 0,
                Tags = live.SelectMany(blog => BlogText.Tags(TextOf(blog)!.Tags))
                    .GroupBy(BlogText.Fold)
                    .OrderByDescending(group => group.Count()).ThenBy(group => group.Key, StringComparer.Ordinal)
                    .Take(TagCount)
                    .Select(group => group.First())
                    .ToList()
            };

            IEnumerable<Blog> found = live;
            var search = query.Search?.Trim();
            var tag = query.Tag?.Trim().TrimStart('#').Trim();
            var asked = !string.IsNullOrWhiteSpace(query.Category) || query.CategoryId.HasValue;
            var category = !string.IsNullOrWhiteSpace(query.Category)
                ? categories.FirstOrDefault(c => string.Equals(c.Slug, query.Category.Trim(), StringComparison.OrdinalIgnoreCase))
                : categories.FirstOrDefault(c => c.Id == query.CategoryId);

            if (category != null)
            {
                // A topic with no articles yet keeps its name and says so, rather than showing everything
                model.Topic = topics.FirstOrDefault(t => t.Id == category.Id)
                              ?? new BlogTopicViewModel { Id = category.Id, Slug = category.Slug, Name = TopicName(category) };
                found = found.Where(blog => blog.CategoryId == category.Id);
            }
            else if (asked)
            {
                // A topic that doesn't exist (or was switched off): the controller answers 404
                model.TopicMissing = true;
                return model;
            }
            else if (!string.IsNullOrEmpty(tag))
            {
                model.Tag = tag;
                found = found.Where(blog => BlogText.HasTag(TextOf(blog)!.Tags, tag));
            }
            else if (!string.IsNullOrEmpty(search))
            {
                model.Search = search.Length > 100 ? search[..100] : search;
                found = found.Where(blog =>
                {
                    var text = TextOf(blog)!;
                    return BlogText.Matches(model.Search, text.Title, text.Excerpt, text.Tags, BlogText.ToPlain(text.Content));
                });
            }

            var list = found.ToList();
            model.Found = list.Count;
            model.Pages = Math.Max(1, (int)Math.Ceiling(list.Count / (double)PageSize));
            model.Page = Math.Clamp(query.Page, 1, model.Pages);

            var cards = list.Skip((model.Page - 1) * PageSize).Take(PageSize).Select(Card).ToList();
            if (!model.IsNarrowed && model.Page == 1 && cards.Count > 0)
            {
                model.Lead = cards[0];
                cards.RemoveAt(0);
            }
            model.Posts = cards;
            return model;
        }

        public async Task<BlogDetailsViewModel?> ArticleAsync(string slug)
        {
            var blog = await _unitOfWork.Blogs.GetBySlugAsync(slug);
            if (blog == null || TextOf(blog) == null)
                return null;

            var model = Article(blog);

            // Read next: the same topic first, then articles that share a tag, newest first
            var tags = model.Tags.Select(tag => BlogText.Fold(tag.Name)).ToHashSet();
            var others = (await _unitOfWork.Blogs.GetPublishedBlogsAsync()).Where(other => other.Id != blog.Id && TextOf(other) != null).ToList();
            model.Related = others.Where(other => other.CategoryId == blog.CategoryId)
                .Concat(others.Where(other => other.CategoryId != blog.CategoryId
                    && BlogText.Tags(TextOf(other)!.Tags).Any(tag => tags.Contains(BlogText.Fold(tag)))))
                .Take(RelatedCount)
                .Select(Card)
                .ToList();

            // The product the article is about, only while a shopper can buy it
            if (blog.Product is { IsActive: true, IsBusinessOnly: false } product)
                model.ProductId = product.Id;

            return model;
        }

        public BlogDetailsViewModel Preview(Blog blog)
        {
            var model = Article(blog);
            model.PreviewOf = blog.IsPublished ? null : blog.Id;
            model.CanonicalUrl = string.Empty;
            return model;
        }

        private BlogDetailsViewModel Article(Blog blog)
        {
            var text = TextOf(blog) ?? new BlogTranslation();
            var blogUrl = _urls.GetBlogUrl();
            var published = blog.PublishedDate.HasValue ? ShopClock.ToShopTime(blog.PublishedDate.Value) : (DateTime?)null;
            var updated = ShopClock.ToShopTime(blog.UpdatedAt);
            var request = _http.HttpContext?.Request;
            var path = _urls.GetBlogPostUrl(text.Slug);

            return new BlogDetailsViewModel
            {
                Id = blog.Id,
                Title = text.Title,
                Slug = text.Slug,
                Content = text.Content,
                Photo = _photos.Existing(blog.FeaturedImage),
                AuthorName = AuthorName(blog.Author),
                TopicName = TopicName(blog.Category),
                TopicUrl = blog.Category == null ? null : Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(blogUrl, "category", blog.Category.Slug),
                Published = published,
                Updated = published.HasValue && updated.Date > published.Value.Date ? updated : null,
                PublishedUtc = blog.PublishedDate,
                UpdatedUtc = blog.UpdatedAt,
                Tags = BlogText.Tags(text.Tags)
                    .Select(tag => new BlogTagViewModel(tag, Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(blogUrl, "tag", tag)))
                    .ToList(),
                ReadingMinutes = BlogText.ReadingMinutes(text.Content),
                WordCount = BlogText.WordCount(text.Content),
                MetaDescription = text.MetaDescription ?? BlogText.Lead(text.Excerpt, text.Content, 155),
                MetaKeywords = text.MetaKeywords ?? string.Empty,
                CanonicalUrl = request == null ? path : $"{request.Scheme}://{request.Host}{path}",
                BlogUrl = blogUrl
            };
        }

        private BlogCardViewModel Card(Blog blog)
        {
            var text = TextOf(blog)!;
            return new BlogCardViewModel
            {
                Id = blog.Id,
                Title = text.Title,
                Url = _urls.GetBlogPostUrl(text.Slug),
                Lead = BlogText.Lead(text.Excerpt, text.Content),
                Photo = _photos.Existing(blog.FeaturedImage),
                TopicName = TopicName(blog.Category),
                TopicUrl = blog.Category == null ? null : Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(_urls.GetBlogUrl(), "category", blog.Category.Slug),
                Published = blog.PublishedDate.HasValue ? ShopClock.ToShopTime(blog.PublishedDate.Value) : null,
                ReadingMinutes = BlogText.ReadingMinutes(text.Content)
            };
        }

        // Topics that have a live article, in the shop's order, each with its name in this language
        private List<BlogTopicViewModel> Topics(IReadOnlyCollection<Blog> live, IEnumerable<BlogCategory> categories)
        {
            var counts = live.GroupBy(blog => blog.CategoryId).ToDictionary(group => group.Key, group => group.Count());
            return categories
                .Where(category => counts.ContainsKey(category.Id))
                .OrderBy(category => category.DisplayOrder).ThenBy(category => category.Name)
                .Select(category => new BlogTopicViewModel
                {
                    Id = category.Id,
                    Slug = category.Slug,
                    Name = TopicName(category),
                    Articles = counts[category.Id]
                })
                .ToList();
        }

        // The article's words in the page's language, else in Polish, else in whatever language it has
        private static BlogTranslation? TextOf(Blog blog)
        {
            var culture = CultureInfo.CurrentUICulture.Name;
            return blog.Translations?.FirstOrDefault(t => t.CultureCode == culture)
                   ?? blog.Translations?.FirstOrDefault(t => t.CultureCode == "pl-PL")
                   ?? blog.Translations?.FirstOrDefault();
        }

        // Topics are stored with one (Polish) name. English comes from resx by the topic's slug, BlogTopic_{slug};
        // a topic without such a key keeps its own name in both languages.
        private string TopicName(BlogCategory? category)
        {
            if (category == null)
                return string.Empty;

            var key = "BlogTopic_" + category.Slug;
            var name = _localization[key];
            return string.IsNullOrWhiteSpace(name) || name == key ? category.Name : name;
        }

        // The name an article is signed with: the author's first name, or the shop's. Never the user name, which is the
        // author's e-mail address, and never an English placeholder on a Polish page.
        private static string AuthorName(ApplicationUser? author) =>
            string.IsNullOrWhiteSpace(author?.FirstName) ? "Kokomija" : author.FirstName.Trim();
    }
}

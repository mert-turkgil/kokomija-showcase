using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Microsoft.EntityFrameworkCore;

namespace Kokomija.Data.Concrete
{
    public class BlogRepository : Repository<Blog>, IBlogRepository
    {
        private new readonly ApplicationDbContext _context;

        public BlogRepository(ApplicationDbContext context) : base(context)
        {
            _context = context;
        }

        public async Task<List<Blog>> GetAllWithDeletedAsync()
        {
            return await _context.Blogs
                .IgnoreQueryFilters()
                .Include(b => b.Translations)
                .Include(b => b.Category)
                .ToListAsync();
        }

        // "Live" is one rule for everything a shopper can reach: published, not deleted, and its date has come.
        public async Task<IEnumerable<Blog>> GetPublishedBlogsAsync()
        {
            return await _context.Blogs
                .Include(b => b.Translations)
                .Include(b => b.Author)
                .Include(b => b.Category)
                .Where(b => b.IsPublished && !b.IsDeleted && b.PublishedDate <= DateTime.UtcNow)
                .OrderByDescending(b => b.PublishedDate)
                .ToListAsync();
        }

        public async Task<IEnumerable<Blog>> GetBlogsByCategoryAsync(int categoryId)
        {
            return await _context.Blogs
                .Include(b => b.Translations)
                .Include(b => b.Author)
                .Include(b => b.Category)
                .Where(b => b.IsPublished && !b.IsDeleted && b.PublishedDate <= DateTime.UtcNow && b.CategoryId == categoryId)
                .OrderByDescending(b => b.PublishedDate)
                .ToListAsync();
        }

        public async Task<Blog?> GetBySlugAsync(string slug)
        {
            return await _context.Blogs
                .Include(b => b.Translations)
                .Include(b => b.Author)
                .Include(b => b.Category)
                .Include(b => b.Product)
                .FirstOrDefaultAsync(b => b.Translations != null && b.Translations.Any(t => t.Slug == slug) && b.IsPublished && !b.IsDeleted && b.PublishedDate <= DateTime.UtcNow);
        }

        public async Task IncrementViewsAsync(int blogId)
        {
            var blog = await _context.Blogs.FindAsync(blogId);
            if (blog != null)
            {
                blog.Views++;
                await _context.SaveChangesAsync();
            }
        }

        public async Task<IEnumerable<Blog>> GetRelatedBlogsAsync(int blogId, int count = 3)
        {
            var blog = await _context.Blogs
                .Include(b => b.Translations)
                .FirstOrDefaultAsync(b => b.Id == blogId);
            if (blog == null) return Enumerable.Empty<Blog>();

            // Get blogs from the same category
            var relatedBlogs = await _context.Blogs
                .Include(b => b.Translations)
                .Include(b => b.Author)
                .Include(b => b.Category)
                .Where(b => b.IsPublished && !b.IsDeleted && b.PublishedDate <= DateTime.UtcNow && b.Id != blogId &&
                    b.CategoryId == blog.CategoryId)
                .OrderByDescending(b => b.PublishedDate)
                .Take(count)
                .ToListAsync();

            // If we don't have enough from the same category, add some by tags
            if (relatedBlogs.Count < count)
            {
                var blogTags = blog.Translations != null ? blog.Translations
                    .SelectMany(t => (t.Tags ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
                    .Select(tag => tag.Trim())
                    .Distinct()
                    .ToList() : new List<string>();

                if (blogTags.Any())
                {
                    var additionalBlogs = await _context.Blogs
                        .Include(b => b.Translations)
                        .Include(b => b.Author)
                        .Include(b => b.Category)
                        .Where(b => b.IsPublished && !b.IsDeleted && b.PublishedDate <= DateTime.UtcNow && b.Id != blogId &&
                            b.CategoryId != blog.CategoryId &&
                            b.Translations != null && b.Translations.Any(t => t.Tags != null))
                        .ToListAsync();

                    var tagMatches = additionalBlogs
                        .Where(b => b.Translations != null && b.Translations
                            .SelectMany(t => (t.Tags ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
                            .Any(t => blogTags.Contains(t.Trim())))
                        .OrderByDescending(b => b.PublishedDate)
                        .Take(count - relatedBlogs.Count);

                    relatedBlogs.AddRange(tagMatches);
                }
            }

            return relatedBlogs.Take(count);
        }

        public async Task<IEnumerable<Blog>> GetRecentBlogsAsync(int count = 5)
        {
            return await _context.Blogs
                .Include(b => b.Translations)
                .Include(b => b.Author)
                .Include(b => b.Category)
                .Where(b => b.IsPublished && !b.IsDeleted && b.PublishedDate <= DateTime.UtcNow)
                .OrderByDescending(b => b.PublishedDate)
                .Take(count)
                .ToListAsync();
        }
    }
}

using Kokomija.Entity;

namespace Kokomija.Data.Abstract
{
    public interface IBlogRepository : IRepository<Blog>
    {
        Task<IEnumerable<Blog>> GetPublishedBlogsAsync();
        /// <summary>Every article with its text, deleted ones too (the model's query filter hides those everywhere else).</summary>
        Task<List<Blog>> GetAllWithDeletedAsync();
        Task<IEnumerable<Blog>> GetBlogsByCategoryAsync(int categoryId);
        Task<Blog?> GetBySlugAsync(string slug);
        Task IncrementViewsAsync(int blogId);
        Task<IEnumerable<Blog>> GetRelatedBlogsAsync(int blogId, int count = 3);
        Task<IEnumerable<Blog>> GetRecentBlogsAsync(int count = 5);
    }
}

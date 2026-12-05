using Kokomija.Entity;

namespace Kokomija.Data.Abstract
{
    public interface ICategoryRepository : IRepository<Category>
    {
        Task<IEnumerable<Category>> GetTopLevelCategoriesAsync();
        Task<IEnumerable<Category>> GetCategoriesWithSubCategoriesAsync();
        /// <summary>
        /// Every shown top-level category, in display order, with the subcategories its menu lists (ShowInNavbar). Which ones
        /// the top bar holds is the shop's choice (ShowInNavbar on the main category, and its room).
        /// </summary>
        Task<IEnumerable<Category>> GetMenuCategoriesAsync();
        Task<Category?> GetCategoryBySlugAsync(string slug);
        Task<IEnumerable<Category>> GetSubCategoriesAsync(int parentId);
        Task<Category?> GetByIdWithTranslationsAsync(int id);
        Task<IEnumerable<Category>> GetAllWithTranslationsAsync();
        Task<Category?> GetCategoryBySlugAndCultureAsync(string slug, string cultureCode);
    }
}

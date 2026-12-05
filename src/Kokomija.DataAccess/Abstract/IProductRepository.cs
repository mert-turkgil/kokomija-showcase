using Kokomija.Entity;

namespace Kokomija.Data.Abstract
{
    public interface IProductRepository : IRepository<Product>
    {
        Task<IEnumerable<Product>> GetProductsByCategoryAsync(int categoryId);
        /// <summary>Products with variants and translations for the shop's listing: read-only, in separate queries.</summary>
        Task<List<Product>> GetForListingAsync(System.Linq.Expressions.Expression<Func<Product, bool>> filter);
        /// <summary>A few products matching every word (name or EAN). For the admin's product pickers.</summary>
        Task<List<Product>> SearchForAdminAsync(string term, int take);
        /// <summary>
        /// One page of the panel's product list, filtered, counted and paged in the database: only the rows shown are read, however
        /// large the catalogue is.
        /// </summary>
        Task<AdminProductPage> AdminListAsync(AdminProductFilter filter);
        /// <summary>Products per category, counted in the database.</summary>
        Task<Dictionary<int, int>> CountByCategoryAsync();
        Task<IEnumerable<Product>> GetActiveProductsAsync();
        /// <summary>Ids of the newest active products (the cards load their own details).</summary>
        Task<List<int>> GetNewestActiveProductIdsAsync(int count);
        Task<IEnumerable<Product>> GetProductsWithImagesAsync();
        Task<IEnumerable<Product>> GetProductsWithVariantsAsync();
        Task<Product?> GetProductWithDetailsAsync(int id);
        Task<IEnumerable<Product>> SearchProductsAsync(string searchTerm);
        Task<Product?> GetProductBySlugAsync(string slug, string cultureCode);
    }
}

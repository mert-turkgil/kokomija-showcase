using Kokomija.Entity;

namespace Kokomija.Data.Abstract
{
    public interface IProductVariantRepository : IRepository<ProductVariant>
    {
        Task<IEnumerable<ProductVariant>> GetVariantsByProductIdAsync(int productId);
        Task<ProductVariant?> GetVariantBySkuAsync(string sku);
        /// <summary>A few sellable variants in stock, matching every word (name, size, colour, SKU or EAN).</summary>
        Task<List<ProductVariant>> SearchForSaleAsync(string term, int take);
        /// <summary>What can be sold now of these SKUs, or when none are given, of these products: a scanned code's sizes and colours.</summary>
        Task<List<ProductVariant>> SellableForAsync(IReadOnlyCollection<int> productIds, IReadOnlyCollection<string> skus, int take);
        Task<ProductVariant?> GetVariantAsync(int productId, int? sizeId, int? colorId);

        /// <summary>
        /// The variant a cart line means: product + size + colour, and the pack when the product has variants in
        /// more than one pack. Returns null when nothing matches or when the line is ambiguous (several packs
        /// match and the line names none), never an arbitrary first match.
        /// </summary>
        Task<ProductVariant?> FindForCartLineAsync(int productId, int? sizeId, int? colorId, int? packQuantityId);
        Task<IEnumerable<ProductVariant>> GetActiveVariantsAsync();
        Task<IEnumerable<ProductVariant>> GetVariantsWithStockAsync(int productId);
    }
}

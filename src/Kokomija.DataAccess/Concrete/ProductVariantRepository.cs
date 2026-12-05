using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Microsoft.EntityFrameworkCore;

namespace Kokomija.Data.Concrete
{
    public class ProductVariantRepository : Repository<ProductVariant>, IProductVariantRepository
    {
        public ProductVariantRepository(ApplicationDbContext context) : base(context)
        {
        }

        public async Task<IEnumerable<ProductVariant>> GetVariantsByProductIdAsync(int productId)
        {
            return await _dbSet
                .Where(v => v.ProductId == productId && v.IsActive)
                .Include(v => v.Size)
                .Include(v => v.Color)
                .Include(v => v.Product)
                .OrderBy(v => v.Size!.DisplayOrder)
                .ThenBy(v => v.Color!.DisplayOrder)
                .ToListAsync();
        }

        private const string SearchCollation = "Latin1_General_100_CI_AI";

        // Words are sorted out here, because sizes and colours are short lists. Asking SQL Server to compare every word with
        // the joined product, size and colour text at once timed out at 15,000 variants.
        public async Task<List<ProductVariant>> SearchForSaleAsync(string term, int take)
        {
            var sellable = _context.Set<ProductVariant>().AsNoTracking()
                .Include(v => v.Product).Include(v => v.Size).Include(v => v.Color)
                .Where(v => v.IsActive && v.StockQuantity > 0 && v.Product.IsActive);

            // A whole SKU, as a scanner types it, goes straight through its index
            var exact = term.Trim();
            var bySku = await sellable.Where(v => v.SKU == exact).ToListAsync();
            if (bySku.Count > 0) return bySku;

            // So does a size and colour's own barcode: it names one variant, not the whole pack
            var byEan = await sellable.Where(v => v.EanCode == exact).ToListAsync();
            if (byEan.Count > 0) return byEan;

            var sizes = await _context.Set<Size>().AsNoTracking().ToListAsync();
            var colours = await _context.Set<Color>().AsNoTracking().ToListAsync();

            var sizeIds = new List<int>();
            var colourIds = new List<int>();
            var products = _context.Set<Product>().AsNoTracking().Where(p => p.IsActive);

            foreach (var word in term.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var size = sizes.FirstOrDefault(s => s.Name.Equals(word, StringComparison.OrdinalIgnoreCase));
                var matchingColours = colours.Where(c => c.Name.Contains(word, StringComparison.OrdinalIgnoreCase)).Select(c => c.Id).ToList();

                if (size != null) sizeIds.Add(size.Id);
                else if (matchingColours.Count > 0) colourIds.AddRange(matchingColours);
                else products = products.Where(p => EF.Functions.Collate(p.Name, SearchCollation).Contains(word) || p.EanCode == word || p.Variants.Any(v => v.EanCode == word));
            }

            var productIds = await products.OrderBy(p => p.Name).Select(p => p.Id).Take(200).ToListAsync();
            var query = sellable.Where(v => productIds.Contains(v.ProductId));
            if (sizeIds.Count > 0) query = query.Where(v => v.SizeId != null && sizeIds.Contains(v.SizeId.Value));
            if (colourIds.Count > 0) query = query.Where(v => v.ColorId != null && colourIds.Contains(v.ColorId.Value));

            return await query.OrderBy(v => v.Product.Name).ThenBy(v => v.Id).Take(take).ToListAsync();
        }

        public async Task<List<ProductVariant>> SellableForAsync(IReadOnlyCollection<int> productIds, IReadOnlyCollection<string> skus, int take)
        {
            var sellable = _context.Set<ProductVariant>().AsNoTracking()
                .Include(v => v.Product).Include(v => v.Size).Include(v => v.Color)
                .Where(v => v.IsActive && v.StockQuantity > 0 && v.Product.IsActive);
            sellable = skus.Count > 0 ? sellable.Where(v => skus.Contains(v.SKU)) : sellable.Where(v => productIds.Contains(v.ProductId));
            return await sellable.OrderBy(v => v.Product.Name).ThenBy(v => v.Id).Take(take).ToListAsync();
        }

        public async Task<ProductVariant?> GetVariantBySkuAsync(string sku)
        {
            return await _dbSet
                .Include(v => v.Product)
                .Include(v => v.Size)
                .Include(v => v.Color)
                .FirstOrDefaultAsync(v => v.SKU == sku && v.IsActive);
        }

        public async Task<ProductVariant?> FindForCartLineAsync(int productId, int? sizeId, int? colorId, int? packQuantityId)
        {
            var matches = await _dbSet
                .Include(v => v.Product)
                .Where(v => v.ProductId == productId && v.SizeId == sizeId && v.ColorId == colorId && v.IsActive)
                .ToListAsync();

            if (packQuantityId.HasValue)
            {
                return matches.FirstOrDefault(v => v.PackQuantityId == packQuantityId);
            }

            // No pack on the line: only an unambiguous match is acceptable
            return matches.Count == 1 ? matches[0] : null;
        }

        public async Task<ProductVariant?> GetVariantAsync(int productId, int? sizeId, int? colorId)
        {
            return await _dbSet
                .Include(v => v.Product)
                .Include(v => v.Size)
                .Include(v => v.Color)
                .FirstOrDefaultAsync(v => 
                    v.ProductId == productId && 
                    v.SizeId == sizeId && 
                    v.ColorId == colorId && 
                    v.IsActive);
        }

        public async Task<IEnumerable<ProductVariant>> GetActiveVariantsAsync()
        {
            return await _dbSet
                .Where(v => v.IsActive)
                .Include(v => v.Product)
                .Include(v => v.Size)
                .Include(v => v.Color)
                .ToListAsync();
        }

        public async Task<IEnumerable<ProductVariant>> GetVariantsWithStockAsync(int productId)
        {
            return await _dbSet
                .Where(v => v.ProductId == productId && v.IsActive && v.StockQuantity > 0)
                .Include(v => v.Size)
                .Include(v => v.Color)
                .OrderBy(v => v.Size!.DisplayOrder)
                .ThenBy(v => v.Color!.DisplayOrder)
                .ToListAsync();
        }
    }
}

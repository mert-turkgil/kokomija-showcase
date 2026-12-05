using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Microsoft.EntityFrameworkCore;

namespace Kokomija.Data.Concrete
{
    public class ProductRepository : Repository<Product>, IProductRepository
    {
        public ProductRepository(ApplicationDbContext context) : base(context)
        {
        }

        // Accent- and case-insensitive whatever the database collation is ("zolc" finds "żółć")
        private const string SearchCollation = "Latin1_General_100_CI_AI";

        public Task<List<Product>> GetForListingAsync(System.Linq.Expressions.Expression<Func<Product, bool>> filter) =>
            _dbSet.AsNoTracking().AsSplitQuery().Where(filter)
                .Include(p => p.Variants).Include(p => p.Translations)
                .ToListAsync();

        public async Task<List<Product>> SearchForAdminAsync(string term, int take)
        {
            var query = _dbSet.AsNoTracking();
            foreach (var word in term.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                query = query.Where(p => EF.Functions.Collate(p.Name, SearchCollation).Contains(word) || p.EanCode == word || p.Variants.Any(v => v.EanCode == word));
            }
            return await query.OrderByDescending(p => p.IsActive).ThenBy(p => p.Name).Take(take).ToListAsync();
        }

        public async Task<AdminProductPage> AdminListAsync(AdminProductFilter filter)
        {
            var query = _dbSet.AsNoTracking();
            var term = filter.Search?.Trim();
            if (!string.IsNullOrEmpty(term))
            {
                // Words in the name (accents and case ignored); codes from their start, which their indexes serve. An exact code
                // never gets here: the list opens its product first (IProductCodeFinder). Each part is its own query joined by
                // UNION: one OR across products and variants made SQL Server read every row (2.5 s at 20,000 products).
                var variants = _context.ProductVariants.AsNoTracking();
                var byName = _dbSet.Where(p => EF.Functions.Collate(p.Name, SearchCollation).Contains(term)).Select(p => p.Id);
                var byEan = _dbSet.Where(p => p.EanCode != null && p.EanCode.StartsWith(term)).Select(p => p.Id)
                    .Union(variants.Where(v => v.EanCode != null && v.EanCode.StartsWith(term)).Select(v => v.ProductId));
                var bySku = variants.Where(v => v.SKU.StartsWith(term)).Select(v => v.ProductId);
                IQueryable<int>? ids = filter.SearchType switch
                {
                    "name" => byName,
                    "sku" => bySku,
                    "ean" => byEan,
                    "stripe" => _dbSet.Where(p => p.StripeProductId != null && p.StripeProductId.StartsWith(term)).Select(p => p.Id),
                    "id" => null,
                    _ => byName.Union(bySku).Union(byEan)
                };
                query = ids != null ? query.Where(p => ids.Contains(p.Id))
                    : int.TryParse(term, out var id) ? query.Where(p => p.Id == id) : query.Where(p => false);
            }
            if (filter.BusinessOnly is bool businessOnly) query = query.Where(p => p.IsBusinessOnly == businessOnly);
            if (filter.CategoryId is AdminProductFilter.NoCategory)
                query = query.Where(p => p.CategoryId == null);
            else if (filter.CategoryId is int category)
                query = query.Where(p => p.CategoryId == category || (p.Category != null && p.Category.ParentCategoryId == category));
            if (filter.Visible is bool visible) query = query.Where(p => p.IsActive == visible);

            // First the page's product ids, counted and ordered on the products alone; then only those rows get their category,
            // stock and photo. Stock from the dashboard: "out" = on sale with nothing left, "low" = on sale and running out, fewest first.
            int total;
            List<int> pageIds;
            var skip = (filter.Page - 1) * filter.PageSize;
            if (filter.Stock is "out" or "low")
            {
                // Which products are short, from one pass over the variants grouped by product (plus those with no variant at all);
                // only those then get their own sum for the order. A sum per product for the whole catalogue took 0.45 s at 20,000.
                var limit = filter.LowStockLimit;
                var byProduct = _context.ProductVariants.GroupBy(v => v.ProductId);
                var shortIds = (filter.Stock == "out"
                        ? byProduct.Where(g => g.Sum(v => v.StockQuantity) == 0)
                        : byProduct.Where(g => g.Sum(v => v.StockQuantity) < limit))
                    .Select(g => g.Key)
                    .Union(_dbSet.Where(p => !p.Variants.Any()).Select(p => p.Id));
                var withStock = query.Where(p => p.IsActive && shortIds.Contains(p.Id))
                    .Select(p => new { p.Id, p.CreatedAt, Stock = p.Variants.Sum(v => (int?)v.StockQuantity) ?? 0 });
                total = await withStock.CountAsync();
                pageIds = await withStock.OrderBy(x => x.Stock).ThenByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
                    .Skip(skip).Take(filter.PageSize).Select(x => x.Id).ToListAsync();
            }
            else
            {
                total = await query.CountAsync();
                pageIds = await query.OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id)
                    .Skip(skip).Take(filter.PageSize).Select(p => p.Id).ToListAsync();
            }

            var rows = pageIds.Count == 0 ? new() : await _dbSet.AsNoTracking().Where(p => pageIds.Contains(p.Id))
                .Select(p => new AdminProductRow(p.Id, p.Name,
                    p.Category != null ? p.Category.Name : null,
                    p.Category != null && p.Category.ParentCategory != null ? p.Category.ParentCategory.Name : null,
                    p.Price, p.PackSize, p.IsActive, p.IsBusinessOnly,
                    p.Variants.Sum(v => (int?)v.StockQuantity) ?? 0,
                    p.Images.OrderBy(i => i.DisplayOrder).Select(i => i.ImageUrl).FirstOrDefault(),
                    p.CategoryId))
                .ToListAsync();
            var shown = await _dbSet.GroupBy(p => p.IsActive).Select(g => new { g.Key, Count = g.Count() }).ToListAsync();

            return new AdminProductPage(
                rows.OrderBy(r => pageIds.IndexOf(r.Id)).ToList(),
                total,
                shown.Where(s => s.Key).Sum(s => s.Count),
                shown.Where(s => !s.Key).Sum(s => s.Count));
        }

        public async Task<Dictionary<int, int>> CountByCategoryAsync()
        {
            return await _dbSet.Where(p => p.CategoryId != null)
                .GroupBy(p => p.CategoryId!.Value)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToDictionaryAsync(g => g.Key, g => g.Count);
        }

        public async Task<IEnumerable<Product>> GetProductsByCategoryAsync(int categoryId)
        {
            return await _dbSet
                .Where(p => p.CategoryId == categoryId && p.IsActive)
                .Include(p => p.Category)
                .Include(p => p.Images)
                .OrderBy(p => p.Name)
                .ToListAsync();
        }

        public async Task<IEnumerable<Product>> GetActiveProductsAsync()
        {
            return await _dbSet
                .Where(p => p.IsActive)
                .Include(p => p.Category)
                .Include(p => p.Translations)
                .Include(p => p.Images.Where(i => i.IsPrimary))
                .OrderByDescending(p => p.CreatedAt)
                .ToListAsync();
        }

        public async Task<List<int>> GetNewestActiveProductIdsAsync(int count)
        {
            return await _dbSet
                .Where(p => p.IsActive)
                .OrderByDescending(p => p.CreatedAt)
                .Select(p => p.Id)
                .Take(count)
                .ToListAsync();
        }

        public async Task<IEnumerable<Product>> GetProductsWithImagesAsync()
        {
            return await _dbSet
                .Include(p => p.Images.OrderBy(i => i.DisplayOrder))
                .Include(p => p.Category)
                .Where(p => p.IsActive)
                .ToListAsync();
        }

        public async Task<IEnumerable<Product>> GetProductsWithVariantsAsync()
        {
            return await _dbSet
                .Include(p => p.Variants)
                    .ThenInclude(v => v.Size)
                .Include(p => p.Variants)
                    .ThenInclude(v => v.Color)
                .Include(p => p.Category)
                .Where(p => p.IsActive)
                .ToListAsync();
        }

        public async Task<Product?> GetProductWithDetailsAsync(int id)
        {
            return await _dbSet
                .Include(p => p.Category)
                .Include(p => p.Images.OrderBy(i => i.DisplayOrder))
                    .ThenInclude(i => i.Color)
                .Include(p => p.Variants)
                    .ThenInclude(v => v.Size)
                .Include(p => p.Variants)
                    .ThenInclude(v => v.Color)
                .Include(p => p.AvailableColors)
                    .ThenInclude(pc => pc.Color)
                .Include(p => p.AvailableSizes)
                    .ThenInclude(ps => ps.Size)
                .Include(p => p.Reviews.Where(r => r.IsVisible).OrderByDescending(r => r.CreatedAt))
                    .ThenInclude(r => r.User)
                .Include(p => p.Reviews.Where(r => r.IsVisible).OrderByDescending(r => r.CreatedAt))
                    .ThenInclude(r => r.AdminUser)
                .FirstOrDefaultAsync(p => p.Id == id);
        }

        public async Task<IEnumerable<Product>> SearchProductsAsync(string searchTerm)
        {
            var lowerSearchTerm = searchTerm.ToLower();
            
            // Get current culture from thread
            var currentCulture = System.Threading.Thread.CurrentThread.CurrentUICulture.Name;
            
            // Get all products that are active
            var products = await _dbSet
                .Where(p => p.IsActive)
                .Include(p => p.Category)
                    .ThenInclude(c => c!.Translations)
                .Include(p => p.Translations)
                .Include(p => p.Images.Where(i => i.IsPrimary))
                .ToListAsync();
            
            // Filter by search term in all languages (product name, description, or translations)
            var results = products
                .Where(p => 
                    p.Name.ToLower().Contains(lowerSearchTerm) ||
                    p.Description.ToLower().Contains(lowerSearchTerm) ||
                    p.Translations.Any(t => 
                        t.Name.ToLower().Contains(lowerSearchTerm) ||
                        t.Description.ToLower().Contains(lowerSearchTerm)))
                .ToList();
            
            // Apply culture-specific translations to product names and descriptions
            foreach (var product in results)
            {
                var translation = product.Translations.FirstOrDefault(t => t.CultureCode == currentCulture)
                               ?? product.Translations.FirstOrDefault(t => t.CultureCode == "pl-PL");
                
                if (translation != null)
                {
                    product.Name = translation.Name ?? product.Name;
                    product.Description = translation.Description ?? product.Description;
                    product.Slug = translation.Slug ?? product.Slug;
                }
                
                // Also translate category if it has translations
                if (product.Category?.Translations != null)
                {
                    var categoryTranslation = product.Category.Translations.FirstOrDefault(t => t.CultureCode == currentCulture)
                                           ?? product.Category.Translations.FirstOrDefault(t => t.CultureCode == "pl-PL");
                    
                    if (categoryTranslation != null)
                    {
                        product.Category.Name = categoryTranslation.Name ?? product.Category.Name;
                    }
                }
            }
            
            return results.OrderBy(p => p.Name).ToList();
        }

        public async Task<Product?> GetProductBySlugAsync(string slug, string cultureCode)
        {
            // Normalize slug for comparison - convert Polish characters to ASCII and handle multiple dashes
            var normalizedSlug = NormalizeSlug(slug);

            // Find the one product in SQL (the collation compares case-insensitively): a translation slug first,
            // then the product's own slug. It used to load every product with all its variants and reviews.
            var productId = await _dbSet
                .Where(p => p.Translations.Any(t => t.Slug == normalizedSlug))
                .Select(p => (int?)p.Id)
                .FirstOrDefaultAsync()
                ?? await _dbSet
                    .Where(p => p.Slug == normalizedSlug)
                    .Select(p => (int?)p.Id)
                    .FirstOrDefaultAsync();
            if (productId == null)
                return null;

            return await _dbSet
                .Where(p => p.Id == productId)
                .Include(p => p.Translations)
                .Include(p => p.Category)
                    .ThenInclude(c => c!.Translations)
                .Include(p => p.Images.OrderBy(i => i.DisplayOrder))
                    .ThenInclude(i => i.Color)
                .Include(p => p.Variants)
                    .ThenInclude(v => v.Size)
                .Include(p => p.Variants)
                    .ThenInclude(v => v.Color)
                .Include(p => p.SizeGuide)
                .AsSplitQuery()
                .FirstOrDefaultAsync();
        }

        private static string NormalizeSlug(string slug)
        {
            if (string.IsNullOrEmpty(slug))
                return slug;
            
            // URL decode first
            slug = System.Net.WebUtility.UrlDecode(slug);
            
            // Convert to lowercase
            slug = slug.ToLowerInvariant();
            
            // Polish character mappings
            var polishMappings = new Dictionary<char, char>
            {
                {'ą', 'a'}, {'ć', 'c'}, {'ę', 'e'}, {'ł', 'l'}, {'ń', 'n'},
                {'ó', 'o'}, {'ś', 's'}, {'ź', 'z'}, {'ż', 'z'},
                {'Ą', 'a'}, {'Ć', 'c'}, {'Ę', 'e'}, {'Ł', 'l'}, {'Ń', 'n'},
                {'Ó', 'o'}, {'Ś', 's'}, {'Ź', 'z'}, {'Ż', 'z'}
            };
            
            var result = new System.Text.StringBuilder();
            foreach (var c in slug)
            {
                if (polishMappings.TryGetValue(c, out var replacement))
                    result.Append(replacement);
                else
                    result.Append(c);
            }
            
            slug = result.ToString();
            
            // Replace multiple consecutive dashes with single dash
            while (slug.Contains("--"))
            {
                slug = slug.Replace("--", "-");
            }
            
            // Trim dashes from start and end
            slug = slug.Trim('-');
            
            return slug;
        }
    }
}

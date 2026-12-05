using System.Globalization;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Models.ViewModels;
using Kokomija.Models.ViewModels.Listing;
using Microsoft.EntityFrameworkCore;

namespace Kokomija.Services
{
    /// <summary>
    /// The product listing: all products, a category (with its subcategories) or a search, narrowed by the shopper's
    /// filters. Facets count what each option would show given the other filters, so an option that leads nowhere
    /// is greyed out instead of producing an empty page. Filtering, counting, sorting and paging run over the listing's index:
    /// one small record per active product (<see cref="ListingProduct"/>), kept in memory with the catalogue's version
    /// (ICatalogueCache), so a visit asks the database only for a search's matches and the coupons. The page's cards are then
    /// loaded together (IProductCardService).
    /// </summary>
    public interface IProductListingService
    {
        /// <returns>null when the category does not exist.</returns>
        Task<ProductListingViewModel?> BuildAsync(ListingKind kind, string? categorySlug, string? search, ProductListingQuery query);
    }

    public class ProductListingService : IProductListingService
    {
        public const int PageSize = 24;

        // Search ignores case and Polish accents; the database collation is Turkish (see ProductController)
        private const string SearchCollation = "Latin1_General_100_CI_AI";

        private readonly IUnitOfWork _unitOfWork;
        private readonly IStorefrontPricing _pricing;
        private readonly IPublicCouponService _coupons;
        private readonly ILocalizationService L;
        private readonly ILocalizedUrlService _urls;
        private readonly ICatalogueCache _catalogue;
        private readonly IPromotionPrices _promotions;
        private readonly IWebHostEnvironment _environment;

        public ProductListingService(IUnitOfWork unitOfWork, IStorefrontPricing pricing, IPublicCouponService coupons,
            ILocalizationService localization, ILocalizedUrlService urls, ICatalogueCache catalogue, IPromotionPrices promotions,
            IWebHostEnvironment environment)
        {
            _environment = environment;
            _promotions = promotions;
            _unitOfWork = unitOfWork;
            _pricing = pricing;
            _coupons = coupons;
            L = localization;
            _urls = urls;
            _catalogue = catalogue;
        }

        public async Task<ProductListingViewModel?> BuildAsync(ListingKind kind, string? categorySlug, string? search, ProductListingQuery query)
        {
            var culture = CultureInfo.CurrentUICulture.Name;
            var model = new ProductListingViewModel { Kind = kind, Query = query, SearchQuery = search?.Trim(), CategorySlug = categorySlug };
            var crumbs = new List<ListingLink> { new(L["Listing_Shop"], _urls.GetProductsUrl()) };

            // ---------- Scope ----------
            var index = await IndexAsync();
            List<ListingProduct> products;
            ListingCategory? category = null;
            if (kind == ListingKind.Category)
            {
                var all = await CategoriesAsync();
                category = string.IsNullOrWhiteSpace(categorySlug)
                    ? null
                    : all.FirstOrDefault(c => string.Equals(c.Slug, categorySlug.Trim(), StringComparison.OrdinalIgnoreCase));
                if (category == null)
                    return null;

                var ids = Descendants(all, category.Id);
                products = index.Where(p => p.CategoryId.HasValue && ids.Contains(p.CategoryId.Value)).ToList();

                model.Title = category.NameIn(culture);
                model.Description = category.DescriptionIn(culture);

                var parent = category.ParentId.HasValue ? all.FirstOrDefault(c => c.Id == category.ParentId) : null;
                if (parent != null)
                    crumbs.Add(new(parent.NameIn(culture), _urls.GetCategoryUrl(parent.Slug)));
                crumbs.Add(new(model.Title, _urls.GetCategoryUrl(category.Slug), true));

                // Chips: a parent shows its children; a child shows its siblings, so the shopper can move sideways. A main
                // category with no subcategories shows the other main categories instead.
                var owner = parent ?? category;
                var children = all.Where(c => c.ParentId == owner.Id).OrderBy(c => c.DisplayOrder).ThenBy(c => c.Name).ToList();
                if (children.Count > 0)
                {
                    model.Subcategories = new[] { new ListingLink(L["Listing_All"], _urls.GetCategoryUrl(owner.Slug), owner.Id == category.Id) }
                        .Concat(children.Select(c => new ListingLink(c.NameIn(culture), _urls.GetCategoryUrl(c.Slug), c.Id == category.Id, c.PhotoUrl)))
                        .ToList();
                }
                else if (parent == null)
                {
                    MainCategoryLinks(model, all, culture, category.Id);
                }
            }
            else if (kind == ListingKind.Sale)
            {
                // Everything a running promotion makes cheaper for this shopper; narrowed below, once prices are known
                products = index.ToList();
                model.Title = L["Listing_SaleTitle"];
                model.Description = L["Listing_SaleLead"];
                crumbs.Add(new(model.Title, _urls.GetSaleUrl(), true));
            }
            else if (kind == ListingKind.Search && !string.IsNullOrWhiteSpace(model.SearchQuery))
            {
                // The words are matched in SQL (case and accents ignored); only the ids come back
                var term = model.SearchQuery;
                var found = (await _unitOfWork.Products.Query()
                        .AsNoTracking()
                        .Where(p => p.IsActive && (
                            EF.Functions.Collate(p.Name, SearchCollation).Contains(term) ||
                            (p.Description != null && EF.Functions.Collate(p.Description, SearchCollation).Contains(term)) ||
                            p.Translations.Any(t => EF.Functions.Collate(t.Name, SearchCollation).Contains(term) ||
                                (t.Description != null && EF.Functions.Collate(t.Description, SearchCollation).Contains(term)))))
                        .Select(p => p.Id)
                        .ToListAsync())
                    .ToHashSet();
                products = index.Where(p => found.Contains(p.Id)).ToList();
                model.Title = string.Format(L["Listing_SearchTitle"], term);
                crumbs.Add(new(model.Title, "", true));
            }
            else
            {
                products = index.ToList();
                model.Title = L["Listing_AllProducts"];
                crumbs.Add(new(model.Title, _urls.GetProductsUrl(), true));
                if (kind == ListingKind.All)
                    MainCategoryLinks(model, await CategoriesAsync(), culture, null);
            }
            model.Breadcrumbs = crumbs;

            // Business-only products are for verified companies in business mode
            var business = await _pricing.IsBusinessModeAsync();
            products = products.Where(p => business ? (!p.IsBusinessOnly || p.IsAvailableForBusiness) : !p.IsBusinessOnly).ToList();

            // The price the shopper pays, the one the cards show: a running promotion's, or the business price when lower; and whether
            // it is a sale price, with the promotion's percent (for "Tylko promocje" and "Największa obniżka")
            var promotions = await _promotions.SetAsync();
            var now = DateTime.UtcNow;
            var prices = promotions.All.Count == 0 && !business ? null
                : products.ToDictionary(p => p.Id, p =>
                {
                    var sale = promotions.SaleFor(p.Id, p.CategoryId, p.Price, now);
                    var unit = CheckoutPricing.Unit(p.Price, p.BusinessPrice, p.IsAvailableForBusiness, business, sale?.Price);
                    return (unit.Price, Percent: unit.OnSale ? sale!.Percent : 0);
                });
            decimal PriceOf(ListingProduct p) => prices?[p.Id].Price ?? p.Price;
            int PercentOf(ListingProduct p) => prices?[p.Id].Percent ?? 0;

            if (kind == ListingKind.Sale)
                products = products.Where(p => PercentOf(p) > 0).ToList();
            model.TotalInScope = products.Count;

            // ---------- Facets ----------
            bool SizeOk(ListingProduct p) => query.Size.Count == 0 || query.Size.Any(p.SizeIds.Contains);
            bool ColorOk(ListingProduct p) => query.Color.Count == 0 || query.Color.Any(p.ColorIds.Contains);
            bool PackOk(ListingProduct p) => query.Pack.Count == 0 || query.Pack.Contains(p.PackSize);
            bool PriceOk(ListingProduct p) => (!query.Min.HasValue || PriceOf(p) >= query.Min) && (!query.Max.HasValue || PriceOf(p) <= query.Max)
                && (!query.Sale || PercentOf(p) > 0);

            var sizes = await _catalogue.GetAsync("listing:sizes", async () =>
                (await _unitOfWork.Sizes.Query().AsNoTracking().Where(s => s.IsActive).ToListAsync()).ToDictionary(s => s.Id));
            var colors = await _catalogue.GetAsync("listing:colors", async () =>
                (await _unitOfWork.Colors.Query().AsNoTracking().Where(c => c.IsActive).ToListAsync()).ToDictionary(c => c.Id));

            model.Sizes = products.SelectMany(p => p.SizeIds).Distinct()
                .Where(sizes.ContainsKey)
                .OrderBy(id => sizes[id].DisplayOrder)
                .Select(id => new ListingFacetOption
                {
                    Value = id,
                    Label = sizes[id].Name,
                    Selected = query.Size.Contains(id),
                    Count = products.Count(p => ColorOk(p) && PackOk(p) && PriceOk(p) && p.SizeIds.Contains(id)),
                })
                .ToList();

            model.Colors = products.SelectMany(p => p.ColorIds).Distinct()
                .Where(colors.ContainsKey)
                .OrderBy(id => colors[id].DisplayOrder)
                .Select(id =>
                {
                    var swatch = SwatchColours.ToOption(colors[id], L);
                    return new ListingFacetOption
                    {
                        Value = id,
                        Label = swatch.Name,
                        Hex = swatch.Hex,
                        IsLight = swatch.IsLight,
                        Selected = query.Color.Contains(id),
                        Count = products.Count(p => SizeOk(p) && PackOk(p) && PriceOk(p) && p.ColorIds.Contains(id)),
                    };
                })
                .ToList();

            model.Packs = products.Select(p => p.PackSize).Distinct().Order()
                .Select(n => new ListingFacetOption
                {
                    Value = n,
                    Label = n == 1 ? L["Listing_PackSingle"] : string.Format(L["Listing_PackOf"], n),
                    Selected = query.Pack.Contains(n),
                    Count = products.Count(p => SizeOk(p) && ColorOk(p) && PriceOk(p) && p.PackSize == n),
                })
                .ToList();

            if (products.Count > 0)
            {
                model.PriceFloor = Math.Floor(products.Min(PriceOf));
                model.PriceCeiling = Math.Ceiling(products.Max(PriceOf));
            }

            // "Tylko promocje" counts what the other choices leave
            model.SaleCount = kind == ListingKind.Sale ? 0 : products.Count(p => PercentOf(p) > 0 && SizeOk(p) && ColorOk(p) && PackOk(p)
                && (!query.Min.HasValue || PriceOf(p) >= query.Min) && (!query.Max.HasValue || PriceOf(p) <= query.Max));

            // ---------- Results ----------
            string Name(ListingProduct p) => p.NameIn(culture);
            var matching = products.Where(p => SizeOk(p) && ColorOk(p) && PackOk(p) && PriceOk(p));
            if (query.Sort == "discount" && !model.OnlySale) query.Sort = null;
            matching = query.Sort switch
            {
                "discount" => matching.OrderByDescending(PercentOf).ThenBy(PriceOf).ThenBy(Name),
                "price_asc" => matching.OrderBy(PriceOf).ThenBy(Name),
                "price_desc" => matching.OrderByDescending(PriceOf).ThenBy(Name),
                "name" => matching.OrderBy(Name, StringComparer.Create(CultureInfo.CurrentUICulture, true)),
                _ => matching.OrderByDescending(p => p.CreatedAt).ThenBy(p => p.Id),
            };
            var ordered = matching.Select(p => p.Id).ToList();
            model.Total = ordered.Count;
            query.Page = Math.Clamp(query.Page, 1, Math.Max(1, (int)Math.Ceiling(ordered.Count / (double)PageSize)));

            // Pages 1..Page: the no-JavaScript "show more" link keeps what was already on screen
            model.ProductIds = ordered.Take(query.Page * PageSize).ToList();
            model.Shown = model.ProductIds.Count;
            model.HasMore = ordered.Count > model.Shown;

            model.ActiveFilters = Chips(model);

            // ---------- Coupons the shopper may use here ----------
            var coupons = await _coupons.GetPublicCouponsAsync();
            model.Coupons = coupons
                .Where(c => c.ProductId == null && (c.CategoryId == null || (category != null && c.CategoryId == category.Id)))
                .Take(3)
                .Select(c => new CouponCardViewModel
                {
                    Id = c.Id,
                    Code = c.Code,
                    Description = c.Description,
                    DiscountType = c.DiscountType,
                    DiscountValue = c.DiscountValue,
                    CouponType = c.CouponType,
                    MinimumOrderAmount = c.MinimumOrderAmount,
                    MaximumDiscountAmount = c.MaximumDiscountAmount,
                    ValidUntil = c.ValidUntil,
                    IsNew = c.CreatedAt >= DateTime.UtcNow.AddDays(-7),
                    CategoryName = c.Category != null ? CategoryName(c.Category, culture) : null,
                })
                .ToList();

            return model;
        }

        private IReadOnlyList<ListingChip> Chips(ProductListingViewModel model)
        {
            var chips = new List<ListingChip>();
            chips.AddRange(model.Sizes.Where(o => o.Selected).Select(o => new ListingChip($"{L["Listing_Size"]}: {o.Label}", "size", o.Value.ToString(CultureInfo.InvariantCulture))));
            chips.AddRange(model.Colors.Where(o => o.Selected).Select(o => new ListingChip(o.Label, "color", o.Value.ToString(CultureInfo.InvariantCulture))));
            chips.AddRange(model.Packs.Where(o => o.Selected).Select(o => new ListingChip(o.Label, "pack", o.Value.ToString(CultureInfo.InvariantCulture))));
            if (model.Query.Min.HasValue)
                chips.Add(new ListingChip($"{L["Listing_PriceFrom"]} {model.Query.Min.Value.ToString("0.##", CultureInfo.CurrentCulture)} zł", "min", ""));
            if (model.Query.Max.HasValue)
                chips.Add(new ListingChip($"{L["Listing_PriceTo"]} {model.Query.Max.Value.ToString("0.##", CultureInfo.CurrentCulture)} zł", "max", ""));
            if (model.Query.Sale)
                chips.Add(new ListingChip(L["Listing_OnlySale"], "sale", ""));
            return chips;
        }

        // ---------- The listing's index and categories, kept with the catalogue's version ----------

        // Four flat queries: the products, their names, and each product's distinct sizes and colours (not every variant: with
        // 20,000 products of 25 variants that is 2 × 100,000 rows instead of 500,000)
        private Task<IReadOnlyList<ListingProduct>> IndexAsync() =>
            _catalogue.GetAsync<IReadOnlyList<ListingProduct>>("listing:index", async () =>
            {
                var products = await _unitOfWork.Products.Query()
                    .AsNoTracking()
                    .Where(p => p.IsActive)
                    .Select(p => new
                    {
                        p.Id, p.CategoryId, p.Price, p.BusinessPrice, p.PackSize, p.CreatedAt, p.IsBusinessOnly, p.IsAvailableForBusiness, p.Name,
                    })
                    .ToListAsync();
                var names = (await _unitOfWork.Repository<ProductTranslation>().Query()
                        .AsNoTracking()
                        .Where(t => t.Product.IsActive)
                        .Select(t => new { t.ProductId, t.CultureCode, t.Name })
                        .ToListAsync())
                    .ToLookup(t => t.ProductId);
                var live = _unitOfWork.Repository<ProductVariant>().Query()
                    .AsNoTracking()
                    .Where(v => v.IsActive && v.Product.IsActive);
                var sizes = (await live.Where(v => v.SizeId != null).Select(v => new { v.ProductId, SizeId = v.SizeId!.Value }).Distinct().ToListAsync())
                    .ToLookup(v => v.ProductId, v => v.SizeId);
                var colors = (await live.Where(v => v.ColorId != null).Select(v => new { v.ProductId, ColorId = v.ColorId!.Value }).Distinct().ToListAsync())
                    .ToLookup(v => v.ProductId, v => v.ColorId);

                return products.Select(p => new ListingProduct(
                        p.Id, p.CategoryId, p.Price, p.BusinessPrice, Math.Max(1, p.PackSize), p.CreatedAt, p.IsBusinessOnly,
                        p.IsAvailableForBusiness, p.Name,
                        Texts(names[p.Id].Select(n => (n.CultureCode, (string?)n.Name))),
                        sizes[p.Id].ToHashSet(),
                        colors[p.Id].ToHashSet()))
                    .ToList();
            });

        /// <summary>
        /// Every main category as a row of links under the title, "All products" first: the shop page reaches each category,
        /// including those the top bar has no room for.
        /// </summary>
        private void MainCategoryLinks(ProductListingViewModel model, IReadOnlyList<ListingCategory> all, string culture, int? current)
        {
            var mains = all.Where(c => c.ParentId == null).OrderBy(c => c.DisplayOrder).ThenBy(c => c.Id).ToList();
            if (mains.Count == 0) return;
            model.MainCategoryLinks = true;
            model.Subcategories = new[] { new ListingLink(L["Listing_AllProducts"], _urls.GetProductsUrl(), current == null) }
                .Concat(mains.Select(c => new ListingLink(c.NameIn(culture), _urls.GetCategoryUrl(c.Slug), c.Id == current, c.PhotoUrl)))
                .ToList();
        }

        private Task<IReadOnlyList<ListingCategory>> CategoriesAsync() =>
            _catalogue.GetAsync<IReadOnlyList<ListingCategory>>("listing:categories", async () =>
            {
                var rows = await _unitOfWork.Categories.Query()
                    .AsNoTracking()
                    .Where(c => c.IsActive && !c.IsDeleted)
                    .Select(c => new
                    {
                        c.Id, c.ParentCategoryId, c.Slug, c.DisplayOrder, c.Name, c.Description, c.ImageUrl,
                        Texts = c.Translations.Select(t => new { t.CultureCode, t.Name, t.Description }).ToList(),
                    })
                    .ToListAsync();
                return rows.Select(r => new ListingCategory(r.Id, r.ParentCategoryId, r.Slug, r.DisplayOrder, r.Name, r.Description,
                        Texts(r.Texts.Select(t => (t.CultureCode, (string?)t.Name))),
                        Texts(r.Texts.Select(t => (t.CultureCode, t.Description))),
                        WebImages.Existing(_environment, r.ImageUrl)))
                    .ToList();
            });

        // One text per language: a blank one doesn't count, and the first of two for one language wins
        private static IReadOnlyDictionary<string, string> Texts(IEnumerable<(string Culture, string? Text)> texts)
        {
            var byCulture = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (culture, text) in texts)
                if (!string.IsNullOrWhiteSpace(text))
                    byCulture.TryAdd(culture, text);
            return byCulture;
        }

        private static HashSet<int> Descendants(IReadOnlyList<ListingCategory> all, int rootId)
        {
            var children = all.Where(c => c.ParentId.HasValue).ToLookup(c => c.ParentId!.Value, c => c.Id);
            var ids = new HashSet<int> { rootId };
            var queue = new Queue<int>(ids);
            while (queue.Count > 0)
                foreach (var child in children[queue.Dequeue()])
                    if (ids.Add(child))
                        queue.Enqueue(child);
            return ids;
        }

        private static string CategoryName(Category c, string culture) =>
            c.Translations?.FirstOrDefault(t => t.CultureCode == culture)?.Name
            ?? c.Translations?.FirstOrDefault(t => t.CultureCode == "pl-PL")?.Name
            ?? c.Name;
    }

    /// <summary>One active product as the listing filters, counts and sorts it (the sizes and colours of its active variants).</summary>
    public sealed record ListingProduct(int Id, int? CategoryId, decimal Price, decimal? BusinessPrice, int PackSize, DateTime CreatedAt,
        bool IsBusinessOnly, bool IsAvailableForBusiness, string Name, IReadOnlyDictionary<string, string> Names,
        IReadOnlySet<int> SizeIds, IReadOnlySet<int> ColorIds)
    {
        public string NameIn(string culture) => Names.TryGetValue(culture, out var name) ? name : Name;
    }

    /// <summary>One active category as the listing finds and names it.</summary>
    public sealed record ListingCategory(int Id, int? ParentId, string Slug, int DisplayOrder, string Name, string? Description,
        IReadOnlyDictionary<string, string> Names, IReadOnlyDictionary<string, string> Descriptions, string? PhotoUrl = null)
    {
        /// <summary>The language's name, then the Polish one, then the category's own.</summary>
        public string NameIn(string culture) =>
            Names.TryGetValue(culture, out var name) ? name : Names.TryGetValue("pl-PL", out var polish) ? polish : Name;

        public string? DescriptionIn(string culture) => Descriptions.TryGetValue(culture, out var text) ? text : Description;
    }
}

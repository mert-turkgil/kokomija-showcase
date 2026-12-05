using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace Kokomija.Services
{
    /// <summary>
    /// Builds the product page from one product and the shop's real data: the shopper's price (StorefrontPricing),
    /// the sibling packs with an honest per-piece comparison, the size × colour × stock matrix, delivery facts from
    /// the shipping rates, the coupons checkout will accept, the size guide when there is one, the reviews of the
    /// whole pack group, and products from the same category.
    /// </summary>
    public interface IProductPageService
    {
        Task<ProductPageViewModel> BuildAsync(Product product, string culture);
    }

    public class ProductPageService : IProductPageService
    {
        private const int RelatedCount = 4;

        // The newest reviews shown at first; ?reviews=all shows every one
        private const int ReviewsShown = 10;

        private readonly IUnitOfWork _unitOfWork;
        private readonly IStorefrontPricing _pricing;
        private readonly IPublicCouponService _coupons;
        private readonly IStorefrontNavigationService _navigation;
        private readonly ILocalizedUrlService _urls;
        private readonly ILocalizationService L;
        private readonly LinkGenerator _links;
        private readonly IHttpContextAccessor _http;
        private readonly IPhotoCatalog _photos;
        private readonly IProductCardService _cards;
        private readonly IPromotionPrices _promotions;

        public ProductPageService(
            IUnitOfWork unitOfWork,
            IStorefrontPricing pricing,
            IPublicCouponService coupons,
            IStorefrontNavigationService navigation,
            ILocalizedUrlService urls,
            ILocalizationService localization,
            LinkGenerator links,
            IHttpContextAccessor http,
            IPhotoCatalog photos,
            IProductCardService cards,
            IPromotionPrices promotions)
        {
            _cards = cards;
            _promotions = promotions;
            _unitOfWork = unitOfWork;
            _pricing = pricing;
            _coupons = coupons;
            _navigation = navigation;
            _urls = urls;
            L = localization;
            _links = links;
            _http = http;
            _photos = photos;
        }

        private HttpContext Http => _http.HttpContext!;
        private string Origin => $"{Http.Request.Scheme}://{Http.Request.Host}";

        public async Task<ProductPageViewModel> BuildAsync(Product product, string culture)
        {
            var translation = Translation(product, culture);
            var name = translation?.Name ?? product.Name;
            var description = translation?.Description ?? product.Description;
            var slug = translation?.Slug ?? product.Slug ?? product.Id.ToString(CultureInfo.InvariantCulture);

            var model = new ProductPageViewModel
            {
                Id = product.Id,
                Name = name,
                Description = description,
                MetaDescription = translation?.MetaDescription
                    ?? (description.Length > 160 ? description[..157].TrimEnd() + "…" : description),
                MetaKeywords = translation?.MetaKeywords,
                CanonicalUrl = Origin + _urls.GetProductUrl(slug),
                PackSize = Math.Max(1, product.PackSize),
                Ean = product.EanCode,
                IsAuthenticated = Http.User.Identity?.IsAuthenticated == true,
                LoginUrl = _urls.GetLoginUrl() + "?ReturnUrl=" + Uri.EscapeDataString(Http.Request.Path + Http.Request.QueryString)
            };

            if (product.Category != null)
            {
                model.CategoryName = product.Category.Translations?.FirstOrDefault(t => t.CultureCode.StartsWith(culture))?.Name
                    ?? product.Category.Name;
                model.CategoryUrl = _urls.GetCategoryUrl(product.Category.Slug);
            }

            // Photos on disk only, in their order; each may belong to one colour
            model.Images = product.Images
                .OrderByDescending(i => i.IsPrimary)
                .ThenBy(i => i.DisplayOrder)
                .Select(i => (Image: i, Url: ExistingImageUrl(i.ImageUrl)))
                .Where(x => x.Url != null)
                .Select((x, index) => new ProductPageImage(x.Url!,
                    string.IsNullOrWhiteSpace(x.Image.AltText) ? $"{name} ({index + 1})" : x.Image.AltText!,
                    x.Image.ColorId))
                .ToList();
            model.ShareImageUrl = Absolute(model.Images.FirstOrDefault()?.Url ?? "/img/brand/kokomija-logo.png");

            var price = await _pricing.PriceAsync(product);
            // What everyone is told (social cards, Google): a running promotion's price, never a code's or a business's
            var sale = await _promotions.SaleAsync(product.Id, product.CategoryId, product.Price);
            var prior = sale == null ? (decimal?)null : await _promotions.PriorAsync(product.Id, product.CategoryId, sale);
            model.PublicPrice = sale?.Price ?? product.Price;
            model.Price = price.Price;
            model.WasPrice = price.WasPrice;
            model.SalePercent = price.SalePercent;
            model.SaleEndsAt = price.SaleEndsAt;
            model.PricePerPiece = price.PricePerPiece;
            model.PriceKind = price.Kind;
            model.WelcomeCode = price.WelcomeCode;
            model.MinBusinessQuantity = price.Kind == ProductCardPriceKind.Business ? product.MinBusinessQuantity : 0;

            await AddPacksAsync(model, product, culture);
            var ldVariants = AddVariants(model, product);

            model.FreeShipping = await _navigation.GetFreeShippingOfferAsync();
            var rates = (await _unitOfWork.ShippingRates.FindAsync(r => r.IsActive)).OrderBy(r => r.BasePrice).ToList();
            model.CheapestShipping = rates.Where(r => r.CountryCode == null || r.CountryCode == "PL").Select(r => (decimal?)r.BasePrice).Min();
            model.ShippingRates = rates
                .Select(r => new ProductShippingRate(r.Name, r.BasePrice, r.FreeShippingThreshold, string.Equals(r.CountryCode, "PL", StringComparison.OrdinalIgnoreCase)))
                .ToList();

            model.SizeGuide = SizeGuide(product.SizeGuide);

            model.Coupons = (await _coupons.GetForProductAsync(product.Id, product.CategoryId))
                .Where(c => c.Code != model.WelcomeCode)   // already in the price
                .Take(3)
                .Select(CouponTicketText.FromCoupon)
                .ToList();

            if (model.IsAuthenticated)
            {
                var userId = Http.User.FindFirstValue(ClaimTypes.NameIdentifier);
                if (!string.IsNullOrEmpty(userId))
                {
                    var mine = product.ProductGroupId.HasValue
                        ? await _unitOfWork.ProductReviews.GetUserReviewForProductGroupAsync(userId, product.ProductGroupId.Value)
                        : await _unitOfWork.ProductReviews.GetUserReviewForProductAsync(userId, product.Id);
                    model.MyReviewStatus = mine?.Status;
                    model.MyReviewReason = mine?.RejectReason;
                }
                model.InWishlist = !string.IsNullOrEmpty(userId) && await _unitOfWork.Wishlists.ExistsAsync(userId, product.Id);
            }

            var (reviews, ratings) = await ReviewsAsync(product);
            model.Reviews = reviews.Select(ReviewView).ToList();
            model.ReviewCount = ratings.Count;
            model.AverageRating = ratings.Count == 0 ? 0 : Math.Round((decimal)ratings.Average(ShopStructuredData.Stars), 1, MidpointRounding.AwayFromZero);
            if (ratings.Count > reviews.Count)
                model.AllReviewsUrl = Http.Request.Path + "?reviews=all#reviews";
            model.RelatedProductIds = await RelatedAsync(product);
            await _cards.PrefetchAsync(model.RelatedProductIds);

            model.StructuredData = ShopStructuredData.Product(new ProductLdInput(
                name,
                description,
                model.CanonicalUrl,
                product.Id.ToString(CultureInfo.InvariantCulture),
                model.CategoryName,
                model.Images.Select(i => new ProductLdImage(Absolute(i.Url), i.ColorId)).ToList(),
                ldVariants,
                reviews.Select(r => new ProductLdReview(FirstName(r), r.Rating, r.CreatedAt, ReviewText.ToPlain(r.Comment))).ToList(),
                rates.Select(ShippingRateFact.From).ToList(),
                product.EanCode,
                ratings,
                sale == null ? null
                    : new ProductLdSale(sale.Percent, sale.EndsAt, PromotionRules.ShownPercent(prior!.Value, sale.Price).HasValue ? prior : null)));
            return model;
        }

        private static ProductTranslation? Translation(Product product, string culture) =>
            product.Translations?.FirstOrDefault(t => t.CultureCode.StartsWith(culture));

        // ---------- Packs: the same product in other pack sizes ----------
        private async Task AddPacksAsync(ProductPageViewModel model, Product product, string culture)
        {
            if (!product.ProductGroupId.HasValue)
                return;

            // The group's packs with their wording, in one query
            var businessMode = await _pricing.IsBusinessModeAsync();
            var siblings = (await _unitOfWork.Products.Query()
                    .AsNoTracking()
                    .Include(p => p.Translations)
                    .Where(p => p.ProductGroupId == product.ProductGroupId && p.IsActive)
                    .ToListAsync())
                .Where(p => businessMode || !p.IsBusinessOnly)
                .OrderBy(p => p.PackSize)
                .ToList();
            if (siblings.Count < 2)
                return;

            var options = new List<ProductPackOption>();
            foreach (var sibling in siblings)
            {
                var full = sibling.Id == product.Id ? product : sibling;
                var slug = Translation(full, culture)?.Slug ?? full.Slug ?? full.Id.ToString(CultureInfo.InvariantCulture);
                var price = await _pricing.PriceAsync(full);
                var packSize = Math.Max(1, sibling.PackSize);
                options.Add(new ProductPackOption(
                    string.Format(L["Card_PackPieces"], packSize),
                    _urls.GetProductUrl(slug), packSize, price.Price,
                    CheckoutPricing.PricePerPiece(price.Price, packSize), sibling.Id == product.Id, false));
            }

            // "Cheapest per piece" only when it really is cheaper than the others
            var perPiece = options.Select(o => o.PricePerPiece ?? o.Price).ToList();
            var lowest = perPiece.Min();
            if (lowest < perPiece.Max())
                options = options.Select(o => o with { IsCheapestPerPiece = (o.PricePerPiece ?? o.Price) == lowest }).ToList();

            model.Packs = options;
        }

        // ---------- Sizes × colours × stock ----------
        // Also gives each variant as the structured data needs it: its names, own barcode and the price checkout charges
        private List<ProductLdVariant> AddVariants(ProductPageViewModel model, Product product)
        {
            var variants = product.Variants.Where(v => v.IsActive).ToList();

            model.Sizes = variants
                .Where(v => v.Size != null)
                .Select(v => v.Size!)
                .DistinctBy(s => s.Id)
                .OrderBy(s => s.DisplayOrder)
                .Select(s => new ProductCardOption { Id = s.Id, Name = s.Name })
                .ToList();

            model.Colors = variants
                .Where(v => v.Color != null)
                .Select(v => v.Color!)
                .DistinctBy(c => c.Id)
                .OrderBy(c => c.DisplayOrder)
                .Select(c => SwatchColours.ToOption(c, L))
                .ToList();

            model.Variants = variants
                .Select(v => new ProductPageVariant(v.SizeId, v.ColorId, v.PackQuantityId, Math.Max(0, v.StockQuantity), v.SKU))
                .ToList();
            model.HasStock = model.Variants.Any(v => v.Stock > 0);

            var sizeNames = model.Sizes.ToDictionary(s => s.Id, s => s.Name);
            var colourNames = model.Colors.ToDictionary(c => c.Id, c => c.Name);
            return variants
                .Select(v => new ProductLdVariant(
                    v.SKU,
                    v.EanCode,
                    v.SizeId,
                    v.SizeId.HasValue ? sizeNames.GetValueOrDefault(v.SizeId.Value) : null,
                    v.ColorId,
                    v.ColorId.HasValue ? colourNames.GetValueOrDefault(v.ColorId.Value) : null,
                    v.Price > 0 ? v.Price : product.Price,
                    Math.Max(0, v.StockQuantity)))
                .ToList();
        }

        // ---------- Size guide ----------
        private ProductSizeGuideViewModel? SizeGuide(Entity.SizeGuide? guide)
        {
            if (guide is not { IsActive: true })
                return null;

            var model = new ProductSizeGuideViewModel
            {
                ChartImageUrl = ExistingImageUrl(guide.ChartImageUrl),
                Instructions = !string.IsNullOrEmpty(guide.MeasurementInstructionsKey)
                    ? L[guide.MeasurementInstructionsKey]
                    : guide.MeasurementInstructions,
                Table = ParseSizeTable(guide.SizeDataJson)
            };
            return model.ChartImageUrl == null && model.Table.Count == 0 && string.IsNullOrWhiteSpace(model.Instructions)
                ? null
                : model;
        }

        /// <summary>
        /// SizeDataJson as written by the admin: either rows (<c>[["Rozmiar","Talia"],["S","64–68"]]</c>) or objects
        /// (<c>[{"Rozmiar":"S","Talia":"64–68"}]</c>). Anything else gives no table.
        /// </summary>
        public static List<List<string>> ParseSizeTable(string? json)
        {
            var table = new List<List<string>>();
            if (string.IsNullOrWhiteSpace(json))
                return table;
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                    return table;

                var rows = doc.RootElement.EnumerateArray().ToList();
                if (rows.Count == 0)
                    return table;

                if (rows[0].ValueKind == JsonValueKind.Object)
                {
                    var headers = rows[0].EnumerateObject().Select(p => p.Name).ToList();
                    table.Add(headers);
                    table.AddRange(rows.Where(r => r.ValueKind == JsonValueKind.Object)
                        .Select(r => headers.Select(h => r.TryGetProperty(h, out var v) ? Cell(v) : string.Empty).ToList()));
                }
                else if (rows[0].ValueKind == JsonValueKind.Array)
                {
                    table.AddRange(rows.Where(r => r.ValueKind == JsonValueKind.Array)
                        .Select(r => r.EnumerateArray().Select(Cell).ToList()));
                }
            }
            catch (JsonException)
            {
                table.Clear();
            }
            return table.Count > 1 ? table : new List<List<string>>();

            static string Cell(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : value.ToString();
        }

        // ---------- Reviews (the whole pack group shares them) ----------
        // The newest ones with their authors (all of them with ?reviews=all), and every rating for the average and the count:
        // two queries, however many reviews there are
        private async Task<(List<ProductReview> Shown, List<decimal> Ratings)> ReviewsAsync(Product product)
        {
            var groupIds = product.ProductGroupId.HasValue
                ? await _unitOfWork.Products.Query()
                    .Where(p => p.ProductGroupId == product.ProductGroupId && p.IsActive)
                    .Select(p => p.Id)
                    .ToListAsync()
                : [];
            if (!groupIds.Contains(product.Id))
                groupIds.Add(product.Id);

            var published = _unitOfWork.ProductReviews.Query()
                .AsNoTracking()
                .Where(r => groupIds.Contains(r.ProductId) && r.IsVisible);
            var ratings = await published.Select(r => r.Rating).ToListAsync();
            var all = Http.Request.Query["reviews"] == "all";
            var shown = await published
                .Include(r => r.User)
                .OrderByDescending(r => r.CreatedAt)
                .Take(all ? int.MaxValue : ReviewsShown)
                .ToListAsync();
            return (shown, ratings);
        }

        private static string? FirstName(ProductReview r) => string.IsNullOrWhiteSpace(r.User?.FirstName) ? null : r.User.FirstName.Trim();

        private ProductReviewViewModel ReviewView(ProductReview r) => new()
        {
            Author = FirstName(r) ?? L["Review_Customer"],
            Rating = ShopStructuredData.Stars(r.Rating),
            Text = ReviewText.ToPlain(r.Comment),
            CreatedAt = r.CreatedAt,
            IsVerifiedPurchase = r.IsVerifiedPurchase,
            ShopReply = string.IsNullOrWhiteSpace(r.AdminReply) ? null : ReviewText.ToPlain(r.AdminReply)
        };

        // ---------- Related: the same category, other products (the packs are in the pack switcher) ----------
        private async Task<List<int>> RelatedAsync(Product product)
        {
            if (!product.CategoryId.HasValue)
                return new List<int>();

            // The newest four, chosen in SQL: it used to load the whole category
            var businessMode = await _pricing.IsBusinessModeAsync();
            var related = _unitOfWork.Products.Query()
                .Where(p => p.CategoryId == product.CategoryId && p.IsActive && p.Id != product.Id);
            if (product.ProductGroupId != null)
                related = related.Where(p => p.ProductGroupId == null || p.ProductGroupId != product.ProductGroupId);
            if (!businessMode)
                related = related.Where(p => !p.IsBusinessOnly);
            return await related
                .OrderByDescending(p => p.CreatedAt)
                .Take(RelatedCount)
                .Select(p => p.Id)
                .ToListAsync();
        }

        // A local photo is used only when its file exists; remote URLs are trusted as they are
        private string? ExistingImageUrl(string? url) => _photos.Existing(url);

        // An address search engines and social cards can open: local paths get the site's origin, full URLs stay
        private string Absolute(string url) =>
            url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                ? url
                : Origin + (url.StartsWith('/') ? url : "/" + url);
    }
}

using System.Globalization;
using System.Security.Claims;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace Kokomija.Services
{
    /// <summary>
    /// The product cards of one request. A page that shows a list of cards (listing, home, related products, wishlist, an article)
    /// asks for all of them first (<see cref="PrefetchAsync"/>): three queries whatever the number of cards, where each card used
    /// to ask for itself (three to four queries a card). The card view component then takes its model from here; a card nobody
    /// asked for in advance is loaded on its own, as before.
    /// </summary>
    public interface IProductCardService
    {
        Task PrefetchAsync(IEnumerable<int> productIds);

        /// <returns>null when the product doesn't exist.</returns>
        Task<ProductCardViewModel?> GetAsync(int productId);
    }

    public sealed class ProductCardService : IProductCardService
    {
        // Cards younger than this carry the "new" flag
        private const int NewForDays = 30;

        private readonly IUnitOfWork _unitOfWork;
        private readonly IStorefrontPricing _pricing;
        private readonly IPhotoCatalog _photos;
        private readonly ILocalizationService _localization;
        private readonly IHttpContextAccessor _http;
        private readonly IPromotionPrices _promotions;
        private readonly Dictionary<int, ProductCardViewModel?> _cards = new();
        private HashSet<int>? _wishlist;

        public ProductCardService(IUnitOfWork unitOfWork, IStorefrontPricing pricing, IPhotoCatalog photos,
            ILocalizationService localization, IHttpContextAccessor http, IPromotionPrices promotions)
        {
            _promotions = promotions;
            _unitOfWork = unitOfWork;
            _pricing = pricing;
            _photos = photos;
            _localization = localization;
            _http = http;
        }

        private ClaimsPrincipal? User => _http.HttpContext?.User;

        public async Task<ProductCardViewModel?> GetAsync(int productId)
        {
            if (!_cards.ContainsKey(productId))
                await PrefetchAsync([productId]);
            return _cards.GetValueOrDefault(productId);
        }

        public async Task PrefetchAsync(IEnumerable<int> productIds)
        {
            var ids = productIds.Distinct().Where(id => !_cards.ContainsKey(id)).ToList();
            if (ids.Count == 0)
                return;

            var products = await _unitOfWork.Products.Query()
                .AsNoTracking()
                .AsSplitQuery()
                .Where(p => ids.Contains(p.Id))
                .Include(p => p.Images)
                .Include(p => p.Translations)
                .ToListAsync();
            var variants = (await _unitOfWork.Repository<ProductVariant>().Query()
                    .AsNoTracking()
                    .Where(v => ids.Contains(v.ProductId) && v.IsActive)
                    .Include(v => v.Size)
                    .Include(v => v.Color)
                    .ToListAsync())
                .OrderBy(v => v.Size?.DisplayOrder ?? int.MaxValue)
                .ThenBy(v => v.Color?.DisplayOrder ?? int.MaxValue)
                .ToLookup(v => v.ProductId);
            var wishlist = await WishlistAsync();
            await _promotions.PrefetchPriorsAsync(products.Select(p => (p.Id, p.CategoryId, p.Price)));

            foreach (var id in ids)
                _cards[id] = null;
            foreach (var product in products)
                _cards[product.Id] = await BuildAsync(product, variants[product.Id].ToList(), wishlist);
        }

        private async Task<ProductCardViewModel> BuildAsync(Product product, List<ProductVariant> variants, HashSet<int> wishlist)
        {
            var culture = CultureInfo.CurrentCulture.TwoLetterISOLanguageName;
            var translation = product.Translations?.FirstOrDefault(t => t.CultureCode.StartsWith(culture));
            var name = translation?.Name ?? product.Name;

            // Photos in their display order; files that aren't on disk are skipped rather than requested
            var photos = product.Images
                .OrderByDescending(i => i.IsPrimary)
                .ThenBy(i => i.DisplayOrder)
                .Select(i => _photos.Existing(i.ImageUrl))
                .Where(url => url != null)
                .Distinct()
                .ToList();

            var model = new ProductCardViewModel
            {
                Id = product.Id,
                Name = name,
                Slug = translation?.Slug ?? product.Slug ?? product.Name.ToLowerInvariant().Replace(" ", "-"),
                ImageUrl = photos.ElementAtOrDefault(0),
                SecondImageUrl = photos.ElementAtOrDefault(1),
                ImageAlt = name,
                PackSize = Math.Max(1, product.PackSize),
                IsNew = (DateTime.UtcNow - product.CreatedAt).TotalDays <= NewForDays,
                TotalStock = variants.Sum(v => Math.Max(0, v.StockQuantity)),
                IsAuthenticated = User?.Identity?.IsAuthenticated == true
            };
            model.HasStock = model.TotalStock > 0;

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
                .Select(c => SwatchColours.ToOption(c, _localization))
                .ToList();

            model.Variants = variants
                .Select(v => new ProductCardVariant(v.SizeId, v.ColorId, v.PackQuantityId, Math.Max(0, v.StockQuantity)))
                .ToList();
            var buyable = model.Variants.Where(v => v.Stock > 0).ToList();
            if (buyable.Count == 1 && model.Sizes.Count <= 1 && model.Colors.Count <= 1)
                model.OnlyVariant = buyable[0];

            var price = await _pricing.PriceAsync(product);
            model.Price = price.Price;
            model.WasPrice = price.WasPrice;
            model.SalePercent = price.SalePercent;
            model.PricePerPiece = price.PricePerPiece;
            model.PriceKind = price.Kind;
            model.WelcomeCode = price.WelcomeCode;
            model.CouponPercent = price.CouponPercent;

            model.InWishlist = model.IsAuthenticated && wishlist.Contains(product.Id);
            return model;
        }

        // The signed-in shopper's wishlist, as product ids only, once per request
        private async Task<HashSet<int>> WishlistAsync()
        {
            if (_wishlist != null)
                return _wishlist;

            var userId = User?.Identity?.IsAuthenticated == true ? User.FindFirstValue(ClaimTypes.NameIdentifier) : null;
            _wishlist = string.IsNullOrEmpty(userId)
                ? []
                : (await _unitOfWork.Repository<Wishlist>().Query()
                    .Where(w => w.UserId == userId)
                    .Select(w => w.ProductId)
                    .ToListAsync())
                  .ToHashSet();
            return _wishlist;
        }
    }
}

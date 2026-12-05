using System.Security.Claims;
using Kokomija.Entity;
using Kokomija.Models.ViewModels;

namespace Kokomija.Services
{
    /// <summary>What one shopper pays for one item (one pack), and the honest notes that go with the price.</summary>
    /// <param name="WasPrice">Struck through beside the price. For a sale, the lowest price of the 30 days before it.</param>
    /// <param name="SalePercent">A sale's reduction from that lowest price; null when there is nothing to announce.</param>
    /// <param name="SaleEndsAt">The moment a running sale stops (UTC).</param>
    public record ShopperPrice(
        decimal Price,
        decimal? WasPrice,
        decimal? PricePerPiece,
        ProductCardPriceKind Kind,
        string? WelcomeCode,
        decimal? CouponPercent,
        int? SalePercent = null,
        DateTime? SaleEndsAt = null);

    /// <summary>
    /// The storefront's price rules in one place, shared by the product card and the product page: a running promotion's sale
    /// price (<see cref="PromotionRules"/>; codes don't add to it, so no code is advertised beside it), the business price for a
    /// verified business in business mode when it is lower, the welcome-code price for guests while that code really works at
    /// checkout, and the best public coupon otherwise. Scoped, so the per-shopper lookups run once per request.
    /// </summary>
    public interface IStorefrontPricing
    {
        Task<bool> IsBusinessModeAsync();
        Task<ShopperPrice> PriceAsync(Product product);
    }

    public class StorefrontPricing : IStorefrontPricing
    {
        /// <summary>The new-customer code advertised to guests on cards and product pages.</summary>
        public const string WelcomeCouponCode = "WELCOME10";

        private readonly IHttpContextAccessor _http;
        private readonly INIPValidationService _nip;
        private readonly IPublicCouponService _coupons;
        private readonly IPromotionPrices _promotions;
        private bool? _businessMode;

        public StorefrontPricing(IHttpContextAccessor http, INIPValidationService nip, IPublicCouponService coupons, IPromotionPrices promotions)
        {
            _http = http;
            _nip = nip;
            _coupons = coupons;
            _promotions = promotions;
        }

        private ClaimsPrincipal? User => _http.HttpContext?.User;

        public async Task<bool> IsBusinessModeAsync()
        {
            if (_businessMode.HasValue)
                return _businessMode.Value;

            var isActive = false;
            var userId = User?.Identity?.IsAuthenticated == true ? User.FindFirstValue(ClaimTypes.NameIdentifier) : null;
            if (!string.IsNullOrEmpty(userId))
            {
                var profile = await _nip.GetBusinessProfileAsync(userId);
                isActive = profile is { IsVerified: true, IsBusinessModeActive: true };
            }
            _businessMode = isActive;
            return isActive;
        }

        public async Task<ShopperPrice> PriceAsync(Product product)
        {
            var packSize = Math.Max(1, product.PackSize);
            decimal? PerPiece(decimal price) => packSize > 1 ? CheckoutPricing.PricePerPiece(price, packSize) : null;

            var isBusinessMode = await IsBusinessModeAsync();
            var sale = await _promotions.SaleAsync(product.Id, product.CategoryId, product.Price);
            var unit = CheckoutPricing.Unit(product.Price, product.BusinessPrice, product.IsAvailableForBusiness, isBusinessMode, sale?.Price);
            if (unit.OnSale && sale != null)
            {
                // The reduction is measured from the lowest price of the 30 days before the sale (Omnibus), never from a higher one
                var prior = await _promotions.PriorAsync(product.Id, product.CategoryId, sale);
                var shown = PromotionRules.ShownPercent(prior, sale.Price);
                return new ShopperPrice(sale.Price, shown.HasValue ? prior : null, PerPiece(sale.Price), ProductCardPriceKind.Sale, null, null,
                    shown, sale.EndsAt);
            }
            if (unit.Business)
            {
                var business = product.BusinessPrice!.Value;
                return new ShopperPrice(business, business < product.Price ? product.Price : null, PerPiece(business),
                    ProductCardPriceKind.Business, null, null);
            }

            var applicable = await _coupons.GetForProductAsync(product.Id, product.CategoryId);

            // Guests see the welcome discount, but only while checkout would accept the code
            var isGuest = User?.Identity?.IsAuthenticated != true;
            var welcome = isGuest && !isBusinessMode
                ? applicable.FirstOrDefault(c => c.Code == WelcomeCouponCode && c.DiscountType == "percentage" && c.DiscountValue > 0)
                : null;
            if (welcome != null)
            {
                var discounted = Math.Round(product.Price * (1 - welcome.DiscountValue / 100m), 2, MidpointRounding.AwayFromZero);
                return new ShopperPrice(discounted, product.Price, PerPiece(discounted), ProductCardPriceKind.WelcomeCode, welcome.Code, null);
            }

            var best = applicable
                .Select(c => c.DiscountType == "percentage"
                    ? c.DiscountValue
                    : product.Price > 0 ? c.DiscountValue / product.Price * 100m : 0m)
                .DefaultIfEmpty(0m)
                .Max();
            return new ShopperPrice(product.Price, null, PerPiece(product.Price), ProductCardPriceKind.Regular, null,
                best >= 1 ? Math.Round(best, 0, MidpointRounding.AwayFromZero) : null);
        }
    }
}

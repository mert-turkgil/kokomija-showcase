using Kokomija.Data.Abstract;
using Kokomija.Entity;

namespace Kokomija.Services
{
    /// <summary>
    /// The coupons a shopper may be shown: active, inside their dates, not used up, open to everyone (no
    /// per-user, birthday or VIP coupons) and with a Stripe promotion code, because checkout applies only codes
    /// that have one. The assistant, the product page, the product card and the cart show these and nothing else,
    /// so the shop never advertises a code that checkout would quietly ignore. Loaded once per request.
    /// </summary>
    public interface IPublicCouponService
    {
        Task<IReadOnlyList<Coupon>> GetPublicCouponsAsync();

        /// <summary>Public coupons that apply to this product: general ones plus its own and its category's.</summary>
        Task<IReadOnlyList<Coupon>> GetForProductAsync(int productId, int? categoryId);
    }

    public class PublicCouponService : IPublicCouponService
    {
        private static readonly string[] PersonalTypes = { "birthday", "vip" };

        private readonly IUnitOfWork _unitOfWork;
        private IReadOnlyList<Coupon>? _coupons;

        public PublicCouponService(IUnitOfWork unitOfWork)
        {
            _unitOfWork = unitOfWork;
        }

        public async Task<IReadOnlyList<Coupon>> GetPublicCouponsAsync()
        {
            if (_coupons != null)
                return _coupons;

            var now = DateTime.UtcNow;
            _coupons = (await _unitOfWork.Coupons.GetActiveCouponsAsync())
                .Where(c => c.UserId == null
                    && !PersonalTypes.Contains(c.CouponType)
                    && string.IsNullOrEmpty(c.VipTierRequired)
                    && !c.IsFullyUsed
                    && (!c.ValidUntil.HasValue || c.ValidUntil.Value >= now)
                    && !string.IsNullOrEmpty(c.StripePromotionCodeId))
                .OrderByDescending(c => c.DiscountType == "percentage" ? c.DiscountValue : 0m)
                .ThenByDescending(c => c.DiscountValue)
                .ToList();
            return _coupons;
        }

        public async Task<IReadOnlyList<Coupon>> GetForProductAsync(int productId, int? categoryId) =>
            (await GetPublicCouponsAsync())
                .Where(c => (c.ProductId == null && c.CategoryId == null)
                    || c.ProductId == productId
                    || (categoryId.HasValue && c.CategoryId == categoryId))
                .ToList();
    }
}

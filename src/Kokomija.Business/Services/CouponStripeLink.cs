using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Microsoft.Extensions.Logging;

namespace Kokomija.Services
{
    /// <summary>What Stripe says about a coupon.</summary>
    public enum StripeCouponState
    {
        Valid,

        /// <summary>Stripe has it, but it can no longer be used.</summary>
        Ended,

        /// <summary>Stripe doesn't know it, for example after a change of Stripe account.</summary>
        Missing,

        /// <summary>Stripe didn't answer. Says nothing about the coupon.</summary>
        Unreachable
    }

    /// <summary>
    /// Links a shop coupon to Stripe. Checkout applies only coupons with a Stripe promotion code, so one without a link
    /// can't be used or shown. A coupon is never removed for lacking one: it holds the coupon's usage history.
    /// </summary>
    public interface ICouponStripeLink
    {
        /// <summary>Links one coupon. False when Stripe refused; the coupon stays as it was, and the reason is logged.</summary>
        Task<bool> LinkAsync(Coupon coupon);

        /// <summary>Links every usable coupon that has no link yet. Runs after each start.</summary>
        Task LinkUnlinkedAsync();

        /// <summary>
        /// Asks Stripe about every linked coupon, drops links it doesn't know and links those coupons again: what a change of
        /// Stripe account or from test to live needs. Makes two or three Stripe calls per coupon, so it's a Root action.
        /// </summary>
        Task CheckAllAsync();
    }

    public class CouponStripeLink : ICouponStripeLink
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly IStripeService _stripe;
        private readonly ILogger<CouponStripeLink> _logger;

        public CouponStripeLink(IUnitOfWork unitOfWork, IStripeService stripe, ILogger<CouponStripeLink> logger)
        {
            _unitOfWork = unitOfWork;
            _stripe = stripe;
            _logger = logger;
        }

        public async Task<bool> LinkAsync(Coupon coupon)
        {
            try
            {
                var (stripeCoupon, promoCode) = await _stripe.SyncCouponToStripeAsync(coupon);
                coupon.StripeCouponId = stripeCoupon.Id;
                coupon.StripePromotionCodeId = promoCode.Id;
                if (!coupon.IsActive && promoCode.Active)
                    await _stripe.UpdateStripePromotionCodeAsync(promoCode.Id, false);
                await _unitOfWork.SaveChangesAsync();
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Coupon {Code} could not be linked to Stripe", coupon.Code);
                await _unitOfWork.SaveChangesAsync();
                return false;
            }
        }

        public async Task CheckAllAsync()
        {
            var linked = await _unitOfWork.Coupons.FindAsync(c => c.StripeCouponId != null && c.StripeCouponId != "");
            foreach (var coupon in linked)
            {
                // Unreachable says nothing about the coupon, so it keeps its link
                if (await _stripe.GetCouponStateAsync(coupon.StripeCouponId) != StripeCouponState.Missing) continue;
                coupon.StripeCouponId = null;
                coupon.StripePromotionCodeId = null;
            }

            await _unitOfWork.SaveChangesAsync();
            await LinkUnlinkedAsync();
        }

        public async Task LinkUnlinkedAsync()
        {
            var now = DateTime.UtcNow;
            var coupons = await _unitOfWork.Coupons.FindAsync(c =>
                c.IsActive
                && (c.StripePromotionCodeId == null || c.StripePromotionCodeId == "")
                && (c.ValidUntil == null || c.ValidUntil > now)
                && (c.UsageLimit == null || c.UsageCount < c.UsageLimit));

            var linked = 0;
            var failed = 0;
            foreach (var coupon in coupons)
            {
                if (await LinkAsync(coupon)) linked++;
                else failed++;
            }

            if (linked + failed > 0)
                _logger.LogInformation("Coupons linked to Stripe: {Linked}, failed: {Failed}", linked, failed);
        }
    }
}

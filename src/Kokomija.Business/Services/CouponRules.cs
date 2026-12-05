using Kokomija.Entity;

namespace Kokomija.Services
{
    /// <summary>
    /// What a coupon takes off, the one rule for the cart page and the payment: a percentage of the goods after the VIP
    /// discount (or a fixed amount), never above the coupon's cap and never above the goods themselves. Delivery is
    /// not discounted, and neither is anything on sale (a Promocja): the goods counted here are the ones at their full price.
    /// </summary>
    public static class CouponRules
    {
        public static decimal Discount(string discountType, decimal discountValue, decimal? cap, decimal goodsAfterVip)
        {
            var amount = discountType == "percentage"
                ? Math.Round(goodsAfterVip * (discountValue / 100m), 2, MidpointRounding.AwayFromZero)
                : discountValue;

            if (cap is > 0 && amount > cap.Value) amount = cap.Value;
            return Math.Min(amount, goodsAfterVip);
        }

        public static decimal Discount(Coupon coupon, decimal goodsAfterVip) =>
            Discount(coupon.DiscountType, coupon.DiscountValue, coupon.MaximumDiscountAmount, goodsAfterVip);

        /// <summary>
        /// Stripe applies the promotion code on its own only when nothing else is in play: it knows no cap, and a
        /// session takes one discount, so a capped coupon, one on top of VIP, or one beside items on sale (which Stripe's code
        /// would discount too) goes through a one-off amount instead.
        /// </summary>
        public static bool NeedsOneOffAmount(Coupon coupon, decimal goodsAfterVip, bool vipDiscountAlso, bool saleItemsAlso = false) =>
            vipDiscountAlso || saleItemsAlso
            || (coupon.DiscountType == "percentage" && coupon.MaximumDiscountAmount is > 0
                && Math.Round(goodsAfterVip * (coupon.DiscountValue / 100m), 2, MidpointRounding.AwayFromZero) > coupon.MaximumDiscountAmount.Value);
    }
}

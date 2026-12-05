namespace Kokomija.Services
{
    /// <summary>
    /// What a delivery option costs for an order. One rule for the cart page and the Stripe checkout:
    /// delivery is free when the goods reach the rate's own free-delivery threshold, and costs the rate otherwise.
    /// VIP tiers give their 2–12 % discount, not free delivery (owner's decision, 2026-11-03).
    /// The order value is the goods after the VIP discount and before a coupon (Stripe applies the promotion code
    /// after the shipping options are chosen), so the cart compares the same number the checkout does.
    /// </summary>
    public static class ShippingPolicy
    {
        /// <summary>Used only when no shipping rate is configured in the database.</summary>
        public const decimal FallbackThreshold = 100m;
        public const decimal FallbackStandard = 15m;
        public const decimal FallbackExpress = 29.99m;

        public static bool IsFree(decimal? freeThreshold, decimal orderValue) =>
            freeThreshold.HasValue && orderValue >= freeThreshold.Value;

        public static decimal Cost(decimal rate, decimal? freeThreshold, decimal orderValue) =>
            IsFree(freeThreshold, orderValue) ? 0m : Math.Max(0m, rate);

        /// <summary>How much more to add for free delivery; 0 when it is already free or no threshold exists.</summary>
        public static decimal RemainingForFree(decimal? freeThreshold, decimal orderValue) =>
            freeThreshold.HasValue && orderValue < freeThreshold.Value ? freeThreshold.Value - orderValue : 0m;
    }
}

namespace Kokomija.Services
{
    /// <summary>
    /// The price rules shared by the cart and the Stripe checkout, in one place so both always agree (and so
    /// they can be tested): which list price applies (regular, sale or business), the VIP discount, and the price per piece of a pack.
    /// </summary>
    public static class CheckoutPricing
    {
        public static bool UsesBusinessPrice(decimal? businessPrice, bool availableForBusiness, bool businessMode) =>
            businessMode && availableForBusiness && businessPrice.HasValue;

        /// <summary>
        /// What one unit costs this shopper: the variant's regular price, a running promotion's sale price
        /// (<see cref="PromotionRules"/>) or, for a verified business in business mode, its business price, whichever is lowest.
        /// <see cref="ShopperUnit.OnSale"/> means the sale price is the one charged: a coupon code then leaves the line alone.
        /// </summary>
        public static ShopperUnit Unit(decimal variantPrice, decimal? businessPrice, bool availableForBusiness, bool businessMode, decimal? salePrice)
        {
            var business = UsesBusinessPrice(businessPrice, availableForBusiness, businessMode) ? businessPrice : null;
            if (salePrice is decimal sale && sale < variantPrice && (business == null || sale < business.Value))
                return new ShopperUnit(sale, OnSale: true, Business: false);
            return business is decimal price ? new ShopperUnit(price, OnSale: false, Business: true) : new ShopperUnit(variantPrice, false, false);
        }

        /// <summary>Price after the VIP tier's percentage discount (not rounded: round when converting to grosze).</summary>
        public static decimal WithVipDiscount(decimal price, decimal vipDiscountPercentage) =>
            vipDiscountPercentage > 0 ? price * (1 - vipDiscountPercentage / 100m) : price;

        /// <summary>Price per piece of a pack (a 6-pack at 59.70 is 9.95 per piece).</summary>
        public static decimal PricePerPiece(decimal packPrice, int packSize) =>
            packSize > 1 ? Math.Round(packPrice / packSize, 2, MidpointRounding.AwayFromZero) : packPrice;
    }

    /// <summary>One unit's price for a shopper, and where it comes from.</summary>
    public readonly record struct ShopperUnit(decimal Price, bool OnSale, bool Business);
}

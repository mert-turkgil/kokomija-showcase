namespace Kokomija.Models.ViewModels.Account
{
    /// <summary>
    /// The brand panel beside the sign-in and sign-up forms. Every line is a fact read from the shop's data:
    /// the free-delivery threshold from the shipping rates, the pack sizes on sale, and the VIP coupon ladder.
    /// </summary>
    public class AuthBrandViewModel
    {
        /// <summary>Free standard delivery from this order value; null when no rate offers it.</summary>
        public decimal? FreeShippingFrom { get; set; }

        /// <summary>Pack sizes on sale (above one piece), smallest first.</summary>
        public IReadOnlyList<int> PackSizes { get; set; } = Array.Empty<int>();

        public decimal VipMinDiscount { get; set; }
        public decimal VipMaxDiscount { get; set; }
    }
}

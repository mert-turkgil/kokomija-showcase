using Kokomija.Entity;

namespace Kokomija.Services
{
    /// <summary>
    /// Where and how fast the shop ships, in one place: checkout and Stripe offer these countries, and the structured data
    /// tells Google the same (ShopStructuredData). A new country goes here, and in Stripe's shipping rates.
    /// </summary>
    public static class ShippingFacts
    {
        /// <summary>The countries a parcel can go to (ISO 3166-1 alpha-2): Poland first, then the EU neighbours served.</summary>
        public static readonly IReadOnlyList<string> Countries = new[] { "PL", "DE", "FR", "IT", "ES", "NL", "BE", "AT" };

        /// <summary>Business days between payment and handing the parcel to the carrier (the owner's answer, 2026-11-17).</summary>
        public const int HandlingDaysMin = 1;
        public const int HandlingDaysMax = 2;
    }

    /// <summary>
    /// One active shipping rate as the storefront and the structured data need it. <see cref="Country"/> null means every
    /// country in <see cref="ShippingFacts.Countries"/>.
    /// </summary>
    public record ShippingRateFact(string Name, string? Country, decimal Price, decimal? FreeFrom, int MinDays, int MaxDays)
    {
        public static ShippingRateFact From(ShippingRate rate) => new(
            rate.Name,
            string.IsNullOrWhiteSpace(rate.CountryCode) ? null : rate.CountryCode.Trim().ToUpperInvariant(),
            rate.BasePrice,
            rate.FreeShippingThreshold,
            Math.Max(0, rate.MinDeliveryDays),
            Math.Max(Math.Max(0, rate.MinDeliveryDays), rate.MaxDeliveryDays));

        /// <summary>The countries this rate reaches.</summary>
        public IEnumerable<string> Countries => Country == null
            ? ShippingFacts.Countries
            : ShippingFacts.Countries.Contains(Country) ? new[] { Country } : Array.Empty<string>();

        /// <summary>What delivery costs for goods worth <paramref name="goods"/>: free from the rate's threshold (ShippingPolicy's rule).</summary>
        public decimal CostFor(decimal goods) => ShippingPolicy.IsFree(FreeFrom, goods) ? 0m : Math.Max(0m, Price);
    }
}

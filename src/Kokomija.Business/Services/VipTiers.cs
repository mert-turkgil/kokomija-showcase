namespace Kokomija.Services
{
    /// <summary>VIP tier thresholds (lifetime spend in PLN) and the discount each tier gives.</summary>
    public static class VipTiers
    {
        public const string None = "None";

        /// <summary>
        /// The tiers from the top down with the lifetime spend each starts at and its discount. Bronze starts
        /// with the first purchase (any spend above zero). The shop assistant explains the programme from this list.
        /// </summary>
        public static readonly IReadOnlyList<(string Tier, decimal From, decimal Discount)> Ladder = new[]
        {
            ("Platinum", 5000m, 12m),
            ("Gold", 1500m, 8m),
            ("Silver", 500m, 5m),
            ("Bronze", 0m, 2m)
        };

        public static string ForTotalSpent(decimal totalSpent) =>
            totalSpent <= 0 ? None : Ladder.First(t => totalSpent >= t.From).Tier;

        public static decimal DiscountPercentage(string? tier) =>
            Ladder.FirstOrDefault(t => t.Tier == tier).Discount;
    }
}

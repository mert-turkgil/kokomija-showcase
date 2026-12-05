using System.Collections.Concurrent;

namespace Kokomija.Services
{
    /// <summary>
    /// The running and planned promotions as shop pages price with them, kept in memory with the catalogue
    /// (<see cref="ICatalogueCache"/>: a saved promotion, product or category reads them again). Each moment is judged by the
    /// clock, so a promotion starts and ends on time without anyone saving anything. The rules are <see cref="PromotionRules"/>.
    /// </summary>
    public interface IPromotionPrices
    {
        Task<PromotionSet> SetAsync();

        /// <summary>The product's sale at this moment, or null.</summary>
        Task<Sale?> SaleAsync(int productId, int? categoryId, decimal regular);

        /// <summary>The lowest price of the 30 days before the sale started (what a reduction is measured from).</summary>
        Task<decimal> PriorAsync(int productId, int? categoryId, Sale sale);

        /// <summary>Reads the lowest prices of a whole list of products together (cards on a page, cart lines).</summary>
        Task PrefetchPriorsAsync(IEnumerable<(int ProductId, int? CategoryId, decimal Regular)> products);
    }

    public sealed class PromotionPrices : IPromotionPrices
    {
        private readonly ICatalogueCache _catalogue;
        private readonly IPromotionReader _reader;
        private PromotionSet? _set;

        public PromotionPrices(ICatalogueCache catalogue, IPromotionReader reader)
        {
            _catalogue = catalogue;
            _reader = reader;
        }

        public async Task<PromotionSet> SetAsync() =>
            _set ??= await _catalogue.GetAsync("promotions", () => _reader.CurrentAsync(DateTime.UtcNow));

        public async Task<Sale?> SaleAsync(int productId, int? categoryId, decimal regular) =>
            (await SetAsync()).SaleFor(productId, categoryId, regular, DateTime.UtcNow);

        public async Task<decimal> PriorAsync(int productId, int? categoryId, Sale sale)
        {
            var known = await KnownAsync();
            if (known.TryGetValue((sale.PromotionId, productId), out var prior)) return prior;
            await ReadAsync(known, new[] { new PriorRequest(productId, categoryId, sale.Regular, sale) });
            return known.TryGetValue((sale.PromotionId, productId), out prior) ? prior : sale.Regular;
        }

        public async Task PrefetchPriorsAsync(IEnumerable<(int ProductId, int? CategoryId, decimal Regular)> products)
        {
            var set = await SetAsync();
            if (set.All.Count == 0) return;
            var known = await KnownAsync();
            var now = DateTime.UtcNow;
            var wanted = products
                .Select(p => (p.ProductId, p.CategoryId, p.Regular, Sale: set.SaleFor(p.ProductId, p.CategoryId, p.Regular, now)))
                .Where(p => p.Sale != null && !known.ContainsKey((p.Sale.PromotionId, p.ProductId)))
                .DistinctBy(p => p.ProductId)
                .Select(p => new PriorRequest(p.ProductId, p.CategoryId, p.Regular, p.Sale!))
                .ToList();
            if (wanted.Count > 0) await ReadAsync(known, wanted);
        }

        // A sale's lowest earlier price never changes once the sale has started (its 30 days are past), so it is kept until the
        // catalogue changes
        private Task<ConcurrentDictionary<(int PromotionId, int ProductId), decimal>> KnownAsync() =>
            _catalogue.GetAsync("promotion-priors", () => Task.FromResult(new ConcurrentDictionary<(int PromotionId, int ProductId), decimal>()));

        private async Task ReadAsync(ConcurrentDictionary<(int PromotionId, int ProductId), decimal> known, IReadOnlyCollection<PriorRequest> wanted)
        {
            var priors = await _reader.PriorPricesAsync(wanted);
            foreach (var request in wanted)
                if (priors.TryGetValue(request.ProductId, out var prior))
                    known[(request.Sale.PromotionId, request.ProductId)] = prior;
        }
    }
}

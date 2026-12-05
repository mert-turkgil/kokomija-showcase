using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Microsoft.EntityFrameworkCore;

namespace Kokomija.Services
{
    public enum PromotionState { Planned, Running, Ended }

    /// <summary>
    /// One promotion as the shop prices with it: what it covers is already resolved to product ids, or to a category with all its
    /// subcategories.
    /// </summary>
    public sealed record PromotionTerms(int Id, string Name, int Percent, DateTime StartsAt, DateTime EndsAt, PromotionScope Scope,
        IReadOnlySet<int> ProductIds, IReadOnlySet<int> CategoryIds)
    {
        public bool Covers(int productId, int? categoryId) => Scope switch
        {
            PromotionScope.Shop => true,
            PromotionScope.Category => categoryId.HasValue && CategoryIds.Contains(categoryId.Value),
            _ => ProductIds.Contains(productId),
        };

        public bool RunsAt(DateTime utc) => StartsAt <= utc && utc < EndsAt;
    }

    /// <summary>A product's sale at one moment: its price, the regular price it comes from, and the promotion behind it.</summary>
    public sealed record Sale(decimal Price, decimal Regular, int Percent, DateTime StartsAt, DateTime EndsAt, int PromotionId);

    /// <summary>A change of a product's regular price (ProductPriceHistory).</summary>
    public sealed record PriceChange(DateTime At, decimal OldPrice, decimal NewPrice);

    /// <summary>An earlier sale on a product, for its lowest price of the last 30 days.</summary>
    public sealed record PastSale(DateTime StartsAt, DateTime EndsAt, int Percent);

    /// <summary>
    /// The rules of a Promocja, in one place for the card, the product page, the listing, the cart, checkout, Google's data and
    /// wishlist alerts:
    /// <list type="bullet">
    /// <item>the sale price is the regular price less the percent, rounded to the grosz; the shop's prices themselves never change,
    /// so the price is the regular one again the moment a promotion ends;</item>
    /// <item>sales never add up: of the promotions covering a product, the biggest percent counts;</item>
    /// <item>the reduction shown (the struck price and "−20 %") is measured from the lowest price of the 30 days before the sale
    /// started, as the Polish price act (art. 4(2), the EU's Omnibus rule) asks; when the sale price isn't below it, nothing is
    /// announced as a reduction;</item>
    /// <item>VIP discounts still apply on top; coupon codes leave sale items alone (<see cref="CouponRules"/>); a business pays the
    /// lower of its business price and the sale price (<see cref="CheckoutPricing.Unit"/>).</item>
    /// </list>
    /// </summary>
    public static class PromotionRules
    {
        public const int MinPercent = 1;
        public const int MaxPercent = 90;

        /// <summary>The ready values on the form.</summary>
        public static readonly IReadOnlyList<int> QuickPercents = new[] { 10, 20, 30, 50 };

        /// <summary>The longest a promotion may run: a lasting price is a new price, set on the product.</summary>
        public const int LongestDays = 92;

        /// <summary>The window of the "lowest price before the reduction".</summary>
        public static readonly TimeSpan PriorWindow = TimeSpan.FromDays(30);

        public static decimal Apply(decimal regular, int percent) =>
            Math.Round(regular * (100 - Math.Clamp(percent, 0, 100)) / 100m, 2, MidpointRounding.AwayFromZero);

        public static PromotionState State(DateTime startsAt, DateTime endsAt, DateTime utcNow) =>
            utcNow < startsAt ? PromotionState.Planned : utcNow < endsAt ? PromotionState.Running : PromotionState.Ended;

        /// <summary>Of the promotions running at this moment that cover the product, the one that counts: the biggest percent.</summary>
        public static PromotionTerms? Best(IEnumerable<PromotionTerms> promotions, int productId, int? categoryId, DateTime utcNow) =>
            promotions
                .Where(p => p.RunsAt(utcNow) && p.Covers(productId, categoryId))
                .OrderByDescending(p => p.Percent).ThenBy(p => p.EndsAt).ThenBy(p => p.Id)
                .FirstOrDefault();

        /// <summary>
        /// The lowest price of the 30 days before a sale started: the regular price at the window's start, every change of it in
        /// the window, and the price under every earlier sale while it ran in the window. A product younger than 30 days has only
        /// the prices it has had.
        /// </summary>
        public static decimal PriorPrice(DateTime saleStart, decimal currentRegular, IEnumerable<PriceChange> changes, IEnumerable<PastSale> earlier)
        {
            var from = saleStart - PriorWindow;
            var history = changes.OrderBy(c => c.At).ToList();

            decimal RegularAt(DateTime at)
            {
                var last = history.LastOrDefault(c => c.At <= at);
                if (last != null) return last.NewPrice;
                return history.Count > 0 ? history[0].OldPrice : currentRegular;
            }

            var prices = new List<decimal> { RegularAt(from) };
            prices.AddRange(history.Where(c => c.At >= from && c.At < saleStart).Select(c => c.NewPrice));
            foreach (var sale in earlier)
            {
                var start = sale.StartsAt > from ? sale.StartsAt : from;
                var end = sale.EndsAt < saleStart ? sale.EndsAt : saleStart;
                if (start >= end) continue;
                prices.Add(Apply(RegularAt(start), sale.Percent));
                prices.AddRange(history.Where(c => c.At >= start && c.At < end).Select(c => Apply(c.NewPrice, sale.Percent)));
            }
            return prices.Where(p => p > 0).DefaultIfEmpty(currentRegular).Min();
        }

        /// <summary>
        /// The reduction shoppers are shown, measured from the lowest price before the sale; null when the sale price isn't at
        /// least a whole percent below it, and then the price is shown as a plain price.
        /// </summary>
        public static int? ShownPercent(decimal prior, decimal price)
        {
            if (prior <= 0 || price >= prior) return null;
            var percent = (int)Math.Round((prior - price) / prior * 100m, MidpointRounding.AwayFromZero);
            return percent >= 1 ? percent : null;
        }

        /// <summary>The days staff chose, as the moments the sale starts and stops (midnight in Poland, stored as UTC).</summary>
        public static (DateTime StartsAt, DateTime EndsAt) Period(DateOnly firstDay, DateOnly lastDay) =>
            (TimeZoneInfo.ConvertTimeToUtc(firstDay.ToDateTime(TimeOnly.MinValue), ShopClock.Zone),
             TimeZoneInfo.ConvertTimeToUtc(lastDay.AddDays(1).ToDateTime(TimeOnly.MinValue), ShopClock.Zone));

        /// <summary>The last day a sale runs, in Polish time (it stops at the midnight after it).</summary>
        public static DateOnly LastDay(DateTime endsAtUtc) =>
            DateOnly.FromDateTime(ShopClock.ToShopTime(endsAtUtc).AddTicks(-1));
    }

    /// <summary>The promotions that run now or will, as the shop prices with them. Read once and kept (the shop's catalogue cache).</summary>
    public sealed class PromotionSet
    {
        public static readonly PromotionSet Empty = new(Array.Empty<PromotionTerms>());

        public PromotionSet(IReadOnlyList<PromotionTerms> all) => All = all;

        public IReadOnlyList<PromotionTerms> All { get; }

        public Sale? SaleFor(int productId, int? categoryId, decimal regular, DateTime utcNow)
        {
            if (All.Count == 0 || regular <= 0) return null;
            var best = PromotionRules.Best(All, productId, categoryId, utcNow);
            return best == null ? null
                : new Sale(PromotionRules.Apply(regular, best.Percent), regular, best.Percent, best.StartsAt, best.EndsAt, best.Id);
        }

        /// <summary>The price everyone pays at this moment: the sale price while a promotion covers the product, else the regular one.</summary>
        public decimal PriceFor(int productId, int? categoryId, decimal regular, DateTime utcNow) =>
            SaleFor(productId, categoryId, regular, utcNow)?.Price ?? regular;
    }

    /// <summary>A product on sale whose lowest price before the reduction is wanted.</summary>
    public sealed record PriorRequest(int ProductId, int? CategoryId, decimal Regular, Sale Sale);

    /// <summary>Reads promotions from the database. The shop keeps what it reads (PromotionPrices in the web layer).</summary>
    public interface IPromotionReader
    {
        /// <summary>The promotions that haven't ended.</summary>
        Task<PromotionSet> CurrentAsync(DateTime utcNow);

        /// <summary>Each sale's lowest price of the 30 days before it, by product id: two queries however many there are.</summary>
        Task<IReadOnlyDictionary<int, decimal>> PriorPricesAsync(IReadOnlyCollection<PriorRequest> sales);
    }

    public class PromotionReader : IPromotionReader
    {
        private readonly IUnitOfWork _unitOfWork;

        public PromotionReader(IUnitOfWork unitOfWork) => _unitOfWork = unitOfWork;

        public async Task<PromotionSet> CurrentAsync(DateTime utcNow)
        {
            var rows = await ReadAsync(p => p.EndsAt > utcNow);
            return rows.Count == 0 ? PromotionSet.Empty : new PromotionSet(rows);
        }

        public async Task<IReadOnlyDictionary<int, decimal>> PriorPricesAsync(IReadOnlyCollection<PriorRequest> sales)
        {
            var result = new Dictionary<int, decimal>();
            if (sales.Count == 0) return result;

            var ids = sales.Select(s => s.ProductId).Distinct().ToList();
            var latestStart = sales.Max(s => s.Sale.StartsAt);
            var earliest = sales.Min(s => s.Sale.StartsAt) - PromotionRules.PriorWindow;

            var history = (await _unitOfWork.Repository<ProductPriceHistory>().Query().AsNoTracking()
                    .Where(h => ids.Contains(h.ProductId) && h.ChangedAt < latestStart)
                    .Select(h => new { h.ProductId, h.ChangedAt, h.OldPrice, h.NewPrice })
                    .ToListAsync())
                .ToLookup(h => h.ProductId, h => new PriceChange(h.ChangedAt, h.OldPrice, h.NewPrice));
            var earlier = await ReadAsync(p => p.StartsAt < latestStart && p.EndsAt > earliest);

            foreach (var request in sales)
            {
                var past = earlier
                    .Where(p => p.Id != request.Sale.PromotionId && p.Covers(request.ProductId, request.CategoryId))
                    .Select(p => new PastSale(p.StartsAt, p.EndsAt, p.Percent));
                result[request.ProductId] = PromotionRules.PriorPrice(request.Sale.StartsAt, request.Regular, history[request.ProductId], past);
            }
            return result;
        }

        private async Task<List<PromotionTerms>> ReadAsync(System.Linq.Expressions.Expression<Func<Promotion, bool>> which)
        {
            var rows = await _unitOfWork.Repository<Promotion>().Query().AsNoTracking()
                .Where(which)
                .Select(p => new
                {
                    p.Id, p.Name, p.Percent, p.StartsAt, p.EndsAt, p.Scope, p.CategoryId,
                    Products = p.Products.Select(x => x.ProductId).ToList()
                })
                .ToListAsync();
            if (rows.Count == 0) return new List<PromotionTerms>();

            // A category counts with everything under it
            var children = rows.Any(r => r.Scope == PromotionScope.Category)
                ? (await _unitOfWork.Repository<Category>().Query().AsNoTracking()
                        .Select(c => new { c.Id, c.ParentCategoryId })
                        .ToListAsync())
                    .Where(c => c.ParentCategoryId.HasValue)
                    .ToLookup(c => c.ParentCategoryId!.Value, c => c.Id)
                : null;

            return rows.Select(r => new PromotionTerms(r.Id, r.Name, r.Percent, r.StartsAt, r.EndsAt, r.Scope,
                    r.Products.ToHashSet(),
                    r.Scope == PromotionScope.Category && r.CategoryId is int root && children != null ? Branch(root, children) : new HashSet<int>()))
                .ToList();
        }

        private static HashSet<int> Branch(int root, ILookup<int, int> children)
        {
            var found = new HashSet<int> { root };
            var waiting = new Queue<int>(found);
            while (waiting.Count > 0)
                foreach (var child in children[waiting.Dequeue()])
                    if (found.Add(child)) waiting.Enqueue(child);
            return found;
        }
    }
}

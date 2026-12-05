using Kokomija.Entity;

namespace Kokomija.Services
{
    /// <summary>What a period's orders add up to. Every paid or refunded order counts once.</summary>
    public record ShopMoneySummary(int Orders, decimal Sales, decimal Refunds, decimal Vat, decimal Discounts, decimal Delivery)
    {
        /// <summary>What stays with the shop after refunds, before Stripe's fees.</summary>
        public decimal Kept => Sales - Refunds;
        public decimal AverageOrder => Orders == 0 ? 0 : Math.Round(Sales / Orders, 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// The money page's arithmetic. Sales are what customers paid; refunds come off once, whether full or partial; VAT
    /// follows the money kept, because a refund also returns its share of VAT.
    /// </summary>
    public static class ShopMoney
    {
        public static bool Counts(Order order) => order.PaymentStatus is "paid" or "refunded";

        public static ShopMoneySummary Summarise(IEnumerable<Order> orders)
        {
            var counted = orders.Where(Counts).ToList();
            return new ShopMoneySummary(
                counted.Count,
                counted.Sum(o => o.TotalAmount),
                counted.Sum(o => Math.Min(o.RefundedAmount, o.TotalAmount)),
                Math.Round(counted.Sum(VatKept), 2, MidpointRounding.AwayFromZero),
                counted.Sum(o => o.DiscountAmount),
                counted.Sum(o => o.ShippingCost));
        }

        private static decimal VatKept(Order order)
        {
            if (order.TotalAmount <= 0) return 0;
            var kept = 1m - Math.Min(order.RefundedAmount, order.TotalAmount) / order.TotalAmount;
            return order.TaxAmount * kept;
        }
    }
}

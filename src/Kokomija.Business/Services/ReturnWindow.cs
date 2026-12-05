using Kokomija.Entity;

namespace Kokomija.Services
{
    /// <summary>Whether goods can still be sent back, and how many days are left. DaysLeft is empty while the clock hasn't started.</summary>
    public readonly record struct ReturnChance(bool Open, int? DaysLeft);

    /// <summary>
    /// The buyer's 14-day right to withdraw from the sale, no reason needed. The days run from the day the parcel reached
    /// them, so the shop's own forgetting can't shorten them: a parcel never marked delivered stays open. An order that
    /// hasn't left isn't a return at all: it's cancelled (OrderCancellation).
    /// </summary>
    public static class ReturnWindow
    {
        public const int Days = 14;

        public static ReturnChance Check(string? orderStatus, DateTime? deliveredAtUtc, DateTime? utcNow = null)
        {
            switch (orderStatus)
            {
                case "shipped":
                    return new(true, null);
                case "delivered" when deliveredAtUtc.HasValue:
                    // Whole calendar days in Poland: the 14th day after delivery counts to its end
                    var left = (ShopClock.ToShopTime(deliveredAtUtc.Value).Date.AddDays(Days) - ShopClock.Now(utcNow).Date).Days;
                    return left >= 0 ? new(true, left) : new(false, null);
                case "delivered":
                    return new(true, null);
                default:
                    return new(false, null);
            }
        }

        /// <summary>The last day, in shop time, for what follows a withdrawal: the buyer's sending back and the shop's refund.</summary>
        public static DateTime LastDayAfter(DateTime requestedAtUtc) => ShopClock.ToShopTime(requestedAtUtc).Date.AddDays(Days);
    }

    /// <summary>What goes back to the buyer. Shared by the request, the staff page and the tests.</summary>
    public static class ReturnMoney
    {
        /// <summary>
        /// What was really paid for one order line: a discount covers the whole cart, so it's shared over the lines. Rounded
        /// on the running total, so the lines always add up to the goods paid, whichever order they come back in.
        /// </summary>
        public static decimal PaidForLine(Order order, int orderItemId)
        {
            var lines = order.OrderItems.OrderBy(l => l.Id).ToList();
            var listed = lines.Sum(l => l.TotalPrice);
            if (listed <= 0) return 0;

            var paid = Math.Max(0, order.TotalAmount - order.ShippingCost);
            decimal Share(decimal upTo) => Math.Round(upTo * paid / listed, 2, MidpointRounding.AwayFromZero);

            var running = 0m;
            foreach (var line in lines)
            {
                var before = Share(running);
                running += line.TotalPrice;
                if (line.Id == orderItemId) return Share(running) - before;
            }
            return 0;
        }

        /// <summary>
        /// What was paid for some pieces of a line. Rounded on the running count too, so pieces returned in two goes add up
        /// to the line.
        /// </summary>
        public static decimal PaidForPieces(Order order, int orderItemId, int pieces, int alreadyBack = 0)
        {
            var line = PaidForLine(order, orderItemId);
            var bought = order.OrderItems.FirstOrDefault(l => l.Id == orderItemId)?.Quantity ?? 0;
            if (bought <= 0) return line;

            decimal UpTo(int count) => Math.Round(line * Math.Min(count, bought) / bought, 2, MidpointRounding.AwayFromZero);
            return UpTo(alreadyBack + pieces) - UpTo(alreadyBack);
        }

        /// <summary>
        /// Delivery comes back only when the whole order does, and only up to the cheapest usual option: a buyer who picked
        /// a dearer one pays the difference. Empty rate means the shop has none to compare with: then what they paid.
        /// </summary>
        public static decimal DeliveryBack(Order order, decimal? cheapestRate) =>
            cheapestRate.HasValue ? Math.Min(order.ShippingCost, cheapestRate.Value) : order.ShippingCost;

        /// <summary>The amount staff are offered: the line, the delivery when it's the last of the order, never more than is left.</summary>
        public static decimal Suggest(Order order, int orderItemId, bool lastOfOrder, decimal? cheapestRate, int? pieces = null, int alreadyBack = 0)
        {
            var goods = pieces.HasValue ? PaidForPieces(order, orderItemId, pieces.Value, alreadyBack) : PaidForLine(order, orderItemId);
            var amount = goods + (lastOfOrder ? DeliveryBack(order, cheapestRate) : 0);
            return Math.Min(amount, OrderRefundService.Refundable(order));
        }
    }
}

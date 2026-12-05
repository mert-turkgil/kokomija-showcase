using Kokomija.Data.Abstract;
using Microsoft.Extensions.Logging;

namespace Kokomija.Services
{
    public interface IOrderCancellation
    {
        /// <summary>Cancels an order that hasn't left: refunds what was paid and puts the pieces back on sale.</summary>
        Task<RefundResult> CancelAsync(int orderId, string who);
    }

    /// <summary>The one rule for cancelling, whether the customer or staff press the button.</summary>
    public class OrderCancellation : IOrderCancellation
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly IOrderRefundService _refunds;
        private readonly ILogger<OrderCancellation> _logger;

        public OrderCancellation(IUnitOfWork unitOfWork, IOrderRefundService refunds, ILogger<OrderCancellation> logger)
        {
            _unitOfWork = unitOfWork;
            _refunds = refunds;
            _logger = logger;
        }

        public static bool CanCancel(string? orderStatus) => orderStatus is "pending" or "processing";

        public async Task<RefundResult> CancelAsync(int orderId, string who)
        {
            var order = await _unitOfWork.Orders.GetByIdAsync(orderId, o => o.OrderItems);
            if (order == null) return new(RefundProblem.OrderNotFound);

            // Also stops a second press: a cancelled order is no longer pending or processing, so nothing is refunded or restocked twice
            if (!CanCancel(order.OrderStatus)) return new(RefundProblem.TooLate);

            if (order.PaymentStatus == "paid")
            {
                var result = await _refunds.RefundAsync(orderId, OrderRefundService.Refundable(order), "requested_by_customer", null);
                if (!result.Success) return result;
            }
            else
            {
                order.OrderStatus = "cancelled";
            }

            // Nothing left the warehouse: the pieces go back on sale
            var variantIds = order.OrderItems.Select(i => i.ProductVariantId).ToList();
            var variants = (await _unitOfWork.ProductVariants.FindAsync(v => variantIds.Contains(v.Id))).ToDictionary(v => v.Id);
            foreach (var item in order.OrderItems)
            {
                if (variants.TryGetValue(item.ProductVariantId, out var variant))
                    variant.StockQuantity += item.Quantity;
            }
            await _unitOfWork.SaveChangesAsync();

            _logger.LogInformation("Order {OrderNumber} cancelled by {Who}; stock returned", order.OrderNumber, who);
            return new(RefundProblem.None);
        }
    }
}

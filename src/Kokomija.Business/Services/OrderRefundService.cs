using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Microsoft.Extensions.Logging;
using Stripe;

namespace Kokomija.Services
{
    /// <summary>
    /// Refunds, one rule for every path: the Stripe webhook (charge.refunded) and the admin's "Refund" button both end
    /// in <see cref="ApplyAsync"/>. Stripe's AmountRefunded is cumulative, so applying the same charge twice changes
    /// nothing. A partial refund keeps the order; a full one cancels it. The developer commission is taken back in
    /// proportion (pending: reduced before payout; transferred: a Stripe transfer reversal). An approved return waiting
    /// for its money is completed. The customer hears of money given back outside a cancellation or a return (which send
    /// their own e-mails): "Zwróciliśmy pieniądze", once per new amount (<see cref="IOrderNotifier.RefundedAsync"/>).
    /// </summary>
    public interface IOrderRefundService
    {
        /// <summary>Records a charge's refunds on its order, as Stripe reports them (the webhook); new money back is told to the customer.</summary>
        Task<RefundResult> ApplyAsync(Charge charge);

        /// <summary>
        /// Refunds <paramref name="amount"/> of a paid order through Stripe, then records it. <paramref name="tellCustomer"/>: the
        /// panel's Refund button; a cancellation and a return say it in their own e-mails.
        /// </summary>
        Task<RefundResult> RefundAsync(int orderId, decimal amount, string reason, string? note, bool tellCustomer = false);
    }

    public enum RefundProblem { None, TooLate, OrderNotFound, NotPaid, NothingLeft, AmountInvalid, DemoOrder, Stripe }

    /// <param name="RefundedTotal">Everything refunded on the order so far.</param>
    /// <param name="NewlyRefunded">What this call recorded that wasn't recorded before (0 when the same refund comes again).</param>
    public record RefundResult(RefundProblem Problem, decimal RefundedTotal = 0, bool FullyRefunded = false, string? StripeMessage = null,
        decimal NewlyRefunded = 0)
    {
        public bool Success => Problem == RefundProblem.None;
    }

    public class OrderRefundService : IOrderRefundService
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly ILogger<OrderRefundService> _logger;
        private readonly IOrderNotifier? _notify;

        public OrderRefundService(IUnitOfWork unitOfWork, ILogger<OrderRefundService> logger, IOrderNotifier? notify = null)
        {
            _unitOfWork = unitOfWork;
            _logger = logger;
            _notify = notify;
        }

        /// <summary>What can still be refunded on an order (total minus what Stripe already gave back).</summary>
        public static decimal Refundable(Order order) => Math.Max(0, order.TotalAmount - order.RefundedAmount);

        public async Task<RefundResult> RefundAsync(int orderId, decimal amount, string reason, string? note, bool tellCustomer = false)
        {
            var order = await _unitOfWork.Orders.GetByIdAsync(orderId);
            if (order == null) return new(RefundProblem.OrderNotFound);
            if (string.IsNullOrEmpty(order.StripePaymentIntentId) || order.StripePaymentIntentId.StartsWith("demo", StringComparison.OrdinalIgnoreCase))
                return new(RefundProblem.DemoOrder);
            if (order.PaymentStatus is not ("paid" or "refunded")) return new(RefundProblem.NotPaid);

            var left = Refundable(order);
            if (left <= 0) return new(RefundProblem.NothingLeft);
            amount = Math.Round(amount, 2, MidpointRounding.AwayFromZero);
            if (amount <= 0 || amount > left) return new(RefundProblem.AmountInvalid);

            try
            {
                var refund = await new RefundService().CreateAsync(new RefundCreateOptions
                {
                    PaymentIntent = order.StripePaymentIntentId,
                    Amount = Money.ToMinorUnits(amount),
                    Reason = reason switch
                    {
                        "duplicate" => RefundReasons.Duplicate,
                        "fraudulent" => RefundReasons.Fraudulent,
                        _ => RefundReasons.RequestedByCustomer
                    },
                    Metadata = new Dictionary<string, string>
                    {
                        ["order_id"] = order.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        ["order_number"] = order.OrderNumber,
                        ["admin_note"] = note ?? string.Empty
                    }
                }, new RequestOptions { IdempotencyKey = $"admin-refund-{order.Id}-{Money.ToMinorUnits(order.RefundedAmount)}-{Money.ToMinorUnits(amount)}" });

                // Record it now (the webhook arrives later and changes nothing). If the key may not read charges,
                // the refund is recorded from what was just sent; the webhook brings the exact totals.
                try
                {
                    var charge = await new ChargeService().GetAsync(refund.ChargeId, new ChargeGetOptions { Expand = new List<string> { "refunds" } });
                    return await RecordAsync(charge, tellCustomer);
                }
                catch (StripeException ex)
                {
                    _logger.LogWarning(ex, "Charge {ChargeId} could not be read after the refund; recording it from the refund", refund.ChargeId);
                    var total = order.RefundedAmount + amount;
                    var result = await ApplyCoreAsync(order, total, order.TotalAmount, total >= order.TotalAmount, refund.Id, refund.Reason, amount);
                    if (tellCustomer) await TellAsync(order, result);
                    return result;
                }
            }
            catch (StripeException ex)
            {
                _logger.LogError(ex, "Stripe refused the refund of {Amount} PLN for order {OrderNumber}", amount, order.OrderNumber);
                return new(RefundProblem.Stripe, order.RefundedAmount, StripeMessage: ex.StripeError?.Message ?? ex.Message);
            }
        }

        // A refund the shop learns from Stripe: one started in Stripe's Dashboard is new here, so the customer is told. One the shop
        // started was recorded the moment it was made, so its webhook adds nothing and tells no one again. (Should the webhook ever
        // be recorded first, a cancellation's customer gets this notice beside the cancellation's own: both are true.)
        public Task<RefundResult> ApplyAsync(Charge charge) => RecordAsync(charge, tellCustomer: true);

        private async Task<RefundResult> RecordAsync(Charge charge, bool tellCustomer)
        {
            if (charge == null || string.IsNullOrEmpty(charge.PaymentIntentId)) return new(RefundProblem.OrderNotFound);
            var order = (await _unitOfWork.Orders.FindAsync(o => o.StripePaymentIntentId == charge.PaymentIntentId)).FirstOrDefault();
            if (order == null) return new(RefundProblem.OrderNotFound);

            var refundedTotal = Money.FromMinorUnits(charge.AmountRefunded);
            var chargeAmount = Money.FromMinorUnits(charge.Amount);
            var latestRefund = charge.Refunds?.Data?.OrderByDescending(r => r.Created).FirstOrDefault();
            var result = await ApplyCoreAsync(order, refundedTotal, chargeAmount, charge.Refunded || refundedTotal >= chargeAmount,
                latestRefund?.Id ?? charge.Id, latestRefund?.Reason, latestRefund != null ? Money.FromMinorUnits(latestRefund.Amount) : null);
            if (tellCustomer) await TellAsync(order, result);
            return result;
        }

        /// <summary>"Zwróciliśmy pieniądze": only for money not told before (a failed e-mail never undoes the refund).</summary>
        private async Task TellAsync(Order order, RefundResult result)
        {
            if (_notify == null || !result.Success || result.NewlyRefunded <= 0) return;
            await _notify.RefundedAsync(order, result.NewlyRefunded, result.RefundedTotal);
        }

        /// <summary>Writes the refunded total on the order, its return request and the commission (idempotent).</summary>
        public async Task<RefundResult> ApplyCoreAsync(Order order, decimal refundedTotal, decimal chargeAmount, bool fullyRefunded,
            string? refundId, string? reason, decimal? latestRefundAmount)
        {
            var newlyRefunded = refundedTotal - order.RefundedAmount;
            order.RefundedAmount = refundedTotal;
            order.RefundedAt = DateTime.UtcNow;
            order.StripeRefundId = refundId ?? order.StripeRefundId;
            order.RefundReason = reason ?? order.RefundReason ?? "stripe_refund";
            if (fullyRefunded)
            {
                // Only a full refund cancels the order; a partial one (e.g. one returned item) keeps it
                order.PaymentStatus = "refunded";
                order.OrderStatus = "cancelled";
                foreach (var fee in await _unitOfWork.Repository<AdminCommission>().FindAsync(c => c.OrderId == order.Id))
                    fee.Status = "refunded";
            }

            // An approved return request waiting for its money is now complete
            var returnRequest = (await _unitOfWork.ReturnRequests.FindAsync(r => r.OrderId == order.Id))
                .FirstOrDefault(r => r.Status == ReturnRequestStatus.Approved && string.IsNullOrEmpty(r.StripeRefundId));
            if (returnRequest != null)
            {
                returnRequest.StripeRefundId = refundId ?? "refund";
                returnRequest.RefundedAmount = latestRefundAmount ?? refundedTotal;
                returnRequest.RefundedAt = DateTime.UtcNow;
                returnRequest.Status = ReturnRequestStatus.Completed;
            }

            await ReverseCommissionAsync(order, chargeAmount > 0 ? refundedTotal / chargeAmount : 1m);

            // Money given back no longer counts towards the buyer's lifetime spend and VIP tier. Only the new part of the refunded total
            // is taken off, so the same refund reported twice changes nothing.
            if (newlyRefunded > 0 && !string.IsNullOrEmpty(order.UserId))
            {
                var buyer = await _unitOfWork.Users.GetByIdAsync(order.UserId);
                if (buyer != null)
                {
                    buyer.TotalSpent = Math.Max(0m, buyer.TotalSpent - newlyRefunded);
                    buyer.VipTier = VipTiers.ForTotalSpent(buyer.TotalSpent);
                }
            }

            await _unitOfWork.SaveChangesAsync();

            _logger.LogInformation("Order {OrderNumber}: refunded {Refunded} of {Charged} PLN ({Kind})",
                order.OrderNumber, refundedTotal, chargeAmount, fullyRefunded ? "full" : "partial");
            return new(RefundProblem.None, refundedTotal, fullyRefunded, NewlyRefunded: Math.Max(0m, newlyRefunded));
        }

        /// <summary>
        /// Takes back the developer commission in proportion to the refunded share of the order (decision of
        /// 2026-11-01). Pending commission is reduced before it is paid out; commission already transferred is
        /// reversed in Stripe. Idempotent: it only ever moves the reversed amount up to its target.
        /// </summary>
        private async Task ReverseCommissionAsync(Order order, decimal refundedShare)
        {
            var earning = (await _unitOfWork.DeveloperEarnings.FindAsync(e => e.OrderId == order.Id)).FirstOrDefault();
            if (earning == null) return;

            var target = Math.Round(earning.DeveloperCommission * Math.Min(1m, refundedShare), 2, MidpointRounding.AwayFromZero);
            var delta = target - earning.ReversedCommission;
            if (delta <= 0) return;

            if (earning.PayoutStatus == PayoutStatus.Processed && !string.IsNullOrEmpty(earning.StripePayoutId))
            {
                // Already sent to the developer: pull the share back from that transfer. The idempotency key names
                // the target, so a retried webhook can't reverse twice. A Stripe error throws, the webhook answers
                // 500 and Stripe retries later.
                await new TransferReversalService().CreateAsync(
                    earning.StripePayoutId,
                    new TransferReversalCreateOptions
                    {
                        Amount = Money.ToMinorUnits(delta),
                        Description = $"Commission reversal for refunded order {order.OrderNumber}",
                        Metadata = new Dictionary<string, string>
                        {
                            ["order_id"] = order.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                            ["order_number"] = order.OrderNumber
                        }
                    },
                    new RequestOptions { IdempotencyKey = $"commission-reversal-{order.Id}-{Money.ToMinorUnits(target)}" });
                _logger.LogInformation("Reversed {Amount} PLN of transferred commission for order {OrderNumber}", delta, order.OrderNumber);
            }

            earning.ReversedCommission = target;
        }
    }
}

using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Stripe;
using Stripe.Checkout;

namespace Kokomija.Services
{
    /// <summary>How running a Stripe event ended.</summary>
    public enum StripeEventOutcome
    {
        Processed,
        /// <summary>Recorded; the shop does nothing with this kind of event.</summary>
        Ignored,
        /// <summary>It had already run: nothing was done again.</summary>
        AlreadyDone,
        /// <summary>Another delivery of it is running now.</summary>
        InProgress,
        Failed
    }

    public record StripeEventResult(StripeEventOutcome Outcome, string? Error = null);

    /// <summary>
    /// Runs one verified Stripe event, once: the webhook (<c>POST /api/StripeWebhook</c>) and Root's "Run again" on the
    /// Stripe events page both come here. The event is written to <see cref="IStripeEventLedger"/> before anything runs,
    /// so a second delivery of the same event does nothing; a handler that throws leaves the event Failed with the
    /// reason, and Stripe (or Root) runs it again once the cause is fixed. The handlers themselves are idempotent too:
    /// an order is made once per Checkout Session, a refund counts the cumulative amount.
    /// </summary>
    public interface IStripeEventProcessor
    {
        Task<StripeEventResult> ProcessAsync(Event stripeEvent, string payloadHash);
    }

    public class StripeEventProcessor : IStripeEventProcessor
    {
        private readonly IStripeEventLedger _ledger;
        private readonly IUnitOfWork _unitOfWork;
        private readonly ILogger<StripeEventProcessor> _logger;
        private readonly IConfiguration _configuration;
        private readonly IEmailService _emailService;
        private readonly IOrderFulfillmentService _orderFulfillment;
        private readonly IOrderConfirmationSender _confirmation;
        private readonly IOrderRefundService _refunds;

        public StripeEventProcessor(
            IStripeEventLedger ledger,
            IUnitOfWork unitOfWork,
            ILogger<StripeEventProcessor> logger,
            IConfiguration configuration,
            IEmailService emailService,
            IOrderFulfillmentService orderFulfillment,
            IOrderConfirmationSender confirmation,
            IOrderRefundService refunds)
        {
            _ledger = ledger;
            _unitOfWork = unitOfWork;
            _logger = logger;
            _configuration = configuration;
            _emailService = emailService;
            _orderFulfillment = orderFulfillment;
            _confirmation = confirmation;
            _refunds = refunds;
        }

        public async Task<StripeEventResult> ProcessAsync(Event stripeEvent, string payloadHash)
        {
            var objectId = (stripeEvent.Data?.Object as IHasId)?.Id;
            var start = await _ledger.BeginAsync(stripeEvent.Id, stripeEvent.Type, objectId, stripeEvent.Livemode, payloadHash);
            if (start == StripeEventStart.AlreadyDone)
                return new StripeEventResult(StripeEventOutcome.AlreadyDone);
            if (start == StripeEventStart.InProgress)
                return new StripeEventResult(StripeEventOutcome.InProgress);

            try
            {
                var handled = await HandleAsync(stripeEvent);
                await _ledger.FinishAsync(stripeEvent.Id, handled);
                _logger.LogInformation("Stripe event {EventId} ({Type}) {Outcome}", stripeEvent.Id, stripeEvent.Type, handled ? "processed" : "ignored");
                return new StripeEventResult(handled ? StripeEventOutcome.Processed : StripeEventOutcome.Ignored);
            }
            catch (Exception ex)
            {
                var reason = EmailKinds.Describe(ex);
                await _ledger.FailAsync(stripeEvent.Id, reason);
                _logger.LogError(ex, "Stripe event {EventId} ({Type}) failed", stripeEvent.Id, stripeEvent.Type);
                return new StripeEventResult(StripeEventOutcome.Failed, reason);
            }
        }

        // The events the shop acts on (the 13 the webhook destinations send). Anything else is recorded as ignored.
        private async Task<bool> HandleAsync(Event stripeEvent)
        {
            switch (stripeEvent.Type)
            {
                case "checkout.session.completed":
                    await HandleCheckoutSessionCompleted(stripeEvent);
                    return true;
                case "checkout.session.async_payment_succeeded":
                    await HandleCheckoutSessionAsyncPaymentSucceeded(stripeEvent);
                    return true;
                case "checkout.session.async_payment_failed":
                    await HandleCheckoutSessionAsyncPaymentFailed(stripeEvent);
                    return true;
                case "payment_intent.succeeded":
                    await HandlePaymentIntentSucceeded(stripeEvent);
                    return true;
                case "payment_intent.payment_failed":
                    await HandlePaymentIntentFailed(stripeEvent);
                    return true;
                case "charge.refunded":
                    await HandleChargeRefunded(stripeEvent);
                    return true;
                case "charge.succeeded":
                    await HandleChargeSucceeded(stripeEvent);
                    return true;
                case "payout.created":
                    await HandlePayoutCreated(stripeEvent);
                    return true;
                case "payout.failed":
                    await HandlePayoutFailed(stripeEvent);
                    return true;
                case "payout.paid":
                    await HandlePayoutPaid(stripeEvent);
                    return true;
                case "coupon.created":
                case "coupon.updated":
                    await HandleCouponCreatedOrUpdated(stripeEvent);
                    return true;
                case "coupon.deleted":
                    await HandleCouponDeleted(stripeEvent);
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// The customer paid: create the order. This is the primary path (the success page only reconciles), so a
        /// customer who closes the tab after paying still gets an order. Stripe retries are harmless: fulfillment
        /// is idempotent per Checkout Session.
        /// </summary>
        private async Task HandleCheckoutSessionCompleted(Event stripeEvent)
        {
            var session = stripeEvent.Data.Object as Session;
            if (session == null) return;

            var result = await _orderFulfillment.FulfillAsync(session);
            _logger.LogInformation("Checkout session {SessionId} completed: {Outcome} {OrderNumber}",
                session.Id, result.Outcome, result.Order?.OrderNumber);
            await ConfirmIfCreatedAsync(result);
        }

        /// <summary>A delayed payment method (e.g. bank transfer) cleared: create the order now.</summary>
        private async Task HandleCheckoutSessionAsyncPaymentSucceeded(Event stripeEvent)
        {
            var session = stripeEvent.Data.Object as Session;
            if (session == null) return;

            var result = await _orderFulfillment.FulfillAsync(session);
            _logger.LogInformation("Async payment for session {SessionId} succeeded: {Outcome} {OrderNumber}",
                session.Id, result.Outcome, result.Order?.OrderNumber);
            await ConfirmIfCreatedAsync(result);
        }

        // The confirmation e-mail goes out once: only from the call that created the order (the success page may
        // have been first). The webhook has no shopper language, so it writes in the shop's language, Polish.
        private Task ConfirmIfCreatedAsync(FulfillmentResult result) =>
            result.Outcome == FulfillmentOutcome.Created && result.Order != null
                ? _confirmation.SendAsync(result.Order, "pl")
                : Task.CompletedTask;

        private async Task HandleCheckoutSessionAsyncPaymentFailed(Event stripeEvent)
        {
            var session = stripeEvent.Data.Object as Session;
            if (session == null) return;

            _logger.LogWarning($"Async payment failed for session: {session.Id}");

            var orders = await _unitOfWork.Orders.FindAsync(o => o.StripeCheckoutSessionId == session.Id);
            var order = orders.FirstOrDefault();

            if (order != null)
            {
                order.PaymentStatus = "failed";
                order.OrderStatus = "cancelled";
                await _unitOfWork.SaveChangesAsync();
            }
        }

        private async Task HandlePaymentIntentSucceeded(Event stripeEvent)
        {
            var paymentIntent = stripeEvent.Data.Object as PaymentIntent;
            if (paymentIntent == null) return;

            _logger.LogInformation($"Payment intent succeeded: {paymentIntent.Id}");

            var orders = await _unitOfWork.Orders.FindAsync(o => o.StripePaymentIntentId == paymentIntent.Id);
            var order = orders.FirstOrDefault();

            if (order != null)
            {
                order.PaymentStatus = "paid";
                order.PaidAt = DateTime.UtcNow;
                
                if (order.OrderStatus == "pending")
                {
                    order.OrderStatus = "processing";
                }

                await _unitOfWork.SaveChangesAsync();
                _logger.LogInformation($"Order {order.OrderNumber} payment confirmed");
            }
        }

        private async Task HandlePaymentIntentFailed(Event stripeEvent)
        {
            var paymentIntent = stripeEvent.Data.Object as PaymentIntent;
            if (paymentIntent == null) return;

            _logger.LogWarning($"Payment intent failed: {paymentIntent.Id}");

            var orders = await _unitOfWork.Orders.FindAsync(o => o.StripePaymentIntentId == paymentIntent.Id);
            var order = orders.FirstOrDefault();

            if (order != null)
            {
                order.PaymentStatus = "failed";
                
                // Add error message if available
                if (paymentIntent.LastPaymentError != null)
                {
                    _logger.LogError($"Payment error for order {order.OrderNumber}: {paymentIntent.LastPaymentError.Message}");
                }

                await _unitOfWork.SaveChangesAsync();
            }
        }

        // Refunds from Stripe's dashboard, the admin's Refund button or a return: one rule (OrderRefundService)
        private async Task HandleChargeRefunded(Event stripeEvent)
        {
            if (stripeEvent.Data.Object is not Charge charge) return;
            _logger.LogInformation("Charge refunded: {ChargeId}", charge.Id);
            await _refunds.ApplyAsync(charge);
        }

        /// <summary>
        /// The commission is recorded when the order is created (often before this event arrives). This only stores
        /// the charge id and replaces the estimated Stripe fee with the actual one. Running it twice changes nothing.
        /// </summary>
        private async Task HandleChargeSucceeded(Event stripeEvent)
        {
            var charge = stripeEvent.Data.Object as Charge;
            if (charge == null || string.IsNullOrEmpty(charge.PaymentIntentId)) return;

            var order = (await _unitOfWork.Orders.FindAsync(o => o.StripePaymentIntentId == charge.PaymentIntentId)).FirstOrDefault();
            if (order == null) return; // not created yet: fulfillment keeps the estimate

            order.StripeChargeId = charge.Id;

            var earning = (await _unitOfWork.DeveloperEarnings.FindAsync(e => e.OrderId == order.Id)).FirstOrDefault();
            if (earning != null && !string.IsNullOrEmpty(charge.BalanceTransactionId))
            {
                var balance = await GetBalanceTransaction(charge.BalanceTransactionId);
                if (balance != null)
                {
                    earning.StripeProcessingFee = Money.FromMinorUnits(balance.Fee);
                    earning.NetAmount = earning.GrossAmount - earning.StripeProcessingFee - earning.DeveloperCommission;
                }
            }

            await _unitOfWork.SaveChangesAsync();
        }

        private async Task<Stripe.BalanceTransaction?> GetBalanceTransaction(string balanceTransactionId)
        {
            try
            {
                var service = new Stripe.BalanceTransactionService();
                return await service.GetAsync(balanceTransactionId);
            }
            catch
            {
                return null;
            }
        }

        private Task HandlePayoutCreated(Event stripeEvent)
        {
            var payout = stripeEvent.Data.Object as Payout;
            if (payout == null) return Task.CompletedTask;

            _logger.LogInformation($"Payout created: {payout.Id}, Amount: {payout.Amount}, Status: {payout.Status}");
            return Task.CompletedTask;

            // Log payout creation - you can extend this to track in database
            // This is useful for audit trail
        }

        private async Task HandlePayoutFailed(Event stripeEvent)
        {
            var payout = stripeEvent.Data.Object as Payout;
            if (payout == null) return;

            _logger.LogError($"Payout failed: {payout.Id}, Amount: {payout.Amount}, Failure: {payout.FailureMessage}");

            // Update DeveloperEarnings payout status to failed
            var developerEarnings = await _unitOfWork.DeveloperEarnings.GetAllAsync(
                de => de.PayoutId == payout.Id && de.PayoutStatus == Entity.PayoutStatus.Processed
            );

            foreach (var earning in developerEarnings)
            {
                earning.PayoutStatus = Entity.PayoutStatus.Failed;
                earning.PayoutDate = null;
            }

            if (developerEarnings.Any())
            {
                await _unitOfWork.SaveChangesAsync();
            }

            // Send email notification to root admin about payout failure
            try
            {
                // To the developer (Developer:Email, else RootUser:Email)
                await _emailService.SendPayoutFailureNotificationAsync(payout.Id, payout.FailureMessage ?? "Unknown error");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to send payout failure notification email");
            }
        }

        private async Task HandlePayoutPaid(Event stripeEvent)
        {
            var payout = stripeEvent.Data.Object as Payout;
            if (payout == null) return;

            _logger.LogInformation($"Payout paid: {payout.Id}, Amount: {payout.Amount}");

            // Update DeveloperEarnings payout status to processed
            var developerEarnings = await _unitOfWork.DeveloperEarnings.GetAllAsync(
                de => de.PayoutId == payout.Id
            );

            foreach (var earning in developerEarnings)
            {
                earning.PayoutStatus = Entity.PayoutStatus.Processed;
                earning.PayoutDate = DateTime.UtcNow;
            }

            if (developerEarnings.Any())
            {
                await _unitOfWork.SaveChangesAsync();
            }

            // Send email notification to root admin about successful payout
            try
            {
                // To the developer (Developer:Email, else RootUser:Email)
                var amountInPln = payout.Amount / 100m; // Convert from grosze
                await _emailService.SendPayoutSuccessNotificationAsync(payout.Id, amountInPln);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to send payout success notification email");
            }
        }

        /// <summary>
        /// Handle coupon.created and coupon.updated events from Stripe
        /// </summary>
        private async Task HandleCouponCreatedOrUpdated(Event stripeEvent)
        {
            var stripeCoupon = stripeEvent.Data.Object as Stripe.Coupon;
            if (stripeCoupon == null) return;

            _logger.LogInformation("Stripe coupon event {EventType}: {CouponId}", stripeEvent.Type, stripeCoupon.Id);

            // Find local coupon by StripeCouponId
            var allCoupons = await _unitOfWork.Coupons.GetAllAsync();
            var localCoupon = allCoupons.FirstOrDefault(c => c.StripeCouponId == stripeCoupon.Id);

            // Also try matching by metadata coupon_id
            if (localCoupon == null && stripeCoupon.Metadata != null &&
                stripeCoupon.Metadata.TryGetValue("coupon_id", out var couponIdStr) &&
                int.TryParse(couponIdStr, out var couponId))
            {
                localCoupon = allCoupons.FirstOrDefault(c => c.Id == couponId);
            }

            if (localCoupon != null)
            {
                // Update local coupon with Stripe data
                localCoupon.StripeCouponId = stripeCoupon.Id;
                localCoupon.UsageCount = (int)stripeCoupon.TimesRedeemed;
                localCoupon.IsActive = stripeCoupon.Valid;
                localCoupon.UpdatedAt = DateTime.UtcNow;

                _unitOfWork.Repository<Entity.Coupon>().Update(localCoupon);
                await _unitOfWork.SaveChangesAsync();

                _logger.LogInformation("Updated local coupon {Code} from Stripe event", localCoupon.Code);
            }
            else
            {
                _logger.LogInformation("No local coupon found for Stripe coupon {CouponId}, will be imported on next sync", stripeCoupon.Id);
            }
        }

        /// <summary>
        /// Handle coupon.deleted event from Stripe
        /// </summary>
        private async Task HandleCouponDeleted(Event stripeEvent)
        {
            var stripeCoupon = stripeEvent.Data.Object as Stripe.Coupon;
            if (stripeCoupon == null) return;

            _logger.LogInformation("Stripe coupon deleted: {CouponId}", stripeCoupon.Id);

            var allCoupons = await _unitOfWork.Coupons.GetAllAsync();
            var localCoupon = allCoupons.FirstOrDefault(c => c.StripeCouponId == stripeCoupon.Id);

            if (localCoupon != null)
            {
                // Don't delete locally — just deactivate and clear Stripe IDs
                localCoupon.IsActive = false;
                localCoupon.StripeCouponId = null;
                localCoupon.StripePromotionCodeId = null;
                localCoupon.UpdatedAt = DateTime.UtcNow;

                _unitOfWork.Repository<Entity.Coupon>().Update(localCoupon);
                await _unitOfWork.SaveChangesAsync();

                _logger.LogInformation("Deactivated local coupon {Code} after Stripe deletion", localCoupon.Code);
            }
        }
    }
}

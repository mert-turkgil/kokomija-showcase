using System.Globalization;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Stripe.Checkout;

namespace Kokomija.Services
{
    /// <summary>One paid line of a Checkout Session, as the checkout recorded it in the line's product metadata.</summary>
    public record PaidLineItem(int? ProductId, int? VariantId, long Quantity, decimal? UnitPrice, string Description);

    /// <summary>Reads Checkout Sessions from Stripe (a seam so fulfillment can be tested without Stripe).</summary>
    /// <summary>The charge behind a payment and Stripe's actual fee for it (null when not available yet).</summary>
    public record PaidCharge(string? ChargeId, decimal? StripeFee);

    public interface ICheckoutSessionReader
    {
        Task<Session?> GetSessionAsync(string sessionId);
        Task<IReadOnlyList<PaidLineItem>> GetLineItemsAsync(string sessionId);
        Task<PaidCharge> GetChargeAsync(string paymentIntentId);
    }

    public class StripeCheckoutSessionReader : ICheckoutSessionReader
    {
        public async Task<Session?> GetSessionAsync(string sessionId)
        {
            try
            {
                return await new SessionService().GetAsync(sessionId);
            }
            catch (Stripe.StripeException)
            {
                return null;
            }
        }

        public async Task<IReadOnlyList<PaidLineItem>> GetLineItemsAsync(string sessionId)
        {
            var items = new List<PaidLineItem>();
            var options = new SessionLineItemListOptions { Limit = 100, Expand = new List<string> { "data.price.product" } };
            await foreach (var line in new SessionLineItemService().ListAutoPagingAsync(sessionId, options))
            {
                var metadata = line.Price?.Product?.Metadata;
                items.Add(new PaidLineItem(
                    ParseInt(metadata, CheckoutLineMetadata.ProductId),
                    ParseInt(metadata, CheckoutLineMetadata.VariantId),
                    line.Quantity ?? 1,
                    metadata != null && metadata.TryGetValue(CheckoutLineMetadata.UnitPrice, out var price)
                        && decimal.TryParse(price, NumberStyles.Number, CultureInfo.InvariantCulture, out var unit) ? unit : null,
                    line.Description ?? string.Empty));
            }
            return items;
        }

        public async Task<PaidCharge> GetChargeAsync(string paymentIntentId)
        {
            try
            {
                var intent = await new Stripe.PaymentIntentService().GetAsync(paymentIntentId,
                    new Stripe.PaymentIntentGetOptions { Expand = new List<string> { "latest_charge.balance_transaction" } });
                var fee = intent.LatestCharge?.BalanceTransaction?.Fee;
                return new PaidCharge(intent.LatestCharge?.Id, fee.HasValue ? Money.FromMinorUnits(fee.Value) : null);
            }
            catch (Stripe.StripeException)
            {
                return new PaidCharge(null, null); // charge.succeeded fills these in later
            }
        }

        private static int? ParseInt(Dictionary<string, string>? metadata, string key) =>
            metadata != null && metadata.TryGetValue(key, out var value)
            && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : null;
    }

    /// <summary>Keys the checkout writes on each line item's product, read back when the order is created.</summary>
    public static class CheckoutLineMetadata
    {
        public const string ProductId = "kokomija_product_id";
        public const string VariantId = "kokomija_variant_id";
        public const string UnitPrice = "kokomija_unit_price"; // list price used (retail or B2B), before VIP/coupon
    }

    public enum FulfillmentOutcome
    {
        Created,
        AlreadyExisted,
        NotPaid,
        UserNotFound,
        NothingToFulfil
    }

    public record FulfillmentResult(FulfillmentOutcome Outcome, Order? Order);

    /// <summary>
    /// Turns a paid Stripe Checkout Session into an order, exactly once. The webhook
    /// (checkout.session.completed / async_payment_succeeded) and the success page both call it; whichever comes
    /// first creates the order, the other finds it. Stock, the customer's lifetime spend (VIP tier), coupon usage
    /// and the developer commission are all recorded in the same transaction as the order.
    /// </summary>
    public interface IOrderFulfillmentService
    {
        Task<FulfillmentResult> FulfillAsync(Session session);
    }

    public class OrderFulfillmentService : IOrderFulfillmentService
    {
        private static readonly string[] VipRoles = { "VIPBronze", "VIPSilver", "VIPGold", "VIPPlatinum" };

        // Used while Root has never saved the commission settings, so no sale goes unrecorded: the same 1.5 %
        // the order and the checkout already default to, and Stripe's EEA card pricing as the fee estimate
        private const decimal DefaultCommissionPercent = 1.5m;
        private const decimal DefaultStripeFeePercent = 1.5m;
        private const decimal DefaultStripeFixedFee = 1.00m;

        private readonly IUnitOfWork _unitOfWork;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly ICheckoutSessionReader _sessions;
        private readonly ILogger<OrderFulfillmentService> _logger;

        public OrderFulfillmentService(
            IUnitOfWork unitOfWork,
            UserManager<ApplicationUser> userManager,
            ICheckoutSessionReader sessions,
            ILogger<OrderFulfillmentService> logger)
        {
            _unitOfWork = unitOfWork;
            _userManager = userManager;
            _sessions = sessions;
            _logger = logger;
        }

        public async Task<FulfillmentResult> FulfillAsync(Session session)
        {
            var existing = await FindOrderAsync(session.Id);
            if (existing != null)
            {
                return new FulfillmentResult(FulfillmentOutcome.AlreadyExisted, existing);
            }

            // Card payments arrive "paid"; delayed methods complete later (checkout.session.async_payment_succeeded)
            if (session.PaymentStatus is not ("paid" or "no_payment_required"))
            {
                return new FulfillmentResult(FulfillmentOutcome.NotPaid, null);
            }

            var userId = session.ClientReferenceId ?? session.Metadata?.GetValueOrDefault("user_id");
            var user = string.IsNullOrEmpty(userId) ? null : await _userManager.FindByIdAsync(userId);

            // Only a payment QR may be paid without an account: staff listed what was bought
            var qrToken = session.Metadata?.GetValueOrDefault(PaymentQrMetadata.Token);
            var qr = string.IsNullOrEmpty(qrToken) ? null
                : (await _unitOfWork.Repository<PaymentQr>().FindAsync(q => q.Token == qrToken)).FirstOrDefault();

            if (user == null && qr == null)
            {
                _logger.LogError("Paid checkout session {SessionId} has no known user ({UserId})", session.Id, userId);
                return new FulfillmentResult(FulfillmentOutcome.UserNotFound, null);
            }

            var lines = await ResolveLinesAsync(session, qr == null ? user?.Id : null);
            if (lines.Count == 0)
            {
                _logger.LogError("Paid checkout session {SessionId} has no lines that match a product variant", session.Id);
                return new FulfillmentResult(FulfillmentOutcome.NothingToFulfil, null);
            }

            // The charge id and Stripe's actual fee, if Stripe already has them (charge.succeeded may come first)
            var charge = string.IsNullOrEmpty(session.PaymentIntentId)
                ? new PaidCharge(null, null)
                : await _sessions.GetChargeAsync(session.PaymentIntentId);

            Order? order = null;
            try
            {
                await _unitOfWork.ExecuteInTransactionAsync(async () =>
                {
                    order = await CreateOrderAsync(session, user, qr, lines, charge);
                });
            }
            catch (DbUpdateException ex)
            {
                // Most likely the webhook and the success page raced and the unique index on the session id fired:
                // the other request created the order. Read it back; anything else is a real failure.
                _unitOfWork.ClearChangeTracker();
                var raced = await FindOrderAsync(session.Id);
                if (raced != null)
                {
                    _logger.LogInformation("Order for session {SessionId} was created concurrently ({OrderNumber})", session.Id, raced.OrderNumber);
                    return new FulfillmentResult(FulfillmentOutcome.AlreadyExisted, raced);
                }
                _logger.LogError(ex, "Could not create the order for paid session {SessionId}", session.Id);
                throw;
            }

            if (user != null) await UpdateVipRoleAsync(user);
            _logger.LogInformation("Order {OrderNumber} created for session {SessionId}", order!.OrderNumber, session.Id);
            return new FulfillmentResult(FulfillmentOutcome.Created, order);
        }

        private async Task<Order?> FindOrderAsync(string sessionId) =>
            (await _unitOfWork.Orders.FindAsync(o => o.StripeCheckoutSessionId == sessionId)).FirstOrDefault();

        private record ResolvedLine(ProductVariant Variant, int Quantity, decimal UnitPrice);

        /// <summary>
        /// What was paid for, as product variants. Lines carry their product/variant ids in Stripe metadata
        /// (written by the checkout); sessions created before that metadata existed fall back to the cart.
        /// </summary>
        private async Task<List<ResolvedLine>> ResolveLinesAsync(Session session, string? userId)
        {
            var resolved = new List<ResolvedLine>();
            var paidLines = await _sessions.GetLineItemsAsync(session.Id);

            if (paidLines.Count > 0 && paidLines.All(l => l.VariantId.HasValue))
            {
                foreach (var line in paidLines)
                {
                    var variant = await _unitOfWork.ProductVariants.GetByIdAsync(line.VariantId!.Value, v => v.Product);
                    if (variant == null)
                    {
                        _logger.LogError("Session {SessionId} paid for variant {VariantId}, which no longer exists", session.Id, line.VariantId);
                        continue;
                    }
                    resolved.Add(new ResolvedLine(variant, (int)line.Quantity, line.UnitPrice ?? variant.Price));
                }
                return resolved;
            }

            if (userId == null) return resolved;

            _logger.LogWarning("Session {SessionId} has no line metadata; building the order from the cart", session.Id);
            foreach (var cartLine in await _unitOfWork.Carts.FindAsync(c => c.UserId == userId))
            {
                var variant = await _unitOfWork.ProductVariants.FindForCartLineAsync(
                    cartLine.ProductId, cartLine.SizeId, cartLine.ColorId, cartLine.PackQuantityId);
                if (variant != null)
                {
                    resolved.Add(new ResolvedLine(variant, cartLine.Quantity, variant.Price));
                }
            }
            return resolved;
        }

        private async Task<Order> CreateOrderAsync(Session session, ApplicationUser? user, PaymentQr? qr, List<ResolvedLine> lines, PaidCharge charge)
        {
            var settings = (await _unitOfWork.CommissionSettings.GetAllAsync()).FirstOrDefault();
            if (settings == null)
            {
                _logger.LogWarning("No commission settings saved yet (Root, Commission settings); recording {Percent} % for session {SessionId}",
                    DefaultCommissionPercent, session.Id);
            }
            var commissionPercent = settings?.DeveloperCommissionRate ?? DefaultCommissionPercent;
            var total = Money.FromMinorUnits(session.AmountTotal ?? 0);

            var couponCode = session.Metadata?.GetValueOrDefault("coupon_code");
            var coupon = string.IsNullOrEmpty(couponCode) ? null : await _unitOfWork.Coupons.GetByCodeAsync(couponCode);
            var discount = Money.FromMinorUnits(session.TotalDetails?.AmountDiscount ?? 0);

            var shipping = session.CollectedInformation?.ShippingDetails?.Address ?? session.CustomerDetails?.Address;
            var billing = session.CustomerDetails?.Address;

            var order = new Order
            {
                UserId = user?.Id,
                OrderNumber = $"ORD-{DateTime.UtcNow:yyyyMMddHHmmss}-{Random.Shared.Next(1000, 9999)}",
                TotalAmount = total,
                SubtotalAmount = Money.FromMinorUnits(session.AmountSubtotal ?? 0),
                TaxAmount = Money.FromMinorUnits(session.TotalDetails?.AmountTax ?? 0),
                ShippingCost = Money.FromMinorUnits(session.TotalDetails?.AmountShipping ?? 0),
                ShippingRateId = session.Metadata != null && session.Metadata.TryGetValue("kokomija_shipping_rate_id", out var rateId)
                    && int.TryParse(rateId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedRate) ? parsedRate : null,
                ShippingMethod = Fit(session.Metadata?.GetValueOrDefault("kokomija_shipping_method"), 120),
                DiscountAmount = discount,
                CouponId = coupon?.Id,
                CommissionRate = commissionPercent / 100m,
                CommissionAmount = Math.Round(total * commissionPercent / 100m, 2, MidpointRounding.AwayFromZero),
                // Paid by QR in person: the goods change hands on the spot, so nothing waits to be sent
                OrderStatus = qr is { Ships: false } ? "delivered" : "processing",
                ShippedAt = qr is { Ships: false } ? DateTime.UtcNow : null,
                DeliveredAt = qr is { Ships: false } ? DateTime.UtcNow : null,
                PaymentStatus = "paid",
                Currency = (session.Currency ?? "pln").ToUpperInvariant(),
                SessionStatus = "complete",
                CustomerCountry = Fit(session.Metadata?.GetValueOrDefault("country") ?? shipping?.Country, 100),
                CustomerEmail = Fit(user?.Email ?? session.CustomerDetails?.Email, 100) ?? string.Empty,
                CustomerName = Fit(user != null ? $"{user.FirstName} {user.LastName}".Trim() : session.CustomerDetails?.Name, 200),
                CustomerPhone = Fit(session.CustomerDetails?.Phone ?? user?.PhoneNumber, 100),
                ShippingAddress = Fit(JoinLines(shipping?.Line1, shipping?.Line2), 500),
                ShippingCity = Fit(shipping?.City, 200),
                ShippingState = Fit(shipping?.State, 200),
                ShippingPostalCode = Fit(shipping?.PostalCode, 20),
                ShippingCountry = Fit(shipping?.Country, 100),
                BillingAddress = Fit(JoinLines(billing?.Line1, billing?.Line2), 500),
                BillingCity = Fit(billing?.City, 200),
                BillingState = Fit(billing?.State, 200),
                BillingPostalCode = Fit(billing?.PostalCode, 20),
                BillingCountry = Fit(billing?.Country, 100),
                StripePaymentIntentId = session.PaymentIntentId ?? string.Empty,
                StripeChargeId = charge.ChargeId,
                StripeCheckoutSessionId = session.Id,
                PaidAt = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow
            };

            foreach (var line in lines)
            {
                order.OrderItems.Add(new OrderItem
                {
                    ProductVariantId = line.Variant.Id,
                    ProductName = line.Variant.Product?.Name ?? line.Variant.SKU,
                    Size = line.Variant.SizeId.HasValue ? (await _unitOfWork.Sizes.GetByIdAsync(line.Variant.SizeId.Value))?.Name : null,
                    Color = line.Variant.ColorId.HasValue ? (await _unitOfWork.Colors.GetByIdAsync(line.Variant.ColorId.Value))?.Name : null,
                    Quantity = line.Quantity,
                    UnitPrice = line.UnitPrice,
                    TotalPrice = line.UnitPrice * line.Quantity,
                    CreatedAt = DateTime.UtcNow
                });

                // Paid is paid: stock may go to zero but never below it (oversell shows up as zero stock)
                line.Variant.StockQuantity = Math.Max(0, line.Variant.StockQuantity - line.Quantity);
                line.Variant.UpdatedAt = DateTime.UtcNow;
            }

            await _unitOfWork.Orders.AddAsync(order);

            if (coupon != null && user != null)
            {
                coupon.UsageCount += 1;
                await _unitOfWork.Repository<CouponUsage>().AddAsync(new CouponUsage
                {
                    Coupon = coupon,
                    Order = order,
                    UserId = user.Id,
                    DiscountAmount = discount,
                    UsedAt = DateTime.UtcNow
                });
            }

            // Developer commission on the gross amount, recorded with every order. The Stripe fee is the actual one
            // when Stripe already has it, otherwise an estimate that charge.succeeded replaces later
            var commission = order.CommissionAmount;
            var stripeFee = charge.StripeFee ?? Math.Round(
                total * (settings?.StripeCommissionRate ?? DefaultStripeFeePercent) / 100m + (settings?.StripeFixedFee ?? DefaultStripeFixedFee),
                2, MidpointRounding.AwayFromZero);
            await _unitOfWork.DeveloperEarnings.AddAsync(new DeveloperEarnings
            {
                Order = order,
                GrossAmount = total,
                StripeProcessingFee = stripeFee,
                DeveloperCommission = commission,
                NetAmount = total - stripeFee - commission,
                EarnedAt = DateTime.UtcNow,
                PayoutStatus = PayoutStatus.Pending
            });

            if (qr != null)
            {
                qr.Status = PaymentQr.Paid;
                qr.PaidAt = DateTime.UtcNow;
                qr.Order = order;
                qr.StripeCheckoutSessionId = session.Id;
            }

            if (user == null) return order;

            // Lifetime spend and VIP tier: counted here, once per order
            user.TotalSpent += total;
            user.VipTier = VipTiers.ForTotalSpent(user.TotalSpent);

            // A QR sale has nothing to do with what the buyer keeps in their online cart
            if (qr != null) return order;

            // Take the bought lines out of the cart (anything added after paying stays)
            var boughtVariantKeys = lines.Select(l => (l.Variant.ProductId, l.Variant.SizeId, l.Variant.ColorId)).ToHashSet();
            foreach (var cartLine in await _unitOfWork.Carts.FindAsync(c => c.UserId == user.Id))
            {
                if (boughtVariantKeys.Contains((cartLine.ProductId, cartLine.SizeId, cartLine.ColorId)))
                {
                    _unitOfWork.Carts.Remove(cartLine);
                }
            }

            return order;
        }

        private async Task UpdateVipRoleAsync(ApplicationUser user)
        {
            try
            {
                var current = (await _userManager.GetRolesAsync(user)).Where(r => VipRoles.Contains(r)).ToList();
                var wanted = user.VipTier is null or VipTiers.None ? null : $"VIP{user.VipTier}";
                if (current.Count == 1 && current[0] == wanted) return;

                if (current.Count > 0) await _userManager.RemoveFromRolesAsync(user, current);
                if (wanted != null) await _userManager.AddToRoleAsync(user, wanted);
            }
            catch (Exception ex)
            {
                // The order stands; the role is cosmetic and recomputed on the next order
                _logger.LogWarning(ex, "Could not update the VIP role for user {UserId}", user.Id);
            }
        }

        // What the shopper typed on Stripe's page, clipped to its column: a paid order must never fail to save
        // because a postal code or street ran long (a postal code longer than its 20-character column once
        // refused a paid test order with "would be truncated").
        private static string? Fit(string? value, int max)
        {
            if (string.IsNullOrWhiteSpace(value))
                return value;
            var trimmed = value.Trim();
            return trimmed.Length <= max ? trimmed : trimmed[..max];
        }

        private static string? JoinLines(string? line1, string? line2) =>
            string.IsNullOrEmpty(line2) ? line1 : $"{line1}, {line2}";
    }
}

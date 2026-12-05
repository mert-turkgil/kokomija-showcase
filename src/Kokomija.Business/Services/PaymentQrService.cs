using System.Security.Cryptography;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Microsoft.Extensions.Logging;

namespace Kokomija.Services
{
    /// <summary>The keys a payment QR writes on its Checkout Session, read back by OrderFulfillmentService.</summary>
    public static class PaymentQrMetadata
    {
        public const string Token = "kokomija_qr";
    }

    /// <param name="UnitPrice">The agreed gross price; empty means the shop's price.</param>
    public record PaymentQrLineRequest(int VariantId, int Quantity, decimal? UnitPrice = null);

    /// <param name="ColourName">How a colour reads for the buyer: stored names are English.</param>
    public record PaymentQrRequest(IReadOnlyList<PaymentQrLineRequest> Lines, bool RequireAccount, string? Note, TimeSpan ValidFor,
        string? CreatedById, string? CreatedByName, Func<Color, string> ColourName, bool Ships = false, decimal DeliveryCost = 0);

    public enum PaymentQrProblem { None, NoLines, NotEnoughStock, NotOnSale, BadPrice }

    /// <param name="Item">The product a problem is about, in words.</param>
    public record PaymentQrCreated(PaymentQr? Qr, PaymentQrProblem Problem, string? Item = null, int Available = 0);

    public enum PaymentQrStartOutcome { Redirect, AlreadyPaid, Closed, NotFound }

    public record PaymentQrStart(PaymentQrStartOutcome Outcome, string? Url = null);

    public interface IPaymentQrService
    {
        Task<PaymentQrCreated> CreateAsync(PaymentQrRequest request);
        Task<PaymentQr?> FindByTokenAsync(string token);
        Task<PaymentQr?> FindAsync(int id);

        /// <summary>Opens the Stripe page for this code, reusing the one already in progress.</summary>
        Task<PaymentQrStart> StartAsync(string token, string? userId, string? email, string language, string successUrl, string cancelUrl);

        /// <returns>False when the code was already paid.</returns>
        Task<bool> CancelAsync(int id);
    }

    public class PaymentQrService : IPaymentQrService
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly IStripeService _stripe;
        private readonly ILogger<PaymentQrService> _logger;

        public PaymentQrService(IUnitOfWork unitOfWork, IStripeService stripe, ILogger<PaymentQrService> logger)
        {
            _unitOfWork = unitOfWork;
            _stripe = stripe;
            _logger = logger;
        }

        public async Task<PaymentQrCreated> CreateAsync(PaymentQrRequest request)
        {
            var wanted = request.Lines.Where(l => l.Quantity > 0).ToList();
            if (wanted.Count == 0) return new PaymentQrCreated(null, PaymentQrProblem.NoLines);
            if (request.DeliveryCost < 0) return new PaymentQrCreated(null, PaymentQrProblem.BadPrice);

            var qr = new PaymentQr
            {
                Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(),
                RequireAccount = request.RequireAccount,
                Ships = request.Ships,
                DeliveryCost = request.Ships ? request.DeliveryCost : 0,
                Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim(),
                ExpiresAt = DateTime.UtcNow.Add(request.ValidFor),
                CreatedById = request.CreatedById,
                CreatedByName = request.CreatedByName
            };

            foreach (var line in wanted)
            {
                var variant = await _unitOfWork.ProductVariants.GetByIdAsync(line.VariantId, v => v.Product, v => v.Size!, v => v.Color!);
                if (variant == null || !variant.IsActive || variant.Product == null || !variant.Product.IsActive)
                    return new PaymentQrCreated(null, PaymentQrProblem.NotOnSale);
                if (line.Quantity > variant.StockQuantity)
                    return new PaymentQrCreated(null, PaymentQrProblem.NotEnoughStock, variant.Product.Name, variant.StockQuantity);
                if (line.UnitPrice is <= 0)
                    return new PaymentQrCreated(null, PaymentQrProblem.BadPrice, variant.Product.Name);

                qr.Lines.Add(new PaymentQrLine
                {
                    ProductVariantId = variant.Id,
                    ProductName = variant.Product.Name,
                    Details = string.Join(" · ", new[] { variant.Size?.Name, variant.Color == null ? null : request.ColourName(variant.Color) }.Where(v => !string.IsNullOrEmpty(v))),
                    Quantity = line.Quantity,
                    UnitPrice = line.UnitPrice ?? variant.Price
                });
            }

            await _unitOfWork.Repository<PaymentQr>().AddAsync(qr);
            await _unitOfWork.SaveChangesAsync();
            return new PaymentQrCreated(qr, PaymentQrProblem.None);
        }

        public async Task<PaymentQr?> FindByTokenAsync(string token) =>
            (await _unitOfWork.Repository<PaymentQr>().FindAsync(q => q.Token == token, q => q.Lines)).FirstOrDefault();

        public Task<PaymentQr?> FindAsync(int id) => _unitOfWork.Repository<PaymentQr>().GetByIdAsync(id, q => q.Lines);

        public async Task<PaymentQrStart> StartAsync(string token, string? userId, string? email, string language, string successUrl, string cancelUrl)
        {
            var qr = await FindByTokenAsync(token);
            if (qr == null) return new PaymentQrStart(PaymentQrStartOutcome.NotFound);
            if (qr.Status == PaymentQr.Paid) return new PaymentQrStart(PaymentQrStartOutcome.AlreadyPaid);
            if (qr.Status != PaymentQr.Open || qr.IsExpired(DateTime.UtcNow)) return new PaymentQrStart(PaymentQrStartOutcome.Closed);

            // A second scan (or a phone that went back) continues the same payment, so one code can't be paid twice
            if (!string.IsNullOrEmpty(qr.StripeCheckoutSessionId))
            {
                var running = await _stripe.GetCheckoutSessionAsync(qr.StripeCheckoutSessionId);
                if (running.Status == "complete") return new PaymentQrStart(PaymentQrStartOutcome.AlreadyPaid);
                if (running.Status == "open") return new PaymentQrStart(PaymentQrStartOutcome.Redirect, running.Url);
            }

            var session = await _stripe.CreatePaymentQrSessionAsync(qr, userId, email, language, successUrl, cancelUrl);
            qr.StripeCheckoutSessionId = session.Id;
            await _unitOfWork.SaveChangesAsync();
            return new PaymentQrStart(PaymentQrStartOutcome.Redirect, session.Url);
        }

        public async Task<bool> CancelAsync(int id)
        {
            var qr = await FindAsync(id);
            if (qr == null || qr.Status == PaymentQr.Paid) return false;

            // Close the Stripe page too, or a phone already on it could still pay
            if (qr.Status == PaymentQr.Open && !string.IsNullOrEmpty(qr.StripeCheckoutSessionId))
            {
                var running = await _stripe.GetCheckoutSessionAsync(qr.StripeCheckoutSessionId);
                if (running.Status == "complete") return false;
                if (running.Status == "open") await _stripe.ExpireCheckoutSessionAsync(qr.StripeCheckoutSessionId);
            }

            qr.Status = PaymentQr.Cancelled;
            await _unitOfWork.SaveChangesAsync();
            _logger.LogInformation("Payment QR {QrId} cancelled", id);
            return true;
        }
    }
}

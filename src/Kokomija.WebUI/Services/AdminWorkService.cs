using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Microsoft.Extensions.Caching.Memory;

namespace Kokomija.Services
{
    /// <summary>
    /// What is waiting for the shop staff: the counts behind the admin side menu's badges and the dashboard's
    /// "to do" list. Counted in the database and kept for 30 seconds, so moving between admin pages stays quick.
    /// </summary>
    public interface IAdminWorkService
    {
        Task<AdminWorkCounts> GetCountsAsync();

        /// <summary>Forgets the kept counts: staff changed something, so the badges must show it on the next page.</summary>
        void Forget();
    }

    /// <param name="OrdersToShip">Paid orders not sent yet (fulfilment saves them as "processing").</param>
    /// <param name="ReturnsWaiting">Return requests nobody has decided on (pending or under review).</param>
    /// <param name="OutOfStock">Active products with no piece left in any variant.</param>
    /// <param name="LowStock">Active products still on sale with fewer than <see cref="AdminWorkService.LowStockLimit"/> pieces in total.</param>
    /// <param name="EmailsFailed">E-mails the mail server refused this week and nobody has sent again. A badge only: not part of <see cref="Total"/>.</param>
    public record AdminWorkCounts(int OrdersToShip, int ReturnsWaiting, int OutOfStock, int LowStock, int ReviewsWaiting, int SupportWaiting, int EmailsFailed = 0)
    {
        public int Total => OrdersToShip + ReturnsWaiting + OutOfStock + LowStock + ReviewsWaiting + SupportWaiting;
    }

    public class AdminWorkService : IAdminWorkService
    {
        public const int LowStockLimit = 10;
        private const string CacheKey = "admin:work-counts";

        private readonly IUnitOfWork _unitOfWork;
        private readonly IMemoryCache _cache;
        private readonly ILogger<AdminWorkService> _logger;

        public AdminWorkService(IUnitOfWork unitOfWork, IMemoryCache cache, ILogger<AdminWorkService> logger)
        {
            _unitOfWork = unitOfWork;
            _cache = cache;
            _logger = logger;
        }

        public void Forget() => _cache.Remove(CacheKey);

        public async Task<AdminWorkCounts> GetCountsAsync()
        {
            if (_cache.TryGetValue(CacheKey, out AdminWorkCounts? cached) && cached != null)
                return cached;

            try
            {
                var weekAgo = DateTime.UtcNow - EmailKinds.ResendWindow;
                var counts = new AdminWorkCounts(
                    await _unitOfWork.Orders.CountAsync(o => o.PaymentStatus == "paid" && (o.OrderStatus == "processing" || o.OrderStatus == "pending")),
                    await _unitOfWork.ReturnRequests.CountAsync(r => r.Status == ReturnRequestStatus.Pending || r.Status == ReturnRequestStatus.UnderReview),
                    await _unitOfWork.Products.CountAsync(p => p.IsActive && !p.Variants.Any(v => v.StockQuantity > 0)),
                    await _unitOfWork.Products.CountAsync(p => p.IsActive && p.Variants.Any(v => v.StockQuantity > 0)
                        && p.Variants.Sum(v => v.StockQuantity) < LowStockLimit),
                    await _unitOfWork.ProductReviews.CountAsync(r => r.Status == ReviewStatus.Pending),
                    await _unitOfWork.Repository<SupportTicket>().CountAsync(t => t.Status == SupportStatus.WaitingForShop),
                    await _unitOfWork.Repository<EmailLog>().CountAsync(e => e.Status == EmailLogStatus.Failed && e.ResentAt == null && e.CreatedAt >= weekAgo));
                _cache.Set(CacheKey, counts, TimeSpan.FromSeconds(30));
                return counts;
            }
            catch (Exception ex)
            {
                // The menu still works without its badges
                _logger.LogError(ex, "Admin work counts could not be read");
                return new AdminWorkCounts(0, 0, 0, 0, 0, 0);
            }
        }
    }
}

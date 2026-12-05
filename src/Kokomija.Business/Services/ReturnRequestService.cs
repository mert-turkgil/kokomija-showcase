using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Models.ViewModels.ReturnRequest;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Kokomija.Services
{
    public interface IReturnRequestService
    {
        Task<(bool Success, string Message, int? ReturnRequestId)> CreateReturnRequestAsync(CreateReturnRequestDto dto, string userId);
        Task<ReturnRequestDetailsDto?> GetReturnRequestDetailsAsync(int id);
        Task<List<ReturnRequestListDto>> GetAllReturnRequestsAsync();
        Task<List<ReturnRequestListDto>> GetReturnRequestsByUserAsync(string userId);
        Task<List<OrderItemDto>> GetEligibleItemsForReturnAsync(string userId);
        Task<(bool Success, string Message)> ReviewReturnRequestAsync(ReviewReturnRequestDto dto, string reviewerId);

        /// <summary>Whether this order can still be sent back. A sale at the stall can't: it wasn't made at a distance.</summary>
        Task<ReturnChance> WindowAsync(Order order);

        /// <summary>Pieces of each order line that can still go back: bought, less those on a return that wasn't refused or called off.</summary>
        Task<Dictionary<int, int>> PiecesLeftAsync(Order order);

        /// <summary>Staff saw the parcel or the proof of posting: the refund can go now, for everything in that parcel.</summary>
        Task<(bool Success, string Message)> MarkArrivedAsync(int id, string staffId);

        /// <summary>The one e-mail that confirms a withdrawal, however many items the form held.</summary>
        Task ConfirmReceivedAsync(IReadOnlyList<int> returnRequestIds);
        Task<ReturnRequestsViewModel> GetReturnRequestsStatisticsAsync();
    }

    public class ReturnRequestService : IReturnRequestService
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly IEmailService _emailService;
        private readonly ILogger<ReturnRequestService> _logger;
        private readonly IOrderRefundService _refunds;
        private readonly ILocalizationService _l;
        private readonly IOrderNotifier _notify;
        private readonly ICompanyProfileService _company;

        public ReturnRequestService(
            IUnitOfWork unitOfWork,
            IEmailService emailService,
            ILogger<ReturnRequestService> logger,
            IOrderRefundService refunds,
            ILocalizationService localizer,
            IOrderNotifier notify,
            ICompanyProfileService company)
        {
            _notify = notify;
            _company = company;
            _unitOfWork = unitOfWork;
            _emailService = emailService;
            _logger = logger;
            _refunds = refunds;
            _l = localizer;
        }

        public async Task<(bool Success, string Message, int? ReturnRequestId)> CreateReturnRequestAsync(CreateReturnRequestDto dto, string userId)
        {
            try
            {
                // Validate order item belongs to user
                var orderItem = await _unitOfWork.Repository<OrderItem>().Query()
                    .Include(oi => oi.Order)
                        .ThenInclude(o => o.OrderItems)
                    .Include(oi => oi.ProductVariant)
                        .ThenInclude(pv => pv.Product)
                    .FirstOrDefaultAsync(oi => oi.Id == dto.OrderItemId && oi.Order.UserId == userId);

                if (orderItem == null)
                    return (false, "Order item not found or does not belong to you.", null);

                var order = orderItem.Order;
                if (!(await WindowAsync(order)).Open)
                    return (false, "Return period has expired. Requests are accepted within 14 days.", null);

                var alreadyBack = (await LivePiecesAsync(order.Id)).GetValueOrDefault(dto.OrderItemId);
                var pieces = dto.Quantity ?? orderItem.Quantity - alreadyBack;
                if (pieces < 1 || alreadyBack + pieces > orderItem.Quantity)
                    return (false, "These pieces are already on a return.", null);

                // Create return request
                var returnRequest = new Entity.ReturnRequest
                {
                    OrderId = dto.OrderId,
                    OrderItemId = dto.OrderItemId,
                    UserId = userId,
                    Reason = dto.Reason,
                    Description = dto.Description,
                    RequestedAmount = ReturnMoney.PaidForPieces(order, dto.OrderItemId, pieces, alreadyBack),
                    Quantity = pieces,
                    ParcelKey = dto.ParcelKey,
                    Status = ReturnRequestStatus.Pending,
                    RequestedAt = DateTime.UtcNow
                };

                await _unitOfWork.Repository<Entity.ReturnRequest>().AddAsync(returnRequest);
                await _unitOfWork.SaveChangesAsync();

                // Add status history
                var statusHistory = new ReturnStatusHistory
                {
                    ReturnRequestId = returnRequest.Id,
                    Status = ReturnRequestStatus.Pending,
                    Notes = "Return request created by customer",
                    ChangedBy = userId,
                    ChangedAt = DateTime.UtcNow
                };
                await _unitOfWork.Repository<Entity.ReturnStatusHistory>().AddAsync(statusHistory);

                foreach (var file in dto.PhotoFiles)
                    await _unitOfWork.Repository<Entity.ReturnRequestImage>().AddAsync(new ReturnRequestImage { ReturnRequestId = returnRequest.Id, ImageUrl = file, UploadedAt = DateTime.UtcNow });

                await _unitOfWork.SaveChangesAsync();

// Send notification to admins
                await _emailService.SendNewReturnRequestNotificationToAdminsAsync(returnRequest.Id);

                _logger.LogInformation("Return request {ReturnRequestId} created by user {UserId}", returnRequest.Id, userId);

                return (true, "Return request submitted successfully. You will be notified once it's reviewed.", returnRequest.Id);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error creating return request for user {UserId}", userId);
                return (false, "An error occurred while submitting your return request. Please try again.", null);
            }
        }

        public async Task<ReturnRequestDetailsDto?> GetReturnRequestDetailsAsync(int id)
        {
            var returnRequest = await _unitOfWork.ReturnRequests.Query()
                .Include(rr => rr.Order)
                    .ThenInclude(o => o.OrderItems)
                .Include(rr => rr.OrderItem)
                    .ThenInclude(oi => oi.ProductVariant)
                        .ThenInclude(pv => pv.Product)
                            .ThenInclude(p => p.Images)
                .Include(rr => rr.User)
                .Include(rr => rr.Reviewer)
                .Include(rr => rr.Images)
                .Include(rr => rr.StatusHistory)
                    .ThenInclude(sh => sh.User)
                .FirstOrDefaultAsync(rr => rr.Id == id);

            if (returnRequest == null)
                return null;

            // Delivery goes back with the last refund of a whole order, up to the cheapest option for that country
            var order = returnRequest.Order;
            var pieces = returnRequest.Quantity ?? returnRequest.OrderItem.Quantity;
            var refunded = PiecesPerLine(order, await _unitOfWork.ReturnRequests.Query()
                .Where(rr => rr.OrderId == order.Id && rr.Id != id && rr.Status == ReturnRequestStatus.Completed)
                .ToListAsync());
            var lastOfOrder = order.OrderItems.All(i => refunded.GetValueOrDefault(i.Id) + (i.Id == returnRequest.OrderItemId ? pieces : 0) >= i.Quantity);
            var cheapest = await _unitOfWork.Repository<Entity.ShippingRate>().Query()
                .Where(r => r.IsActive && (r.CountryCode == null || r.CountryCode == order.ShippingCountry))
                .MinAsync(r => (decimal?)r.BasePrice);

            return new ReturnRequestDetailsDto
            {
                SuggestedRefund = ReturnMoney.Suggest(order, returnRequest.OrderItemId, lastOfOrder, cheapest, pieces, refunded.GetValueOrDefault(returnRequest.OrderItemId)),
                DeliveryInRefund = lastOfOrder ? ReturnMoney.DeliveryBack(order, cheapest) : 0,
                RefundBy = ReturnWindow.LastDayAfter(returnRequest.RequestedAt),
                Id = returnRequest.Id,
                OrderId = returnRequest.OrderId,
                OrderNumber = returnRequest.Order.OrderNumber,
                OrderItemId = returnRequest.OrderItemId,
                ProductName = returnRequest.OrderItem.ProductVariant.Product.Name,
                ProductImageUrl = returnRequest.OrderItem.ProductVariant.Product.Images.FirstOrDefault()?.ImageUrl,
                ProductPrice = returnRequest.OrderItem.UnitPrice,
                Quantity = pieces,
                CustomerName = $"{returnRequest.User.FirstName} {returnRequest.User.LastName}",
                CustomerEmail = returnRequest.User.Email!,
                Reason = returnRequest.Reason,
                Description = returnRequest.Description,
                RequestedAmount = returnRequest.RequestedAmount,
                Status = returnRequest.Status,
                RequestedAt = returnRequest.RequestedAt,
                ReviewedAt = returnRequest.ReviewedAt,
                ReviewerName = returnRequest.Reviewer != null ? $"{returnRequest.Reviewer.FirstName} {returnRequest.Reviewer.LastName}" : null,
                ReviewNotes = returnRequest.ReviewNotes,
                StripeRefundId = returnRequest.StripeRefundId,
                RefundedAmount = returnRequest.RefundedAmount,
                RefundedAt = returnRequest.RefundedAt,
                ImageIds = returnRequest.Images.Select(i => i.Id).ToList(),
                ParcelMates = returnRequest.ParcelKey == null ? new() : await _unitOfWork.ReturnRequests.Query()
                    .Where(rr => rr.ParcelKey == returnRequest.ParcelKey && rr.Id != id)
                    .OrderBy(rr => rr.Id)
                    .Select(rr => new ParcelMateDto(rr.Id, rr.OrderItem.ProductName, rr.Status))
                    .ToListAsync(),
                StatusHistory = returnRequest.StatusHistory
                    .OrderByDescending(sh => sh.ChangedAt)
                    .Select(sh => new ReturnStatusHistoryDto
                    {
                        Id = sh.Id,
                        Status = sh.Status,
                        Notes = sh.Notes,
                        ChangedBy = $"{sh.User.FirstName} {sh.User.LastName}",
                        ChangedAt = sh.ChangedAt
                    }).ToList()
            };
        }

        public async Task<List<ReturnRequestListDto>> GetAllReturnRequestsAsync()
        {
            return await _unitOfWork.ReturnRequests.Query()
                .Include(rr => rr.Order)
                .Include(rr => rr.OrderItem)
                    .ThenInclude(oi => oi.ProductVariant)
                        .ThenInclude(pv => pv.Product)
                            .ThenInclude(p => p.Images)
                .Include(rr => rr.User)
                .Include(rr => rr.Images)
                .OrderByDescending(rr => rr.RequestedAt)
                .Select(rr => new ReturnRequestListDto
                {
                    Id = rr.Id,
                    OrderId = rr.OrderId,
                    OrderNumber = rr.Order.OrderNumber,
                    ProductName = rr.OrderItem.ProductVariant.Product.Name,
                    ProductImageUrl = rr.OrderItem.ProductVariant.Product.Images.FirstOrDefault()!.ImageUrl,
                    CustomerName = rr.User.FirstName + " " + rr.User.LastName,
                    CustomerEmail = rr.User.Email!,
                    Reason = rr.Reason,
                    RequestedAmount = rr.RequestedAmount,
                    Status = rr.Status,
                    RequestedAt = rr.RequestedAt,
                    HasImages = rr.Images.Any()
                })
                .ToListAsync();
        }

        public async Task<List<ReturnRequestListDto>> GetReturnRequestsByUserAsync(string userId)
        {
            return await _unitOfWork.ReturnRequests.Query()
                .Include(rr => rr.Order)
                .Include(rr => rr.OrderItem)
                    .ThenInclude(oi => oi.ProductVariant)
                        .ThenInclude(pv => pv.Product)
                            .ThenInclude(p => p.Images)
                .Include(rr => rr.Images)
                .Where(rr => rr.UserId == userId)
                .OrderByDescending(rr => rr.RequestedAt)
                .Select(rr => new ReturnRequestListDto
                {
                    Id = rr.Id,
                    OrderId = rr.OrderId,
                    OrderNumber = rr.Order.OrderNumber,
                    ProductName = rr.OrderItem.ProductVariant.Product.Name,
                    ProductImageUrl = rr.OrderItem.ProductVariant.Product.Images.FirstOrDefault()!.ImageUrl,
                    CustomerName = rr.User.FirstName + " " + rr.User.LastName,
                    CustomerEmail = rr.User.Email!,
                    Reason = rr.Reason,
                    RequestedAmount = rr.RequestedAmount,
                    Status = rr.Status,
                    RequestedAt = rr.RequestedAt,
                    HasImages = rr.Images.Any()
                })
                .ToListAsync();
        }

        public async Task<List<OrderItemDto>> GetEligibleItemsForReturnAsync(string userId)
        {
            var thirtyDaysAgo = DateTime.UtcNow.AddDays(-30);

            var orderItems = await _unitOfWork.Repository<OrderItem>().Query()
                .Include(oi => oi.Order)
                .Include(oi => oi.ProductVariant)
                    .ThenInclude(pv => pv.Product)
                        .ThenInclude(p => p.Images)
                .Where(oi => oi.Order.UserId == userId && 
                            oi.Order.PaymentStatus == "paid" &&
                            oi.Order.CreatedAt >= thirtyDaysAgo)
                .ToListAsync();

            var returnRequestItems = await _unitOfWork.ReturnRequests.Query()
                .Where(rr => rr.UserId == userId)
                .Select(rr => rr.OrderItemId)
                .ToListAsync();

            return orderItems.Select(oi => new OrderItemDto
            {
                OrderId = oi.OrderId,
                OrderNumber = oi.Order.OrderNumber,
                OrderItemId = oi.Id,
                ProductName = oi.ProductVariant.Product.Name,
                ProductImageUrl = oi.ProductVariant.Product.Images.FirstOrDefault()?.ImageUrl,
                Price = oi.UnitPrice,
                Quantity = oi.Quantity,
                Total = oi.UnitPrice * oi.Quantity,
                OrderDate = oi.Order.CreatedAt,
                CanReturn = !returnRequestItems.Contains(oi.Id),
                CannotReturnReason = returnRequestItems.Contains(oi.Id) ? "Return request already exists" : null
            }).ToList();
        }

        /// <summary>
        /// The staff's decision on a return. Approving refunds through OrderRefundService first (the same rule as the
        /// Stripe webhook: cumulative total, proportional commission), so a refused refund changes nothing; the
        /// request is completed only after the money has moved. <paramref name="reviewerId"/> is the user's id.
        /// </summary>
        public async Task<ReturnChance> WindowAsync(Order order)
        {
            if (await _unitOfWork.Repository<PaymentQr>().Query().AnyAsync(q => q.OrderId == order.Id && !q.Ships))
                return new(false, null);
            return ReturnWindow.Check(order.OrderStatus, order.DeliveredAt);
        }

        public async Task<Dictionary<int, int>> PiecesLeftAsync(Order order)
        {
            var live = await LivePiecesAsync(order.Id);
            return order.OrderItems.ToDictionary(i => i.Id, i => Math.Max(0, i.Quantity - live.GetValueOrDefault(i.Id)));
        }

        private async Task<Dictionary<int, int>> LivePiecesAsync(int orderId)
        {
            var order = await _unitOfWork.Orders.Query().Include(o => o.OrderItems).FirstAsync(o => o.Id == orderId);
            return PiecesPerLine(order, await _unitOfWork.ReturnRequests.Query()
                .Where(rr => rr.OrderId == orderId && rr.Status != ReturnRequestStatus.Cancelled && rr.Status != ReturnRequestStatus.Rejected)
                .ToListAsync());
        }

        // An old request has no count of its own: it took the whole line
        private static Dictionary<int, int> PiecesPerLine(Order order, IEnumerable<Entity.ReturnRequest> requests)
        {
            var bought = order.OrderItems.ToDictionary(i => i.Id, i => i.Quantity);
            return requests
                .GroupBy(rr => rr.OrderItemId)
                .ToDictionary(g => g.Key, g => g.Sum(rr => rr.Quantity ?? bought.GetValueOrDefault(rr.OrderItemId)));
        }

        public async Task<(bool Success, string Message)> MarkArrivedAsync(int id, string staffId)
        {
            var returnRequest = await _unitOfWork.ReturnRequests.Query()
                .Include(rr => rr.Order)
                .FirstOrDefaultAsync(rr => rr.Id == id);
            if (returnRequest == null) return (false, _l["AdminReturn_NotFound"]);
            if (returnRequest.Status != ReturnRequestStatus.Pending) return (false, _l["AdminReturn_AlreadyDecided"]);

            // One parcel arrives once, however many items came on the form
            var parcel = returnRequest.ParcelKey == null ? new List<Entity.ReturnRequest> { returnRequest } : await _unitOfWork.ReturnRequests.Query()
                .Where(rr => rr.ParcelKey == returnRequest.ParcelKey && rr.Status == ReturnRequestStatus.Pending)
                .ToListAsync();

            foreach (var request in parcel)
            {
                request.Status = ReturnRequestStatus.UnderReview;
                await _unitOfWork.Repository<Entity.ReturnStatusHistory>().AddAsync(new ReturnStatusHistory
                {
                    ReturnRequestId = request.Id,
                    Status = ReturnRequestStatus.UnderReview,
                    ChangedBy = staffId,
                    ChangedAt = DateTime.UtcNow
                });
            }
            await _unitOfWork.SaveChangesAsync();

            await _notify.ReturnUnderWayAsync(returnRequest.Order, returnRequest.RequestedAt);
            return (true, _l["AdminReturn_ArrivedDone"]);
        }

        public async Task ConfirmReceivedAsync(IReadOnlyList<int> returnRequestIds)
        {
            var requests = await _unitOfWork.ReturnRequests.Query()
                .Include(rr => rr.Order)
                .Include(rr => rr.OrderItem)
                .Where(rr => returnRequestIds.Contains(rr.Id))
                .ToListAsync();
            if (requests.Count == 0) return;

            var company = await _company.GetAsync();
            await _notify.ReturnReceivedAsync(requests[0].Order, requests.Select(r => $"{r.OrderItem.ProductName} × {r.Quantity ?? r.OrderItem.Quantity}").ToList(), requests[0].RequestedAt, company.ReturnsTo);
        }

        public async Task<(bool Success, string Message)> ReviewReturnRequestAsync(ReviewReturnRequestDto dto, string reviewerId)
        {
            try
            {
                var returnRequest = await _unitOfWork.ReturnRequests.Query()
                    .Include(rr => rr.Order)
                    .Include(rr => rr.OrderItem)
                    .Include(rr => rr.User)
                    .FirstOrDefaultAsync(rr => rr.Id == dto.ReturnRequestId);

                if (returnRequest == null)
                    return (false, _l["AdminReturn_NotFound"]);

                if (returnRequest.Status != ReturnRequestStatus.Pending && returnRequest.Status != ReturnRequestStatus.UnderReview)
                    return (false, _l["AdminReturn_AlreadyDecided"]);

                // The law lets the shop hold the money only until it has the parcel or the proof of posting
                if (dto.Approve && returnRequest.Status != ReturnRequestStatus.UnderReview)
                    return (false, _l["AdminReturn_WaitForParcel"]);

                var now = DateTime.UtcNow;
                var notesBefore = returnRequest.ReviewNotes;
                returnRequest.ReviewedAt = now;
                returnRequest.ReviewedBy = reviewerId;
                returnRequest.ReviewNotes = dto.ReviewNotes;

                if (dto.Approve)
                {
                    var amount = dto.RefundAmount ?? returnRequest.RequestedAmount;
                    var refund = await _refunds.RefundAsync(returnRequest.OrderId, amount, "requested_by_customer", $"return {returnRequest.Id}");
                    if (!refund.Success)
                    {
                        // Nothing was refunded: the request stays open for another try
                        returnRequest.ReviewedAt = null;
                        returnRequest.ReviewedBy = null;
                        returnRequest.ReviewNotes = notesBefore;
                        return (false, refund.Problem switch
                        {
                            RefundProblem.AmountInvalid => string.Format(_l["AdminReturn_AmountTooHigh"], OrderRefundService.Refundable(returnRequest.Order).ToString("N2", System.Globalization.CultureInfo.GetCultureInfo("pl-PL"))),
                            RefundProblem.NothingLeft => _l["AdminOrder_RefundNothingLeft"],
                            RefundProblem.DemoOrder => _l["AdminOrder_RefundDemo"],
                            RefundProblem.NotPaid => _l["AdminOrder_RefundNotPaid"],
                            RefundProblem.Stripe => string.Format(_l["AdminOrder_RefundStripe"], refund.StripeMessage),
                            _ => _l["AdminProducts_SaveFailed"]
                        });
                    }

                    returnRequest.Status = ReturnRequestStatus.Completed;
                    returnRequest.StripeRefundId = returnRequest.Order.StripeRefundId;
                    returnRequest.RefundedAmount = amount;
                    returnRequest.RefundedAt = now;
                    await _unitOfWork.Repository<Entity.PaymentTransaction>().AddAsync(new PaymentTransaction
                    {
                        OrderId = returnRequest.OrderId,
                        ReturnRequestId = returnRequest.Id,
                        Type = TransactionType.Refund,
                        Amount = amount,
                        Currency = "PLN",
                        StripeRefundId = returnRequest.StripeRefundId,
                        Status = TransactionStatus.Succeeded,
                        ProcessedAt = now,
                        CreatedAt = now
                    });

                    // The returned pieces are back on the shelf when the staff say they can be sold again
                    if (dto.Restock)
                    {
                        var variant = await _unitOfWork.ProductVariants.GetByIdAsync(returnRequest.OrderItem.ProductVariantId);
                        if (variant != null)
                            variant.StockQuantity += returnRequest.Quantity ?? returnRequest.OrderItem.Quantity;
                    }
                }
                else
                {
                    returnRequest.Status = ReturnRequestStatus.Rejected;
                }

                await _unitOfWork.Repository<Entity.ReturnStatusHistory>().AddAsync(new ReturnStatusHistory
                {
                    ReturnRequestId = returnRequest.Id,
                    Status = returnRequest.Status,
                    Notes = dto.ReviewNotes ?? dto.CustomerMessage,
                    ChangedBy = reviewerId,
                    ChangedAt = now
                });
                await _unitOfWork.SaveChangesAsync();

                // The decision stands even when the e-mail doesn't go out: the notifier logs that and carries on
                if (dto.Approve)
                    await _notify.ReturnRefundedAsync(returnRequest.Order, returnRequest.OrderItem.ProductName, returnRequest.RefundedAmount ?? 0, dto.CustomerMessage);
                else
                    await _notify.ReturnRefusedAsync(returnRequest.Order, returnRequest.OrderItem.ProductName, dto.CustomerMessage);

_logger.LogInformation("Return request {ReturnRequestId} {Action} by {ReviewerId}",
                    returnRequest.Id, dto.Approve ? "approved" : "rejected", reviewerId);
                return (true, dto.Approve ? _l["AdminReturn_ApprovedDone"] : _l["AdminReturn_RejectedDone"]);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error reviewing return request {ReturnRequestId}", dto.ReturnRequestId);
                return (false, _l["AdminProducts_SaveFailed"]);
            }
        }

        public async Task<ReturnRequestsViewModel> GetReturnRequestsStatisticsAsync()
        {
            var allRequests = await GetAllReturnRequestsAsync();

            return new ReturnRequestsViewModel
            {
                ReturnRequests = allRequests,
                TotalCount = allRequests.Count,
                PendingCount = allRequests.Count(r => r.Status == ReturnRequestStatus.Pending || r.Status == ReturnRequestStatus.UnderReview),
                ApprovedCount = allRequests.Count(r => r.Status == ReturnRequestStatus.Approved),
                RejectedCount = allRequests.Count(r => r.Status == ReturnRequestStatus.Rejected),
                CompletedCount = allRequests.Count(r => r.Status == ReturnRequestStatus.Completed),
                TotalRefundedAmount = await _unitOfWork.ReturnRequests.Query()
                    .Where(r => r.Status == ReturnRequestStatus.Completed && r.RefundedAmount.HasValue)
                    .SumAsync(r => r.RefundedAmount!.Value)
            };
        }
    }
}

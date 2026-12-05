using Microsoft.AspNetCore.RateLimiting;
using Ganss.Xss;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace Kokomija.Controllers
{
    [Route("[controller]")]
    public class ReviewController : Controller
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly ILogger<ReviewController> _logger;
        private readonly ILocalizationService _localizationService;
        private readonly IReviewWordList _words;
        private readonly IAdminWorkService _work;

        public ReviewController(
            IUnitOfWork unitOfWork, 
            ILogger<ReviewController> logger,
            ILocalizationService localizationService,
            IReviewWordList words,
            IAdminWorkService work)
        {
            _words = words;
            _work = work;
            _unitOfWork = unitOfWork;
            _logger = logger;
            _localizationService = localizationService;
        }

        [HttpPost("Create")]
        [Authorize]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("forms")]
        public async Task<IActionResult> Create([FromBody] ReviewCreateModel? model)
        {
            if (model == null) return BadRequest();

            try
            {
                // Plain text, as on most shops: any markup is dropped and the page shows the text encoded
                var comment = ReviewText.ToPlain(model.Comment);
                if (model.Rating < 1 || model.Rating > 5)
                {
                    return Json(new { success = false, message = _localizationService.GetString("Review_PickRating") });
                }
                if (comment.Length < 3)
                {
                    return Json(new { success = false, message = _localizationService.GetString("Review_WriteSomething") });
                }

                // Stopped before anything is saved. The message names the kind of problem, never the word
                var problem = ReviewContentFilter.Check(comment, await _words.GetAsync());
                if (problem != null)
                {
                    return Json(new { success = false, message = _localizationService.GetString($"Review_Blocked{problem}") });
                }

                var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
                if (string.IsNullOrEmpty(userId))
                {
                    return Json(new { success = false, message = _localizationService.GetString("Review_LoginRequired") });
                }

                // Get the product to check ProductGroup
                var product = await _unitOfWork.Products.GetByIdAsync(model.ProductId);
                if (product == null)
                {
                    return Json(new { success = false, message = _localizationService.GetString("Product_NotFound") });
                }

                // Check if user has already reviewed this product OR any product in the same group
                ProductReview? existingReview = null;
                if (product.ProductGroupId.HasValue)
                {
                    existingReview = await _unitOfWork.ProductReviews.GetUserReviewForProductGroupAsync(userId, product.ProductGroupId.Value);
                }
                else
                {
                    existingReview = await _unitOfWork.ProductReviews.GetUserReviewForProductAsync(userId, model.ProductId);
                }
                
                // A rejected review can be written again: it goes back to staff as the same row
                if (existingReview?.Status == ReviewStatus.Rejected)
                {
                    existingReview.Rating = model.Rating;
                    existingReview.Comment = comment;
                    existingReview.Status = ReviewStatus.Pending;
                    existingReview.RejectReason = null;
                    existingReview.ReviewedAt = null;
                    existingReview.ReviewedBy = null;
                    existingReview.UpdatedAt = DateTime.UtcNow;
                    await _unitOfWork.SaveChangesAsync();
                    _work.Forget();
                    return Json(new { success = true, message = _localizationService.GetString("Review_SubmitSuccess") });
                }

                if (existingReview != null)
                {
                    return Json(new { success = false, message = _localizationService.GetString("Review_AlreadyReviewed") });
                }

                // Check if user has purchased the product or any product in the same group
                bool hasPurchased;
                if (product.ProductGroupId.HasValue)
                {
                    hasPurchased = await _unitOfWork.ProductReviews.HasUserPurchasedProductGroupAsync(userId, product.ProductGroupId.Value);
                }
                else
                {
                    hasPurchased = await _unitOfWork.ProductReviews.HasUserPurchasedProductAsync(userId, model.ProductId);
                }

                if (!hasPurchased)
                {
                    return Json(new { success = false, message = _localizationService.GetString("Review_MustPurchaseFirst") });
                }

                var review = new ProductReview
                {
                    ProductId = model.ProductId,
                    UserId = userId,
                    Rating = model.Rating,
                    Comment = comment,
                    IsVerifiedPurchase = true, // Always verified since we check purchase
                    Status = ReviewStatus.Pending,
                    IsVisible = false,
                    CreatedAt = DateTime.UtcNow
                };

                await _unitOfWork.ProductReviews.AddAsync(review);
                await _unitOfWork.SaveChangesAsync();
                _work.Forget();

                _logger.LogInformation("User {UserId} created review {ReviewId} for product {ProductId}", userId, review.Id, model.ProductId);

                return Json(new { success = true, message = _localizationService.GetString("Review_SubmitSuccess") });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error creating review for product {ProductId}", model.ProductId);
                return Json(new { success = false, message = _localizationService.GetString("Error_Generic") });
            }
        }
        
        public class ReviewCreateModel
        {
            public int ProductId { get; set; }
            public decimal Rating { get; set; }
            public string Comment { get; set; } = string.Empty;
        }
    }
}

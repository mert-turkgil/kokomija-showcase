using System.Security.Claims;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Models.ViewModels.Admin;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Kokomija.Controllers;

/// <summary>
/// Reviews wait here before they're published. The words stay the customer's: staff publish, reject for a listed reason, or
/// reply, and never edit or delete them.
/// </summary>
[Authorize(Roles = StaffRoles.Content)]
public class AdminReviewsController : Controller
{
    private const int PageSize = 20;

    private readonly IUnitOfWork _unitOfWork;
    private readonly ILocalizationService _l;
    private readonly IAdminWorkService _work;
    private readonly IReviewWordList _words;

    public AdminReviewsController(IUnitOfWork unitOfWork, ILocalizationService localizer, IAdminWorkService work, IReviewWordList words)
    {
        _unitOfWork = unitOfWork;
        _l = localizer;
        _work = work;
        _words = words;
    }

    public async Task<IActionResult> Index(string tab = "waiting", int page = 1)
    {
        var status = tab switch
        {
            "published" => ReviewStatus.Approved,
            "rejected" => ReviewStatus.Rejected,
            _ => ReviewStatus.Pending
        };

        var waiting = await _unitOfWork.ProductReviews.CountAsync(r => r.Status == ReviewStatus.Pending);
        var published = await _unitOfWork.ProductReviews.CountAsync(r => r.Status == ReviewStatus.Approved);
        var rejected = await _unitOfWork.ProductReviews.CountAsync(r => r.Status == ReviewStatus.Rejected);
        var inTab = status == ReviewStatus.Pending ? waiting : status == ReviewStatus.Approved ? published : rejected;

        var pages = Math.Max(1, (int)Math.Ceiling(inTab / (double)PageSize));
        page = Math.Clamp(page, 1, pages);

        var rows = await _unitOfWork.ProductReviews.GetForAdminAsync(status, (page - 1) * PageSize, PageSize);

        return View(new AdminReviewsViewModel
        {
            Tab = tab is "published" or "rejected" ? tab : "waiting",
            Waiting = waiting,
            Published = published,
            Rejected = rejected,
            Page = page,
            Pages = pages,
            BlockedWords = string.Join('\n', await _words.GetAsync()),
            Reviews = rows.Select(r => new AdminReviewRow(
                r.Id, r.ProductId, r.Product?.Name ?? $"#{r.ProductId}", CustomerName(r.User),
                r.Rating, ReviewText.ToPlain(r.Comment), r.IsVerifiedPurchase, r.Status, r.RejectReason, r.AdminReply, r.CreatedAt)).ToList()
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Approve(int id, string tab = "waiting", int page = 1)
    {
        var review = await _unitOfWork.ProductReviews.GetByIdAsync(id);
        if (review == null) return NotFound();

        await DecideAsync(review, ReviewStatus.Approved, null);
        TempData["ReviewsNotice"] = _l["AdminReviews_ApprovedDone"];
        return RedirectToAction(nameof(Index), new { tab, page });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Reject(int id, string? reason, string tab = "waiting", int page = 1)
    {
        var review = await _unitOfWork.ProductReviews.GetByIdAsync(id);
        if (review == null) return NotFound();

        if (reason == null || !ReviewRules.RejectReasons.Contains(reason))
        {
            TempData["ReviewsError"] = _l["AdminReviews_PickReason"];
            return RedirectToAction(nameof(Index), new { tab, page });
        }

        await DecideAsync(review, ReviewStatus.Rejected, reason);
        TempData["ReviewsNotice"] = _l["AdminReviews_RejectedDone"];
        return RedirectToAction(nameof(Index), new { tab, page });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Reply(int id, string? reply, string tab = "published", int page = 1)
    {
        var review = await _unitOfWork.ProductReviews.GetByIdAsync(id);
        if (review == null) return NotFound();

        var text = ReviewText.ToPlain(reply);
        if (text.Length > 1000)
        {
            TempData["ReviewsError"] = _l["AdminReviews_ReplyTooLong"];
            return RedirectToAction(nameof(Index), new { tab, page });
        }

        review.AdminReply = text.Length == 0 ? null : text;
        review.AdminReplyBy = text.Length == 0 ? null : User.FindFirstValue(ClaimTypes.NameIdentifier);
        review.AdminReplyAt = text.Length == 0 ? null : DateTime.UtcNow;
        review.UpdatedAt = DateTime.UtcNow;
        await _unitOfWork.SaveChangesAsync();

        TempData["ReviewsNotice"] = _l[text.Length == 0 ? "AdminReviews_ReplyRemoved" : "AdminReviews_ReplySaved"];
        return RedirectToAction(nameof(Index), new { tab, page });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Words(string? words, string tab = "waiting")
    {
        await _words.SaveAsync(words);
        TempData["ReviewsNotice"] = _l["AdminReviews_WordsSaved"];
        return RedirectToAction(nameof(Index), new { tab });
    }

    // IsVisible is what every public page reads, so it always follows the decision
    private async Task DecideAsync(ProductReview review, ReviewStatus status, string? reason)
    {
        review.Status = status;
        review.IsVisible = status == ReviewStatus.Approved;
        review.RejectReason = reason;
        review.ReviewedAt = DateTime.UtcNow;
        review.ReviewedBy = User.FindFirstValue(ClaimTypes.NameIdentifier);
        review.UpdatedAt = DateTime.UtcNow;
        await _unitOfWork.SaveChangesAsync();
        _work.Forget();
    }

    private string CustomerName(ApplicationUser? user)
    {
        if (user == null) return _l["AdminReviews_NoCustomer"];
        var name = $"{user.FirstName} {user.LastName}".Trim();
        return name.Length > 0 ? name : user.Email ?? _l["AdminReviews_NoCustomer"];
    }
}

using System.Globalization;
using System.Security.Claims;
using Kokomija.Entity;
using Kokomija.Models.ViewModels.ReturnRequest;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Kokomija.Controllers;

/// <summary>
/// Returns for the shop staff: the list by what still needs doing, and one request with what the customer sent. A return
/// waits for the parcel (or the proof of posting), then refunds at once (OrderRefundService). Rejecting asks for the
/// reason the customer will read.
/// </summary>
// Packing and customer service see returns and mark a parcel arrived; the refund decision is the shop's own staff's
[Authorize(Roles = StaffRoles.Orders)]
public class AdminReturnsController : Controller
{
    private readonly IReturnRequestService _returns;
    private readonly ILocalizationService _l;
    private readonly IWebHostEnvironment _environment;
    private readonly IAdminWorkService _work;

    public AdminReturnsController(IReturnRequestService returns, ILocalizationService localizer, IWebHostEnvironment environment, IAdminWorkService work)
    {
        _work = work;
        _returns = returns;
        _l = localizer;
        _environment = environment;
    }

    public async Task<IActionResult> Index(string? tab = null)
    {
        var all = await _returns.GetAllReturnRequestsAsync();
        tab = tab is "done" or "all" ? tab : "waiting";
        bool Waiting(ReturnRequestListDto r) => r.Status is ReturnRequestStatus.Pending or ReturnRequestStatus.UnderReview;

        foreach (var row in all)
            row.ProductImageUrl = WebImages.Existing(_environment, row.ProductImageUrl);

        ViewBag.Tab = tab;
        ViewBag.Waiting = all.Count(Waiting);
        ViewBag.Done = all.Count(r => !Waiting(r));
        ViewBag.All = all.Count;
        return View(tab switch
        {
            "waiting" => all.Where(Waiting).ToList(),
            "done" => all.Where(r => !Waiting(r)).ToList(),
            _ => all
        });
    }

    public async Task<IActionResult> Details(int id)
    {
        var model = await _returns.GetReturnRequestDetailsAsync(id);
        if (model == null) return NotFound();
        model.ProductImageUrl = WebImages.Existing(_environment, model.ProductImageUrl);
        model.ImageUrls = model.ImageIds.Select(photo => Url.Action("ReturnPhoto", "Account", new { id = photo })!).ToList();
        ViewBag.Notice = TempData["ReturnNotice"];
        ViewBag.Error = TempData["ReturnError"];
        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Arrived(int id)
    {
        var result = await _returns.MarkArrivedAsync(id, User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        _work.Forget();
        TempData[result.Success ? "ReturnNotice" : "ReturnError"] = result.Message;
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = StaffRoles.Shop)]
    public async Task<IActionResult> Approve(int id, string? refundAmount, bool restock, string? customerMessage)
    {
        var amount = ParseMoney(refundAmount);
        if (amount == null)
        {
            TempData["ReturnError"] = _l["AdminOrder_RefundAmountInvalid"];
            return RedirectToAction(nameof(Details), new { id });
        }
        return await Decide(new ReviewReturnRequestDto
        {
            ReturnRequestId = id,
            Approve = true,
            RefundAmount = amount,
            Restock = restock,
            CustomerMessage = Clean(customerMessage)
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = StaffRoles.Shop)]
    public async Task<IActionResult> Reject(int id, string? customerMessage)
    {
        // The customer is owed an explanation: the e-mail carries this text
        if (string.IsNullOrWhiteSpace(customerMessage))
        {
            TempData["ReturnError"] = _l["AdminReturn_RejectNeedsReason"];
            return RedirectToAction(nameof(Details), new { id });
        }
        return await Decide(new ReviewReturnRequestDto { ReturnRequestId = id, Approve = false, CustomerMessage = Clean(customerMessage) });
    }

    private async Task<IActionResult> Decide(ReviewReturnRequestDto dto)
    {
        var result = await _returns.ReviewReturnRequestAsync(dto, User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        _work.Forget();
        TempData[result.Success ? "ReturnNotice" : "ReturnError"] = result.Message;
        return RedirectToAction(nameof(Details), new { id = dto.ReturnRequestId });
    }

    private static string? Clean(string? text)
    {
        text = text?.Trim();
        return string.IsNullOrEmpty(text) ? null : text.Length > 1000 ? text[..1000] : text;
    }

    private static decimal? ParseMoney(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var normalised = text.Trim().Replace(" ", "").Replace("zł", "", StringComparison.OrdinalIgnoreCase).Replace(',', '.');
        return decimal.TryParse(normalised, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) && value > 0
            ? Math.Round(value, 2, MidpointRounding.AwayFromZero)
            : null;
    }
}

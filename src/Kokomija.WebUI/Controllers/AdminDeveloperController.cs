using System.Globalization;
using System.Security.Claims;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Models.ViewModels.Admin;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Kokomija.Controllers;

/// <summary>
/// Root only (admin roadmap 4.5): the developer's commission, what it has earned, payouts, and the site kill switch. A
/// closure made here can't be lifted by the shop's staff, and it has no end date unless Root sets one.
/// </summary>
[Authorize(Policy = StaffRoles.DeveloperPolicy)]
public class AdminDeveloperController : Controller
{
    private const int PageSize = 30;
    private static readonly CultureInfo Polish = CultureInfo.GetCultureInfo("pl-PL");

    private readonly IUnitOfWork _unitOfWork;
    private readonly ILocalizationService _l;
    private readonly ISiteControlService _site;
    private readonly IStripePayoutService _payouts;
    private readonly IConfiguration _configuration;
    private readonly ILogger<AdminDeveloperController> _logger;
    private readonly Kokomija.BackgroundServices.PhotoSizesProgress _photos;
    private readonly IDeveloperRequestService _requests;

    public AdminDeveloperController(IUnitOfWork unitOfWork, ILocalizationService localizer, ISiteControlService site,
        IStripePayoutService payouts, IConfiguration configuration, ILogger<AdminDeveloperController> logger,
        Kokomija.BackgroundServices.PhotoSizesProgress photos, IDeveloperRequestService requests)
    {
        _photos = photos;
        _requests = requests;
        _unitOfWork = unitOfWork;
        _l = localizer;
        _site = site;
        _payouts = payouts;
        _configuration = configuration;
        _logger = logger;
    }

    public async Task<IActionResult> Index()
    {
        var settings = (await _unitOfWork.CommissionSettings.GetAllAsync()).FirstOrDefault();
        var model = new AdminDeveloperViewModel
        {
            Configured = settings != null,
            Rate = (settings?.DeveloperCommissionRate ?? 1.5m).ToString("0.##", Polish),
            MinimumPayout = (settings?.MinimumPayoutAmount ?? 100m).ToString("0.00", Polish),
            Frequency = (settings?.PayoutFrequency ?? PayoutFrequency.Weekly).ToString(),
            AutoPayout = settings?.AutoPayoutEnabled ?? false,
            ModifiedAt = settings?.LastModifiedAt
        };
        await FillAsync(model);
        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveRate(AdminDeveloperViewModel input)
    {
        input.Errors = new();
        if (!TryAmount(input.Rate, out var rate) || rate < 0 || rate > 100) input.Errors["Rate"] = _l["AdminDev_RateInvalid"];
        if (!TryAmount(input.MinimumPayout, out var minimum) || minimum < 0) input.Errors["MinimumPayout"] = _l["AdminCoupon_AmountInvalid"];
        if (!Enum.TryParse<PayoutFrequency>(input.Frequency, out var frequency)) frequency = PayoutFrequency.Weekly;

        if (input.Errors.Count > 0)
        {
            await FillAsync(input);
            return View(nameof(Index), input);
        }

        var settings = (await _unitOfWork.CommissionSettings.GetAllAsync()).FirstOrDefault();
        if (settings == null)
        {
            settings = new CommissionSettings();
            await _unitOfWork.CommissionSettings.AddAsync(settings);
        }

        settings.DeveloperCommissionRate = rate;
        settings.MinimumPayoutAmount = minimum;
        settings.PayoutFrequency = frequency;
        settings.AutoPayoutEnabled = input.AutoPayout;
        settings.LastModifiedBy = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        settings.LastModifiedAt = DateTime.UtcNow;
        await _unitOfWork.SaveChangesAsync();

        TempData["DeveloperNotice"] = _l["AdminDev_RateSaved"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Payout()
    {
        if (await _payouts.GetPendingPayoutAmountAsync() <= 0)
        {
            TempData["DeveloperError"] = _l["AdminDev_NothingToPay"];
            return RedirectToAction(nameof(Index));
        }

        var (success, message) = await _payouts.ProcessPendingDeveloperEarningsAsync();
        _logger.LogInformation("Manual payout by {User}: {Message}", User.Identity?.Name, message);
        TempData[success ? "DeveloperNotice" : "DeveloperError"] = message;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CloseSite(string? reason, DateTime? reopenOn)
    {
        DateTime? reopenAt = reopenOn is DateTime day
            ? TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(day.Date, DateTimeKind.Unspecified), ShopClock.Zone)
            : null;
        if (reopenAt < DateTime.UtcNow)
        {
            TempData["DeveloperError"] = _l["AdminCoupon_EndPassed"];
            return RedirectToAction(nameof(Index));
        }

        var closed = await _site.CloseSiteAsync(reason?.Trim() ?? string.Empty, User.Identity?.Name ?? "Root", reopenAt, byDeveloper: true);
        TempData[closed ? "DeveloperNotice" : "DeveloperError"] = _l[closed ? "AdminSettings_ClosedDone" : "AdminSettings_CloseFailed"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> OpenSite()
    {
        var opened = await _site.ReopenSiteAsync(User.Identity?.Name ?? "Root", SiteReopen.Developer);
        TempData[opened ? "DeveloperNotice" : "DeveloperError"] = _l[opened ? "AdminSettings_OpenedDone" : "AdminSettings_OpenFailed"];
        return RedirectToAction(nameof(Index));
    }

    /// <summary>What the shop's staff asked the developer for (today: new 3D objects for the home page wardrobes).</summary>
    public async Task<IActionResult> Requests()
    {
        var rows = (await _requests.ListAsync())
            .Select(r => new AdminDevRequestRow(r.Id, r.Details, r.RequestedBy, r.CreatedAt, r.DoneAt))
            .ToList();
        return View(new AdminDevRequestsViewModel { Requests = rows });
    }

    /// <summary>Done: the staff see it on their wardrobe page.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RequestDone(int id)
    {
        if (await _requests.MarkDoneAsync(id)) TempData["DeveloperNotice"] = _l["DevRequest_MarkedDone"].ToString();
        return RedirectToAction(nameof(Requests));
    }

    public async Task<IActionResult> Earnings(int page = 1)
    {
        var all = (await _unitOfWork.DeveloperEarnings.GetAllAsync(e => e.Order)).OrderByDescending(e => e.EarnedAt).ToList();
        var pages = Math.Max(1, (int)Math.Ceiling(all.Count / (double)PageSize));
        page = Math.Clamp(page, 1, pages);

        return View(new AdminEarningsViewModel
        {
            Page = page,
            Pages = pages,
            Rows = all.Skip((page - 1) * PageSize).Take(PageSize).Select(e => new AdminEarningRow(
                e.OrderId, e.Order?.OrderNumber ?? $"#{e.OrderId}", e.EarnedAt, e.GrossAmount, e.DeveloperCommission,
                e.ReversedCommission, e.PayoutStatus.ToString(), e.StripePayoutId ?? e.PayoutId)).ToList()
        });
    }

    // ---------- helpers ----------

    private static bool TryAmount(string? text, out decimal amount) =>
        decimal.TryParse(text?.Trim().Replace(" ", string.Empty).Replace('.', ','), NumberStyles.Number, Polish, out amount);

    private async Task FillAsync(AdminDeveloperViewModel model)
    {
        model.Photos = _photos;
        var earnings = (await _unitOfWork.DeveloperEarnings.GetAllAsync()).ToList();
        static decimal Net(DeveloperEarnings e) => e.DeveloperCommission - e.ReversedCommission;
        var monthStart = ShopClock.MonthStartUtc();

        var counted = earnings.Where(e => e.PayoutStatus != PayoutStatus.Cancelled).ToList();
        model.EarnedTotal = counted.Sum(Net);
        model.EarnedThisMonth = counted.Where(e => e.EarnedAt >= monthStart).Sum(Net);
        model.WaitingPayout = counted.Where(e => e.PayoutStatus == PayoutStatus.Pending).Sum(Net);
        model.PaidOut = counted.Where(e => e.PayoutStatus == PayoutStatus.Processed).Sum(Net);

        var closure = await _site.GetCurrentClosureAsync();
        model.IsClosed = closure != null;
        model.ClosedByDeveloper = closure?.ByDeveloper == true;
        model.ClosureReason = closure?.Reason;
        model.ReopenAt = closure?.ScheduledReopenAt;

        var accountId = _configuration["Stripe:ConnectedAccountId"];
        model.HasAccount = !string.IsNullOrEmpty(accountId);
        if (!model.HasAccount) return;

        try
        {
            var account = await new Stripe.AccountService().GetAsync(accountId);
            model.AccountState = account.PayoutsEnabled ? "ready" : account.DetailsSubmitted ? "checking" : "incomplete";
        }
        catch (Stripe.StripeException ex)
        {
            _logger.LogWarning(ex, "The connected account could not be read");
            model.AccountState = "error";
        }
    }
}

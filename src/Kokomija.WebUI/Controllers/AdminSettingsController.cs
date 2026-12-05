using Kokomija.Models.ViewModels.Admin;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Kokomija.Controllers;

/// <summary>
/// Shop settings (admin roadmap 4.5): open or close the shop for customers, the facts staff ask about, each with a link to
/// where it changes, and Stripe (test or real payments, and "Synchronizuj ze Stripe"). Nothing here pretends to be editable.
/// A closure made by the developer stays out of reach: only Root can lift it (see <see cref="AdminDeveloperController"/>).
/// </summary>
[Authorize(Roles = StaffRoles.Shop)]
public class AdminSettingsController : Controller
{
    private static readonly int[] ReopenHours = { 1, 4, 24, 72 };

    private readonly ISiteControlService _site;
    private readonly IAutoTranslationService _translation;
    private readonly IShopInquiryService _inquiries;
    private readonly ILocalizationService _l;
    private readonly IConfiguration _configuration;
    private readonly IStripeSync _stripe;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<AdminSettingsController> _logger;

    public AdminSettingsController(ISiteControlService site, IAutoTranslationService translation, IShopInquiryService inquiries,
        ILocalizationService localizer, IConfiguration configuration, IStripeSync stripe, IServiceScopeFactory scopes,
        ILogger<AdminSettingsController> logger)
    {
        _site = site;
        _translation = translation;
        _inquiries = inquiries;
        _l = localizer;
        _configuration = configuration;
        _stripe = stripe;
        _scopes = scopes;
        _logger = logger;
    }

    public async Task<IActionResult> Index()
    {
        var closure = await _site.GetCurrentClosureAsync();
        return View(new AdminSettingsViewModel
        {
            IsClosed = closure != null,
            ByDeveloper = closure?.ByDeveloper == true,
            Reason = closure?.Reason,
            ClosedBy = closure?.ClosedBy,
            ReopenAt = closure?.ScheduledReopenAt,
            ContactEmail = _inquiries.Inbox,
            BaseUrl = _configuration["AppSettings:BaseUrl"] ?? "https://kokomija.com",
            ReopenChoices = ReopenHours,
            Stripe = await _stripe.StatusAsync()
        });
    }

    /// <summary>
    /// "Synchronizuj ze Stripe": every product, shipping rate and coupon is checked in Stripe and the missing ones are made. With
    /// a big catalogue it takes minutes, so it runs behind the page; the panel shows the result when it is done.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult SyncStripe()
    {
        if (StripeSync.Running)
        {
            TempData["SettingsError"] = _l["AdminSettings_StripeBusy"].ToString();
            return Redirect(Url.Action(nameof(Index)) + "#settings-stripe");
        }

        var by = User.Identity?.Name ?? "Admin";
        _ = Task.Run(async () =>
        {
            try
            {
                using var scope = _scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<IStripeSync>().RunAllAsync(by);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "The Stripe sync asked from the panel failed");
            }
        });

        TempData["SettingsNotice"] = _l["AdminSettings_StripeStarted"].ToString();
        return Redirect(Url.Action(nameof(Index)) + "#settings-stripe");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Close(string? reason, int hours)
    {
        DateTime? reopenAt = ReopenHours.Contains(hours) ? DateTime.UtcNow.AddHours(hours) : null;
        var text = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        var closed = await _site.CloseSiteAsync(text ?? string.Empty, User.Identity?.Name ?? "Admin", reopenAt);
        TempData[closed ? "SettingsNotice" : "SettingsError"] = _l[closed ? "AdminSettings_ClosedDone" : "AdminSettings_CloseFailed"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Open()
    {
        var opened = await _site.ReopenSiteAsync(User.Identity?.Name ?? "Admin");
        TempData[opened ? "SettingsNotice" : "SettingsError"] = _l[opened ? "AdminSettings_OpenedDone" : "AdminSettings_OpenFailed"];
        return RedirectToAction(nameof(Index));
    }

    /// <summary>Tries one short translation, so staff can tell whether automatic English works.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [NotRecorded]   // changes nothing the team needs to see
    public async Task<IActionResult> TestTranslator()
    {
        var result = await _translation.TestConnectionAsync();
        TempData[result.Success ? "SettingsNotice" : "SettingsError"] = result.Success
            ? string.Format(_l["AdminSettings_TranslatorWorks"], result.Provider)
            : _l["AdminSettings_TranslatorFailed"].ToString();
        return RedirectToAction(nameof(Index));
    }
}

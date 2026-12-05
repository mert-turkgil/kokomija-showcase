using Microsoft.AspNetCore.RateLimiting;
using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Localization;
using Microsoft.EntityFrameworkCore;
using Kokomija.Models;
using Kokomija.Models.ViewModels;
using Kokomija.Data.Abstract;
using Kokomija.Services;
using Microsoft.AspNetCore.Identity;
using Kokomija.Entity;
using Microsoft.Extensions.Caching.Memory;

namespace Kokomija.Controllers;

public class HomeController : Controller
{
    private readonly ILogger<HomeController> _logger;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILocalizationService _localizationService;
    private readonly IStripeService _stripeService;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IStorefrontNavigationService _navigation;
    private readonly IHomeDoorsService _doors;
    private readonly INIPValidationService _nipValidationService;
    private readonly IPhotoCatalog _photos;
    private readonly IMemoryCache _cache;
    private readonly IShopInquiryService _inquiries;
    private readonly IProductCardService _cards;
    private readonly ICategoryPicks _picks;

    public HomeController(
        ILogger<HomeController> logger,
        IUnitOfWork unitOfWork,
        ILocalizationService localizationService,
        IStripeService stripeService,
        UserManager<ApplicationUser> userManager,
        IStorefrontNavigationService navigation,
        IHomeDoorsService doors,
        INIPValidationService nipValidationService,
        IPhotoCatalog photos,
        IMemoryCache cache,
        IShopInquiryService inquiries,
        IProductCardService cards,
        ICategoryPicks picks)
    {
        _cards = cards;
        _picks = picks;
        _logger = logger;
        _unitOfWork = unitOfWork;
        _localizationService = localizationService;
        _stripeService = stripeService;
        _userManager = userManager;
        _navigation = navigation;
        _doors = doors;
        _nipValidationService = nipValidationService;
        _photos = photos;
        _cache = cache;
        _inquiries = inquiries;
    }

    public async Task<IActionResult> Index(string? culture = null)
    {
        // Canonical URL with the language prefix (SEO)
        var canonicalPath = SiteLanguages.Prefix(System.Globalization.CultureInfo.CurrentUICulture.Name) == "pl" ? "/pl/strona-glowna" : "/en/home";

        // The same categories as the navbar: the owner's two (or the first two) are the doors, the rest go in the band below
        var categories = await _navigation.GetCategoriesAsync();
        var doors = await _doors.GetAsync();
        var wardrobes = await _doors.ItemsAsync();
        var userId = User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;

        var model = new HomeIndexViewModel
        {
            MetaTitle = _localizationService.GetString("MetaTitle", "Home"),
            MetaDescription = _localizationService.GetString("MetaDescription", "Home"),
            CanonicalUrl = $"{Request.Scheme}://{Request.Host}{canonicalPath}",
            Doors = doors.Select((c, i) => new HomeDoorViewModel
            {
                Name = c.Name,
                Slug = c.Slug,
                Description = c.Description,
                PhotoUrl = ExistingImageUrl(c.ImageUrl),
                SceneItems = WardrobeItems.ForScene(wardrobes[Math.Min(i, wardrobes.Count - 1)]),
                Children = c.Children
            }).ToList(),
            MoreCategories = categories.Where(c => !doors.Contains(c)).ToList(),
            Categories = await _picks.HomeCardsAsync(),
            FreeShipping = await _navigation.GetFreeShippingOfferAsync(),
            NewProductIds = await _unitOfWork.Products.GetNewestActiveProductIdsAsync(8),
            Coupon = await GetCouponForVisitorAsync(userId),
            ShowBusinessInvite = !await HasVerifiedBusinessProfileAsync(userId),
            // For search engines: the shop-wide delivery rules (Organization → ShippingService)
            ShippingRates = (await _unitOfWork.ShippingRates.FindAsync(r => r.IsActive)).Select(ShippingRateFact.From).ToList()
        };
        await _cards.PrefetchAsync(model.NewProductIds);

        return View(model);
    }

    /// <summary>
    /// A category photo URL only when it can actually be served: absolute URLs pass, site paths must exist
    /// under wwwroot (seeded rows hold paths like "categories/women.jpg" that 404).
    /// </summary>
    private string? ExistingImageUrl(string? imageUrl)
    {
        if (string.IsNullOrWhiteSpace(imageUrl)) return null;
        if (imageUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            imageUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return imageUrl;
        }

        var path = imageUrl.StartsWith('/') ? imageUrl : "/img/" + imageUrl;
        return _photos.Existing(path);
    }

    private async Task<bool> HasVerifiedBusinessProfileAsync(string? userId)
    {
        if (string.IsNullOrEmpty(userId)) return false;
        var profile = await _nipValidationService.GetBusinessProfileAsync(userId);
        return profile?.IsVerified == true;
    }

    /// <summary>
    /// The coupon to show on the home page: guests see new-user coupons; signed-in shoppers see general and
    /// personal coupons they haven't used yet (locally or in Stripe).
    /// </summary>
    private async Task<CouponBannerViewModel?> GetCouponForVisitorAsync(string? userId)
    {
        // Filtered in SQL: it used to load every coupon with every use of it, a list that grows with each order
        var now = DateTime.UtcNow;
        var query = _unitOfWork.Coupons.Query()
            .AsNoTracking()
            .Where(c => c.IsActive &&
                        (c.ValidFrom == null || c.ValidFrom <= now) &&
                        c.ValidUntil != null &&
                        c.ValidUntil >= now &&
                        (c.UsageLimit == null || c.UsageCount < c.UsageLimit) &&
                        (c.UserId == null || c.UserId == userId));
        query = string.IsNullOrEmpty(userId)
            ? query.Where(c => c.CouponType == "new_user")
            : query.Where(c => !c.CouponUsages.Any(cu => cu.UserId == userId));
        var coupons = await query.ToListAsync();

        if (!string.IsNullOrEmpty(userId) && coupons.Count > 0)
        {
            var stripeUsedPromotionCodes = await GetStripeUsedPromotionCodesAsync(userId);
            coupons = coupons
                .Where(c => string.IsNullOrEmpty(c.StripePromotionCodeId) || !stripeUsedPromotionCodes.Contains(c.StripePromotionCodeId))
                .ToList();
        }

        return coupons
            .Select(c => new CouponBannerViewModel
            {
                Id = c.Id,
                Code = c.Code,
                Description = c.Description ?? string.Empty,
                DiscountType = c.DiscountType,
                DiscountValue = c.DiscountValue,
                MinimumOrderAmount = c.MinimumOrderAmount,
                ValidUntil = c.ValidUntil!.Value,
                IsNew = c.CreatedAt >= now.AddDays(-7),
                DaysUntilExpiry = (int)(c.ValidUntil!.Value - now).TotalDays
            })
            .OrderByDescending(c => c.IsNew)
            .ThenBy(c => c.DaysUntilExpiry)
            .FirstOrDefault();
    }

    /// <summary>
    /// Promotion codes this shopper already used in Stripe. It is a Stripe API call, so it is cached for
    /// 10 minutes per user instead of running on every home page view.
    /// </summary>
    private async Task<List<string>> GetStripeUsedPromotionCodesAsync(string userId)
    {
        return await _cache.GetOrCreateAsync($"home:stripe-used-promos:{userId}", async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10);
            var user = await _userManager.FindByIdAsync(userId);
            if (user == null || string.IsNullOrEmpty(user.StripeCustomerId)) return new List<string>();
            try
            {
                return await _stripeService.GetCustomerUsedPromotionCodesAsync(user.StripeCustomerId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to get Stripe used promotion codes for user {UserId}", userId);
                return new List<string>();
            }
        }) ?? new List<string>();
    }

        // Localized privacy policy routes
        [Route("{culture}/polityka-prywatnosci")]
        [Route("{culture}/privacy-policy")]
        public IActionResult Privacy(string? culture = null)
        {
            // Set culture if provided
            if (!string.IsNullOrEmpty(culture))
            {
                var cultureCode = culture switch
                {
                    "pl" => "pl-PL",
                    _ => "en-US"
                };
                var cultureInfo = new System.Globalization.CultureInfo(cultureCode);
                System.Globalization.CultureInfo.CurrentCulture = cultureInfo;
                System.Globalization.CultureInfo.CurrentUICulture = cultureInfo;
            }

            var currentCulture = System.Globalization.CultureInfo.CurrentCulture.TwoLetterISOLanguageName;
            var routePath = currentCulture switch
            {
                "pl" => "polityka-prywatnosci",
                _ => "privacy-policy"
            };
            
            var model = new PrivacyViewModel
            {
                MetaTitle = _localizationService.GetString("Privacy_MetaTitle"),
                MetaDescription = _localizationService.GetString("Privacy_MetaDescription"),
                MetaKeywords = _localizationService.GetString("Privacy_MetaKeywords"),
                CanonicalUrl = $"{Request.Scheme}://{Request.Host}/{currentCulture}/{routePath}"
            };
            return View(model);
        }    
    public async Task<IActionResult> FAQ()
    {
        string T(string key) => _localizationService[key];
        var polish = System.Globalization.CultureInfo.GetCultureInfo("pl-PL");
        string Money(decimal v) => v.ToString(v % 1 == 0 ? "C0" : "C2", polish);

        var rates = (await _unitOfWork.ShippingRates.FindAsync(r => r.IsActive))
            .OrderBy(r => r.BasePrice)
            .Select(r => new FaqRate(r.Name, r.BasePrice, r.FreeShippingThreshold, r.MinDeliveryDays, r.MaxDeliveryDays,
                string.Equals(r.CountryCode, "PL", StringComparison.OrdinalIgnoreCase)))
            .ToList();
        var packs = (await _unitOfWork.Products.FindAsync(p => p.IsActive && p.PackSize > 1))
            .Select(p => p.PackSize).Distinct().Order().ToList();
        var packList = packs.Count < 2 ? string.Join("", packs)
            : $"{string.Join(", ", packs.Take(packs.Count - 1))} {T("SignIn_And")} {packs[^1]}";
        var vip = string.Join("; ", VipTiers.Ladder.OrderBy(t => t.From)
            .Select(t => string.Format(T("Faq_VipStep"), t.Tier, Money(t.From), t.Discount.ToString("0.##"))));

        var model = new FAQViewModel
        {
            MetaTitle = T("FaqPage_Title"),
            MetaDescription = T("Faq_Lead"),
            CanonicalUrl = $"{Request.Scheme}://{Request.Host}{Request.Path}",
            Rates = rates,
            ContactEmail = _inquiries.Inbox,
            Groups = new[]
            {
                new FaqGroup("zamowienia", T("Faq_GroupOrders"), "fa-bag-shopping", new[]
                {
                    new FaqItem("konto", T("Faq_QAccount"), T("Faq_AAccount")),
                    new FaqItem("jak-zamowic", T("Faq_QHowOrder"), T("Faq_AHowOrder")),
                    new FaqItem("anulowanie", T("Faq_QCancel"), T("Faq_ACancel")),
                }),
                new FaqGroup("dostawa", T("Faq_GroupDelivery"), "fa-truck-fast", new[]
                {
                    new FaqItem("koszt-dostawy", T("Faq_QDeliveryCost"), rates.Count > 0 ? T("Faq_ADeliveryCost") : T("Faq_ADeliveryNone"), ShowRates: rates.Count > 0),
                    new FaqItem("kraje", T("Faq_QCountries"), T("Faq_ACountries")),
                    new FaqItem("sledzenie", T("Faq_QTracking"), T("Faq_ATracking")),
                }),
                new FaqGroup("platnosci", T("Faq_GroupPayment"), "fa-credit-card", new[]
                {
                    new FaqItem("platnosc", T("Faq_QPayment"), T("Faq_APayment")),
                    new FaqItem("vat", T("Faq_QVat"), T("Faq_AVat")),
                    new FaqItem("faktura", T("Faq_QInvoice"), T("Faq_AInvoice")),
                }),
                new FaqGroup("zwroty", T("Faq_GroupReturns"), "fa-rotate-left", new[]
                {
                    new FaqItem("czas-na-zwrot", T("Faq_QReturnTime"), T("Faq_AReturnTime")),
                    new FaqItem("jak-zwrocic", T("Faq_QReturnHow"), T("Faq_AReturnHow")),
                    new FaqItem("koszt-odeslania", T("Faq_QReturnCost"), T("Faq_AReturnCost")),
                    new FaqItem("zwrot-pieniedzy", T("Faq_QRefund"), T("Faq_ARefund")),
                }),
                new FaqGroup("produkty", T("Faq_GroupProducts"), "fa-shirt", new[]
                {
                    new FaqItem("paczki", T("Faq_QPacks"), packs.Count > 0 ? string.Format(T("Faq_APacks"), packList) : T("Faq_APacksNone")),
                    new FaqItem("rozmiar", T("Faq_QSize"), T("Faq_ASize")),
                }),
                new FaqGroup("rabaty", T("Faq_GroupDiscounts"), "fa-ticket", new[]
                {
                    new FaqItem("vip", T("Faq_QVip"), string.Format(T("Faq_AVip"), vip)),
                    new FaqItem("kod-rabatowy", T("Faq_QCoupon"), T("Faq_ACoupon")),
                    new FaqItem("firmy", T("Faq_QBusiness"), T("Faq_ABusiness")),
                }),
            }
        };

        return View(model);
    }

    public IActionResult Contact()
    {
        var model = new ContactViewModel
        {
            MetaTitle = "Contact Us - Kokomija",
            MetaDescription = "Get in touch with Kokomija. Contact us for any questions about our products, orders, or services.",
            MetaKeywords = "contact, customer service, support, kokomija",
            CanonicalUrl = $"{Request.Scheme}://{Request.Host}{Request.Path}"
        };

        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("forms")]
    public async Task<IActionResult> Contact(ContactViewModel model, [FromServices] ITurnstileService turnstile,
        [FromServices] ISupportService support, [FromServices] ISupportNotifier notify)
    {
        if (!ModelState.IsValid)
        {
            return View(model);
        }

        // A bot sees the usual thank-you, and nothing is sent
        if (Request.HitBotTrap())
        {
            TempData["SuccessMessage"] = _localizationService["Contact_SuccessMessage"];
            return RedirectToAction(nameof(Contact));
        }

        if (!await turnstile.PassesAsync(Request.Form["cf-turnstile-response"], HttpContext.Connection.RemoteIpAddress?.ToString()))
        {
            ModelState.AddModelError(string.Empty, _localizationService["Register_CaptchaFailed"]);
            return View(model);
        }

        // The message goes to the shop inbox with Reply-To set to the sender (it used to be only logged)
        var outcome = await _inquiries.SendContactAsync(
            new ContactInquiry(model.Name, model.Email, model.Phone, model.Subject, model.Message),
            HttpContext.Connection.RemoteIpAddress?.ToString(),
            System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);

        // Also a ticket, so nothing lives only in an inbox. A guest gets a link to the conversation.
        if (outcome != InquiryOutcome.Throttled)
        {
            var userId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            var ticket = await support.CreateAsync(new NewSupportTicket(
                userId, userId == null ? model.Name : null, userId == null ? model.Email : null,
                model.Name, ReviewText.ToPlain(model.Subject), "general", null, ReviewText.ToPlain(model.Message)));
            if (userId == null) await notify.WelcomeGuestAsync(ticket);
        }

        if (outcome == InquiryOutcome.Sent)
        {
            TempData["SuccessMessage"] = _localizationService["Contact_SuccessMessage"];
            return RedirectToAction(nameof(Contact));
        }

        ViewData["ErrorMessage"] = outcome == InquiryOutcome.Throttled
            ? string.Format(_localizationService["Assistant_QuoteThrottled"], _inquiries.Inbox)
            : string.Format(_localizationService["Contact_SendFailed"], _inquiries.Inbox);
        return View(model);
    }


    /// <summary>
    /// The language switch: remembers the choice for a year (like the theme) and opens the same page in that
    /// language. LocalizedUrlMiddleware keeps the shopper on it afterwards.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> SetLanguage(string culture, string? returnUrl, [FromServices] ILanguageUrlService languageUrls,
        [FromServices] IUserChoiceService choices)
    {
        if (!SiteLanguages.IsSupported(culture))
            culture = SiteLanguages.Polish;

        await choices.SetLanguageAsync(HttpContext, culture);

        if (string.IsNullOrEmpty(returnUrl) || !Url.IsLocalUrl(returnUrl))
            returnUrl = "/";

        return LocalRedirect(await languageUrls.TranslateAsync(returnUrl, culture) ?? returnUrl);
    }


    /// <summary>
    /// The maintenance page with the staff sign-in. Shoppers normally see it at the address they asked for (the
    /// closure middleware answers 503 and Status re-renders this page); staff are sent on to the admin.
    /// </summary>
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public async Task<IActionResult> Maintenance(string? returnUrl = null)
    {
        if (User?.Identity?.IsAuthenticated == true && StaffRoles.IsStaff(User))
            return RedirectToAction("Index", "Admin");

        return await MaintenancePageAsync(returnUrl);
    }

    private async Task<IActionResult> MaintenancePageAsync(string? returnUrl)
    {
        var closure = (await _unitOfWork.SiteClosures.GetAllAsync()).FirstOrDefault(c => c.IsClosed);

        // 503 + Retry-After tells search engines the closure is temporary
        Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        if (closure?.ScheduledReopenAt is DateTime reopen && reopen > DateTime.UtcNow)
            Response.Headers.RetryAfter = ((int)Math.Ceiling((reopen - DateTime.UtcNow).TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);

        return View("Maintenance", new MaintenanceViewModel(
            closure?.Reason,
            closure?.ScheduledReopenAt is DateTime reopenAt ? ShopClock.ToShopTime(reopenAt) : null,
            _inquiries.Inbox,
            Url.IsLocalUrl(returnUrl) ? returnUrl : null,
            TempData["Error"] as string));
    }

    // Unhandled exceptions (UseExceptionHandler) and every error status (UseStatusCodePagesWithReExecute) show the
    // same friendly page; the template's English "Development Mode" page is gone
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public Task<IActionResult> Error() => Status(StatusCodes.Status500InternalServerError);

    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    [Route("Home/Status/{code:int}")]
    public async Task<IActionResult> Status(int code)
    {
        // A closed site (SiteClosureCheckMiddleware) answers 503: show the maintenance page at the asked address
        if (code == StatusCodes.Status503ServiceUnavailable)
        {
            var original = HttpContext.Features.Get<Microsoft.AspNetCore.Diagnostics.IStatusCodeReExecuteFeature>();
            return await MaintenancePageAsync(original == null ? null : original.OriginalPath + original.OriginalQueryString);
        }

        Response.StatusCode = code is >= 400 and < 600 ? code : StatusCodes.Status500InternalServerError;
        return View("Status", code == StatusCodes.Status404NotFound ? 404 : 500);
    }
}

using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Models.ViewModels.Admin;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace Kokomija.Controllers;

/// <summary>
/// Coupons (admin roadmap 4.4). Each row says in plain words who gets what and whether it works right now. A coupon
/// reaches shoppers only through its Stripe promotion code, so saving always tries the link and the page says when it
/// failed. The code and the discount can't change once created: Stripe keeps them fixed.
/// </summary>
[Authorize(Roles = StaffRoles.Shop)]
public class AdminCouponsController : Controller
{
    private static readonly string[] Types = { "general", "new_user", "first_purchase", "birthday", "vip" };
    private static readonly CultureInfo Polish = CultureInfo.GetCultureInfo("pl-PL");

    private readonly IUnitOfWork _unitOfWork;
    private readonly ILocalizationService _l;
    private readonly IStripeService _stripe;
    private readonly ILogger<AdminCouponsController> _logger;
    private readonly UserManager<ApplicationUser> _users;
    private readonly ICouponStripeLink _links;

    public AdminCouponsController(IUnitOfWork unitOfWork, ILocalizationService localizer, IStripeService stripe, ILogger<AdminCouponsController> logger,
        UserManager<ApplicationUser> users, ICouponStripeLink links)
    {
        _links = links;
        _users = users;
        _unitOfWork = unitOfWork;
        _l = localizer;
        _stripe = stripe;
        _logger = logger;
    }

    public async Task<IActionResult> Index(string tab = "active", string? q = null)
    {
        var coupons = (await _unitOfWork.Coupons.GetAllWithRelationsAsync()).Where(c => c.UserId == null && !IsVipLadder(c)).ToList();
        var rows = coupons.OrderByDescending(c => c.CreatedAt)
            .Select(c => new AdminCouponRow(c.Id, c.Code, Value(c), Conditions(c), State(c), c.UsageCount, c.UsageLimit, c.ValidUntil))
            .ToList();

        static bool IsActive(AdminCouponRow r) => r.State is "works" or "scheduled" or "offline";
        var chosen = tab switch
        {
            "finished" => rows.Where(r => !IsActive(r)),
            "all" => rows,
            _ => rows.Where(IsActive)
        };

        var query = q?.Trim();
        if (!string.IsNullOrEmpty(query))
            chosen = chosen.Where(r => r.Code.Contains(query, StringComparison.OrdinalIgnoreCase));

        var ids = coupons.Select(c => c.Id).ToList();
        var given = (await _unitOfWork.Repository<CouponUsage>().FindAsync(u => ids.Contains(u.CouponId))).Sum(u => u.DiscountAmount);

        return View(new AdminCouponsViewModel
        {
            Tab = tab is "finished" or "all" ? tab : "active",
            Query = query,
            Active = rows.Count(IsActive),
            Finished = rows.Count(r => !IsActive(r)),
            All = rows.Count,
            TotalGiven = given,
            Coupons = chosen.ToList()
        });
    }

    public async Task<IActionResult> Create(string? userId = null)
    {
        var model = new AdminCouponFormViewModel { ValidFrom = ShopClock.Now().Date, UserId = userId };
        await FillAsync(model);
        return View("Form", model);
    }

    public async Task<IActionResult> Edit(int id)
    {
        var coupon = await _unitOfWork.Coupons.GetByIdWithRelationsAsync(id);
        if (coupon == null) return NotFound();

        var model = new AdminCouponFormViewModel
        {
            Id = id,
            Code = coupon.Code,
            Description = coupon.Description,
            DiscountType = coupon.DiscountType,
            DiscountValue = coupon.DiscountValue.ToString("0.##", Polish),
            CouponType = Types.Contains(coupon.CouponType) ? coupon.CouponType : "general",
            MinimumOrder = coupon.MinimumOrderAmount?.ToString("0.00", Polish),
            MaximumDiscount = coupon.MaximumDiscountAmount?.ToString("0.00", Polish),
            UsageLimit = coupon.UsageLimit,
            UsageLimitPerUser = coupon.UsageLimitPerUser,
            ValidFrom = coupon.ValidFrom is DateTime from ? ShopClock.ToShopTime(from).Date : null,
            ValidUntil = coupon.ValidUntil is DateTime until ? ShopClock.ToShopTime(until).Date : null,
            IsActive = coupon.IsActive,
            AppliesTo = coupon.ProductId != null ? "p" : coupon.CategoryId is int c ? $"c{c}" : null,
            ProductId = coupon.ProductId,
            ProductName = coupon.Product?.Name,
            VipTier = coupon.VipTierRequired,
            DaysBefore = coupon.DaysBeforeBirthday ?? 7,
            DaysAfter = coupon.DaysAfterBirthday ?? 7,
            AccountAgeDays = coupon.AccountAgeDays ?? 30
        };
        await FillAsync(model, coupon);
        return View("Form", model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(AdminCouponFormViewModel input)
    {
        input.Errors = new();
        var coupon = input.Id is int id ? await _unitOfWork.Coupons.GetByIdWithRelationsAsync(id) : null;
        if (input.Id != null && coupon == null) return NotFound();

        var value = coupon?.DiscountValue ?? 0m;
        string? code = coupon?.Code;
        if (coupon == null)
        {
            code = input.Code?.Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(code)) code = await NewCodeAsync("KOKO-", 6);
            else if (!Regex.IsMatch(code, "^[A-Z0-9-]{3,30}$")) input.Errors["Code"] = _l["AdminCoupon_CodeInvalid"];
            else if (await _unitOfWork.Coupons.AnyAsync(c => c.Code == code)) input.Errors["Code"] = _l["AdminCoupon_CodeTaken"];

            value = ReadValue(input.DiscountValue, input.DiscountType, input.Errors);
        }

        var minimum = ReadAmount(input.MinimumOrder, "MinimumOrder", input.Errors);
        var maximum = ReadAmount(input.MaximumDiscount, "MaximumDiscount", input.Errors);

        if (input.UsageLimit is < 1) input.Errors["UsageLimit"] = _l["AdminCoupon_LimitInvalid"];
        if (input.UsageLimitPerUser is < 1) input.Errors["UsageLimitPerUser"] = _l["AdminCoupon_LimitInvalid"];
        if (coupon != null && input.UsageLimit < coupon.UsageCount)
            input.Errors["UsageLimit"] = string.Format(_l["AdminCoupon_LimitBelowUsed"], coupon.UsageCount);

        var from = DayStart(input.ValidFrom);
        var until = DayEnd(input.ValidUntil);
        if (from != null && until != null && until < from) input.Errors["ValidUntil"] = _l["AdminBanner_DatesReversed"];
        else if (input.IsActive && until < DateTime.UtcNow) input.Errors["ValidUntil"] = _l["AdminCoupon_EndPassed"];

        if (input.AppliesTo == "p" && input.ProductId is not > 0) input.Errors["ProductId"] = _l["AdminCoupon_ProductRequired"];

        var type = coupon != null ? coupon.CouponType : Types.Contains(input.CouponType) ? input.CouponType : "general";
        if (input.Errors.Count > 0)
        {
            input.Code = code ?? input.Code;
            await FillAsync(input, coupon);
            return View("Form", input);
        }

        var isNew = coupon == null;
        coupon ??= new Coupon
        {
            Code = code!,
            DiscountType = input.DiscountType == "fixed_amount" ? "fixed_amount" : "percentage",
            DiscountValue = value,
            CouponType = type,
            UserId = string.IsNullOrEmpty(input.UserId) ? null : input.UserId,
            CreatedAt = DateTime.UtcNow
        };

        coupon.Description = string.IsNullOrWhiteSpace(input.Description) ? null : input.Description.Trim();
        coupon.MinimumOrderAmount = minimum;
        coupon.MaximumDiscountAmount = coupon.DiscountType == "percentage" ? maximum : null;
        coupon.UsageLimit = input.UsageLimit;
        coupon.UsageLimitPerUser = type == "first_purchase" ? 1 : input.UsageLimitPerUser;
        coupon.ValidFrom = from;
        coupon.ValidUntil = until;
        coupon.IsActive = input.IsActive;
        coupon.ProductId = input.AppliesTo == "p" ? input.ProductId : null;
        coupon.CategoryId = input.AppliesTo is ['c', ..] && int.TryParse(input.AppliesTo[1..], out var categoryId) ? categoryId : null;
        coupon.VipTierRequired = type == "vip" && VipTiers.Ladder.Any(t => t.Tier == input.VipTier) ? input.VipTier : null;
        coupon.DaysBeforeBirthday = type == "birthday" ? Math.Clamp(input.DaysBefore ?? 7, 0, 60) : null;
        coupon.DaysAfterBirthday = type == "birthday" ? Math.Clamp(input.DaysAfter ?? 7, 0, 60) : null;
        coupon.AccountAgeDays = type == "new_user" ? Math.Clamp(input.AccountAgeDays ?? 30, 1, 3650) : null;
        coupon.UpdatedAt = DateTime.UtcNow;

        if (isNew) await _unitOfWork.Repository<Coupon>().AddAsync(coupon);
        await _unitOfWork.SaveChangesAsync();

        var linked = await _links.LinkAsync(coupon);
        var saved = string.Format(_l[linked ? "AdminCoupon_Saved" : "AdminCoupon_SavedNotLinked"], coupon.Code);
        if (coupon.UserId != null)
        {
            TempData[linked ? "CustomerNotice" : "CustomerError"] = saved;
            return RedirectToAction("Edit", "AdminUser", new { id = coupon.UserId });
        }

        TempData[linked ? "CouponsNotice" : "CouponsWarning"] = saved;
        if (linked && coupon.IsActive && coupon.CouponType == WishlistAlertRules.GeneralCoupon) TempData["NewsletterOfferId"] = coupon.Id;
        return RedirectToAction(nameof(Index));
    }

    /// <summary>Tries the link to payments again for a coupon that doesn't have one.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Link(int id)
    {
        var coupon = await _unitOfWork.Coupons.GetByIdAsync(id);
        if (coupon == null) return NotFound();

        if (coupon.IsExpired)
        {
            TempData["CouponsWarning"] = string.Format(_l["AdminCoupon_LinkExpired"], coupon.Code);
            return RedirectToAction(nameof(Edit), new { id });
        }

        var linked = await _links.LinkAsync(coupon);
        TempData[linked ? "CouponsNotice" : "CouponsWarning"] = string.Format(_l[linked ? "AdminCoupon_Linked" : "AdminCoupon_LinkFailed"], coupon.Code);
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Toggle(int id)
    {
        var coupon = await _unitOfWork.Coupons.GetByIdAsync(id);
        if (coupon == null) return NotFound();

        coupon.IsActive = !coupon.IsActive;
        coupon.UpdatedAt = DateTime.UtcNow;

        var failed = false;
        if (!string.IsNullOrEmpty(coupon.StripePromotionCodeId))
        {
            try
            {
                await _stripe.UpdateStripePromotionCodeAsync(coupon.StripePromotionCodeId, coupon.IsActive);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Coupon {Code} could not be switched on Stripe", coupon.Code);
                coupon.IsActive = !coupon.IsActive;
                failed = true;
            }
        }
        await _unitOfWork.SaveChangesAsync();

        if (failed) TempData["CouponsWarning"] = _l["AdminCoupon_ToggleFailed"];
        else TempData["CouponsNotice"] = string.Format(_l[coupon.IsActive ? "AdminCoupon_OnDone" : "AdminCoupon_OffDone"], coupon.Code);
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id)
    {
        var coupon = await _unitOfWork.Coupons.GetByIdAsync(id);
        if (coupon == null) return NotFound();

        if (coupon.UsageCount > 0 || await _unitOfWork.Orders.AnyAsync(o => o.CouponId == id))
        {
            TempData["CouponsWarning"] = string.Format(_l["AdminCoupon_UsedNoDelete"], coupon.Code);
            return RedirectToAction(nameof(Index));
        }

        if (!string.IsNullOrEmpty(coupon.StripeCouponId))
        {
            try
            {
                await _stripe.DeleteStripeCouponAsync(coupon.StripeCouponId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Coupon {Code} could not be deleted on Stripe", coupon.Code);
            }
        }

        _unitOfWork.Repository<Coupon>().Remove(coupon);
        await _unitOfWork.SaveChangesAsync();
        TempData["CouponsNotice"] = string.Format(_l["AdminCoupon_Deleted"], coupon.Code);
        return RedirectToAction(nameof(Index));
    }

    public IActionResult Bulk() => View(new AdminCouponBulkViewModel());

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Bulk(AdminCouponBulkViewModel input)
    {
        input.Errors = new();
        var prefix = input.Prefix?.Trim().ToUpperInvariant() ?? string.Empty;
        if (prefix.Length > 12 || !Regex.IsMatch(prefix, "^[A-Z0-9-]*$")) input.Errors["Prefix"] = _l["AdminCoupon_CodeInvalid"];
        if (input.Count is < 1 or > 100) input.Errors["Count"] = _l["AdminCoupon_BulkCountInvalid"];
        var value = ReadValue(input.DiscountValue, input.DiscountType, input.Errors);
        var until = DayEnd(input.ValidUntil);
        if (until == null) input.Errors["ValidUntil"] = _l["AdminCoupon_BulkEndRequired"];
        else if (until < DateTime.UtcNow) input.Errors["ValidUntil"] = _l["AdminCoupon_EndPassed"];
        if (input.Errors.Count > 0) return View(input);

        var failed = 0;
        for (var i = 0; i < input.Count; i++)
        {
            var coupon = new Coupon
            {
                Code = await NewCodeAsync(prefix.Length == 0 ? "KOKO-" : prefix, 8),
                DiscountType = input.DiscountType == "fixed_amount" ? "fixed_amount" : "percentage",
                DiscountValue = value,
                CouponType = "general",
                UsageLimit = 1,
                UsageLimitPerUser = 1,
                ValidUntil = until,
                IsAutoGenerated = true,
                CreatedAt = DateTime.UtcNow
            };
            await _unitOfWork.Repository<Coupon>().AddAsync(coupon);
            await _unitOfWork.SaveChangesAsync();
            if (!await _links.LinkAsync(coupon)) failed++;
        }

        TempData[failed == 0 ? "CouponsNotice" : "CouponsWarning"] = failed == 0
            ? string.Format(_l["AdminCoupon_BulkDone"], input.Count)
            : string.Format(_l["AdminCoupon_BulkPartial"], input.Count, failed);
        return RedirectToAction(nameof(Index), new { q = prefix.Length == 0 ? "KOKO-" : prefix });
    }

    // ---------- helpers ----------

    // The VIP ladder keeps its own Stripe coupons; those have nothing for staff to change
    private static bool IsVipLadder(Coupon c) => c.IsAutoGenerated && c.CouponType == "vip";

    private static string State(Coupon c) =>
        !c.IsActive ? "off"
        : c.IsExpired ? "ended"
        : c.IsFullyUsed ? "used"
        : c.ValidFrom > DateTime.UtcNow ? "scheduled"
        : string.IsNullOrEmpty(c.StripePromotionCodeId) ? "offline"
        : "works";

    private static string Value(Coupon c) => c.DiscountType == "percentage"
        ? $"{c.DiscountValue.ToString("0.##", Polish)}%"
        : c.DiscountValue.ToString("C2", Polish);

    private string Conditions(Coupon c)
    {
        var parts = new List<string>
        {
            c.CouponType switch
            {
                "new_user" => string.Format(_l["AdminCoupon_ForNewUser"], c.AccountAgeDays ?? 30),
                "first_purchase" => _l["AdminCoupon_ForFirstPurchase"],
                "birthday" => _l["AdminCoupon_ForBirthday"],
                "vip" => string.Format(_l["AdminCoupon_ForVip"], c.VipTierRequired ?? "VIP"),
                _ => _l["AdminCoupon_ForEveryone"]
            }
        };
        if (c.Product != null) parts.Add(string.Format(_l["AdminCoupon_WithProduct"], c.Product.Name));
        else if (c.Category != null) parts.Add(string.Format(_l["AdminCoupon_WithCategory"], c.Category.Name));
        if (c.MinimumOrderAmount is > 0) parts.Add(string.Format(_l["AdminCoupon_FromAmount"], c.MinimumOrderAmount.Value.ToString("C2", Polish)));
        return string.Join(" · ", parts);
    }

    // Polish days: "from" starts at midnight, "until" includes the whole day
    private static DateTime? DayStart(DateTime? day) =>
        day is DateTime d ? TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(d.Date, DateTimeKind.Unspecified), ShopClock.Zone) : null;

    private static DateTime? DayEnd(DateTime? day) =>
        day is DateTime d ? TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(d.Date.AddDays(1).AddSeconds(-1), DateTimeKind.Unspecified), ShopClock.Zone) : null;

    private static bool TryAmount(string? text, out decimal amount) =>
        decimal.TryParse(text?.Trim().Replace(" ", string.Empty).Replace('.', ','), NumberStyles.Number, Polish, out amount);

    private decimal ReadValue(string? text, string type, Dictionary<string, string> errors)
    {
        if (!TryAmount(text, out var value) || value <= 0)
            errors["DiscountValue"] = _l["AdminCoupon_ValueInvalid"];
        else if (type == "percentage" && value > 100)
            errors["DiscountValue"] = _l["AdminCoupon_PercentTooBig"];
        return value;
    }

    private decimal? ReadAmount(string? text, string field, Dictionary<string, string> errors)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (TryAmount(text, out var amount) && amount > 0) return amount;
        errors[field] = _l["AdminCoupon_AmountInvalid"];
        return null;
    }

    private async Task<string> NewCodeAsync(string prefix, int length)
    {
        // No 0/O or 1/I: staff read these aloud and print them on leaflets
        const string letters = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        while (true)
        {
            var code = prefix + new string(RandomNumberGenerator.GetItems<char>(letters, length));
            if (!await _unitOfWork.Coupons.AnyAsync(c => c.Code == code)) return code;
        }
    }

    private async Task FillAsync(AdminCouponFormViewModel model, Coupon? coupon = null)
    {
        var categories = (await _unitOfWork.Categories.FindAsync(c => !c.IsDeleted && c.IsActive)).OrderBy(c => c.DisplayOrder).ToList();
        if (model.UserId != null || coupon?.UserId != null)
        {
            model.UserId ??= coupon!.UserId;
            model.UserEmail = coupon?.User?.Email ?? (await _users.FindByIdAsync(model.UserId!))?.Email;
        }
        model.Categories = categories.Select(c => new AdminCouponOption($"c{c.Id}", c.Name)).ToList();
        if (model.ProductId is int productId && string.IsNullOrEmpty(model.ProductName))
            model.ProductName = (await _unitOfWork.Products.GetByIdAsync(productId))?.Name;

        if (coupon == null) return;
        model.Locked = true;
        model.Code = coupon.Code;
        model.DiscountType = coupon.DiscountType;
        model.DiscountValue = Value(coupon);
        model.CouponType = Types.Contains(coupon.CouponType) ? coupon.CouponType : "general";
        model.State = State(coupon);
        model.TotalGiven = coupon.CouponUsages.Sum(u => u.DiscountAmount);
        model.Uses = coupon.CouponUsages.OrderByDescending(u => u.UsedAt).Take(20)
            .Select(u => new AdminCouponUse(u.OrderId, u.Order?.OrderNumber ?? $"#{u.OrderId}", u.User?.Email, u.DiscountAmount, u.UsedAt)).ToList();
    }
}

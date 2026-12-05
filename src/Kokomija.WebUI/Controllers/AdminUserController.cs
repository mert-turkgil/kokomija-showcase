using System.Globalization;
using System.Security.Claims;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Models.ViewModels.Admin;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Kokomija.Controllers;

/// <summary>
/// Customers (admin roadmap 4.5): find a person, see their orders, and do one thing at a time on their card. Staff never
/// see or set a customer's password: the customer gets a reset link. Root and staff accounts are protected; a customer with
/// orders can't be deleted, because those orders are the shop's records.
/// </summary>
[Authorize(Roles = StaffRoles.Shop)]
public class AdminUserController : Controller
{
    private const int PageSize = 25;
    private const string BusinessRole = "Business";
    private static readonly CultureInfo Polish = CultureInfo.GetCultureInfo("pl-PL");
    private static readonly int[] BlockDays = { 7, 30, 365 };

    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger<AdminUserController> _logger;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly INIPValidationService _nip;
    private readonly IEmailService _email;
    private readonly ILocalizationService _l;

    public AdminUserController(IUnitOfWork unitOfWork, ILogger<AdminUserController> logger, UserManager<ApplicationUser> userManager,
        INIPValidationService nip, IEmailService email, ILocalizationService localizer)
    {
        _unitOfWork = unitOfWork;
        _logger = logger;
        _userManager = userManager;
        _nip = nip;
        _email = email;
        _l = localizer;
    }

    public async Task<IActionResult> Index(string tab = "all", string? q = null, int page = 1)
    {
        var users = await _userManager.Users.AsNoTracking().ToListAsync();
        var orders = (await _unitOfWork.Orders.GetAllAsync()).GroupBy(o => o.UserId).ToDictionary(g => g.Key ?? string.Empty, g => g.Count());
        var companies = (await _unitOfWork.Repository<BusinessProfile>().GetAllAsync()).GroupBy(b => b.UserId).ToDictionary(g => g.Key, g => g.First());
        var staff = new HashSet<string>();
        foreach (var role in StaffRoles.All)
            staff.UnionWith((await _userManager.GetUsersInRoleAsync(role)).Select(u => u.Id));

        var rows = users.Select(u =>
        {
            var company = companies.GetValueOrDefault(u.Id);
            return new AdminCustomerRow(u.Id, $"{u.FirstName} {u.LastName}".Trim(), u.Email ?? string.Empty, orders.GetValueOrDefault(u.Id),
                u.TotalSpent, u.VipTier, u.CreatedAt, u.LockoutEnd > DateTimeOffset.UtcNow, company?.CompanyName, company?.IsVerified == true, staff.Contains(u.Id));
        }).OrderByDescending(r => r.JoinedAt).ToList();

        var chosen = tab switch
        {
            // Companies waiting for a check come first: that is the work on this tab
            "business" => rows.Where(r => r.Company != null).OrderBy(r => r.CompanyVerified),
            "blocked" => rows.Where(r => r.Blocked),
            "staff" => rows.Where(r => r.IsStaff),
            _ => rows.AsEnumerable()
        };

        var query = q?.Trim();
        if (!string.IsNullOrEmpty(query))
            chosen = chosen.Where(r => r.Email.Contains(query, StringComparison.OrdinalIgnoreCase)
                || r.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || r.Company?.Contains(query, StringComparison.OrdinalIgnoreCase) == true);

        var list = chosen.ToList();
        var pages = Math.Max(1, (int)Math.Ceiling(list.Count / (double)PageSize));
        page = Math.Clamp(page, 1, pages);

        return View(new AdminCustomersViewModel
        {
            Tab = tab is "business" or "blocked" or "staff" ? tab : "all",
            Query = query,
            All = rows.Count,
            Business = rows.Count(r => r.Company != null),
            Blocked = rows.Count(r => r.Blocked),
            Staff = rows.Count(r => r.IsStaff),
            Page = page,
            Pages = pages,
            Rows = list.Skip((page - 1) * PageSize).Take(PageSize).ToList()
        });
    }

    public async Task<IActionResult> Edit(string id)
    {
        var model = await BuildAsync(id);
        if (model == null) return NotFound();
        if (model.IsRoot && !model.ViewerIsRoot) return Forbid();
        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(string id, string? firstName, string? lastName, string? phoneNumber)
    {
        var (user, refused) = await FindEditableAsync(id);
        if (refused != null) return refused;

        user!.FirstName = Clean(firstName);
        user.LastName = Clean(lastName);
        user.PhoneNumber = Clean(phoneNumber);
        var result = await _userManager.UpdateAsync(user);

        return Back(id, result.Succeeded ? "AdminCustomer_Saved" : "AdminCustomer_SaveFailed", result.Succeeded);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Block(string id, int days)
    {
        var (user, refused) = await FindManageableAsync(id);
        if (refused != null) return refused;

        user!.LockoutEnd = BlockDays.Contains(days) ? DateTimeOffset.UtcNow.AddDays(days) : DateTimeOffset.MaxValue;
        var result = await _userManager.UpdateAsync(user);
        // Signs them out everywhere at the next check
        if (result.Succeeded) await _userManager.UpdateSecurityStampAsync(user);
        return Back(id, result.Succeeded ? "AdminCustomer_Blocked" : "AdminCustomer_SaveFailed", result.Succeeded);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Unblock(string id)
    {
        var (user, refused) = await FindManageableAsync(id);
        if (refused != null) return refused;

        user!.LockoutEnd = null;
        var result = await _userManager.UpdateAsync(user);
        return Back(id, result.Succeeded ? "AdminCustomer_Unblocked" : "AdminCustomer_SaveFailed", result.Succeeded);
    }

    /// <summary>Sends the customer the same link "forgot password" sends. Staff never handle the password.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SendPasswordLink(string id)
    {
        var (user, refused) = await FindEditableAsync(id);
        if (refused != null) return refused;

        try
        {
            var code = await _userManager.GeneratePasswordResetTokenAsync(user!);
            var link = Url.Action("ResetPassword", "Account", new { code, email = user!.Email }, Request.Scheme)!;
            await _email.SendPasswordResetAsync(user.Email!, link, CultureInfo.CurrentCulture.TwoLetterISOLanguageName);
            return Back(id, "AdminCustomer_LinkSent", true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The password link for user {UserId} could not be sent", id);
            return Back(id, "AdminCustomer_LinkFailed", false);
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(string id)
    {
        var (user, refused) = await FindManageableAsync(id);
        if (refused != null) return refused;

        if (await _unitOfWork.Orders.AnyAsync(o => o.UserId == id))
            return Back(id, "AdminCustomer_HasOrders", false);

        var result = await _userManager.DeleteAsync(user!);
        if (!result.Succeeded) return Back(id, "AdminCustomer_SaveFailed", false);

        TempData["CustomersNotice"] = string.Format(_l["AdminCustomer_Deleted"], user!.Email);
        return RedirectToAction(nameof(Index));
    }

    /// <summary>
    /// What the account may open in the panel: nothing (a customer), the content pages (Redaktor) or the whole shop panel
    /// (Admin); see <see cref="StaffRoles"/>. The shop's staff give or take Redaktor; only Root gives or takes the whole
    /// panel. Never Root's account and never your own. The security stamp changes, so the old roles stop counting.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetAccess(string id, string access)
    {
        var user = await _userManager.FindByIdAsync(id);
        if (user == null) return NotFound();
        if (!PanelAccess.IsLevel(access)) return BadRequest();
        if (id == User.FindFirstValue(ClaimTypes.NameIdentifier) || await _userManager.IsInRoleAsync(user, StaffRoles.Root)) return Forbid();

        // Only Root makes someone the shop's admin, or takes it away
        var current = PanelAccess.Of(await _userManager.GetRolesAsync(user));
        if (!PanelAccess.MayGive(User.IsInRole(StaffRoles.Root), current, access)) return Forbid();

        // One level per person: its role on, every other panel role off
        var result = IdentityResult.Success;
        foreach (var (level, role) in PanelAccess.Levels.Where(l => l.Role != null).Select(l => (l.Level, l.Role!)))
        {
            var wanted = level == access;
            if (await _userManager.IsInRoleAsync(user, role) == wanted) continue;
            result = wanted ? await _userManager.AddToRoleAsync(user, role) : await _userManager.RemoveFromRoleAsync(user, role);
            if (!result.Succeeded) break;
        }

        if (result.Succeeded) await _userManager.UpdateSecurityStampAsync(user);
        _logger.LogWarning("{Viewer} set panel access for {UserId} to {Access}", User.Identity?.Name, id, access);
        return Back(id, result.Succeeded ? "AdminCustomer_AccessSaved" : "AdminCustomer_SaveFailed", result.Succeeded);
    }

    // ---------- Business customers ----------

    /// <summary>Adds a company to the account and checks it in the tax office's register straight away.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CompanyAdd(string id, string? nip, string? companyName)
    {
        if (await _userManager.FindByIdAsync(id) == null) return NotFound();
        if (await _nip.GetBusinessProfileAsync(id) != null) return RedirectToAction(nameof(Edit), new { id });

        var digits = new string((nip ?? string.Empty).Where(char.IsDigit).ToArray());
        if (digits.Length != 10) return Back(id, "AdminCustomer_NipInvalid", false);
        if (string.IsNullOrWhiteSpace(companyName)) return Back(id, "AdminCustomer_CompanyRequired", false);

        return await CheckCompanyAsync(id, digits, companyName.Trim());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CompanyCheck(string id)
    {
        var company = await _nip.GetBusinessProfileAsync(id);
        return company == null ? NotFound() : await CheckCompanyAsync(id, company.NIP, company.CompanyName);
    }

    /// <summary>Staff confirm the company themselves, when the register can't (name written differently, service down).</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CompanyApprove(string id)
    {
        var company = await _nip.GetBusinessProfileAsync(id);
        if (company == null) return NotFound();

        company.IsVerified = true;
        company.VerifiedAt = DateTime.UtcNow;
        company.UpdatedAt = DateTime.UtcNow;
        await _unitOfWork.SaveChangesAsync();
        await AddBusinessRoleAsync(id);
        return Back(id, "AdminCustomer_CompanyApproved", true);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CompanyRevoke(string id)
    {
        var company = await _nip.GetBusinessProfileAsync(id);
        if (company == null) return NotFound();

        company.IsVerified = false;
        company.IsBusinessModeActive = false;
        company.UpdatedAt = DateTime.UtcNow;
        await _unitOfWork.SaveChangesAsync();

        var user = await _userManager.FindByIdAsync(id);
        if (user != null && await _userManager.IsInRoleAsync(user, BusinessRole))
            await _userManager.RemoveFromRoleAsync(user, BusinessRole);
        return Back(id, "AdminCustomer_CompanyRevoked", true);
    }

    // ---------- helpers ----------

    private async Task<IActionResult> CheckCompanyAsync(string id, string nip, string companyName)
    {
        var ip = Request.HttpContext.Connection.RemoteIpAddress?.ToString();
        var result = await _nip.ValidateNIPAsync(nip, id, ip, companyName, byStaff: true);

        if (result.IsValid)
        {
            await AddBusinessRoleAsync(id);
            TempData["CustomerNotice"] = string.Format(_l["AdminCustomer_CompanyChecked"], result.CompanyName ?? companyName);
            return RedirectToAction(nameof(Edit), new { id });
        }

        _logger.LogInformation("Company check for user {UserId} failed: {Code}", id, result.ErrorCode);
        var key = result.ErrorCode switch
        {
            NIPValidationError.InvalidFormat or NIPValidationError.InvalidChecksum => "AdminCustomer_NipInvalid",
            NIPValidationError.NotFound => "AdminCustomer_NipNotFound",
            NIPValidationError.NameMismatch => "AdminCustomer_NameMismatch",
            NIPValidationError.NotActive => "AdminCustomer_NipNotActive",
            _ => "AdminCustomer_RegisterDown"
        };
        TempData["CustomerError"] = string.Format(_l[key].ToString(), result.VATStatus);
        return RedirectToAction(nameof(Edit), new { id });
    }

    private async Task AddBusinessRoleAsync(string id)
    {
        var user = await _userManager.FindByIdAsync(id);
        if (user != null && !await _userManager.IsInRoleAsync(user, BusinessRole))
            await _userManager.AddToRoleAsync(user, BusinessRole);
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private IActionResult Back(string id, string key, bool good)
    {
        TempData[good ? "CustomerNotice" : "CustomerError"] = _l[key].ToString();
        return RedirectToAction(nameof(Edit), new { id });
    }

    private async Task<(ApplicationUser? User, IActionResult? Refused)> FindEditableAsync(string id)
    {
        var user = await _userManager.FindByIdAsync(id);
        if (user == null) return (null, NotFound());
        if (await _userManager.IsInRoleAsync(user, "Root") && !User.IsInRole("Root")) return (null, Forbid());
        return (user, null);
    }

    /// <summary>Block and delete: never Root, never yourself, and only Root may touch a staff account.</summary>
    private async Task<(ApplicationUser? User, IActionResult? Refused)> FindManageableAsync(string id)
    {
        var user = await _userManager.FindByIdAsync(id);
        if (user == null) return (null, NotFound());

        var isSelf = id == User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (isSelf || await _userManager.IsInRoleAsync(user, "Root")
            || (await _userManager.IsInRoleAsync(user, "Admin") && !User.IsInRole("Root")))
            return (null, Forbid());

        return (user, null);
    }

    private async Task<AdminCustomerViewModel?> BuildAsync(string id)
    {
        var user = await _userManager.FindByIdAsync(id);
        if (user == null) return null;

        var orders = await _unitOfWork.Orders.GetOrdersByUserIdAsync(id);
        var coupons = await _unitOfWork.Repository<Coupon>().FindAsync(c => c.UserId == id);
        var company = await _nip.GetBusinessProfileAsync(id);

        return new AdminCustomerViewModel
        {
            Id = id,
            FirstName = user.FirstName,
            LastName = user.LastName,
            PhoneNumber = user.PhoneNumber,
            Email = user.Email ?? string.Empty,
            EmailConfirmed = user.EmailConfirmed,
            JoinedAt = user.CreatedAt,
            LastLogin = user.LastLoginAt,
            VipTier = user.VipTier,
            TotalSpent = user.TotalSpent,
            BlockedUntil = user.LockoutEnd,
            IsRoot = await _userManager.IsInRoleAsync(user, "Root"),
            IsAdmin = await _userManager.IsInRoleAsync(user, "Admin"),
            Access = PanelAccess.Of(await _userManager.GetRolesAsync(user)),
            ViewerIsRoot = User.IsInRole("Root"),
            IsSelf = id == User.FindFirstValue(ClaimTypes.NameIdentifier),
            ReviewCount = await _unitOfWork.ProductReviews.CountAsync(r => r.UserId == id),
            Orders = orders.OrderByDescending(o => o.CreatedAt).Take(10)
                .Select(o => new AdminCustomerOrder(o.Id, o.OrderNumber, o.CreatedAt, o.TotalAmount, o.OrderStatus, o.PaymentStatus)).ToList(),
            Coupons = coupons.OrderByDescending(c => c.CreatedAt).Select(c => new AdminCustomerCoupon(c.Id, c.Code,
                c.DiscountType == "percentage" ? $"{c.DiscountValue.ToString("0.##", Polish)}%" : c.DiscountValue.ToString("C2", Polish),
                c.IsActive && !c.IsExpired, c.ValidUntil, c.UsageCount)).ToList(),
            Company = company == null ? null : new AdminCustomerCompany(company.NIP, company.CompanyName, company.REGON,
                company.WorkingAddress ?? company.ResidenceAddress, company.IsVerified, company.VerifiedAt, company.IsBusinessModeActive)
        };
    }
}

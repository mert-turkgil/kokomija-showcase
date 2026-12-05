using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Models.ViewModels.Admin;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Security.Claims;

namespace Kokomija.Controllers;

[Authorize(Roles = StaffRoles.Panel)]
public class AdminController : Controller
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger<AdminController> _logger;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly ICarrierApiService _carrierApiService;
    private readonly IWebHostEnvironment _environment;

    // Constants for demo order detection
    private const string DemoPaymentIntentPrefix = "demo_";
    private const string DemoPaymentIntent = "demo";

    public AdminController(IUnitOfWork unitOfWork, ILogger<AdminController> logger, UserManager<ApplicationUser> userManager,
        ICarrierApiService carrierApiService, IWebHostEnvironment environment)
    {
        _environment = environment;
        _unitOfWork = unitOfWork;
        _logger = logger;
        _userManager = userManager;
        _carrierApiService = carrierApiService;
    }

    /// <summary>
    /// The start page: what is waiting, today's and this month's sales in Polish time, the latest orders and the
    /// products running out. Counted in the database (no whole tables in memory); demo orders are left out.
    /// The rest of the team (Redaktor, packing, customer service) gets a start page of its own jobs instead (Views/Admin/Team):
    /// no sales figures.
    /// </summary>
    public async Task<IActionResult> Index([FromServices] IAdminWorkService work, [FromServices] IAdminSetupService setup)
    {
        var model = new AdminDashboardViewModel { ShopNow = ShopClock.Now() };

        if (!StaffRoles.IsShopStaff(User))
        {
            model.FirstName = (await _userManager.GetUserAsync(User))?.FirstName;
            model.Work = await work.GetCountsAsync();
            return View("Team", model);
        }

        try
        {
            model.FirstName = (await _userManager.GetUserAsync(User))?.FirstName;
            model.Work = await work.GetCountsAsync();
            model.Setup = await setup.GetAsync();

            var todayStart = ShopClock.TodayStartUtc();
            var monthStart = ShopClock.MonthStartUtc();
            var month = (await _unitOfWork.Orders.FindAsync(o => o.CreatedAt >= monthStart
                && o.StripePaymentIntentId != "" && !o.StripePaymentIntentId.StartsWith(DemoPaymentIntent)
                && (o.PaymentStatus == "paid" || o.PaymentStatus == "refunded"))).ToList();

            // Sales are what the shop keeps: the order total less any refund
            model.OrdersThisMonth = month.Count;
            model.SalesThisMonth = month.Sum(o => o.TotalAmount - o.RefundedAmount);
            model.OrdersToday = month.Count(o => o.CreatedAt >= todayStart);
            model.SalesToday = month.Where(o => o.CreatedAt >= todayStart).Sum(o => o.TotalAmount - o.RefundedAmount);

            model.RecentOrders = (await _unitOfWork.Orders.GetRecentOrdersAsync(12))
                .Where(o => !IsDemoOrder(o.StripePaymentIntentId))
                .Take(6)
                .Select(o => new DashboardOrderRow(o.Id, o.OrderNumber,
                    string.IsNullOrWhiteSpace(o.CustomerName) ? o.CustomerEmail : o.CustomerName!,
                    ShopClock.ToShopTime(o.CreatedAt), o.TotalAmount, o.OrderStatus, o.PaymentStatus))
                .ToList();

            model.LowStock = (await _unitOfWork.Products.FindAsync(
                    p => p.IsActive && p.Variants.Sum(v => v.StockQuantity) < AdminWorkService.LowStockLimit,
                    p => p.Variants, p => p.Images))
                .OrderBy(p => p.Variants.Sum(v => v.StockQuantity))
                .ThenBy(p => p.Name)
                .Take(6)
                .Select(p => new DashboardStockRow(p.Id, p.Name, p.Variants.Sum(v => v.StockQuantity),
                    WebImages.Existing(_environment, p.Images.OrderByDescending(i => i.IsPrimary).ThenBy(i => i.DisplayOrder).FirstOrDefault()?.ImageUrl), p.PackSize))
                .ToList();

            var now = DateTime.UtcNow;
            model.ProductsOnSale = await _unitOfWork.Products.CountAsync(p => p.IsActive);
            model.ProductsTotal = await _unitOfWork.Products.CountAsync(p => true);
            var staffIds = new HashSet<string>();
            foreach (var role in StaffRoles.All)
                staffIds.UnionWith((await _userManager.GetUsersInRoleAsync(role)).Select(u => u.Id));
            var staff = staffIds.Count;
            model.Customers = Math.Max(0, await _userManager.Users.CountAsync() - staff);
            model.NewsletterSubscribers = await _unitOfWork.Repository<NewsletterSubscription>().CountAsync(n => n.IsActive);
            model.ActiveCoupons = await _unitOfWork.Coupons.CountAsync(c => c.IsActive && (c.ValidUntil == null || c.ValidUntil > now));
            var monthAgo = now.AddDays(-30);
            model.ReviewsLast30Days = await _unitOfWork.ProductReviews.CountAsync(r => r.CreatedAt >= monthAgo);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Admin dashboard data could not be read");
            model.LoadFailed = true;
        }

        return View(model);
    }

    // There was never a page here; the customer list lives in AdminUser
    public IActionResult Users() => RedirectToAction("Index", "AdminUser");

    // Orders and returns moved to their own controllers (roadmap 4.3); old links and bookmarks land there
    public IActionResult Orders() => RedirectToAction("Index", "AdminOrders");
    public IActionResult OrderDetails(int id) => RedirectToAction("Details", "AdminOrders", new { id });
    public IActionResult ReturnRequests() => RedirectToAction("Index", "AdminReturns");
    public IActionResult ReturnRequestDetails(int id) => RedirectToAction("Details", "AdminReturns", new { id });


    /// <summary>
    /// Helper method to determine if an order is a demo order based on payment intent ID
    /// </summary>
    private static bool IsDemoOrder(string? paymentIntentId)
    {
        if (string.IsNullOrEmpty(paymentIntentId))
            return true;

        return paymentIntentId.Equals(DemoPaymentIntent, StringComparison.OrdinalIgnoreCase) ||
               paymentIntentId.StartsWith(DemoPaymentIntentPrefix, StringComparison.OrdinalIgnoreCase);
    }

    #region Carrier API Endpoints

    /// <summary>
    /// POST: Process carrier webhook
    /// </summary>
    [HttpPost]
    [AllowAnonymous]
    [IgnoreAntiforgeryToken]  // the carrier signs this instead
    public async Task<IActionResult> CarrierWebhook([FromRoute] string carrierCode)
    {
        try
        {
            using var reader = new StreamReader(Request.Body);
            var payload = await reader.ReadToEndAsync();
            var signature = Request.Headers["X-Webhook-Signature"].ToString();
            
            var result = await _carrierApiService.ProcessWebhookAsync(carrierCode, payload, signature);
            
            if (result.Success)
            {
                return Ok(new { success = true });
            }
            
            return BadRequest(new { success = false, message = result.Message });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error processing carrier webhook for {CarrierCode}", carrierCode);
            return StatusCode(500, new { success = false, message = "Error processing webhook" });
        }
    }

    #endregion

    // Old addresses keep working
    public IActionResult Settings(string? tab = null) => tab switch
    {
        "categories" => RedirectToAction("Index", "AdminCategories"),
        "carousel" => RedirectToAction("Index", "AdminBanner"),
        "translations" => RedirectToAction("Index", "AdminTranslations"),
        _ => RedirectToAction("Index", "AdminSettings")
    };
    public IActionResult ShippingRates() => RedirectToAction("Index", "AdminShipping");
    public IActionResult ShippingProviders() => RedirectToAction("Carriers", "AdminShipping");
    public IActionResult TaxRates() => RedirectToAction("Index", "AdminSettings");
    public IActionResult Financial() => RedirectToAction("Index", "AdminMoney");
    public IActionResult CommissionSettings() => RedirectToAction("Index", "AdminDeveloper");
    public IActionResult DeveloperEarnings() => RedirectToAction("Earnings", "AdminDeveloper");

    // The coupon pages moved to AdminCouponsController; old addresses still land there
    public IActionResult Coupons() => RedirectToAction("Index", "AdminCoupons");
    public IActionResult CreateCoupon() => RedirectToAction("Create", "AdminCoupons");
    public IActionResult CouponDetails(int id) => RedirectToAction("Edit", "AdminCoupons", new { id });
    public IActionResult EditCoupon(int id) => RedirectToAction("Edit", "AdminCoupons", new { id });
}

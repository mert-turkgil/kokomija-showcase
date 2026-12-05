using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Models.ViewModels;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using System.Security.Claims;

namespace Kokomija.Controllers;

[Authorize]
public class WishlistController : Controller
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger<WishlistController> _logger;
    private readonly AlertLinks _alertLinks;
    private readonly ILocalizationService _l;

    private readonly IPromotionPrices _promotions;

    public WishlistController(IUnitOfWork unitOfWork, ILogger<WishlistController> logger, AlertLinks alertLinks, ILocalizationService l,
        IPromotionPrices promotions)
    {
        _promotions = promotions;
        _unitOfWork = unitOfWork;
        _logger = logger;
        _alertLinks = alertLinks;
        _l = l;
    }

    // ---------- Wishlist alerts: e-mail when something on the list gets cheaper or a coupon covers it ----------

    /// <summary>The switch on the wishlist page. On means the customer asked for these e-mails; the time is kept.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Alerts(bool on)
    {
        var user = await _unitOfWork.Repository<ApplicationUser>().FirstOrDefaultAsync(u => u.Id == User.FindFirstValue(ClaimTypes.NameIdentifier));
        if (user == null) return Challenge();

        if (user.WishlistAlerts != on)
        {
            user.WishlistAlerts = on;
            user.WishlistAlertsChangedAt = DateTime.UtcNow;
            await _unitOfWork.SaveChangesAsync();
        }
        TempData["WishlistAlertsNotice"] = (string)_l[on ? "WishlistAlerts_TurnedOn" : "WishlistAlerts_TurnedOff"];
        return RedirectToAction("Wishlist", "Account");
    }

    /// <summary>The link in an alert e-mail only asks: mail scanners follow links, so turning off takes a button press.</summary>
    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> AlertsOff(string? token)
    {
        var user = await UserFromTokenAsync(token);
        if (user == null) return AlertsBadLink();
        if (!user.WishlistAlerts) return AlertsAreOff();
        return View("~/Views/Newsletter/Result.cshtml", new NewsletterResultViewModel(
            _l["WishlistAlerts_OffTitle"], _l["WishlistAlerts_OffLead"], "info", "fa-bell-slash", token,
            Controller: "Wishlist", Action: "AlertsOff", Confirm: _l["WishlistAlerts_OffYes"], Keep: _l["WishlistAlerts_OffKeep"]));
    }

    [HttpPost]
    [AllowAnonymous]
    [ActionName("AlertsOff")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("forms")]
    public async Task<IActionResult> AlertsOffConfirmed(string? token)
    {
        var user = await UserFromTokenAsync(token);
        if (user == null) return AlertsBadLink();
        await TurnOffAsync(user);
        return AlertsAreOff();
    }

    /// <summary>The mail program's own "unsubscribe" button (RFC 8058): a POST with no page, no form and no sign-in.</summary>
    [HttpPost]
    [AllowAnonymous]
    [IgnoreAntiforgeryToken]
    [EnableRateLimiting("forms")]
    public async Task<IActionResult> AlertsOneClick(string? token)
    {
        var user = await UserFromTokenAsync(token);
        if (user == null) return BadRequest();
        await TurnOffAsync(user);
        return Ok();
    }

    private async Task<ApplicationUser?> UserFromTokenAsync(string? token)
    {
        var userId = _alertLinks.UserIdFrom(token);
        return userId == null ? null : await _unitOfWork.Repository<ApplicationUser>().FirstOrDefaultAsync(u => u.Id == userId);
    }

    private async Task TurnOffAsync(ApplicationUser user)
    {
        if (!user.WishlistAlerts) return;
        user.WishlistAlerts = false;
        user.WishlistAlertsChangedAt = DateTime.UtcNow;
        await _unitOfWork.SaveChangesAsync();
        _logger.LogInformation("Wishlist alerts turned off from an e-mail link for user {UserId}", user.Id);
    }

    private ViewResult AlertsAreOff() => View("~/Views/Newsletter/Result.cshtml",
        new NewsletterResultViewModel(_l["WishlistAlerts_OffDoneTitle"], _l["WishlistAlerts_OffDoneLead"], "ok", "fa-check"));

    private ViewResult AlertsBadLink() => View("~/Views/Newsletter/Result.cshtml",
        new NewsletterResultViewModel(_l["Newsletter_BadLinkTitle"], _l["Newsletter_BadLinkLead"], "error", "fa-link-slash"));

    // View wishlist page - redirects to Account page wishlist tab
    [HttpGet]
    public IActionResult Index()
    {
        return RedirectToAction("Wishlist", "Account");
    }

    // Toggle wishlist (add or remove)
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Toggle(int productId)
    {
        try
        {
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(userId))
            {
                return Json(new { success = false, message = "User not authenticated", requiresLogin = true });
            }

            var exists = await _unitOfWork.Wishlists.ExistsAsync(userId, productId);
            
            if (exists)
            {
                // Remove from wishlist
                var wishlistItem = await _unitOfWork.Wishlists.GetByUserAndProductAsync(userId, productId);
                if (wishlistItem != null)
                {
                    _unitOfWork.Wishlists.Remove(wishlistItem);
                    await _unitOfWork.SaveChangesAsync();
                    return Json(new { success = true, added = false, message = "Removed from wishlist" });
                }
            }
            else
            {
                // Add to wishlist
                var product = await _unitOfWork.Products.GetByIdAsync(productId);
                if (product == null)
                {
                    return Json(new { success = false, message = "Product not found" });
                }
                if (!product.IsActive)
                {
                    return Json(new { success = false, message = "This product is no longer available" });
                }

                var wishlistItem = new Wishlist
                {
                    UserId = userId,
                    ProductId = productId,
                    AddedAt = DateTime.UtcNow,
                    NotifiedPrice = await PriceNowAsync(product)
                };

                await _unitOfWork.Wishlists.AddAsync(wishlistItem);
                await _unitOfWork.SaveChangesAsync();
                
                return Json(new { success = true, added = true, message = "Added to wishlist" });
            }

            return Json(new { success = false, message = "Operation failed" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error toggling wishlist");
            return Json(new { success = false, message = "An error occurred" });
        }
    }

    // API endpoints for AJAX calls
    [HttpPost("api/wishlist/add")]
    [ValidateAntiForgeryToken]
public async Task<IActionResult> AddToWishlist([FromBody] WishlistRequest request)
    {
        try
        {
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(userId))
            {
                return Unauthorized(new { message = "User not authenticated" });
            }

            // Check if product exists
            var product = await _unitOfWork.Products.GetByIdAsync(request.ProductId);
            if (product == null)
            {
                return NotFound(new { message = "Product not found" });
            }
            if (!product.IsActive)
            {
                return NotFound(new { message = "This product is no longer available" });
            }

            // Check if already in wishlist
            var exists = await _unitOfWork.Wishlists.ExistsAsync(userId, request.ProductId);
            if (exists)
            {
                return BadRequest(new { message = "Product already in wishlist" });
            }

            // Add to wishlist
            var wishlistItem = new Wishlist
            {
                UserId = userId,
                ProductId = request.ProductId,
                AddedAt = DateTime.UtcNow,
                NotifiedPrice = await PriceNowAsync(product)
            };

            await _unitOfWork.Wishlists.AddAsync(wishlistItem);
            await _unitOfWork.SaveChangesAsync();

            _logger.LogInformation("User {UserId} added product {ProductId} to wishlist", userId, request.ProductId);

            return Ok(new { message = "Product added to wishlist", wishlistId = wishlistItem.Id });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding product to wishlist");
            return StatusCode(500, new { message = "An error occurred while adding to wishlist" });
        }
    }

    [HttpPost("remove")]
    [Route("api/wishlist/remove")]
    [ValidateAntiForgeryToken]
public async Task<IActionResult> RemoveFromWishlist([FromBody] WishlistRequest request)
    {
        try
        {
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(userId))
            {
                return Unauthorized(new { message = "User not authenticated" });
            }

            var wishlistItem = await _unitOfWork.Wishlists.GetByUserAndProductAsync(userId, request.ProductId);
            if (wishlistItem == null)
            {
                return NotFound(new { message = "Product not in wishlist" });
            }

            _unitOfWork.Wishlists.Remove(wishlistItem);
            await _unitOfWork.SaveChangesAsync();

            _logger.LogInformation("User {UserId} removed product {ProductId} from wishlist", userId, request.ProductId);

            return Ok(new { message = "Product removed from wishlist" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error removing product from wishlist");
            return StatusCode(500, new { message = "An error occurred while removing from wishlist" });
        }
    }

    [HttpGet]
    [Route("api/wishlist")]
    public async Task<IActionResult> GetWishlist()
    {
        try
        {
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(userId))
            {
                return Unauthorized(new { message = "User not authenticated" });
            }

            var wishlistItems = await _unitOfWork.Wishlists.GetByUserIdAsync(userId);
            var promotions = await _promotions.SetAsync();
            var now = DateTime.UtcNow;

            var result = wishlistItems.Select(w => new
            {
                id = w.Id,
                productId = w.ProductId,
                productName = w.Product.Name,
                price = promotions.PriceFor(w.ProductId, w.Product.CategoryId, w.Product.Price, now),
                imageUrl = w.Product.Images?.FirstOrDefault()?.ImageUrl ?? "logo_black.png",
                addedAt = w.AddedAt
            });

            return Ok(result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error retrieving wishlist");
            return StatusCode(500, new { message = "An error occurred while retrieving wishlist" });
        }
    }

    [HttpGet("check/{productId}")]
    [Route("api/wishlist/check/{productId}")]
    public async Task<IActionResult> CheckWishlist(int productId)
    {
        try
        {
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(userId))
            {
                return Unauthorized(new { message = "User not authenticated" });
            }

            var exists = await _unitOfWork.Wishlists.ExistsAsync(userId, productId);

            return Ok(new { inWishlist = exists });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error checking wishlist status");
            return StatusCode(500, new { message = "An error occurred while checking wishlist" });
        }
    }
    /// <summary>The price the shopper sees now (a running promotion's counts): where a wishlist alert's "cheaper" starts.</summary>
    private async Task<decimal> PriceNowAsync(Product product) =>
        (await _promotions.SaleAsync(product.Id, product.CategoryId, product.Price))?.Price ?? product.Price;
}

public class WishlistRequest
{
    public int ProductId { get; set; }
}

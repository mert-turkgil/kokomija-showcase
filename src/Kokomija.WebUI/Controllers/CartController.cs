using Microsoft.AspNetCore.RateLimiting;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Models.ViewModels.Cart;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace Kokomija.Controllers
{
    [Route("Cart")]
    public class CartController : Controller
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly ILocalizationService _localizationService;
        private readonly ILogger<CartController> _logger;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IConfiguration _configuration;
        private readonly IShippingService _shippingService;
        private readonly INIPValidationService _nipValidationService;
        private readonly IStripeService _stripeService;
        private readonly ICouponEligibilityService _couponEligibility;

        private readonly IPhotoCatalog _photos;
        private readonly IPromotionPrices _promotions;

        public CartController(
            IUnitOfWork unitOfWork,
            ILocalizationService localizationService,
            ILogger<CartController> logger,
            UserManager<ApplicationUser> userManager,
            IConfiguration configuration,
            IShippingService shippingService,
            INIPValidationService nipValidationService,
            IStripeService stripeService,
            IPhotoCatalog photos,
            ICouponEligibilityService couponEligibility,
            IPromotionPrices promotions)
        {
            _photos = photos;
            _promotions = promotions;
            _unitOfWork = unitOfWork;
            _localizationService = localizationService;
            _logger = logger;
            _userManager = userManager;
            _configuration = configuration;
            _shippingService = shippingService;
            _nipValidationService = nipValidationService;
            _stripeService = stripeService;
            _couponEligibility = couponEligibility;
        }

        #region View Actions

        [HttpGet("")]
        [HttpGet("Index")]
        public async Task<IActionResult> Index()
        {
            // Redirect to login if not authenticated
            if (User.Identity?.IsAuthenticated != true)
            {
                // Store the return URL so user can continue after login
                return RedirectToAction("Login", "Account", new { returnUrl = Url.Action("Index", "Cart") });
            }

            var userId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userId))
            {
                return RedirectToAction("Login", "Account", new { returnUrl = Url.Action("Index", "Cart") });
            }

            var cartItems = await _unitOfWork.Carts.GetByUserIdAsync(userId);
            
            // Check for applied coupon in session
            Coupon? appliedCoupon = null;
            var couponCode = HttpContext.Session.GetString("AppliedCouponCode");
            if (!string.IsNullOrEmpty(couponCode))
            {
                appliedCoupon = await _unitOfWork.Coupons.GetByCodeAsync(couponCode);
            }
            
            var viewModel = await BuildCartViewModel(cartItems, appliedCoupon);

            // js/cart-page.js refreshes the lines and the summary in place after every change
            if (Request.Query["partial"] == "body")
                return PartialView("_CartBody", viewModel);

            ViewData["Title"] = _localizationService["CartPage_Title"];
            return View(viewModel);
        }

        #endregion

        #region API Actions - Cart Management

        [HttpPost("api/add")]
        [ValidateAntiForgeryToken]
public async Task<IActionResult> AddToCart([FromBody] CartAddRequest request)
        {
            // If not authenticated, return unauthorized - client will redirect to login
            if (User.Identity?.IsAuthenticated != true)
            {
                return Json(new { success = false, message = "Please login to add items to cart", requiresLogin = true });
            }

            var userId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userId))
                return Json(new { success = false, message = _localizationService["Cart_SignInFirst"], requiresLogin = true });

            try
            {
                // Validate product exists and is active
                var product = await _unitOfWork.Products.GetByIdAsync(request.ProductId);
                if (product == null)
                    return Json(new { success = false, message = "Product not found" });
                if (!product.IsActive)
                    return Json(new { success = false, message = "This product is no longer available" });
                if (product.IsBusinessOnly && !await IsBusinessModeActiveAsync())
                    return Json(new { success = false, message = string.Format(_localizationService["Business_OnlyForBusiness"], product.Name) });

                // Validate stock availability (size + colour + pack; an ambiguous line is refused)
                var variant = await _unitOfWork.ProductVariants.FindForCartLineAsync(
                    request.ProductId, request.SizeId, request.ColorId, request.PackQuantityId);

                if (variant == null)
                    return Json(new { success = false, message = "Selected variant not found" });

                // Check if item already exists in cart
                var existingItem = await _unitOfWork.Carts.GetCartItemAsync(
                    userId,
                    request.ProductId,
                    request.ColorId,
                    request.SizeId,
                    request.PackQuantityId);

                var requestedTotal = request.Quantity + (existingItem?.Quantity ?? 0);

                if (variant.StockQuantity <= 0)
                    return Json(new { success = false, message = "This product is out of stock" });
                if (requestedTotal > variant.StockQuantity)
                    return Json(new { success = false, message = $"Only {variant.StockQuantity} items available in stock" });

                if (existingItem != null)
                {
                    // Update quantity
                    existingItem.Quantity += request.Quantity;
                }
                else
                {
                    // Add new item
                    var cartItem = new Cart
                    {
                        UserId = userId,
                        ProductId = request.ProductId,
                        ColorId = request.ColorId,
                        SizeId = request.SizeId,
                        PackQuantityId = request.PackQuantityId,
                        Quantity = request.Quantity,
                        AddedAt = DateTime.UtcNow
                    };

                    await _unitOfWork.Carts.AddAsync(cartItem);
                }

                await _unitOfWork.SaveChangesAsync();

                var count = await _unitOfWork.Carts.GetCartCountAsync(userId);
                return Json(new { success = true, count });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error adding to cart");
                return Json(new { success = false, message = _localizationService["Cart_TryAgain"] });
            }
        }

        [Authorize]
        [HttpPost("api/update-quantity")]
        [ValidateAntiForgeryToken]
public async Task<IActionResult> UpdateQuantity([FromBody] UpdateCartItemRequest request)
        {
            var userId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userId))
            {
                return Json(new { success = false, message = _localizationService["Cart_SignInFirst"] });
            }

            try
            {
                var cartItem = await _unitOfWork.Carts.GetCartItemAsync(
                    userId,
                    request.ProductId,
                    request.ColorId,
                    request.SizeId,
                    request.PackQuantityId);

                if (cartItem == null)
                {
                    return Json(new { success = false, message = _localizationService["Cart_NotInCart"] });
                }

                if (request.Quantity <= 0)
                {
                    _unitOfWork.Carts.Remove(cartItem);
                }
                else
                {
                    // Never more than the stock of that size, colour and pack
                    var variant = await _unitOfWork.ProductVariants.FindForCartLineAsync(
                        cartItem.ProductId, cartItem.SizeId, cartItem.ColorId, cartItem.PackQuantityId);
                    cartItem.Quantity = variant != null && variant.StockQuantity > 0
                        ? Math.Min(request.Quantity, variant.StockQuantity)
                        : request.Quantity;
                }

                await _unitOfWork.SaveChangesAsync();

                // Recalculate cart totals
                var cartItems = await _unitOfWork.Carts.GetByUserIdAsync(userId);
                var updatedViewModel = await BuildCartViewModel(cartItems);

                return Json(new
                {
                    success = true,
                    subtotal = updatedViewModel.Subtotal,
                    shippingCost = updatedViewModel.ShippingCost,
                    discountAmount = updatedViewModel.DiscountAmount,
                    taxAmount = updatedViewModel.TaxAmount,
                    total = updatedViewModel.Total,
                    itemCount = cartItems.Count(),
                    hasFreeShipping = updatedViewModel.HasFreeShipping,
                    remainingForFreeShipping = updatedViewModel.RemainingForFreeShipping
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating cart quantity");
                return Json(new { success = false, message = _localizationService["Cart_TryAgain"] });
            }
        }

        [Authorize]
        [HttpPost("api/remove")]
        [ValidateAntiForgeryToken]
public async Task<IActionResult> RemoveItem([FromBody] RemoveCartItemRequest request)
        {
            var userId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userId))
            {
                return Json(new { success = false, message = _localizationService["Cart_SignInFirst"] });
            }

            try
            {
                var cartItem = await _unitOfWork.Carts.GetCartItemAsync(
                    userId,
                    request.ProductId,
                    request.ColorId,
                    request.SizeId,
                    request.PackQuantityId);

                if (cartItem != null)
                {
                    _unitOfWork.Carts.Remove(cartItem);
                    await _unitOfWork.SaveChangesAsync();
                }

                // Recalculate cart totals
                var cartItems = await _unitOfWork.Carts.GetByUserIdAsync(userId);
                var updatedViewModel = await BuildCartViewModel(cartItems);

                return Json(new
                {
                    success = true,
                    subtotal = updatedViewModel.Subtotal,
                    shippingCost = updatedViewModel.ShippingCost,
                    discountAmount = updatedViewModel.DiscountAmount,
                    taxAmount = updatedViewModel.TaxAmount,
                    total = updatedViewModel.Total,
                    itemCount = cartItems.Count(),
                    hasFreeShipping = updatedViewModel.HasFreeShipping,
                    remainingForFreeShipping = updatedViewModel.RemainingForFreeShipping
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error removing cart item");
                return Json(new { success = false, message = _localizationService["Cart_TryAgain"] });
            }
        }

        [AllowAnonymous]
        [HttpGet("api/items")]
        public async Task<IActionResult> GetCartItems()
        {
            var userId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userId))
                return Json(new List<object>());

            var items = await _unitOfWork.Carts.GetByUserIdAsync(userId);
            var promotions = await _promotions.SetAsync();
            var now = DateTime.UtcNow;

            var cartItems = items.Select(c => new
            {
                productId = c.ProductId,
                productName = c.Product.Name,
                colorId = c.ColorId,
                colorName = c.Color?.DisplayName ?? c.Color?.Name,
                sizeId = c.SizeId,
                sizeName = c.Size?.DisplayName ?? c.Size?.Name,
                quantity = c.Quantity,
                price = promotions.PriceFor(c.ProductId, c.Product.CategoryId, c.Product.Price, now),
                imageUrl = c.Product.Images.FirstOrDefault()?.ImageUrl ?? "logo_black.png"
            });

            return Json(cartItems);
        }

        [Authorize]
        [HttpGet("api/count")]
        public async Task<IActionResult> GetCartCount()
        {
            var userId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userId))
                return Json(new { count = 0 });

            var count = await _unitOfWork.Carts.GetCartCountAsync(userId);
            return Json(new { count });
        }

        [Authorize]
        [HttpPost("api/merge")]
        [ValidateAntiForgeryToken]
public async Task<IActionResult> MergeGuestCart([FromBody] List<GuestCartItem> guestItems)
        {
            var userId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userId))
                return Json(new { success = false, message = _localizationService["Cart_SignInFirst"] });

            try
            {
                foreach (var guestItem in guestItems)
                {
                    var existingItem = await _unitOfWork.Carts.GetCartItemAsync(
                        userId,
                        guestItem.ProductId,
                        guestItem.ColorId,
                        guestItem.SizeId,
                        guestItem.PackQuantityId);

                    if (existingItem != null)
                    {
                        existingItem.Quantity += guestItem.Quantity;
                    }
                    else
                    {
                        var cartItem = new Cart
                        {
                            UserId = userId,
                            ProductId = guestItem.ProductId,
                            ColorId = guestItem.ColorId,
                            SizeId = guestItem.SizeId,
                            PackQuantityId = guestItem.PackQuantityId,
                            Quantity = guestItem.Quantity,
                            AddedAt = DateTime.UtcNow
                        };

                        await _unitOfWork.Carts.AddAsync(cartItem);
                    }
                }

                await _unitOfWork.SaveChangesAsync();
                var count = await _unitOfWork.Carts.GetCartCountAsync(userId);

                return Json(new { success = true, count });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error merging guest cart");
                return Json(new { success = false, message = _localizationService["Cart_TryAgain"] });
            }
        }

        #endregion

        #region Coupon Management

        [Authorize]
        [HttpPost("api/apply-coupon")]
        [ValidateAntiForgeryToken]
[EnableRateLimiting("checkout")]
public async Task<IActionResult> ApplyCoupon([FromBody] ApplyCouponRequest request)
        {
            var userId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userId))
            {
                return Json(new { success = false, message = _localizationService["Cart_SignInFirst"] });
            }

            try
            {
                // Validate coupon code
                var coupon = await _unitOfWork.Coupons.GetByCodeAsync(request.CouponCode);

                if (coupon == null)
                {
                    return Json(new { success = false, message = _localizationService["Cart_Coupon_Invalid"] });
                }

                // Checkout applies a coupon only through its Stripe promotion code; one without it would show a
                // discount here that the payment page then drops
                if (string.IsNullOrEmpty(coupon.StripePromotionCodeId))
                {
                    return Json(new { success = false, message = _localizationService["Cart_CouponNotOnline"] });
                }

                // Stripe has to know the coupon for it to work at payment. The row stays either way: it holds the coupon's history,
                // and a coupon Stripe no longer has can be linked again.
                if (!string.IsNullOrEmpty(coupon.StripeCouponId))
                {
                    var state = await _stripeService.GetCouponStateAsync(coupon.StripeCouponId);
                    if (state == StripeCouponState.Missing)
                    {
                        _logger.LogWarning("Coupon {Code} is no longer on Stripe; marked as not linked", coupon.Code);
                        coupon.StripeCouponId = null;
                        coupon.StripePromotionCodeId = null;
                        await _unitOfWork.SaveChangesAsync();
                    }

                    if (state != StripeCouponState.Valid)
                    {
                        return Json(new { success = false, message = _localizationService[state == StripeCouponState.Unreachable ? "Cart_TryAgain" : "Cart_Coupon_Invalid"] });
                    }
                }

                var cartItems = await _unitOfWork.Carts.GetByUserIdAsync(userId);
                decimal subtotal = cartItems.Sum(c => c.Product.Price * c.Quantity);

                var shopper = await _userManager.FindByIdAsync(userId);
                var refusal = shopper == null
                    ? CouponRefusal.Inactive
                    : await _couponEligibility.CheckAsync(coupon, shopper, subtotal, await CouponLinesAsync(cartItems, await IsBusinessModeActiveAsync()));
                if (refusal != null)
                {
                    return Json(new { success = false, message = await CouponRefusalMessageAsync(refusal.Value, coupon) });
                }

                // Apply coupon - recalculate cart with discount
                var updatedViewModel = await BuildCartViewModel(cartItems, coupon);

                // Store coupon in session
                HttpContext.Session.SetString("AppliedCouponCode", coupon.Code);

                return Json(new
                {
                    success = true,
                    message = _localizationService["Cart_Coupon_Applied"],
                    couponCode = coupon.Code,
                    discountValue = coupon.DiscountValue,
                    discountType = coupon.DiscountType,
                    subtotal = updatedViewModel.Subtotal,
                    discountAmount = updatedViewModel.DiscountAmount,
                    shippingCost = updatedViewModel.ShippingCost,
                    taxAmount = updatedViewModel.TaxAmount,
                    total = updatedViewModel.Total
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error applying coupon");
                return Json(new { success = false, message = _localizationService["Cart_TryAgain"] });
            }
        }

        [Authorize]
        [HttpPost("api/remove-coupon")]
        [ValidateAntiForgeryToken]
public async Task<IActionResult> RemoveCoupon()
        {
            var userId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userId))
            {
                return Json(new { success = false, message = _localizationService["Cart_SignInFirst"] });
            }

            try
            {
                // Remove coupon from session
                HttpContext.Session.Remove("AppliedCouponCode");

                // Recalculate cart without discount
                var cartItems = await _unitOfWork.Carts.GetByUserIdAsync(userId);
                var updatedViewModel = await BuildCartViewModel(cartItems);

                return Json(new
                {
                    success = true,
                    subtotal = updatedViewModel.Subtotal,
                    discountAmount = updatedViewModel.DiscountAmount,
                    shippingCost = updatedViewModel.ShippingCost,
                    taxAmount = updatedViewModel.TaxAmount,
                    total = updatedViewModel.Total
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error removing coupon");
                return Json(new { success = false, message = _localizationService["Cart_TryAgain"] });
            }
        }

        #endregion

        #region Private Helper Methods

        private async Task<bool> IsBusinessModeActiveAsync()
        {
            if (User.Identity?.IsAuthenticated != true) return false;
            
            var userId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userId)) return false;
            
            var businessProfile = await _nipValidationService.GetBusinessProfileAsync(userId);
            return businessProfile?.IsVerified == true && businessProfile?.IsBusinessModeActive == true;
        }

        private async Task<CartIndexViewModel> BuildCartViewModel(
            IEnumerable<Cart> cartItems,
            Coupon? appliedCoupon = null)
        {
            var items = new List<CartItemViewModel>();
            var couponLines = new List<CouponCartLine>();
            decimal subtotal = 0;
            decimal fullPriceSubtotal = 0;   // the goods not on sale: what a coupon code counts on

            // Check if user is in business mode
            bool isBusinessMode = await IsBusinessModeActiveAsync();
            var promotions = await _promotions.SetAsync();
            var now = DateTime.UtcNow;
            await _promotions.PrefetchPriorsAsync(cartItems.Select(c => (c.ProductId, c.Product.CategoryId, c.Product.Price)));

            foreach (var cartItem in cartItems)
            {
                // Get product variant for stock check
                var variant = await _unitOfWork.ProductVariants.FindForCartLineAsync(
                    cartItem.ProductId,
                    cartItem.SizeId,
                    cartItem.ColorId,
                    cartItem.PackQuantityId);

                // Get base price (from variant or product)
                decimal basePrice = variant?.Price ?? cartItem.Product.Price;
                
                // A running promotion's price, or the business price in verified business mode when lower (the Stripe checkout's rule)
                var sale = promotions.SaleFor(cartItem.ProductId, cartItem.Product.CategoryId, basePrice, now);
                var unit = CheckoutPricing.Unit(basePrice, cartItem.Product.BusinessPrice, cartItem.Product.IsAvailableForBusiness, isBusinessMode, sale?.Price);
                bool isBusinessPrice = unit.Business;
                decimal effectivePrice = unit.Price;
                decimal? struck = isBusinessPrice ? basePrice : null;
                if (unit.OnSale && sale != null)
                {
                    // Measured from the lowest price of the 30 days before the sale, as on the product page
                    var prior = await _promotions.PriorAsync(cartItem.ProductId, cartItem.Product.CategoryId, sale);
                    struck = PromotionRules.ShownPercent(prior, sale.Price).HasValue ? prior : null;
                }
                couponLines.Add(new CouponCartLine(cartItem.ProductId, cartItem.Product.CategoryId, unit.OnSale));

                var itemViewModel = new CartItemViewModel
                {
                    Id = cartItem.Id,
                    ProductId = cartItem.ProductId,
                    ProductName = cartItem.Product.Translations
                        .FirstOrDefault(t => t.CultureCode == System.Globalization.CultureInfo.CurrentUICulture.Name)?.Name
                        ?? cartItem.Product.Name,
                    ProductImage = cartItem.Product.Images.OrderBy(i => i.DisplayOrder)
                        .Select(i => _photos.Existing(i.ImageUrl)).FirstOrDefault(u => u != null),
                    // The product's own slug in the shopper's language (it used to be the category's)
                    ProductSlug = cartItem.Product.Translations
                        .FirstOrDefault(t => t.CultureCode.StartsWith(System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName))?.Slug
                        ?? cartItem.Product.Slug ?? cartItem.ProductId.ToString(),
                    ColorId = cartItem.ColorId,
                    PackQuantityId = cartItem.PackQuantityId,
                    ColorName = cartItem.Color != null ? SwatchColours.LocalName(cartItem.Color, _localizationService) : null,
                    ColorHex = cartItem.Color?.HexCode,
                    SizeId = cartItem.SizeId,
                    SizeName = cartItem.Size?.Name,
                    Quantity = cartItem.Quantity,
                    UnitPrice = effectivePrice,
                    TotalPrice = effectivePrice * cartItem.Quantity,
                    StockQuantity = variant?.StockQuantity ?? 0,
                    IsInStock = variant != null && variant.StockQuantity >= cartItem.Quantity,
                    MaxQuantity = variant?.StockQuantity ?? 10,
                    PackSize = cartItem.Product.PackSize,
                    IsBusinessPrice = isBusinessPrice,
                    IsOnSale = unit.OnSale,
                    OriginalPrice = struck,
                    MinBusinessQuantity = cartItem.Product.MinBusinessQuantity,
                    IsAvailableForBusiness = cartItem.Product.IsAvailableForBusiness
                };

                items.Add(itemViewModel);
                subtotal += itemViewModel.TotalPrice;
                if (!unit.OnSale) fullPriceSubtotal += itemViewModel.TotalPrice;
            }

            // Get VIP discount if user is authenticated
            decimal vipDiscountPercentage = 0;
            string vipTier = "None";
            ApplicationUser? shopper = null;
            if (User.Identity?.IsAuthenticated == true)
            {
                var userId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
                if (!string.IsNullOrEmpty(userId))
                {
                    shopper = await _userManager.FindByIdAsync(userId);
                    if (shopper != null)
                    {
                        vipTier = shopper.VipTier ?? "None";
                        vipDiscountPercentage = VipTiers.DiscountPercentage(vipTier);
                    }
                }
            }

            // Calculate VIP discount (applied to subtotal first)
            decimal vipDiscountAmount = subtotal * (vipDiscountPercentage / 100);
            decimal subtotalAfterVip = subtotal - vipDiscountAmount;

            // Calculate coupon discount (applied to VIP-discounted price)
            decimal couponDiscountAmount = 0;
            decimal? couponDiscountPercentage = null;
            string? appliedCouponCode = null;

            // Checked again on every view: the cart may have changed since the coupon went in, and the summary must show
            // what the payment will really take
            if (appliedCoupon != null && shopper != null
                && await _couponEligibility.CheckAsync(appliedCoupon, shopper, subtotal, couponLines) == null)
            {
                // Codes leave sale items alone: the coupon counts on the goods at full price, after the VIP discount
                couponDiscountAmount = CouponRules.Discount(appliedCoupon, fullPriceSubtotal * (1 - vipDiscountPercentage / 100));
                if (appliedCoupon.DiscountType == "percentage")
                {
                    couponDiscountPercentage = appliedCoupon.DiscountValue;
                }

                appliedCouponCode = appliedCoupon.Code;
            }

            // Total discount (VIP + Coupon)
            decimal totalDiscountAmount = vipDiscountAmount + couponDiscountAmount;

            // Get dynamic shipping rates from database
            var availableRates = await _shippingService.GetAvailableRatesForOrderAsync(CheckoutController.CartShippingCountry, subtotalAfterVip);
            
            // Get selected shipping option from session (default to first rate or "standard")
            var selectedShippingOption = HttpContext.Session.GetString("SelectedShippingOption") ?? 
                (availableRates.Any() ? availableRates.First().Id.ToString() : "standard");
            
            // Build shipping options from database rates
            var shippingOptions = new List<ShippingOptionModel>();
            
            if (availableRates.Any())
            {
                foreach (var rate in availableRates)
                {
                    // The same rule as the Stripe checkout: free from the rate's own threshold (ShippingPolicy)
                    decimal originalCost = rate.Rate;
                    decimal actualCost = ShippingPolicy.Cost(rate.Rate, rate.FreeShippingThreshold, subtotalAfterVip);
                    bool isFree = ShippingPolicy.IsFree(rate.FreeShippingThreshold, subtotalAfterVip);
                    
                    // Calculate estimated delivery date (business days)
                    var maxDays = rate.EstimatedDaysMax > 0 ? rate.EstimatedDaysMax : 5;
                    var minDays = rate.EstimatedDaysMin > 0 ? rate.EstimatedDaysMin : 3;
                    var estimatedDeliveryDate = AddBusinessDays(DateTime.UtcNow, maxDays);
                    
                    shippingOptions.Add(new ShippingOptionModel
                    {
                        Id = rate.Id.ToString(),
                        Name = rate.Zone ?? rate.ProviderName,
                        ProviderName = rate.ProviderName,
                        Description = $"{rate.ProviderName}",
                        OriginalCost = originalCost,
                        Cost = actualCost,
                        DeliveryEstimate = minDays == maxDays 
                            ? $"{minDays}" 
                            : $"{minDays}-{maxDays}",
                        MinDays = minDays,
                        MaxDays = maxDays,
                        EstimatedDeliveryDate = estimatedDeliveryDate,
                        IsFree = isFree,
                        IsSelected = selectedShippingOption == rate.Id.ToString()
                    });
                }
            }
            else
            {
                // Fallback to default shipping options if no rates configured
                shippingOptions.Add(new ShippingOptionModel
                {
                    Id = "standard",
                    Name = _localizationService["Shipping_Standard"],
                    ProviderName = "Standard Shipping",
                    Description = _localizationService["Shipping_Standard_Desc"],
                    OriginalCost = ShippingPolicy.FallbackStandard,
                    Cost = ShippingPolicy.Cost(ShippingPolicy.FallbackStandard, ShippingPolicy.FallbackThreshold, subtotalAfterVip),
                    DeliveryEstimate = "3-7",
                    MinDays = 3,
                    MaxDays = 7,
                    EstimatedDeliveryDate = AddBusinessDays(DateTime.UtcNow, 7),
                    IsFree = ShippingPolicy.IsFree(ShippingPolicy.FallbackThreshold, subtotalAfterVip),
                    IsSelected = selectedShippingOption == "standard"
                });
                shippingOptions.Add(new ShippingOptionModel
                {
                    Id = "express",
                    Name = _localizationService["Shipping_Express"],
                    ProviderName = "Express Shipping",
                    Description = _localizationService["Shipping_Express_Desc"],
                    OriginalCost = ShippingPolicy.FallbackExpress,
                    Cost = ShippingPolicy.FallbackExpress,
                    DeliveryEstimate = "1-2",
                    MinDays = 1,
                    MaxDays = 2,
                    EstimatedDeliveryDate = AddBusinessDays(DateTime.UtcNow, 2),
                    IsFree = false,
                    IsSelected = selectedShippingOption == "express"
                });
            }
            
            // Ensure at least one option is selected
            if (!shippingOptions.Any(o => o.IsSelected) && shippingOptions.Any())
            {
                shippingOptions.First().IsSelected = true;
            }
            
            // Get shipping cost based on selected option
            var selectedOption = shippingOptions.FirstOrDefault(o => o.IsSelected) ?? shippingOptions.First();
            decimal shippingCost = selectedOption.Cost;
            decimal originalShippingCost = selectedOption.OriginalCost;

            // Free-delivery progress for the chosen option (or the lowest threshold on offer)
            decimal? freeThreshold = availableRates.FirstOrDefault(r => r.Id.ToString() == selectedOption.Id)?.FreeShippingThreshold
                ?? availableRates.Where(r => r.FreeShippingThreshold.HasValue).Select(r => r.FreeShippingThreshold).Min()
                ?? (availableRates.Any() ? null : ShippingPolicy.FallbackThreshold);
            bool hasFreeShipping = selectedOption.IsFree;
            decimal remainingForFreeShipping = hasFreeShipping ? 0 : ShippingPolicy.RemainingForFree(freeThreshold, subtotalAfterVip);

            // Calculate tax (23% VAT in Poland)
            decimal subtotalAfterDiscount = subtotal - totalDiscountAmount;
           

            // Calculate total
            decimal total = subtotalAfterDiscount + shippingCost;
            decimal taxAmount = total * (0.23m / 1.23m); // VAT included in total
            // Get available coupons for user
            var availableCoupons = await GetAvailableCouponsForUser();
            var availableCouponCards = await GetAvailableCouponCardsForUser();

            return new CartIndexViewModel
            {
                Items = items,
                Subtotal = subtotal,
                ShippingCost = shippingCost,
                OriginalShippingCost = originalShippingCost,
                DiscountAmount = totalDiscountAmount,
                VipDiscountAmount = vipDiscountAmount,
                CouponDiscountAmount = couponDiscountAmount,
                TaxAmount = taxAmount,
                Total = total,
                AppliedCouponCode = appliedCouponCode,
                CouponDiscountPercentage = couponDiscountPercentage,
                VipTier = vipTier,
                VipDiscountPercentage = vipDiscountPercentage,
                HasFreeShipping = hasFreeShipping,
                FreeShippingThreshold = freeThreshold ?? 0,
                RemainingForFreeShipping = remainingForFreeShipping,
                AvailableCoupons = availableCoupons,
                AvailableCouponCards = availableCouponCards,
                SelectedShippingOption = selectedShippingOption,
                ShippingOptions = shippingOptions,
                IsBusinessMode = isBusinessMode,
                HasSaleItems = items.Any(i => i.IsOnSale)
            };
        }

        [Authorize]
        [HttpPost("api/update-shipping")]
        [ValidateAntiForgeryToken]
public async Task<IActionResult> UpdateShipping([FromBody] UpdateShippingRequest request)
        {
            var userId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userId))
            {
                return Json(new { success = false, message = _localizationService["Cart_SignInFirst"] });
            }

            try
            {
                // Validate shipping option - accept database rate IDs or fallback "standard"/"express"
                if (string.IsNullOrWhiteSpace(request.ShippingOption))
                {
                    return Json(new { success = false, message = "Invalid shipping option" });
                }
                
                // Try to parse as database ID, otherwise accept standard/express for fallback
                bool isValidOption = int.TryParse(request.ShippingOption, out int rateId) || 
                                     request.ShippingOption == "standard" || 
                                     request.ShippingOption == "express";
                
                if (!isValidOption)
                {
                    return Json(new { success = false, message = "Invalid shipping option" });
                }

                // Store in session
                HttpContext.Session.SetString("SelectedShippingOption", request.ShippingOption);

                // Recalculate cart
                var cartItems = await _unitOfWork.Carts.GetByUserIdAsync(userId);
                
                Coupon? appliedCoupon = null;
                var couponCode = HttpContext.Session.GetString("AppliedCouponCode");
                if (!string.IsNullOrEmpty(couponCode))
                {
                    appliedCoupon = await _unitOfWork.Coupons.GetByCodeAsync(couponCode);
                }
                
                var updatedViewModel = await BuildCartViewModel(cartItems, appliedCoupon);

                return Json(new
                {
                    success = true,
                    shippingCost = updatedViewModel.ShippingCost,
                    originalShippingCost = updatedViewModel.OriginalShippingCost,
                    total = updatedViewModel.Total,
                    taxAmount = updatedViewModel.TaxAmount,
                    hasFreeShipping = updatedViewModel.HasFreeShipping,
                    selectedOption = request.ShippingOption
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating shipping option");
                return Json(new { success = false, message = _localizationService["Cart_TryAgain"] });
            }
        }

        private async Task<IEnumerable<string>> GetAvailableCouponsForUser()
        {
            // Get all active coupons
            var activeCoupons = await _unitOfWork.Coupons.GetActiveCouponsAsync();
            
            // Get current user ID if authenticated
            string? userId = null;
            ApplicationUser? currentUser = null;
            if (User.Identity?.IsAuthenticated == true)
            {
                userId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
                if (!string.IsNullOrEmpty(userId))
                    currentUser = await _userManager.FindByIdAsync(userId);
            }

            var availableCouponCodes = new List<string>();

            foreach (var coupon in activeCoupons)
            {
                // Check if coupon is for a specific user
                if (coupon.UserId != null)
                {
                    // Only show if it's for this specific user
                    if (userId != coupon.UserId)
                        continue;
                }

                // Check per-user usage limit
                if (!string.IsNullOrEmpty(userId) && coupon.UsageLimitPerUser.HasValue)
                {
                    var userUsageCount = await _unitOfWork.Coupons.GetUserUsageCountAsync(coupon.Id, userId);
                    if (userUsageCount >= coupon.UsageLimitPerUser.Value)
                        continue;
                }

                // Check global usage limit
                if (coupon.UsageLimit.HasValue && coupon.UsageCount >= coupon.UsageLimit.Value)
                    continue;

                // Skip type-specific coupons user isn't eligible for
                if (!await IsUserEligibleForCouponAsync(coupon, userId, currentUser))
                    continue;

                // Coupon is available for this user
                availableCouponCodes.Add(coupon.Code);
            }

            return availableCouponCodes;
        }
        
        private async Task<List<Models.ViewModels.CouponCardViewModel>> GetAvailableCouponCardsForUser()
        {
            var activeCoupons = await _unitOfWork.Coupons.GetActiveCouponsAsync();
            string? userId = null;
            ApplicationUser? currentUser = null;
            if (User.Identity?.IsAuthenticated == true)
            {
                userId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
                if (!string.IsNullOrEmpty(userId))
                    currentUser = await _userManager.FindByIdAsync(userId);
            }

            var cards = new List<Models.ViewModels.CouponCardViewModel>();
            foreach (var coupon in activeCoupons)
            {
                if (coupon.UserId != null && userId != coupon.UserId) continue;
                if (string.IsNullOrEmpty(coupon.StripePromotionCodeId)) continue;  // checkout could not apply it
                if (!string.IsNullOrEmpty(userId) && coupon.UsageLimitPerUser.HasValue)
                {
                    var usage = await _unitOfWork.Coupons.GetUserUsageCountAsync(coupon.Id, userId);
                    if (usage >= coupon.UsageLimitPerUser.Value) continue;
                }
                if (coupon.UsageLimit.HasValue && coupon.UsageCount >= coupon.UsageLimit.Value) continue;

                // Skip type-specific coupons user isn't eligible for
                if (!await IsUserEligibleForCouponAsync(coupon, userId, currentUser))
                    continue;

                cards.Add(new Models.ViewModels.CouponCardViewModel
                {
                    Id = coupon.Id,
                    Code = coupon.Code,
                    Description = coupon.Description,
                    DiscountType = coupon.DiscountType,
                    DiscountValue = coupon.DiscountValue,
                    CouponType = coupon.CouponType,
                    MinimumOrderAmount = coupon.MinimumOrderAmount,
                    MaximumDiscountAmount = coupon.MaximumDiscountAmount,
                    ValidUntil = coupon.ValidUntil,
                    IsNew = coupon.CreatedAt >= DateTime.UtcNow.AddDays(-7),
                    CategoryName = coupon.Category?.Name,
                    ProductName = coupon.Product?.Name
                });
            }
            return cards;
        }

        /// <summary>
        /// Checks if user is eligible for a coupon based on its type (birthday, new_user, first_purchase, vip)
        /// </summary>
        private async Task<bool> IsUserEligibleForCouponAsync(Coupon coupon, string? userId, ApplicationUser? user)
        {
            // Birthday: only show during birthday window
            if (coupon.CouponType == "birthday")
            {
                if (user?.Birthday == null) return false;
                if (!CouponEligibility.InBirthdayWindow(user.Birthday.Value, DateTime.UtcNow.Date, coupon.DaysBeforeBirthday ?? 7, coupon.DaysAfterBirthday ?? 7))
                    return false;
            }

            // New user: only show if account is young enough
            if (coupon.CouponType == "new_user" && coupon.AccountAgeDays.HasValue)
            {
                if (user == null) return false;
                if ((DateTime.UtcNow - user.CreatedAt).TotalDays > coupon.AccountAgeDays.Value)
                    return false;
            }

            // First purchase: only show if user has no orders
            if (coupon.CouponType == "first_purchase")
            {
                if (string.IsNullOrEmpty(userId)) return false;
                var userOrders = await _unitOfWork.Orders.GetOrdersByUserIdAsync(userId);
                if (userOrders.Any()) return false;
            }

            // VIP tier: only show if user meets tier requirement
            if (!string.IsNullOrEmpty(coupon.VipTierRequired))
            {
                var userTier = user?.VipTier ?? "None";
                var tierOrder = new Dictionary<string, int> { { "None", 0 }, { "Bronze", 1 }, { "Silver", 2 }, { "Gold", 3 }, { "Platinum", 4 } };
                if (tierOrder.GetValueOrDefault(userTier, 0) < tierOrder.GetValueOrDefault(coupon.VipTierRequired, 0))
                    return false;
            }

            return true;
        }

        /// <summary>
        /// Adds business days to a date, skipping weekends
        /// </summary>
        private DateTime AddBusinessDays(DateTime startDate, int businessDays)
        {
            var currentDate = startDate;
            var daysAdded = 0;

            while (daysAdded < businessDays)
            {
                currentDate = currentDate.AddDays(1);
                if (currentDate.DayOfWeek != DayOfWeek.Saturday && currentDate.DayOfWeek != DayOfWeek.Sunday)
                {
                    daysAdded++;
                }
            }

            return currentDate;
        }

        #endregion

        /// <summary>The cart's lines as the coupon rule reads them: which product, which category, and whether it is on sale.</summary>
        private async Task<List<CouponCartLine>> CouponLinesAsync(IEnumerable<Cart> cartItems, bool businessMode)
        {
            var promotions = await _promotions.SetAsync();
            var now = DateTime.UtcNow;
            return cartItems.Select(item =>
            {
                var sale = item.Product == null ? null : promotions.SaleFor(item.ProductId, item.Product.CategoryId, item.Product.Price, now);
                var onSale = item.Product != null && CheckoutPricing.Unit(item.Product.Price, item.Product.BusinessPrice,
                    item.Product.IsAvailableForBusiness, businessMode, sale?.Price).OnSale;
                return new CouponCartLine(item.ProductId, item.Product?.CategoryId, onSale);
            }).ToList();
        }

        /// <summary>
        /// What the shopper reads. A personal coupon on someone else's account reads like a wrong code, so it doesn't
        /// reveal that the code exists.
        /// </summary>
        private async Task<string> CouponRefusalMessageAsync(CouponRefusal refusal, Coupon coupon)
        {
            switch (refusal)
            {
                case CouponRefusal.NotYours:
                    return _localizationService["Cart_Coupon_Invalid"];
                case CouponRefusal.Inactive:
                    return _localizationService["Cart_Coupon_Inactive"];
                case CouponRefusal.NotStarted:
                    return string.Format(_localizationService["Cart_CouponNotStarted"], coupon.ValidFrom!.Value.ToString("dd/MM/yyyy"));
                case CouponRefusal.Expired:
                    return $"{_localizationService["Cart_Coupon_Expired"]} ({coupon.ValidUntil!.Value:dd/MM/yyyy})";
                case CouponRefusal.UsedUp:
                    return _localizationService["Cart_Coupon_LimitReached"];
                case CouponRefusal.AlreadyUsed:
                    return _localizationService["Cart_Coupon_AlreadyUsed"];
                case CouponRefusal.BirthdayNoDate:
                    return _localizationService["Cart_CouponBirthdayNoDate"];
                case CouponRefusal.BirthdayWindow:
                    return _localizationService["Cart_CouponBirthdayWindow"];
                case CouponRefusal.AccountTooOld:
                    return string.Format(_localizationService["Cart_CouponNewAccount"], coupon.AccountAgeDays!.Value);
                case CouponRefusal.NotFirstOrder:
                    return _localizationService["Cart_CouponFirstOrder"];
                case CouponRefusal.VipTierTooLow:
                    return string.Format(_localizationService["Cart_CouponVipTier"], coupon.VipTierRequired);
                case CouponRefusal.CategoryNotInCart:
                    var category = await _unitOfWork.Categories.GetByIdAsync(coupon.CategoryId!.Value);
                    return string.Format(_localizationService["Cart_CouponCategory"], category?.Name);
                case CouponRefusal.ProductNotInCart:
                    var product = await _unitOfWork.Products.GetByIdAsync(coupon.ProductId!.Value);
                    return string.Format(_localizationService["Cart_CouponProduct"], product?.Name);
                case CouponRefusal.OnSale:
                    return _localizationService["Cart_CouponOnSale"];
                default:
                    return $"{_localizationService["Cart_Coupon_MinimumAmount"]} {coupon.MinimumOrderAmount!.Value.ToString("C", new System.Globalization.CultureInfo("pl-PL"))}";
            }
        }
    }

    #region Request Models
    // CartAddRequest, UpdateCartItemRequest and RemoveCartItemRequest live in Models/ViewModels/Cart

    public class ApplyCouponRequest
    {
        public string CouponCode { get; set; } = string.Empty;
    }

    public class GuestCartItem
    {
        public int ProductId { get; set; }
        public int? ColorId { get; set; }
        public int? SizeId { get; set; }
        public int? PackQuantityId { get; set; }
        public int Quantity { get; set; }
    }

    public class UpdateShippingRequest
    {
        public string ShippingOption { get; set; } = "standard";
    }

    #endregion
}

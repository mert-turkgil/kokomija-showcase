using Microsoft.AspNetCore.RateLimiting;
using Kokomija.Data.Abstract;
using Kokomija.Data;
using Kokomija.Entity;
using Kokomija.Models.ViewModels.Checkout;
using Kokomija.Models.ViewModels;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Stripe.Checkout;
using Microsoft.EntityFrameworkCore;

namespace Kokomija.Controllers
{
    public class CheckoutController : Controller
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly ApplicationDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IStripeService _stripeService;
        private readonly ICouponEligibilityService _couponEligibility;
        private readonly ILocalizationService _localizationService;
        private readonly IOrderFulfillmentService _orderFulfillment;
        private readonly IOrderConfirmationSender _confirmation;
        private readonly IWebHostEnvironment _environment;
        private readonly IStripeCustomerService _stripeCustomerService;
private readonly IConfiguration _configuration;
        private readonly ILogger<CheckoutController> _logger;
        private readonly IShippingService _shippingService;
        private readonly INIPValidationService _nipValidationService;
        private readonly IPromotionPrices _promotions;

        private readonly Dictionary<string, string> _currencyMap = new Dictionary<string, string>
        {
            { "PL", "pln" }, // Poland
            { "AT", "eur" }, { "BE", "eur" }, { "HR", "eur" }, { "CY", "eur" },
            { "EE", "eur" }, { "FI", "eur" }, { "FR", "eur" }, { "DE", "eur" },
            { "GR", "eur" }, { "IE", "eur" }, { "IT", "eur" }, { "LV", "eur" },
            { "LT", "eur" }, { "LU", "eur" }, { "MT", "eur" }, { "NL", "eur" },
            { "PT", "eur" }, { "SK", "eur" }, { "SI", "eur" }, { "ES", "eur" }
        };

        public CheckoutController(
            IUnitOfWork unitOfWork,
            ApplicationDbContext context,
            UserManager<ApplicationUser> userManager,
            IStripeService stripeService,
            ICouponEligibilityService couponEligibility,
            ILocalizationService localizationService,
            IOrderFulfillmentService orderFulfillment,
            IOrderConfirmationSender confirmation,
            IStripeCustomerService stripeCustomerService,
IConfiguration configuration,
            ILogger<CheckoutController> logger,
            IShippingService shippingService,
            INIPValidationService nipValidationService,
            IWebHostEnvironment environment,
            IPromotionPrices promotions)
        {
            _environment = environment;
            _promotions = promotions;
            _unitOfWork = unitOfWork;
            _context = context;
            _userManager = userManager;
            _stripeService = stripeService;
            _couponEligibility = couponEligibility;
            _localizationService = localizationService;
            _orderFulfillment = orderFulfillment;
            _confirmation = confirmation;
            _stripeCustomerService = stripeCustomerService;
_configuration = configuration;
            _logger = logger;
            _shippingService = shippingService;
            _nipValidationService = nipValidationService;
        }

        private async Task<bool> IsBusinessModeActiveAsync(string userId)
        {
            var businessProfile = await _nipValidationService.GetBusinessProfileAsync(userId);
            return businessProfile?.IsVerified == true && businessProfile?.IsBusinessModeActive == true;
        }

        [HttpPost]
        [Authorize]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("checkout")]
        public async Task<IActionResult> CreateCheckoutSession([FromBody] CreateCheckoutSessionRequest? request)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null)
            {
                return Json(new { success = false, message = "User not found" });
            }

            // The delivery option chosen in the cart; without a choice, the cart's default (the first rate)
            var shippingOption = request?.ShippingOption
                ?? HttpContext.Session.GetString("SelectedShippingOption");
            
            var couponCode = request?.CouponCode;

            try
            {

                // Get cart items
                var cartItems = (await _unitOfWork.Carts.FindAsync(c => c.UserId == user.Id)).ToList();
                if (!cartItems.Any())
                {
                    return Json(new { success = false, message = _localizationService["Cart_Empty"] });
                }

                // Check if user is in business mode
                bool isBusinessMode = await IsBusinessModeActiveAsync(user.Id);
                _logger.LogInformation($"Checkout for user {user.Id}: Business Mode = {isBusinessMode}");

                // Enforce minimum business quantity
                if (isBusinessMode)
                {
                    foreach (var cartItem in cartItems)
                    {
                        var prod = await _unitOfWork.Products.GetByIdAsync(cartItem.ProductId);
                        if (prod != null && prod.IsAvailableForBusiness && prod.BusinessPrice.HasValue 
                            && prod.MinBusinessQuantity > 0 && cartItem.Quantity < prod.MinBusinessQuantity)
                        {
                            return Json(new { 
                                success = false, 
                                message = string.Format(_localizationService["Business_MinQuantity"], prod.Name, prod.MinBusinessQuantity, cartItem.Quantity)
                            });
                        }
                    }
                }

                // Calculate VIP discount
                var vipTier = user.VipTier ?? VipTiers.None;
                decimal vipDiscountPercentage = VipTiers.DiscountPercentage(vipTier);

                // Resolve VIP Stripe coupon ID (will be applied as a Stripe discount, not a price reduction)
                string? vipStripeCouponId = null;
                if (vipDiscountPercentage > 0)
                {
                    vipStripeCouponId = await _stripeService.GetVipTierStripeCouponIdAsync(vipTier);
                    if (vipStripeCouponId == null)
                    {
                        _logger.LogWarning("VIP Stripe coupon not found for tier {Tier}, falling back to price reduction", vipTier);
                    }
                }

                // Store coupon code for Stripe (don't apply to price, let Stripe handle it)
                couponCode = couponCode ?? HttpContext.Session.GetString("AppliedCouponCode");

                _logger.LogInformation($"Checkout for user {user.Id}: VIP {vipDiscountPercentage}%");

                // Build Stripe line items
                var lineItems = new List<SessionLineItemOptions>();
                var packSizeInfo = new List<string>();
                var baseUrl = $"{Request.Scheme}://{Request.Host}";
                
                // Get the VAT 23% tax rate from Stripe
                var taxRateService = new Stripe.TaxRateService();
                var taxRates = await taxRateService.ListAsync(new Stripe.TaxRateListOptions
                {
                    Active = true,
                    Limit = 10
                });
                var vat23TaxRate = taxRates.Data.FirstOrDefault(t => 
                    t.Percentage == 23.0m && 
                    t.Jurisdiction == "PL" && 
                    t.DisplayName == "VAT");
                
                var taxRateIds = new List<string>();
                if (vat23TaxRate != null)
                {
                    taxRateIds.Add(vat23TaxRate.Id);
                    _logger.LogInformation($"Using tax rate: {vat23TaxRate.Id} (23% VAT)");
                }

                var outOfStockItems = new List<string>();
                decimal subtotalAfterDiscount = 0m; // what the goods cost after the VIP discount, for the free-shipping threshold
                decimal subtotalBeforeVip = 0m;     // list prices, for a coupon's minimum order
                decimal fullPriceAfterVip = 0m;     // the goods not on sale after the VIP discount: what a coupon code counts on
                var couponLines = new List<CouponCartLine>();
                var promotions = await _promotions.SetAsync();
                var now = DateTime.UtcNow;

                foreach (var cartItem in cartItems)
                {
                    var product = await _unitOfWork.Products.GetByIdAsync(cartItem.ProductId);
                    if (product == null) continue;

                    // Skip archived/inactive products
                    if (!product.IsActive)
                    {
                        outOfStockItems.Add($"{product.Name} (no longer available)");
                        continue;
                    }

                    // Business-only products are sold to verified businesses in business mode only (the product
                    // page hides them, but the cart API and the guest-cart merge don't)
                    if (product.IsBusinessOnly && !isBusinessMode)
                    {
                        return Json(new { success = false, message = string.Format(_localizationService["Business_OnlyForBusiness"], product.Name) });
                    }

                    // Find variant (size + colour + pack) and validate stock. A line that matches no variant used to
                    // be skipped silently, so the customer paid for less than their cart showed.
                    var variant = await _unitOfWork.ProductVariants.FindForCartLineAsync(
                        cartItem.ProductId, cartItem.SizeId, cartItem.ColorId, cartItem.PackQuantityId);

                    if (variant == null)
                    {
                        outOfStockItems.Add($"{product.Name} (variant not available)");
                        continue;
                    }

                    if (variant.StockQuantity <= 0)
                    {
                        outOfStockItems.Add($"{product.Name} (out of stock)");
                        continue;
                    }
                    if (variant.StockQuantity < cartItem.Quantity)
                    {
                        outOfStockItems.Add($"{product.Name} (only {variant.StockQuantity} left, you requested {cartItem.Quantity})");
                        continue;
                    }

                    var packSize = product.PackSize;
                    var totalItems = packSize * cartItem.Quantity;
                    packSizeInfo.Add($"{product.Name}|PackSize:{packSize}|Qty:{cartItem.Quantity}|Total:{totalItems}");

                    // Get product image
                    var firstImage = await _context.ProductImages
                        .Where(pi => pi.ProductId == product.Id)
                        .FirstOrDefaultAsync();
                    
                    string? imageUrl = null;
                    if (firstImage != null && !string.IsNullOrEmpty(firstImage.ImageUrl))
                    {
                        if (baseUrl.StartsWith("https://") && !baseUrl.Contains("localhost") && !baseUrl.Contains("127.0.0.1"))
                        {
                            imageUrl = $"{baseUrl}{firstImage.ImageUrl}";
                        }
                    }
                    
                    if (imageUrl == null && baseUrl.StartsWith("https://") && !baseUrl.Contains("localhost") && !baseUrl.Contains("127.0.0.1"))
                    {
                        imageUrl = $"{baseUrl}/img/logo_black.png";
                    }

                    // List price: a running promotion's sale price, or the business price in verified business mode when lower,
                    // otherwise the variant's retail price (the cart's rule, CheckoutPricing.Unit)
                    var sale = promotions.SaleFor(product.Id, product.CategoryId, variant.Price, now);
                    var unit = CheckoutPricing.Unit(variant.Price, product.BusinessPrice, product.IsAvailableForBusiness, isBusinessMode, sale?.Price);
                    bool isBusinessPrice = unit.Business;
                    decimal basePrice = unit.Price;

                    // Apply VIP discount to the price only if Stripe VIP coupon is NOT available
                    // When Stripe VIP coupon exists, show original price and let Stripe apply the discount
                    decimal originalPrice = basePrice;
                    decimal finalPrice = vipStripeCouponId == null
                        ? CheckoutPricing.WithVipDiscount(originalPrice, vipDiscountPercentage)
                        : originalPrice;
                    
                    // Convert to grosze (cents) for Stripe
                    long priceInGrosze = Money.ToMinorUnits(finalPrice);
                    subtotalAfterDiscount += CheckoutPricing.WithVipDiscount(originalPrice, vipDiscountPercentage) * cartItem.Quantity;
                    subtotalBeforeVip += originalPrice * cartItem.Quantity;
                    couponLines.Add(new CouponCartLine(product.Id, product.CategoryId, unit.OnSale));
                    if (!unit.OnSale) fullPriceAfterVip += CheckoutPricing.WithVipDiscount(originalPrice, vipDiscountPercentage) * cartItem.Quantity;

                    _logger.LogInformation($"Product {product.Name}: Base {originalPrice} PLN{(isBusinessPrice ? " (B2B)" : "")}{(unit.OnSale ? $" (sale -{sale!.Percent}%)" : "")}{(vipStripeCouponId != null ? ", VIP discount via Stripe coupon" : (vipDiscountPercentage > 0 ? $", VIP Discounted {finalPrice} PLN ({vipDiscountPercentage}% off)" : ""))}");

                    // Always use PriceData with PLN currency
                    var lineItem = new SessionLineItemOptions
                    {
                        PriceData = new SessionLineItemPriceDataOptions
                        {
                            Currency = "pln", // Always PLN
                            UnitAmount = priceInGrosze,
                            ProductData = new SessionLineItemPriceDataProductDataOptions
                            {
                                Name = packSize > 1 
                                    ? $"{product.Name} ({packSize} items per pack)"
                                    : $"{product.Name} ({variant.SKU})",
                                Description = packSize > 1
                                    ? $"{product.Description} - {packSize} items per pack, {totalItems} total items"
                                    : product.Description,
                                // Read back by OrderFulfillmentService to build the order from what was paid
                                Metadata = new Dictionary<string, string>
                                {
                                    [CheckoutLineMetadata.ProductId] = product.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                                    [CheckoutLineMetadata.VariantId] = variant.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                                    [CheckoutLineMetadata.UnitPrice] = originalPrice.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)
                                }
                            }
                        },
                        Quantity = cartItem.Quantity
                    };
                    
                    // Apply tax rates if available
                    if (taxRateIds.Any())
                    {
                        lineItem.TaxRates = taxRateIds;
                    }

                    // Only add images if we have a valid public URL
                    if (!string.IsNullOrEmpty(imageUrl))
                    {
                        lineItem.PriceData.ProductData.Images = new List<string> { imageUrl };
                    }

                    lineItems.Add(lineItem);
                }

                // Block checkout if any items are out of stock or unavailable
                if (outOfStockItems.Any())
                {
                    var message = "The following items cannot be purchased: " + string.Join("; ", outOfStockItems);
                    return Json(new { success = false, message });
                }

                if (!lineItems.Any())
                {
                    return Json(new { success = false, message = _localizationService["Cart_Empty"] });
                }

                // Detect user's country and currency
                var country = DetectCountry();
                var currency = "pln"; // Always use PLN
                
                // subtotalAfterDiscount was summed per line above (effective price × quantity, after VIP)

                // The same rates, in the same order, as the cart page offered (CartController.BuildCartViewModel), so
                // Stripe charges the option the shopper saw. The browser's language is not a delivery country: it
                // used to turn "en-US" into US and silently swap the chosen InPost rate for DHL.
                var availableShippingRates = await _shippingService.GetAvailableRatesForOrderAsync(CartShippingCountry, subtotalAfterDiscount);


                // Create metadata
                var metadata = new Dictionary<string, string>
                {
                    { "user_id", user.Id },
                    { "cart_items_count", cartItems.Count.ToString() },
                    { "currency", currency },
                    { "country", country },
                    { "pack_info", string.Join(";", packSizeInfo) },
                    { "vip_tier", vipTier },
                    { "vip_discount_percentage", vipDiscountPercentage.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) }
                };

                // Add coupon if applied
                if (!string.IsNullOrEmpty(couponCode))
                {
                    metadata.Add("coupon_code", couponCode);
                }

                // Create Stripe Checkout Session with shipping options
                var domain = $"{Request.Scheme}://{Request.Host}";
                
                var options = new SessionCreateOptions
                {
                    LineItems = lineItems,
                    Mode = "payment",
                    // Stripe's page in the shop's language, not the browser's (a Turkish browser got a Turkish page)
                    Locale = SiteLanguages.Prefix(System.Globalization.CultureInfo.CurrentUICulture.Name),
                    SuccessUrl = $"{domain}/Checkout/Success?session_id={{CHECKOUT_SESSION_ID}}",
                    CancelUrl = $"{domain}/Checkout/Cancel",
                    ClientReferenceId = user.Id, // Set user ID for order creation
                    Metadata = metadata,
                    PhoneNumberCollection = new SessionPhoneNumberCollectionOptions
                    {
                        Enabled = true
                    },
                    ShippingAddressCollection = new SessionShippingAddressCollectionOptions
                    {
                        AllowedCountries = ShippingFacts.Countries.ToList()
                    },
                    CustomerUpdate = new SessionCustomerUpdateOptions
                    {
                        Shipping = "auto"
                    },
                    ShippingOptions = new List<SessionShippingOptionOptions>()
                };
                
                // Add shipping options based on selection
                if (availableShippingRates.Any())
                {
                    // Find the selected shipping rate from database
                    // First try to match by ID (when user selected a database rate)
                    ShippingRateDto? selectedRate = null;
                    
                    if (int.TryParse(shippingOption, out int rateId))
                    {
                        selectedRate = availableShippingRates.FirstOrDefault(r => r.Id == rateId);
                    }
                    
                    // If not found by ID, try to match by type (express/standard)
                    selectedRate ??= availableShippingRates.FirstOrDefault(r => 
                        (shippingOption == "express" && (r.Zone?.Contains("Express", StringComparison.OrdinalIgnoreCase) == true || r.ProviderName.Contains("Express", StringComparison.OrdinalIgnoreCase))) ||
                        (shippingOption == "standard" && r.Zone?.Contains("Standard", StringComparison.OrdinalIgnoreCase) == true));
                    
                    // Fallback to first available rate if not found
                    selectedRate ??= availableShippingRates.First();
                    
                    // Free only from the rate's own threshold (ShippingPolicy; VIP tiers give coupons, not free delivery)
                    var qualifiesForFreeShipping = ShippingPolicy.IsFree(selectedRate.FreeShippingThreshold, subtotalAfterDiscount);
                    decimal shippingCost = ShippingPolicy.Cost(selectedRate.Rate, selectedRate.FreeShippingThreshold, subtotalAfterDiscount);
                    string displayName = selectedRate.Zone ?? selectedRate.ProviderName;
                    if (qualifiesForFreeShipping)
                    {
                        displayName = $"{displayName} ({_localizationService["Cart_FreeShipping"]})";
                    }
                    
                    // The order remembers the chosen delivery, so the person packing it knows how to send it
                    options.Metadata["kokomija_shipping_rate_id"] = selectedRate.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    options.Metadata["kokomija_shipping_method"] = string.IsNullOrWhiteSpace(selectedRate.Zone) || selectedRate.Zone == selectedRate.ProviderName
                        ? selectedRate.ProviderName
                        : $"{selectedRate.ProviderName}: {selectedRate.Zone}";

                    _logger.LogInformation("Checkout delivery: rate {RateId} ({Name}), {Cost} PLN, free={Free}, goods {Goods} PLN, chosen '{Option}'",
                        selectedRate.Id, displayName, shippingCost, qualifiesForFreeShipping, subtotalAfterDiscount, shippingOption);

                    // Convert to grosze for Stripe
                    var shippingCostInGrosze = Money.ToMinorUnits(shippingCost);
                    
                    // Use pre-created Stripe shipping rate if available, otherwise create on the fly
                    if (!string.IsNullOrEmpty(selectedRate.StripeShippingRateId) && !qualifiesForFreeShipping)
                    {
                        // Use the pre-created Stripe shipping rate ID
                        options.ShippingOptions.Add(new SessionShippingOptionOptions
                        {
                            ShippingRate = selectedRate.StripeShippingRateId
                        });
                    }
                    else
                    {
                        // Create shipping rate data on the fly (for discounted/free shipping)
                        options.ShippingOptions.Add(new SessionShippingOptionOptions
                        {
                            ShippingRateData = new SessionShippingOptionShippingRateDataOptions
                            {
                                Type = "fixed_amount",
                                FixedAmount = new SessionShippingOptionShippingRateDataFixedAmountOptions
                                {
                                    Amount = shippingCostInGrosze,
                                    Currency = "pln"
                                },
                                DisplayName = displayName,
                                DeliveryEstimate = new SessionShippingOptionShippingRateDataDeliveryEstimateOptions
                                {
                                    Minimum = new SessionShippingOptionShippingRateDataDeliveryEstimateMinimumOptions
                                    {
                                        Unit = "business_day",
                                        Value = selectedRate.EstimatedDaysMin > 0 ? selectedRate.EstimatedDaysMin : 3
                                    },
                                    Maximum = new SessionShippingOptionShippingRateDataDeliveryEstimateMaximumOptions
                                    {
                                        Unit = "business_day",
                                        Value = selectedRate.EstimatedDaysMax > 0 ? selectedRate.EstimatedDaysMax : 7
                                    }
                                }
                            }
                        });
                    }
                }
                else
                {
                    // Fallback to hardcoded values if no rates configured in database
                    var fallbackFreeShipping = ShippingPolicy.IsFree(ShippingPolicy.FallbackThreshold, subtotalAfterDiscount);
                    
                    if (shippingOption == "express")
                    {
                        var expressCost = Money.ToMinorUnits(ShippingPolicy.FallbackExpress);
                        options.ShippingOptions.Add(new SessionShippingOptionOptions
                        {
                            ShippingRateData = new SessionShippingOptionShippingRateDataOptions
                            {
                                Type = "fixed_amount",
                                FixedAmount = new SessionShippingOptionShippingRateDataFixedAmountOptions
                                {
                                    Amount = expressCost,
                                    Currency = "pln"
                                },
                                DisplayName = _localizationService["Shipping_Express"],
                                DeliveryEstimate = new SessionShippingOptionShippingRateDataDeliveryEstimateOptions
                                {
                                    Minimum = new SessionShippingOptionShippingRateDataDeliveryEstimateMinimumOptions
                                    {
                                        Unit = "business_day",
                                        Value = 1
                                    },
                                    Maximum = new SessionShippingOptionShippingRateDataDeliveryEstimateMaximumOptions
                                    {
                                        Unit = "business_day",
                                        Value = 2
                                    }
                                }
                            }
                        });
                    }
                    else
                    {
                        var standardCost = fallbackFreeShipping ? 0 : Money.ToMinorUnits(ShippingPolicy.FallbackStandard);
                        options.ShippingOptions.Add(new SessionShippingOptionOptions
                        {
                            ShippingRateData = new SessionShippingOptionShippingRateDataOptions
                            {
                                Type = "fixed_amount",
                                FixedAmount = new SessionShippingOptionShippingRateDataFixedAmountOptions
                                {
                                    Amount = standardCost,
                                    Currency = "pln"
                                },
                                DisplayName = fallbackFreeShipping ? $"{_localizationService["Shipping_Standard"]} ({_localizationService["Cart_FreeShipping"]})" : _localizationService["Shipping_Standard"],
                                DeliveryEstimate = new SessionShippingOptionShippingRateDataDeliveryEstimateOptions
                                {
                                    Minimum = new SessionShippingOptionShippingRateDataDeliveryEstimateMinimumOptions
                                    {
                                        Unit = "business_day",
                                        Value = 3
                                    },
                                    Maximum = new SessionShippingOptionShippingRateDataDeliveryEstimateMaximumOptions
                                    {
                                        Unit = "business_day",
                                        Value = 7
                                    }
                                }
                            }
                        });
                    }
                }
                
                // Set customer or email (not both). The customer is created in the current Stripe account when
                // missing (new users, or ids cleared after the account change)
                var stripeCustomerId = await EnsureStripeCustomerIdAsync(user);
                if (!string.IsNullOrEmpty(stripeCustomerId))
                {
                    options.Customer = stripeCustomerId;
                }
                else
                {
                    // customer_update is only valid with a customer
                    options.CustomerUpdate = null;
                    if (!string.IsNullOrEmpty(user.Email))
                    {
                        options.CustomerEmail = user.Email;
                    }
                }
                
                // Set receipt email for automatic Stripe receipts
                options.PaymentIntentData = new SessionPaymentIntentDataOptions
                {
                    ReceiptEmail = user.Email
                };
                
                // Build Stripe Discounts list (VIP coupon + user coupon)
                var discountOptions = new List<SessionDiscountOptions>();

                // Add VIP tier discount as a Stripe coupon
                if (!string.IsNullOrEmpty(vipStripeCouponId))
                {
                    discountOptions.Add(new SessionDiscountOptions { Coupon = vipStripeCouponId });
                    _logger.LogInformation("Applied VIP tier Stripe coupon {CouponId} for {Tier} customer {Email}",
                        vipStripeCouponId, vipTier, user.Email);
                }

                // Add user-applied coupon discount
                if (!string.IsNullOrEmpty(couponCode))
                {
                    var coupon = await _unitOfWork.Coupons.GetByCodeAsync(couponCode);
                    if (coupon != null && coupon.IsActive && !string.IsNullOrEmpty(coupon.StripePromotionCodeId))
                    {
                        // Stripe has to know the coupon for it to work. The row stays either way: it holds the coupon's
                        // history, and a coupon Stripe no longer has can be linked again.
                        var couponState = await _stripeService.GetCouponStateAsync(coupon.StripeCouponId);
                        if (couponState == StripeCouponState.Missing)
                        {
                            _logger.LogWarning("Coupon {Code} is no longer on Stripe; marked as not linked", coupon.Code);
                            coupon.StripeCouponId = null;
                            coupon.StripePromotionCodeId = null;
                            await _unitOfWork.SaveChangesAsync();
                        }

                        if (couponState != StripeCouponState.Valid)
                        {
                            HttpContext.Session.Remove("AppliedCouponCode");
                            couponCode = null;
                        }
                    }
                }
                if (!string.IsNullOrEmpty(couponCode))
                {
                    var coupon = await _unitOfWork.Coupons.GetByCodeAsync(couponCode);
                    if (coupon != null && coupon.IsActive && !string.IsNullOrEmpty(coupon.StripePromotionCodeId))
                    {
                        var eligible = await _couponEligibility.CheckAsync(coupon, user, subtotalBeforeVip, couponLines) == null;

                        if (eligible)
                        {
                            var vipAlso = !string.IsNullOrEmpty(vipStripeCouponId);
                            var saleAlso = couponLines.Any(line => line.OnSale);
                            if (CouponRules.NeedsOneOffAmount(coupon, fullPriceAfterVip, vipAlso, saleAlso))
                            {
                                // A session takes one discount and Stripe knows no cap, and its code would discount sale items too:
                                // one amount, as the cart showed it (the code counts only on the goods at full price)
                                var vipAmount = vipAlso ? subtotalBeforeVip - subtotalAfterDiscount : 0m;
                                var oneOff = await _stripeService.CreateOneOffDiscountAsync(
                                    vipAmount + CouponRules.Discount(coupon, fullPriceAfterVip), coupon.Code);
                                discountOptions.Clear();
                                discountOptions.Add(new SessionDiscountOptions { Coupon = oneOff.Id });
                            }
                            else
                            {
                                discountOptions.Add(new SessionDiscountOptions { PromotionCode = coupon.StripePromotionCodeId });
                            }
                            _logger.LogInformation("Applied coupon {Code} for customer {Email}", couponCode, user.Email);
                        }
                        else
                        {
                            _logger.LogWarning("Skipping promotion code {Code} for customer {Email} — eligibility check failed", 
                                couponCode, user.Email);
                            HttpContext.Session.Remove("AppliedCouponCode");
                            // Not used, so the order must not count it
                            options.Metadata.Remove("coupon_code");
                        }
                    }
                }

                // Apply pre-selected discounts (VIP + cart coupon)
                if (discountOptions.Any())
                {
                    options.Discounts = discountOptions;
                }

                var sessionService = new SessionService();
                var session = await sessionService.CreateAsync(options);

                return Json(new { success = true, sessionId = session.Id, url = session.Url });
            }
            catch (Stripe.StripeException stripeEx) when (stripeEx.Message.Contains("promotion code cannot be redeemed"))
            {
                _logger.LogWarning(stripeEx, "Promotion code cannot be used for customer {Email}. This may be due to customer restrictions.", user.Email);
                // Clear the invalid coupon from session
                HttpContext.Session.Remove("AppliedCouponCode");
                return Json(new 
                { 
                    success = false, 
                    message = "The promotion code you entered cannot be used with your account. It has been removed from your cart.",
                    redirectUrl = Url.Action("Index", "Cart")
                });
            }
            catch (Stripe.StripeException stripeEx)
            {
                _logger.LogError(stripeEx, "Stripe error creating checkout session: {Error}", stripeEx.Message);
                return Json(new 
                { 
                    success = false, 
                    // Stripe's own text is for the log: it can hold part of a key, and it means nothing to a shopper
                    message = _localizationService["Checkout_PaymentUnavailable"],
                    redirectUrl = Url.Action("Index", "Cart")
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create checkout session");
                return Json(new { success = false, message = _localizationService["Checkout_PaymentUnavailable"] });
            }
        }

        [HttpGet]
        public async Task<IActionResult> Success(string session_id)
        {
            if (string.IsNullOrEmpty(session_id))
            {
                TempData["Error"] = _localizationService["Checkout_InvalidSession"];
                return RedirectToAction("Index", "Cart");
            }

            try
            {
                // Retrieve the session from Stripe
                var session = await _stripeService.GetCheckoutSessionAsync(session_id);
                
                if (session == null)
                {
                    _logger.LogWarning("Checkout session not found: {SessionId}", session_id);
                    TempData["Error"] = _localizationService["Checkout_SessionNotFound"];
                    return RedirectToAction("Index", "Cart");
                }

                // No sign-in from this address: the session id travels in URLs (history, shared links), and it used
                // to log anyone who opened it into the buyer's account. Only the signed-in buyer sees the details.

                // The order is normally created by the Stripe webhook; if the customer gets here first, this creates
                // it (the same idempotent code path, so it can never be created twice)
                var result = await _orderFulfillment.FulfillAsync(session);
                switch (result.Outcome)
                {
                    case FulfillmentOutcome.Created:
                    case FulfillmentOutcome.AlreadyExisted:
                        if (result.Outcome == FulfillmentOutcome.Created)
                        {
                            // The webhook usually creates the order and sends this; when the shopper is faster, here
                            await _confirmation.SendAsync(result.Order!, System.Globalization.CultureInfo.CurrentUICulture.Name);
                        }
                        HttpContext.Session.Remove("AppliedCouponCode");
                        return await BuildSuccessView(result.Order!, session);

                    case FulfillmentOutcome.NotPaid:
                        _logger.LogWarning("Checkout session {SessionId} not paid yet. Status: {Status}", session_id, session.PaymentStatus);
                        return RedirectToAction("Failure", new { session_id, reason = "payment_pending" });

                    case FulfillmentOutcome.UserNotFound:
                        TempData["Error"] = _localizationService["Error_UserNotFound"];
                        return RedirectToAction("Index", "Cart");

                    default:
                        TempData["Error"] = _localizationService["Checkout_ProcessingError"];
                        return RedirectToAction("Failure", new { session_id, reason = "processing_error" });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing successful checkout for session {SessionId}", session_id);
                TempData["Error"] = _localizationService["Checkout_ProcessingError"];
                return RedirectToAction("Failure", new { session_id, reason = "processing_error" });
            }
        }

        /// <summary>
        /// Builds the success view with order and payment details
        /// </summary>
        private async Task<IActionResult> BuildSuccessView(Order order, Stripe.Checkout.Session? session)
        {
            // Someone other than the buyer (signed out, or another account) sees the order number and nothing else
            var viewerId = _userManager.GetUserId(User);
            if (viewerId == null || viewerId != order.UserId)
            {
                ViewData["Title"] = _localizationService["Checkout_Success_Title"];
                ViewData["Robots"] = "noindex, nofollow";
                return View("Success", new Models.ViewModels.Checkout.CheckoutSuccessViewModel
                {
                    OrderNumber = order.OrderNumber,
                    OrderId = order.Id,
                    IsOwner = false
                });
            }

            // Get order items with product details
            var orderItems = await _unitOfWork.Repository<OrderItem>().FindAsync(oi => oi.OrderId == order.Id);
            
            var items = new List<Models.ViewModels.Checkout.CheckoutOrderItemViewModel>();
            foreach (var item in orderItems)
            {
                var variant = await _unitOfWork.ProductVariants.GetByIdAsync(item.ProductVariantId);
                var product = variant != null ? await _unitOfWork.Products.GetByIdAsync(variant.ProductId, p => p.Images) : null;
                var productImage = product?.Images?.OrderBy(i => i.DisplayOrder).Select(i => WebImages.Existing(_environment, i.ImageUrl)).FirstOrDefault(u => u != null);
                
                items.Add(new Models.ViewModels.Checkout.CheckoutOrderItemViewModel
                {
                    ProductId = product?.Id ?? 0,
                    ProductName = item.ProductName,
                    ProductImage = productImage != null ? productImage : null,
                    Size = item.Size,
                    Color = item.Color,
                    Quantity = item.Quantity,
                    UnitPrice = item.UnitPrice,
                    TotalPrice = item.TotalPrice,
                    PackSize = product?.PackSize ?? 1
                });
            }

            // Try to get payment method info from Stripe
            string? paymentMethod = null;
            string? last4 = null;
            if (!string.IsNullOrEmpty(order.StripePaymentIntentId))
            {
                try
                {
                    var paymentIntentService = new Stripe.PaymentIntentService();
                    var paymentIntent = await paymentIntentService.GetAsync(order.StripePaymentIntentId, new Stripe.PaymentIntentGetOptions
                    {
                        Expand = new List<string> { "payment_method" }
                    });
                    
                    if (paymentIntent.PaymentMethod?.Card != null)
                    {
                        paymentMethod = paymentIntent.PaymentMethod.Card.Brand;
                        last4 = paymentIntent.PaymentMethod.Card.Last4;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Could not retrieve payment method details for order {OrderNumber}", order.OrderNumber);
                }
            }

            var viewModel = new Models.ViewModels.Checkout.CheckoutSuccessViewModel
            {
                OrderNumber = order.OrderNumber,
                OrderId = order.Id,
                OrderDate = order.CreatedAt,
                SubtotalAmount = order.SubtotalAmount,
                ShippingCost = order.ShippingCost,
                TaxAmount = order.TaxAmount,
                DiscountAmount = order.DiscountAmount,
                TotalAmount = order.TotalAmount,
                Currency = order.Currency,
                PaymentStatus = order.PaymentStatus,
                OrderStatus = order.OrderStatus,
                CustomerEmail = order.CustomerEmail,
                CustomerName = order.CustomerName,
                ShippingAddress = order.ShippingAddress,
                ShippingCity = order.ShippingCity,
                ShippingState = order.ShippingState,
                ShippingPostalCode = order.ShippingPostalCode,
                ShippingCountry = order.ShippingCountry,
                Items = items,
                VipTier = session?.Metadata?.GetValueOrDefault("vip_tier"),
                VipDiscount = decimal.TryParse(session?.Metadata?.GetValueOrDefault("vip_discount_percentage"),
                    System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var vipDisc) ? vipDisc : 0,
                PaymentIntentId = order.StripePaymentIntentId,
                PaymentMethod = paymentMethod,
                Last4 = last4,
                IsOwner = true
            };

            ViewData["Title"] = _localizationService["Checkout_Success_Title"];
            ViewData["Robots"] = "noindex, nofollow";
            return View("Success", viewModel);
        }

        [HttpGet]
        public async Task<IActionResult> Failure(string? session_id, string? reason)
        {
            var viewModel = new Models.ViewModels.Checkout.CheckoutFailureViewModel
            {
                SessionId = session_id,
                FailureReason = reason ?? "unknown",
                CanRetry = true
            };

            // Get cart item count for retry button
            var user = await _userManager.GetUserAsync(User);

            // Try to get session details if available
            if (!string.IsNullOrEmpty(session_id))
            {
                try
                {
                    var session = await _stripeService.GetCheckoutSessionAsync(session_id);
                    if (session != null)
                    {
                        viewModel.AttemptedAmount = (session.AmountTotal ?? 0) / 100m;
                        viewModel.Currency = session.Metadata?.GetValueOrDefault("currency")?.ToUpper() ?? "PLN";
                        viewModel.WasPaymentAttempted = session.PaymentStatus != "unpaid";
                        viewModel.AttemptedAt = DateTime.UtcNow;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Could not retrieve session details for failure page");
                }
            }

            if (user != null)
            {
                var cartItems = await _unitOfWork.Carts.FindAsync(c => c.UserId == user.Id);
                viewModel.CartItemCount = cartItems.Count();
            }

            // Set appropriate error message based on reason
            viewModel.ErrorMessage = reason switch
            {
                "payment_failed" => _localizationService["Checkout_PaymentFailed"],
                "payment_pending" => _localizationService["Checkout_PaymentPending"],
                "expired" => _localizationService["Checkout_SessionExpired"],
                "processing_error" => _localizationService["Checkout_ProcessingError"],
                _ => _localizationService["Checkout_Cancelled"]
            };

            ViewData["Title"] = _localizationService["Checkout_Failure_Title"];
            return View(viewModel);
        }

        [HttpGet]
        public IActionResult Cancel(string? session_id)
        {
            _logger.LogInformation("Checkout cancelled for session: {SessionId}", session_id);
            
            // Don't create cancelled order records - just redirect to failure page
            // The webhook will handle any necessary cleanup
            
            return RedirectToAction("Failure", new { session_id, reason = "cancelled" });
        }


        /// <summary>
        /// The user's Stripe customer in the current Stripe account: an existing valid id, a customer found by
        /// email, or a new one. Ids left from the retired account are replaced. Null only if Stripe is unreachable.
        /// </summary>
        private async Task<string?> EnsureStripeCustomerIdAsync(ApplicationUser user)
        {
            try
            {
                var customerId = await _stripeCustomerService.CreateCustomerAsync(user);
                if (user.StripeCustomerId != customerId)
                {
                    user.StripeCustomerId = customerId;
                    await _userManager.UpdateAsync(user);
                }
                return customerId;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not get a Stripe customer for user {UserId}; checkout continues with the email", user.Id);
                return null;
            }
        }

        /// <summary>The delivery country the cart quotes rates for; the address itself is entered on Stripe's page.</summary>
        public const string CartShippingCountry = "PL";

        private string DetectCountry()
        {
            // Try to get country from request headers (CloudFlare, AWS, etc.)
            if (Request.Headers.ContainsKey("CF-IPCountry"))
            {
                return Request.Headers["CF-IPCountry"].ToString();
            }
            
            // Try Accept-Language header as fallback
            var languages = Request.Headers["Accept-Language"].ToString().Split(',');
            if (languages.Length > 0)
            {
                var primaryLanguage = languages[0].Split(';')[0].Trim();
                if (primaryLanguage.Contains("-"))
                {
                    var countryCode = primaryLanguage.Split('-')[1].ToUpper();
                    return countryCode;
                }
            }
            
            // Default to Poland
            return "PL";
        }

        private string DetectCurrency()
        {
            var country = DetectCountry();
            
            // Check if country uses specific currency
            if (_currencyMap.ContainsKey(country))
            {
                return _currencyMap[country];
            }
            
            // Default to PLN for Poland and unknown countries
            return "pln";
        }

        private decimal ConvertCurrency(decimal amount, string fromCurrency, string toCurrency)
        {
            if (fromCurrency == toCurrency)
                return amount;

            // Simple conversion rates (in production, use real-time rates API)
            var rates = new Dictionary<string, decimal>
            {
                { "pln", 1.0m },
                { "eur", 0.22m }, // 1 PLN ≈ 0.22 EUR
                { "usd", 0.24m }  // 1 PLN ≈ 0.24 USD
            };

            if (!rates.ContainsKey(fromCurrency.ToLower()) || !rates.ContainsKey(toCurrency.ToLower()))
                return amount;

            // Convert to base (PLN) then to target currency
            var baseAmount = amount / rates[fromCurrency.ToLower()];
            return baseAmount * rates[toCurrency.ToLower()];
        }

    }
}

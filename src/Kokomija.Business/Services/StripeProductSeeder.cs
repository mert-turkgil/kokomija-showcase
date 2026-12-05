using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Microsoft.EntityFrameworkCore;
using Stripe;

namespace Kokomija.Services
{
    public interface IStripeProductSeeder
    {
        Task SeedProductsToStripeAsync(bool onlyMissing = false);
        Task SeedStripeConfigurationAsync();
    }

    public class StripeProductSeeder : IStripeProductSeeder
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly IStripeService _stripeService;
        private readonly ILogger<StripeProductSeeder> _logger;

        public StripeProductSeeder(
            IUnitOfWork unitOfWork,
            IStripeService stripeService,
            ILogger<StripeProductSeeder> logger)
        {
            _unitOfWork = unitOfWork;
            _stripeService = stripeService;
            _logger = logger;
        }

        /// <param name="onlyMissing">
        /// Only products Stripe doesn't have yet: what runs at every start. The full check asks Stripe about every product, so it
        /// runs from Ustawienia → "Synchronizuj ze Stripe" and after a change of Stripe account, not at each start.
        /// </param>
        /// <remarks>
        /// A product is found in Stripe by its saved id, else by its id in the Stripe product's metadata (product_id) together with
        /// this database's own mark (shop), so a sync that stopped half way never makes a second copy, and another database
        /// sharing the Stripe test account (a developer's, CI) never takes this shop's products. Two products at the same price
        /// are two Stripe products. Prices: the retail one, and the business one (metadata type=business) when the product has a
        /// business price. A sync is not a price change, so it writes no price history.
        /// </remarks>
        public async Task SeedProductsToStripeAsync(bool onlyMissing = false)
        {
            var products = (onlyMissing
                ? await _unitOfWork.Products.FindAsync(p => p.StripeProductId == null || p.StripeProductId == "")
                : await _unitOfWork.Products.GetAllAsync()).ToList();
            if (products.Count == 0)
            {
                _logger.LogInformation("Every product is already on Stripe.");
                return;
            }

            var productService = new Stripe.ProductService();
            var priceService = new Stripe.PriceService();
            var shop = await ShopMarkAsync();
            var byShopId = new Dictionary<string, Stripe.Product>();
            await foreach (var stripeProduct in productService.ListAutoPagingAsync(new Stripe.ProductListOptions { Limit = 100 }))
            {
                var metadata = stripeProduct.Metadata;
                if (metadata != null && metadata.TryGetValue(ShopMetadata, out var mark) && mark == shop
                    && metadata.TryGetValue("product_id", out var shopId) && !string.IsNullOrEmpty(shopId))
                    byShopId.TryAdd(shopId, stripeProduct);
            }

            var created = 0;
            var failed = 0;
            foreach (var product in products)
            {
                try
                {
                    Stripe.Product? stripeProduct = null;
                    if (!string.IsNullOrEmpty(product.StripeProductId))
                    {
                        try { stripeProduct = await productService.GetAsync(product.StripeProductId); }
                        catch (StripeException ex) when (ex.StripeError?.Code == "resource_missing") { }
                    }
                    stripeProduct ??= byShopId.GetValueOrDefault(product.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));

                    if (stripeProduct == null)
                    {
                        stripeProduct = await _stripeService.CreateProductAsync(product);
                        await productService.UpdateAsync(stripeProduct.Id, new Stripe.ProductUpdateOptions
                        {
                            Metadata = new Dictionary<string, string> { [ShopMetadata] = shop }
                        });
                        created++;
                    }
                    else
                        await _stripeService.UpdateProductAsync(stripeProduct.Id, product);
                    product.StripeProductId = stripeProduct.Id;

                    var prices = await priceService.ListAsync(new Stripe.PriceListOptions { Product = stripeProduct.Id, Active = true, Limit = 100 });
                    product.StripePriceId = (MatchingPrice(prices.Data, product.Price, business: false)
                        ?? await _stripeService.CreatePriceAsync(stripeProduct.Id, product.Price, "pln")).Id;
                    if (product.BusinessPrice is decimal businessPrice)
                        product.BusinessStripePriceId = (MatchingPrice(prices.Data, businessPrice, business: true)
                            ?? await priceService.CreateAsync(new Stripe.PriceCreateOptions
                            {
                                Product = stripeProduct.Id,
                                UnitAmount = Money.ToMinorUnits(businessPrice),
                                Currency = "pln",
                                TaxBehavior = "exclusive",
                                Metadata = new Dictionary<string, string> { ["type"] = "business" }
                            })).Id;

                    // Every variant sells at the product's price
                    foreach (var variant in await _unitOfWork.ProductVariants.FindAsync(v => v.ProductId == product.Id))
                        variant.StripePriceId = product.StripePriceId;

                    await _unitOfWork.SaveChangesAsync();
                }
                catch (Exception ex)
                {
                    failed++;
                    _logger.LogError(ex, "Product {ProductId} could not be brought to Stripe", product.Id);
                }
            }

            _logger.LogInformation("Stripe products: {Checked} checked, {Created} made, {Failed} failed", products.Count, created, failed);
        }

        /// <summary>The Stripe metadata key that names the database a Stripe product was made from.</summary>
        public const string ShopMetadata = "shop";

        /// <summary>This database's own mark (SiteSettings <c>Stripe.ShopMark</c>), made once.</summary>
        private async Task<string> ShopMarkAsync()
        {
            var row = (await _unitOfWork.SiteSettings.FindAsync(s => s.Key == "Stripe.ShopMark")).FirstOrDefault();
            if (row != null && !string.IsNullOrWhiteSpace(row.Value)) return row.Value;
            var mark = Guid.NewGuid().ToString("N");
            await _unitOfWork.SiteSettings.AddAsync(new SiteSetting
            {
                Key = "Stripe.ShopMark", Value = mark, Category = "Stripe", UpdatedAt = DateTime.UtcNow, UpdatedBy = "System",
                Description = "Names this database on the Stripe products made from it"
            });
            await _unitOfWork.SaveChangesAsync();
            return mark;
        }

        private static Stripe.Price? MatchingPrice(IEnumerable<Stripe.Price> prices, decimal amount, bool business) =>
            prices.FirstOrDefault(p => p.Currency == "pln" && p.UnitAmount == Money.ToMinorUnits(amount)
                && (p.Metadata != null && p.Metadata.TryGetValue("type", out var type) && type == "business") == business);

        public async Task SeedStripeConfigurationAsync()
        {
            try
            {
                _logger.LogInformation("Starting Stripe configuration seeding...");

                // Check if coupons already exist in database - if so, skip coupon seeding
                var existingDbCoupons = await _unitOfWork.Coupons.GetAllAsync();
                bool skipCouponSeeding = existingDbCoupons.Any();
                
                if (skipCouponSeeding)
                {
                    _logger.LogInformation("Coupons already exist in database, skipping coupon seeding to avoid duplicates.");
                }

                // 1. Create or verify 23% VAT tax rate
                var taxRateService = new Stripe.TaxRateService();
                var existingTaxRates = await taxRateService.ListAsync(new Stripe.TaxRateListOptions
                {
                    Active = true,
                    Limit = 100
                });

                var vat23Rate = existingTaxRates.Data.FirstOrDefault(t => 
                    t.Percentage == 23.0m && 
                    t.Jurisdiction == "PL" && 
                    t.DisplayName == "VAT");

                if (vat23Rate == null)
                {
                    _logger.LogInformation("Creating 23% VAT tax rate...");
                    var taxRateOptions = new Stripe.TaxRateCreateOptions
                    {
                        DisplayName = "VAT",
                        Description = "Poland VAT 23%",
                        Jurisdiction = "PL",
                        Percentage = 23.0m,
                        Inclusive = true, // VAT is included in price
                        Active = true
                    };
                    vat23Rate = await taxRateService.CreateAsync(taxRateOptions);
                    _logger.LogInformation($"Created VAT tax rate: {vat23Rate.Id}");
                }
                else
                {
                    _logger.LogInformation($"VAT 23% tax rate already exists: {vat23Rate.Id}");
                }

                // 2. Create or verify 9.99 PLN shipping rate
                var shippingRateService = new Stripe.ShippingRateService();
                var existingShippingRates = await shippingRateService.ListAsync(new Stripe.ShippingRateListOptions
                {
                    Active = true,
                    Limit = 100
                });

                var standardShipping = existingShippingRates.Data.FirstOrDefault(s => 
                    s.DisplayName == "Standard Shipping" && 
                    s.FixedAmount?.Amount == 999 && // 9.99 PLN in grosze
                    s.FixedAmount?.Currency == "pln");

                if (standardShipping == null)
                {
                    _logger.LogInformation("Creating standard shipping rate (9.99 PLN)...");
                    var shippingRateOptions = new Stripe.ShippingRateCreateOptions
                    {
                        DisplayName = "Standard Shipping",
                        Type = "fixed_amount",
                        FixedAmount = new Stripe.ShippingRateFixedAmountOptions
                        {
                            Amount = 999, // 9.99 PLN in grosze
                            Currency = "pln"
                        },
                        DeliveryEstimate = new Stripe.ShippingRateDeliveryEstimateOptions
                        {
                            Minimum = new Stripe.ShippingRateDeliveryEstimateMinimumOptions
                            {
                                Unit = "business_day",
                                Value = 3
                            },
                            Maximum = new Stripe.ShippingRateDeliveryEstimateMaximumOptions
                            {
                                Unit = "business_day",
                                Value = 7
                            }
                        },
                        TaxBehavior = "exclusive" // Tax calculated separately
                    };
                    standardShipping = await shippingRateService.CreateAsync(shippingRateOptions);
                    _logger.LogInformation($"Created shipping rate: {standardShipping.Id}");
                }
                else
                {
                    _logger.LogInformation($"Standard shipping rate already exists: {standardShipping.Id}");
                }

                // 3. Create or verify WELCOME10 coupon (only if not skipping)
                if (!skipCouponSeeding)
                {
                    var couponService = new Stripe.CouponService();
                    Stripe.Coupon? welcomeCoupon = null;

                    try
                    {
                        welcomeCoupon = await couponService.GetAsync("WELCOME10");
                        _logger.LogInformation($"WELCOME10 coupon already exists: {welcomeCoupon.Id}");
                    }
                    catch (StripeException ex) when (ex.StripeError?.Code == "resource_missing")
                    {
                        _logger.LogInformation("Creating WELCOME10 coupon...");
                        var couponOptions = new Stripe.CouponCreateOptions
                        {
                            Id = "WELCOME10",
                            Name = "Welcome 10% Off",
                            PercentOff = 10,
                            Duration = "once",
                            MaxRedemptions = 1000,
                            Currency = "pln"
                        };
                        welcomeCoupon = await couponService.CreateAsync(couponOptions);
                        _logger.LogInformation($"Created coupon: {welcomeCoupon.Id}");
                    }

                    // 4. Create promotion code for the coupon
                    var promoCodeService = new Stripe.PromotionCodeService();
                    var existingPromoCodes = await promoCodeService.ListAsync(new Stripe.PromotionCodeListOptions
                    {
                        Coupon = welcomeCoupon.Id,
                        Active = true,
                        Limit = 10
                    });

                    var welcomePromoCode = existingPromoCodes.Data.FirstOrDefault(p => p.Code == "WELCOME10");

                    if (welcomePromoCode == null)
                    {
                        _logger.LogInformation("Creating WELCOME10 promotion code...");
                        var promoCodeOptions = new Stripe.PromotionCodeCreateOptions
                        {
                            Code = "WELCOME10",
                            Promotion = new Stripe.PromotionCodePromotionOptions
                            {
                                Type = "coupon",
                                Coupon = welcomeCoupon.Id
                            },
                            Active = true,
                            MaxRedemptions = 1000,
                            Restrictions = new Stripe.PromotionCodeRestrictionsOptions
                            {
                                FirstTimeTransaction = true,
                                MinimumAmount = 5000, // 50.00 PLN in grosze
                                MinimumAmountCurrency = "pln"
                            }
                        };
                        welcomePromoCode = await promoCodeService.CreateAsync(promoCodeOptions);
                        _logger.LogInformation($"Created promotion code: {welcomePromoCode.Id}");
                    }
                    else
                    {
                        _logger.LogInformation($"WELCOME10 promotion code already exists: {welcomePromoCode.Id}");
                    }

                    // Update database coupon with Stripe IDs
                    var dbCoupons = await _unitOfWork.Coupons.GetAllAsync();
                    var welcomeDbCoupon = dbCoupons.FirstOrDefault(c => c.Code == "WELCOME10");
                    
                    if (welcomeDbCoupon != null)
                    {
                        welcomeDbCoupon.StripeCouponId = welcomeCoupon.Id;
                        welcomeDbCoupon.StripePromotionCodeId = welcomePromoCode.Id;
                        await _unitOfWork.SaveChangesAsync();
                        _logger.LogInformation("Updated database coupon with Stripe IDs");
                    }

                    _logger.LogInformation("Stripe configuration seeding completed successfully!");
                    _logger.LogInformation($"  - VAT Tax Rate: {vat23Rate.Id} (23%)");
                    _logger.LogInformation($"  - Shipping Rate: {standardShipping.Id} (9.99 PLN)");
                    _logger.LogInformation($"  - Coupon: {welcomeCoupon.Id}");
                    _logger.LogInformation($"  - Promotion Code: {welcomePromoCode.Id}");
                }
                else
                {
                    _logger.LogInformation("Stripe configuration seeding completed successfully!");
                    _logger.LogInformation($"  - VAT Tax Rate: {vat23Rate.Id} (23%)");
                    _logger.LogInformation($"  - Shipping Rate: {standardShipping.Id} (9.99 PLN)");
                    _logger.LogInformation("  - Coupon seeding skipped (coupons already exist in database)");
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during Stripe configuration seeding");
                throw;
            }
        }
    }
}

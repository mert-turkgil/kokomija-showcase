using Kokomija.Data;
using Kokomija.Data.Concrete;
using Kokomija.Entity;
using Kokomija.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Kokomija.Tests;

/// <summary>
/// Promocja (PromotionRules): the sale price, which promotion counts, the lowest price of the 30 days before a reduction (the Polish
/// price act's Omnibus rule), and how a sale meets business prices and coupon codes.
/// </summary>
public class PromotionRulesTests
{
    private static readonly DateTime Start = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    private static PromotionTerms Terms(int id, int percent, DateTime starts, DateTime ends, PromotionScope scope = PromotionScope.Shop,
        int[]? products = null, int[]? categories = null) =>
        new(id, "P" + id, percent, starts, ends, scope, (products ?? Array.Empty<int>()).ToHashSet(), (categories ?? Array.Empty<int>()).ToHashSet());

    [Theory]
    [InlineData("59.90", 20, "47.92")]
    [InlineData("49.99", 30, "34.99")]   // 34.993
    [InlineData("10.01", 50, "5.01")]    // 5.005, half away from zero
    [InlineData("29.85", 10, "26.87")]   // 26.865
    public void The_sale_price_is_the_regular_price_less_the_percent_to_the_grosz(string regular, int percent, string expected) =>
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture),
            PromotionRules.Apply(decimal.Parse(regular, System.Globalization.CultureInfo.InvariantCulture), percent));

    [Fact]
    public void A_promotion_runs_from_its_start_up_to_but_not_at_its_end()
    {
        var p = Terms(1, 20, Start, Start.AddDays(7));
        Assert.False(p.RunsAt(Start.AddTicks(-1)));
        Assert.True(p.RunsAt(Start));
        Assert.True(p.RunsAt(Start.AddDays(7).AddTicks(-1)));
        Assert.False(p.RunsAt(Start.AddDays(7)));
        Assert.Equal(PromotionState.Planned, PromotionRules.State(Start, Start.AddDays(7), Start.AddDays(-1)));
        Assert.Equal(PromotionState.Running, PromotionRules.State(Start, Start.AddDays(7), Start.AddDays(1)));
        Assert.Equal(PromotionState.Ended, PromotionRules.State(Start, Start.AddDays(7), Start.AddDays(7)));
    }

    [Fact]
    public void Sales_never_add_up_the_biggest_running_percent_counts()
    {
        var set = new PromotionSet(new[]
        {
            Terms(1, 10, Start, Start.AddDays(30)),
            Terms(2, 30, Start, Start.AddDays(30), PromotionScope.Products, products: new[] { 5 }),
            Terms(3, 50, Start.AddDays(10), Start.AddDays(20)),   // not yet
        });
        var now = Start.AddDays(1);

        var sale = set.SaleFor(5, null, 100m, now)!;
        Assert.Equal(30, sale.Percent);
        Assert.Equal(70m, sale.Price);
        Assert.Equal(2, sale.PromotionId);
        Assert.Equal(90m, set.PriceFor(6, null, 100m, now));        // only the shop-wide one covers product 6
        Assert.Equal(50m, set.PriceFor(6, null, 100m, Start.AddDays(11)));
        Assert.Equal(100m, set.PriceFor(6, null, 100m, Start.AddDays(31)));   // over: the regular price, by itself
    }

    [Fact]
    public void What_a_promotion_covers()
    {
        var products = Terms(1, 20, Start, Start.AddDays(1), PromotionScope.Products, products: new[] { 5, 6 });
        var category = Terms(2, 20, Start, Start.AddDays(1), PromotionScope.Category, categories: new[] { 3, 4 });
        var shop = Terms(3, 20, Start, Start.AddDays(1));

        Assert.True(products.Covers(5, 99));
        Assert.False(products.Covers(7, 3));
        Assert.True(category.Covers(7, 4));
        Assert.False(category.Covers(7, 9));
        Assert.False(category.Covers(7, null));
        Assert.True(shop.Covers(7, null));
    }

    // ---------- The lowest price of the 30 days before ----------

    [Fact]
    public void With_no_change_and_no_earlier_sale_the_lowest_price_is_the_regular_one() =>
        Assert.Equal(50m, PromotionRules.PriorPrice(Start, 50m, Array.Empty<PriceChange>(), Array.Empty<PastSale>()));

    [Fact]
    public void A_price_raised_just_before_a_sale_doesnt_make_a_bigger_reduction()
    {
        // 40 zł until ten days before, then 50 zł, then "−20 %": the sale price is 40, which is no reduction at all
        var changes = new[] { new PriceChange(Start.AddDays(-10), 40m, 50m) };
        var prior = PromotionRules.PriorPrice(Start, 50m, changes, Array.Empty<PastSale>());

        Assert.Equal(40m, prior);
        Assert.Null(PromotionRules.ShownPercent(prior, PromotionRules.Apply(50m, 20)));
    }

    [Fact]
    public void A_change_before_the_thirty_days_is_only_the_price_they_started_with()
    {
        var changes = new[] { new PriceChange(Start.AddDays(-45), 40m, 55m) };
        Assert.Equal(55m, PromotionRules.PriorPrice(Start, 55m, changes, Array.Empty<PastSale>()));
    }

    [Fact]
    public void A_price_lowered_inside_the_thirty_days_counts_even_when_raised_again()
    {
        var changes = new[] { new PriceChange(Start.AddDays(-20), 50m, 45m), new PriceChange(Start.AddDays(-5), 45m, 50m) };
        Assert.Equal(45m, PromotionRules.PriorPrice(Start, 50m, changes, Array.Empty<PastSale>()));
    }

    [Fact]
    public void An_earlier_sale_in_the_thirty_days_counts_and_the_reduction_is_measured_from_it()
    {
        var earlier = new[] { new PastSale(Start.AddDays(-12), Start.AddDays(-5), 10) };   // 45 zł for a week
        var prior = PromotionRules.PriorPrice(Start, 50m, Array.Empty<PriceChange>(), earlier);

        Assert.Equal(45m, prior);
        Assert.Equal(11, PromotionRules.ShownPercent(prior, PromotionRules.Apply(50m, 20)));   // 40 from 45, not "−20 %"
    }

    [Fact]
    public void An_earlier_sale_that_ended_before_the_thirty_days_doesnt_count()
    {
        var earlier = new[] { new PastSale(Start.AddDays(-50), Start.AddDays(-31), 50) };
        Assert.Equal(50m, PromotionRules.PriorPrice(Start, 50m, Array.Empty<PriceChange>(), earlier));
    }

    [Fact]
    public void An_earlier_sale_counts_on_the_price_it_was_taken_from()
    {
        // 10 % off while the price was 60, then the price went to 50 and a new sale started
        var changes = new[] { new PriceChange(Start.AddDays(-3), 60m, 50m) };
        var earlier = new[] { new PastSale(Start.AddDays(-20), Start.AddDays(-4), 10) };
        Assert.Equal(50m, PromotionRules.PriorPrice(Start, 50m, changes, earlier));   // 54 under the sale, 50 since
    }

    [Theory]
    [InlineData("50", "40", 20)]
    [InlineData("10.01", "9.01", 10)]    // 9.99 %, rounded
    [InlineData("50", "50", null)]
    [InlineData("50", "55", null)]
    [InlineData("100", "99.6", null)]    // under a whole percent: nothing to announce
    public void The_reduction_shown_is_whole_percent_from_the_lowest_price(string prior, string price, int? expected) =>
        Assert.Equal(expected, PromotionRules.ShownPercent(decimal.Parse(prior, System.Globalization.CultureInfo.InvariantCulture),
            decimal.Parse(price, System.Globalization.CultureInfo.InvariantCulture)));

    // ---------- Days in Polish time ----------

    [Fact]
    public void A_sale_runs_from_midnight_to_midnight_in_poland()
    {
        var (starts, ends) = PromotionRules.Period(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 10));
        Assert.Equal(new DateTime(2026, 11, 30, 23, 0, 0, DateTimeKind.Utc), starts);   // winter: UTC+1
        Assert.Equal(new DateTime(2026, 12, 10, 23, 0, 0, DateTimeKind.Utc), ends);
        Assert.Equal(new DateOnly(2026, 12, 10), PromotionRules.LastDay(ends));

        var (summer, _) = PromotionRules.Period(new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 1));
        Assert.Equal(new DateTime(2026, 6, 30, 22, 0, 0, DateTimeKind.Utc), summer);   // summer: UTC+2
    }

    // ---------- With business prices and coupon codes ----------

    [Fact]
    public void A_sale_below_the_regular_price_is_what_a_shopper_pays()
    {
        var unit = CheckoutPricing.Unit(59.70m, 45m, availableForBusiness: true, businessMode: false, salePrice: 47.76m);
        Assert.Equal(new ShopperUnit(47.76m, OnSale: true, Business: false), unit);
    }

    [Fact]
    public void A_business_pays_the_lower_of_its_price_and_the_sale_price()
    {
        Assert.Equal(new ShopperUnit(45m, false, true), CheckoutPricing.Unit(59.70m, 45m, true, true, salePrice: 47.76m));
        Assert.Equal(new ShopperUnit(41.79m, true, false), CheckoutPricing.Unit(59.70m, 45m, true, true, salePrice: 41.79m));
    }

    [Fact]
    public void With_no_sale_the_old_rules_stand()
    {
        Assert.Equal(new ShopperUnit(59.70m, false, false), CheckoutPricing.Unit(59.70m, 45m, true, businessMode: false, null));
        Assert.Equal(new ShopperUnit(45m, false, true), CheckoutPricing.Unit(59.70m, 45m, true, businessMode: true, null));
        Assert.Equal(new ShopperUnit(59.70m, false, false), CheckoutPricing.Unit(59.70m, 45m, availableForBusiness: false, true, null));
        Assert.Equal(new ShopperUnit(59.70m, false, false), CheckoutPricing.Unit(59.70m, null, true, true, null));
    }

    private static readonly CouponShopper Me = new("me", null, Start.AddYears(-1), "None", 0, 0);

    [Fact]
    public void A_code_is_refused_when_everything_in_the_cart_is_on_sale() =>
        Assert.Equal(CouponRefusal.OnSale, CouponEligibility.Check(new Coupon(), Me, 100m,
            new[] { new CouponCartLine(1, 10, OnSale: true), new CouponCartLine(2, 10, OnSale: true) }, Start));

    [Fact]
    public void A_code_works_beside_sale_items_on_the_rest()
    {
        Assert.Null(CouponEligibility.Check(new Coupon(), Me, 100m,
            new[] { new CouponCartLine(1, 10, OnSale: true), new CouponCartLine(2, 20) }, Start));
        // Its amount counts only on the goods at full price: the callers pass those (cart, checkout)
        Assert.Equal(6m, CouponRules.Discount("percentage", 10, null, goodsAfterVip: 60m));
    }

    [Fact]
    public void A_restricted_code_whose_product_is_on_sale_says_so()
    {
        var cart = new[] { new CouponCartLine(1, 10, OnSale: true), new CouponCartLine(2, 20) };
        Assert.Equal(CouponRefusal.OnSale, CouponEligibility.Check(new Coupon { ProductId = 1 }, Me, 100m, cart, Start));
        Assert.Equal(CouponRefusal.OnSale, CouponEligibility.Check(new Coupon { CategoryId = 10 }, Me, 100m, cart, Start));
        Assert.Equal(CouponRefusal.ProductNotInCart, CouponEligibility.Check(new Coupon { ProductId = 3 }, Me, 100m, cart, Start));
        Assert.Null(CouponEligibility.Check(new Coupon { CategoryId = 20 }, Me, 100m, cart, Start));
    }

    [Fact]
    public void Stripe_gets_one_amount_when_sale_items_are_in_the_cart()
    {
        var coupon = new Coupon { DiscountType = "percentage", DiscountValue = 10 };
        Assert.False(CouponRules.NeedsOneOffAmount(coupon, 100m, vipDiscountAlso: false));
        Assert.True(CouponRules.NeedsOneOffAmount(coupon, 100m, vipDiscountAlso: false, saleItemsAlso: true));
    }
}

/// <summary>PromotionReader against a database: categories with their subcategories, and the lowest earlier prices.</summary>
public sealed class PromotionReaderTests : IDisposable
{
    private readonly ServiceProvider _services;
    private readonly IServiceScope _scope;
    private readonly ApplicationDbContext _db;
    private readonly PromotionReader _reader;
    private static readonly DateTime Now = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);

    public PromotionReaderTests()
    {
        var collection = new ServiceCollection();
        collection.AddLogging();
        var dbName = Guid.NewGuid().ToString();
        collection.AddDbContext<ApplicationDbContext>(o => o
            .UseInMemoryDatabase(dbName)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        collection.AddIdentityCore<ApplicationUser>().AddRoles<IdentityRole>().AddEntityFrameworkStores<ApplicationDbContext>();
        _services = collection.BuildServiceProvider();
        _scope = _services.CreateScope();
        _db = _scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        _reader = new PromotionReader(new UnitOfWork(_db, _scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>()));

        // Kobiety (1) → Bielizna (2) → Majtki (3); Mężczyźni (4)
        _db.Categories.AddRange(
            new Category { Id = 1, Name = "Kobiety", Slug = "kobiety" },
            new Category { Id = 2, Name = "Bielizna", Slug = "bielizna", ParentCategoryId = 1 },
            new Category { Id = 3, Name = "Majtki", Slug = "majtki", ParentCategoryId = 2 },
            new Category { Id = 4, Name = "Mężczyźni", Slug = "mezczyzni" });
        _db.Products.AddRange(
            new Product { Id = 10, Name = "Figi", Slug = "figi", Price = 50m, CategoryId = 3, IsActive = true },
            new Product { Id = 11, Name = "Bokserki", Slug = "bokserki", Price = 60m, CategoryId = 4, IsActive = true });
        _db.SaveChanges();
    }

    public void Dispose()
    {
        _scope.Dispose();
        _services.Dispose();
    }

    private Promotion Add(int percent, DateTime starts, DateTime ends, PromotionScope scope, int? category = null, params int[] products)
    {
        var promotion = new Promotion { Name = "P", Percent = percent, StartsAt = starts, EndsAt = ends, Scope = scope, CategoryId = category };
        foreach (var id in products) promotion.Products.Add(new PromotionProduct { ProductId = id });
        _db.Promotions.Add(promotion);
        _db.SaveChanges();
        return promotion;
    }

    [Fact]
    public async Task A_category_promotion_covers_everything_under_it_and_ended_ones_are_left_out()
    {
        Add(20, Now.AddDays(-1), Now.AddDays(5), PromotionScope.Category, category: 1);
        Add(50, Now.AddDays(-20), Now.AddDays(-10), PromotionScope.Shop);

        var set = await _reader.CurrentAsync(Now);

        Assert.Single(set.All);
        Assert.Equal(40m, set.PriceFor(10, 3, 50m, Now));   // Majtki sits two levels under Kobiety
        Assert.Equal(60m, set.PriceFor(11, 4, 60m, Now));
    }

    [Fact]
    public async Task Chosen_products_only()
    {
        Add(30, Now.AddDays(-1), Now.AddDays(5), PromotionScope.Products, null, 11);
        var set = await _reader.CurrentAsync(Now);
        Assert.Equal(50m, set.PriceFor(10, 3, 50m, Now));
        Assert.Equal(42m, set.PriceFor(11, 4, 60m, Now));
    }

    [Fact]
    public async Task The_lowest_earlier_price_reads_the_history_and_the_earlier_sales_of_that_product()
    {
        var current = Add(20, Now.AddDays(-1), Now.AddDays(5), PromotionScope.Shop);
        Add(10, Now.AddDays(-15), Now.AddDays(-8), PromotionScope.Products, null, 10);        // Figi only: 45 zł
        _db.ProductPriceHistories.Add(new ProductPriceHistory { ProductId = 11, OldPrice = 55m, NewPrice = 60m, ChangedAt = Now.AddDays(-6) });
        _db.SaveChanges();

        var set = await _reader.CurrentAsync(Now);
        var figi = set.SaleFor(10, 3, 50m, Now)!;
        var bokserki = set.SaleFor(11, 4, 60m, Now)!;
        Assert.Equal(current.Id, figi.PromotionId);

        var priors = await _reader.PriorPricesAsync(new[] { new PriorRequest(10, 3, 50m, figi), new PriorRequest(11, 4, 60m, bokserki) });

        Assert.Equal(45m, priors[10]);   // the earlier 10 % sale on Figi
        Assert.Equal(55m, priors[11]);   // Bokserki cost 55 until six days before
    }
}

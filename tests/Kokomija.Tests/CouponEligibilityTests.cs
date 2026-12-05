using Kokomija.Entity;
using Kokomija.Services;
using Xunit;

namespace Kokomija.Tests;

public class CouponEligibilityTests
{
    private static readonly DateTime Now = new(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
    private static readonly CouponCartLine[] Cart = { new(10, 100), new(20, 200) };

    private static CouponShopper Shopper(string id = "me", DateTime? birthday = null, DateTime? created = null, string? tier = "None",
        int pastOrders = 0, int timesUsed = 0) =>
        new(id, birthday, created ?? Now.AddYears(-1), tier, pastOrders, timesUsed);

    private static CouponRefusal? Check(Coupon coupon, CouponShopper? shopper = null, decimal goods = 100m, CouponCartLine[]? cart = null) =>
        CouponEligibility.Check(coupon, shopper ?? Shopper(), goods, cart ?? Cart, Now);

    [Fact]
    public void A_plain_coupon_passes() => Assert.Null(Check(new Coupon()));

    [Fact]
    public void A_switched_off_coupon_is_refused() =>
        Assert.Equal(CouponRefusal.Inactive, Check(new Coupon { IsActive = false }));

    [Fact]
    public void A_personal_coupon_works_for_its_owner() => Assert.Null(Check(new Coupon { UserId = "me" }));

    [Fact]
    public void A_personal_coupon_is_refused_for_anyone_else() =>
        Assert.Equal(CouponRefusal.NotYours, Check(new Coupon { UserId = "someone-else" }));

    [Fact]
    public void A_coupon_that_has_not_started_is_refused() =>
        Assert.Equal(CouponRefusal.NotStarted, Check(new Coupon { ValidFrom = Now.AddDays(1) }));

    [Fact]
    public void An_expired_coupon_is_refused() =>
        Assert.Equal(CouponRefusal.Expired, Check(new Coupon { ValidUntil = Now.AddSeconds(-1) }));

    [Fact]
    public void The_total_limit_counts() =>
        Assert.Equal(CouponRefusal.UsedUp, Check(new Coupon { UsageLimit = 5, UsageCount = 5 }));

    [Fact]
    public void The_limit_per_customer_counts() =>
        Assert.Equal(CouponRefusal.AlreadyUsed, Check(new Coupon { UsageLimitPerUser = 1 }, Shopper(timesUsed: 1)));

    [Fact]
    public void No_limit_means_no_limit()
    {
        Assert.Null(Check(new Coupon { UsageCount = 999 }));
        Assert.Null(Check(new Coupon(), Shopper(timesUsed: 999)));
    }

    [Fact]
    public void A_birthday_coupon_needs_a_birthday() =>
        Assert.Equal(CouponRefusal.BirthdayNoDate, Check(new Coupon { CouponType = "birthday" }));

    [Fact]
    public void A_birthday_coupon_works_near_the_birthday_only()
    {
        var coupon = new Coupon { CouponType = "birthday", DaysBeforeBirthday = 3, DaysAfterBirthday = 3 };
        Assert.Null(Check(coupon, Shopper(birthday: new DateTime(1990, 6, 17))));
        Assert.Equal(CouponRefusal.BirthdayWindow, Check(coupon, Shopper(birthday: new DateTime(1990, 1, 1))));
    }

    [Fact]
    public void The_window_crosses_New_Year()
    {
        Assert.True(CouponEligibility.InBirthdayWindow(new DateTime(1990, 12, 30), new DateTime(2027, 1, 1), 7, 7));
        Assert.True(CouponEligibility.InBirthdayWindow(new DateTime(1990, 1, 2), new DateTime(2026, 12, 30), 7, 7));
        Assert.False(CouponEligibility.InBirthdayWindow(new DateTime(1990, 1, 2), new DateTime(2026, 7, 1), 7, 7));
    }

    [Fact]
    public void Born_on_29_February_does_not_crash_and_counts_from_the_28th()
    {
        var leapling = new DateTime(2000, 2, 29);
        Assert.True(CouponEligibility.InBirthdayWindow(leapling, new DateTime(2026, 2, 27), 3, 3));
        Assert.False(CouponEligibility.InBirthdayWindow(leapling, new DateTime(2026, 6, 1), 3, 3));
    }

    [Fact]
    public void A_new_customer_coupon_goes_by_account_age()
    {
        var coupon = new Coupon { CouponType = "new_user", AccountAgeDays = 30 };
        Assert.Null(Check(coupon, Shopper(created: Now.AddDays(-5))));
        Assert.Equal(CouponRefusal.AccountTooOld, Check(coupon, Shopper(created: Now.AddDays(-31))));
    }

    [Fact]
    public void A_first_order_coupon_needs_no_past_orders()
    {
        var coupon = new Coupon { CouponType = "first_purchase" };
        Assert.Null(Check(coupon));
        Assert.Equal(CouponRefusal.NotFirstOrder, Check(coupon, Shopper(pastOrders: 1)));
    }

    [Theory]
    [InlineData("Gold", "Gold", true)]
    [InlineData("Platinum", "Gold", true)]
    [InlineData("Silver", "Gold", false)]
    [InlineData("None", "Bronze", false)]
    [InlineData(null, "Bronze", false)]
    public void A_vip_coupon_needs_the_tier(string? tier, string required, bool passes)
    {
        var result = Check(new Coupon { VipTierRequired = required }, Shopper(tier: tier));
        Assert.Equal(passes ? null : CouponRefusal.VipTierTooLow, result);
    }

    [Fact]
    public void A_category_coupon_needs_that_category_in_the_cart()
    {
        Assert.Null(Check(new Coupon { CategoryId = 200 }));
        Assert.Equal(CouponRefusal.CategoryNotInCart, Check(new Coupon { CategoryId = 999 }));
    }

    [Fact]
    public void A_product_coupon_needs_that_product_in_the_cart()
    {
        Assert.Null(Check(new Coupon { ProductId = 20 }));
        Assert.Equal(CouponRefusal.ProductNotInCart, Check(new Coupon { ProductId = 999 }));
    }

    [Fact]
    public void The_minimum_order_counts_exactly()
    {
        Assert.Null(Check(new Coupon { MinimumOrderAmount = 100m }, goods: 100m));
        Assert.Equal(CouponRefusal.BelowMinimum, Check(new Coupon { MinimumOrderAmount = 100m }, goods: 99.99m));
    }

    [Theory]
    [InlineData(8160, 6120, false)]  // a 50 megapixel phone photo
    [InlineData(4000, 3000, false)]
    [InlineData(20000, 20000, true)]
    [InlineData(int.MaxValue, 2, true)]  // must not overflow into "small"
    public void The_pixel_limit_stops_oversized_images(int width, int height, bool refused) =>
        Assert.Equal(refused, ImageProcessing.TooManyPixels(width, height));
}

using Kokomija.Entity;
using Kokomija.Services;
using Xunit;

namespace Kokomija.Tests;

public class CouponRulesTests
{
    [Theory]
    [InlineData("percentage", 10, null, 200, 20)]    // plain percentage
    [InlineData("percentage", 10, 15.0, 200, 15)]      // the cap wins
    [InlineData("percentage", 10, 50.0, 200, 20)]      // cap not reached
    [InlineData("fixed_amount", 30, null, 200, 30)]  // fixed amount
    [InlineData("fixed_amount", 30, null, 20, 20)]   // never more than the goods
    [InlineData("percentage", 33.33, null, 99.99, 33.33)] // rounded to grosze
    public void Discount_follows_the_rule(string type, double value, double? cap, double goods, double expected)
    {
        var result = CouponRules.Discount(type, (decimal)value, (decimal?)cap, (decimal)goods);
        Assert.Equal((decimal)expected, result);
    }

    [Fact]
    public void A_plain_coupon_goes_through_its_promotion_code()
    {
        var coupon = new Coupon { DiscountType = "percentage", DiscountValue = 10 };
        Assert.False(CouponRules.NeedsOneOffAmount(coupon, 200, vipDiscountAlso: false));
    }

    [Fact]
    public void A_cap_that_is_not_reached_leaves_the_promotion_code()
    {
        var coupon = new Coupon { DiscountType = "percentage", DiscountValue = 10, MaximumDiscountAmount = 50 };
        Assert.False(CouponRules.NeedsOneOffAmount(coupon, 200, vipDiscountAlso: false));
    }

    [Fact]
    public void A_reached_cap_needs_a_one_off_amount()
    {
        var coupon = new Coupon { DiscountType = "percentage", DiscountValue = 10, MaximumDiscountAmount = 15 };
        Assert.True(CouponRules.NeedsOneOffAmount(coupon, 200, vipDiscountAlso: false));
    }

    [Fact]
    public void A_coupon_on_top_of_vip_needs_a_one_off_amount()
    {
        var coupon = new Coupon { DiscountType = "fixed_amount", DiscountValue = 20 };
        Assert.True(CouponRules.NeedsOneOffAmount(coupon, 200, vipDiscountAlso: true));
    }
}

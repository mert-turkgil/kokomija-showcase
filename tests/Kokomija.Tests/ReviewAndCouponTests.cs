using Kokomija.Data;
using Kokomija.Data.Concrete;
using Kokomija.Entity;
using Kokomija.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kokomija.Tests;

public class ReviewTextTests
{
    [Theory]
    [InlineData("Świetne, polecam!", "Świetne, polecam!")]
    [InlineData("<p>Dobra jakość</p><p>Rozmiar <b>M</b> pasuje</p>", "Dobra jakość\nRozmiar M pasuje")]
    [InlineData("Linia 1<br>Linia 2", "Linia 1\nLinia 2")]
    [InlineData("<script>alert(1)</script>Tekst", "alert(1)Tekst")]
    [InlineData("Cena &lt; 10 zł &amp; dobra", "Cena < 10 zł & dobra")]
    [InlineData("  \n\n\n\nA\n\n\n\nB  ", "A\n\nB")]
    [InlineData(null, "")]
    public void Reviews_become_plain_text(string? input, string expected)
    {
        Assert.Equal(expected, ReviewText.ToPlain(input));
    }

    [Fact]
    public void Long_reviews_are_cut_to_the_limit()
    {
        Assert.Equal(ReviewText.MaxLength, ReviewText.ToPlain(new string('a', ReviewText.MaxLength + 500)).Length);
    }
}

/// <summary>Only coupons checkout will honour may be advertised.</summary>
public class PublicCouponTests : IDisposable
{
    private readonly ServiceProvider _services;
    private readonly IServiceScope _scope;
    private readonly ApplicationDbContext _db;
    private readonly PublicCouponService _coupons;

    public PublicCouponTests()
    {
        var collection = new ServiceCollection();
        collection.AddLogging();
        var dbName = Guid.NewGuid().ToString();
        collection.AddDbContext<ApplicationDbContext>(o => o.UseInMemoryDatabase(dbName));
        collection.AddIdentityCore<ApplicationUser>().AddRoles<IdentityRole>().AddEntityFrameworkStores<ApplicationDbContext>();
        _services = collection.BuildServiceProvider();
        _scope = _services.CreateScope();
        _db = _scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var unitOfWork = new UnitOfWork(_db, _scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>());

        var now = DateTime.Now;
        Coupon Coupon(int id, string code, Action<Coupon>? change = null)
        {
            var coupon = new Coupon
            {
                Id = id, Code = code, DiscountType = "percentage", DiscountValue = 10, CouponType = "general", IsActive = true,
                ValidFrom = now.AddDays(-1), ValidUntil = now.AddDays(10), StripePromotionCodeId = "promo_" + code
            };
            change?.Invoke(coupon);
            return coupon;
        }

        _db.Coupons.AddRange(
            Coupon(1, "WELCOME10"),
            Coupon(2, "NOSTRIPE", c => c.StripePromotionCodeId = null),          // checkout would ignore it
            Coupon(3, "EXPIRED", c => c.ValidUntil = now.AddDays(-1)),
            Coupon(4, "USEDUP", c => { c.UsageLimit = 5; c.UsageCount = 5; }),
            Coupon(5, "BIRTHDAY", c => c.CouponType = "birthday"),             // personal
            Coupon(6, "VIPONLY", c => c.VipTierRequired = "Gold"),
            Coupon(7, "MINE", c => c.UserId = "user-1"),
            Coupon(8, "OFF", c => c.IsActive = false),
            Coupon(9, "SHIRTS", c => c.CategoryId = 9),
            Coupon(10, "THISONE", c => c.ProductId = 4));
        _db.SaveChanges();

        _coupons = new PublicCouponService(unitOfWork);
    }

    [Fact]
    public async Task Only_public_coupons_with_a_promotion_code_are_shown()
    {
        var codes = (await _coupons.GetPublicCouponsAsync()).Select(c => c.Code).OrderBy(c => c).ToList();
        Assert.Equal(new[] { "SHIRTS", "THISONE", "WELCOME10" }, codes);
    }

    [Fact]
    public async Task A_product_sees_general_coupons_and_its_own()
    {
        var forProduct4 = (await _coupons.GetForProductAsync(4, categoryId: 1)).Select(c => c.Code).OrderBy(c => c);
        Assert.Equal(new[] { "THISONE", "WELCOME10" }, forProduct4);

        var forShirt = (await _coupons.GetForProductAsync(7, categoryId: 9)).Select(c => c.Code).OrderBy(c => c);
        Assert.Equal(new[] { "SHIRTS", "WELCOME10" }, forShirt);
    }

    public void Dispose()
    {
        _scope.Dispose();
        _services.Dispose();
    }
}

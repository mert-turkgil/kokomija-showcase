using System.Reflection;
using Kokomija.Data;
using Kokomija.Data.Concrete;
using Kokomija.Entity;
using Kokomija.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kokomija.Tests;

/// <summary>
/// Only buyers review. The check once waited for an order status nothing ever set, so nobody could review at all.
/// </summary>
public class ReviewBuyerTests : IDisposable
{
    private readonly ApplicationDbContext _db;
    private readonly ProductReviewRepository _reviews;

    public ReviewBuyerTests()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        _db = new ApplicationDbContext(options);
        _reviews = new ProductReviewRepository(_db);

        var product = new Product { Id = 4, Name = "Majtki", Price = 99.50m, PackSize = 5, ProductGroupId = 9, IsActive = true };
        _db.Products.Add(product);
        _db.ProductVariants.Add(new ProductVariant { Id = 40, ProductId = 4, Product = product, Price = 99.50m, StockQuantity = 5, SKU = "M-1" });
        _db.SaveChanges();
    }

    private void AddOrder(string status)
    {
        var order = new Order
        {
            UserId = "buyer",
            OrderNumber = "KK-" + status,
            StripeCheckoutSessionId = "cs_" + status,
            OrderStatus = status,
            PaymentStatus = "paid",
            CustomerEmail = "anna@example.com",
            CustomerName = "Anna",
            Currency = "pln",
            OrderItems = new List<OrderItem>
            {
                new() { ProductVariantId = 40, ProductName = "Majtki", Quantity = 1, UnitPrice = 99.50m, TotalPrice = 99.50m }
            }
        };
        _db.Orders.Add(order);
        _db.SaveChanges();
    }

    [Theory]
    [InlineData("shipped")]
    [InlineData("delivered")]
    public async Task A_buyer_whose_order_was_sent_may_review(string status)
    {
        AddOrder(status);

        Assert.True(await _reviews.HasUserPurchasedProductAsync("buyer", 4));
        Assert.True(await _reviews.HasUserPurchasedProductGroupAsync("buyer", 9));
    }

    [Theory]
    [InlineData("processing")]
    [InlineData("cancelled")]
    public async Task A_buyer_whose_order_never_arrived_may_not(string status)
    {
        AddOrder(status);

        Assert.False(await _reviews.HasUserPurchasedProductAsync("buyer", 4));
        Assert.False(await _reviews.HasUserPurchasedProductGroupAsync("buyer", 9));
    }

    [Fact]
    public async Task Someone_else_may_not()
    {
        AddOrder("delivered");

        Assert.False(await _reviews.HasUserPurchasedProductAsync("stranger", 4));
    }

    public void Dispose() => _db.Dispose();
}

/// <summary>
/// Moving to a new Stripe account leaves coupons without a link. They must come back by themselves and never be lost.
/// </summary>
public class CouponStripeLinkTests : IDisposable
{
    private readonly ServiceProvider _services;
    private readonly IServiceScope _scope;
    private readonly ApplicationDbContext _db;
    private readonly List<string> _sent = new();
    private readonly CouponStripeLink _links;
    private readonly FakeStripe _stripe;
    private bool _stripeDown;

    public CouponStripeLinkTests()
    {
        var collection = new ServiceCollection();
        collection.AddLogging();
        var dbName = Guid.NewGuid().ToString();
        collection.AddDbContext<ApplicationDbContext>(o => o
            .UseInMemoryDatabase(dbName)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        collection.AddIdentityCore<ApplicationUser>()
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<ApplicationDbContext>();
        _services = collection.BuildServiceProvider();
        _scope = _services.CreateScope();

        _db = _scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var unitOfWork = new UnitOfWork(_db, _scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>());
        var stripe = DispatchProxy.Create<IStripeService, FakeStripe>();
        _stripe = (FakeStripe)(object)stripe;
        _stripe.Link = coupon =>
        {
            if (_stripeDown) throw new Stripe.StripeException("Stripe is down");
            _sent.Add(coupon.Code);
            return (new Stripe.Coupon { Id = "cpn_" + coupon.Code }, new Stripe.PromotionCode { Id = "promo_" + coupon.Code });
        };
        _links = new CouponStripeLink(unitOfWork, stripe, NullLogger<CouponStripeLink>.Instance);

        _db.Coupons.AddRange(
            new Coupon { Id = 1, Code = "UNLINKED", IsActive = true },
            new Coupon { Id = 2, Code = "LINKED", IsActive = true, StripeCouponId = "cpn", StripePromotionCodeId = "promo" },
            new Coupon { Id = 3, Code = "OFF", IsActive = false },
            new Coupon { Id = 4, Code = "EXPIRED", IsActive = true, ValidUntil = DateTime.UtcNow.AddDays(-1) },
            new Coupon { Id = 5, Code = "USEDUP", IsActive = true, UsageLimit = 1, UsageCount = 1 });
        _db.SaveChanges();
    }

    [Fact]
    public async Task Only_usable_coupons_without_a_link_are_sent_to_Stripe()
    {
        await _links.LinkUnlinkedAsync();

        Assert.Equal(new[] { "UNLINKED" }, _sent);
        var coupon = await _db.Coupons.SingleAsync(c => c.Code == "UNLINKED");
        Assert.Equal("cpn_UNLINKED", coupon.StripeCouponId);
        Assert.Equal("promo_UNLINKED", coupon.StripePromotionCodeId);
    }

    [Fact]
    public async Task Stripe_being_down_loses_nothing()
    {
        _stripeDown = true;

        await _links.LinkUnlinkedAsync();

        Assert.Equal(5, await _db.Coupons.CountAsync());
        Assert.Null((await _db.Coupons.SingleAsync(c => c.Code == "UNLINKED")).StripePromotionCodeId);
    }

    [Fact]
    public async Task A_change_of_Stripe_account_links_coupons_again()
    {
        var coupon = await _db.Coupons.SingleAsync(c => c.Code == "LINKED");
        _stripe.States["cpn"] = StripeCouponState.Missing;

        await _links.CheckAllAsync();

        Assert.Equal("cpn_LINKED", coupon.StripeCouponId);
        Assert.Contains("LINKED", _sent);
    }

    [Fact]
    public async Task Stripe_not_answering_keeps_a_coupons_link()
    {
        var coupon = await _db.Coupons.SingleAsync(c => c.Code == "LINKED");
        _stripe.States["cpn"] = StripeCouponState.Unreachable;

        await _links.CheckAllAsync();

        Assert.Equal("cpn", coupon.StripeCouponId);
        Assert.DoesNotContain("LINKED", _sent);
    }

    public void Dispose()
    {
        _scope.Dispose();
        _services.Dispose();
    }

    /// <summary>The calls linking makes. Anything else fails the test.</summary>
    public class FakeStripe : DispatchProxy
    {
        public Func<Coupon, (Stripe.Coupon, Stripe.PromotionCode)> Link { get; set; } = null!;
        public Dictionary<string, StripeCouponState> States { get; } = new();

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            nameof(IStripeService.SyncCouponToStripeAsync) => Task.FromResult(Link((Coupon)args![0]!)),
            nameof(IStripeService.UpdateStripePromotionCodeAsync) => Task.FromResult(new Stripe.PromotionCode()),
            nameof(IStripeService.GetCouponStateAsync) => Task.FromResult(States.GetValueOrDefault((string)args![0]!, StripeCouponState.Valid)),
            _ => throw new NotSupportedException(method?.Name)
        };
    }
}

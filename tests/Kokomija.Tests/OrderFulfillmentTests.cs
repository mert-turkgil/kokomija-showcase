using Kokomija.Data;
using Kokomija.Data.Abstract;
using Kokomija.Data.Concrete;
using Kokomija.Entity;
using Kokomija.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Stripe.Checkout;

namespace Kokomija.Tests;

/// <summary>
/// A paid Checkout Session reaches the shop twice (the webhook and the success page) and Stripe may retry the
/// webhook: the order, stock, lifetime spend, commission and coupon usage must each happen exactly once.
/// </summary>
public class OrderFulfillmentTests : IDisposable
{
    private readonly ServiceProvider _services;
    private readonly IServiceScope _scope;
    private readonly ApplicationDbContext _db;
    private readonly FakeSessionReader _reader = new();
    private readonly OrderFulfillmentService _fulfillment;
    private readonly ApplicationUser _user;
    private readonly ProductVariant _variant;

    public OrderFulfillmentTests()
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
        var userManager = _scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        IUnitOfWork unitOfWork = new UnitOfWork(_db, userManager);

        _user = new ApplicationUser { Id = "user-1", UserName = "anna@example.com", Email = "anna@example.com", FirstName = "Anna", LastName = "Nowak" };
        _db.Users.Add(_user);
        var product = new Product { Id = 4, Name = "Majtki damskie 10 pak", Price = 99.50m, PackSize = 10, IsActive = true };
        _db.Products.Add(product);
        _variant = new ProductVariant { Id = 40, ProductId = 4, Product = product, Price = 99.50m, StockQuantity = 5, SKU = "MAJ-10", IsActive = true };
        _db.ProductVariants.Add(_variant);
        _db.CommissionSettings.Add(new CommissionSettings { DeveloperCommissionRate = 1.5m, StripeCommissionRate = 1.4m, StripeFixedFee = 1m, LastModifiedBy = _user.Id });
        _db.Coupons.Add(new Coupon { Id = 7, Code = "WELCOME10", DiscountType = "percentage", DiscountValue = 10, IsActive = true });
        _db.Carts.Add(new Cart { UserId = _user.Id, ProductId = 4, Quantity = 2 });
        _db.SaveChanges();

        _fulfillment = new OrderFulfillmentService(unitOfWork, userManager, _reader, NullLogger<OrderFulfillmentService>.Instance);
    }

    private Session PaidSession(string id = "cs_test_1", string? coupon = null) => new()
    {
        Id = id,
        PaymentStatus = "paid",
        ClientReferenceId = _user.Id,
        Currency = "pln",
        AmountTotal = 17910, // 2 × 99.50 − 10 %
        AmountSubtotal = 19900,
        TotalDetails = new SessionTotalDetails { AmountDiscount = 1990, AmountTax = 3349, AmountShipping = 0 },
        PaymentIntentId = "pi_test_1",
        Metadata = coupon == null ? new() : new() { ["coupon_code"] = coupon }
    };

    [Fact]
    public async Task Paid_session_creates_one_order_with_its_side_effects()
    {
        _reader.Lines = new() { new PaidLineItem(4, 40, 2, 99.50m, "Majtki") };

        var result = await _fulfillment.FulfillAsync(PaidSession(coupon: "WELCOME10"));

        Assert.Equal(FulfillmentOutcome.Created, result.Outcome);
        var order = await _db.Orders.Include(o => o.OrderItems).SingleAsync();
        Assert.Equal(179.10m, order.TotalAmount);
        Assert.Equal("paid", order.PaymentStatus);
        Assert.Equal(2, order.OrderItems.Single().Quantity);
        Assert.Equal(99.50m, order.OrderItems.Single().UnitPrice);
        Assert.Equal(3, (await _db.ProductVariants.SingleAsync()).StockQuantity);       // 5 − 2
        Assert.Equal(179.10m, (await _db.Users.SingleAsync()).TotalSpent);
        Assert.Equal("Bronze", (await _db.Users.SingleAsync()).VipTier);
        var earning = await _db.DeveloperEarnings.SingleAsync();
        Assert.Equal(2.69m, earning.DeveloperCommission);                                 // 1.5 % of 179.10
        Assert.Equal(1, (await _db.Coupons.SingleAsync()).UsageCount);
        Assert.Single(await _db.Set<CouponUsage>().ToListAsync());
        Assert.Empty(await _db.Carts.ToListAsync());                                      // bought lines left the cart
    }

    [Fact]
    public async Task Second_delivery_of_the_same_session_changes_nothing()
    {
        _reader.Lines = new() { new PaidLineItem(4, 40, 2, 99.50m, "Majtki") };

        var first = await _fulfillment.FulfillAsync(PaidSession(coupon: "WELCOME10"));
        var second = await _fulfillment.FulfillAsync(PaidSession(coupon: "WELCOME10"));

        Assert.Equal(FulfillmentOutcome.Created, first.Outcome);
        Assert.Equal(FulfillmentOutcome.AlreadyExisted, second.Outcome);
        Assert.Equal(first.Order!.Id, second.Order!.Id);
        Assert.Single(await _db.Orders.ToListAsync());
        Assert.Equal(3, (await _db.ProductVariants.SingleAsync()).StockQuantity);
        Assert.Equal(179.10m, (await _db.Users.SingleAsync()).TotalSpent);
        Assert.Single(await _db.DeveloperEarnings.ToListAsync());
        Assert.Equal(1, (await _db.Coupons.SingleAsync()).UsageCount);
    }

    [Fact]
    public async Task Unpaid_session_creates_no_order()
    {
        _reader.Lines = new() { new PaidLineItem(4, 40, 2, 99.50m, "Majtki") };
        var session = PaidSession();
        session.PaymentStatus = "unpaid";

        var result = await _fulfillment.FulfillAsync(session);

        Assert.Equal(FulfillmentOutcome.NotPaid, result.Outcome);
        Assert.Empty(await _db.Orders.ToListAsync());
        Assert.Equal(5, (await _db.ProductVariants.SingleAsync()).StockQuantity);
    }

    [Fact]
    public async Task Order_reflects_what_was_paid_not_the_cart()
    {
        // The cart holds 2, but the paid session says 1: the order follows Stripe
        _reader.Lines = new() { new PaidLineItem(4, 40, 1, 99.50m, "Majtki") };

        await _fulfillment.FulfillAsync(PaidSession());

        Assert.Equal(1, (await _db.OrderItems.SingleAsync()).Quantity);
        Assert.Equal(4, (await _db.ProductVariants.SingleAsync()).StockQuantity);
    }

    [Fact]
    public async Task Session_without_line_metadata_falls_back_to_the_cart()
    {
        _reader.Lines = new() { new PaidLineItem(null, null, 2, null, "created before the metadata existed") };

        var result = await _fulfillment.FulfillAsync(PaidSession());

        Assert.Equal(FulfillmentOutcome.Created, result.Outcome);
        Assert.Equal(2, (await _db.OrderItems.SingleAsync()).Quantity);
    }

    [Fact]
    public async Task Commission_is_recorded_even_without_saved_settings()
    {
        _db.CommissionSettings.RemoveRange(_db.CommissionSettings);
        await _db.SaveChangesAsync();
        _reader.Lines = new() { new PaidLineItem(4, 40, 2, 99.50m, "Majtki") };

        await _fulfillment.FulfillAsync(PaidSession());

        var earning = await _db.DeveloperEarnings.SingleAsync();
        Assert.Equal(2.69m, earning.DeveloperCommission);   // default 1.5 % of 179.10
        Assert.Equal(3.69m, earning.StripeProcessingFee);   // the actual fee from the charge
        Assert.Equal("ch_test_1", (await _db.Orders.SingleAsync()).StripeChargeId);
    }

    public void Dispose()
    {
        _scope.Dispose();
        _services.Dispose();
    }

    private PaymentQr AddQr(string token = "qr-token-1")
    {
        var qr = new PaymentQr { Token = token, ExpiresAt = DateTime.UtcNow.AddMinutes(30) };
        _db.Set<PaymentQr>().Add(qr);
        _db.SaveChanges();
        return qr;
    }

    private Session QrSession(string? userId = null, string token = "qr-token-1") => new()
    {
        Id = "cs_test_qr",
        PaymentStatus = "paid",
        ClientReferenceId = userId,
        Currency = "pln",
        AmountTotal = 9950,
        AmountSubtotal = 9950,
        TotalDetails = new SessionTotalDetails { AmountDiscount = 0, AmountTax = 1860, AmountShipping = 0 },
        PaymentIntentId = "pi_test_qr",
        CustomerDetails = new SessionCustomerDetails { Email = "kupujacy@example.com", Name = "Jan Kowalski" },
        Metadata = new() { [PaymentQrMetadata.Token] = token }
    };

    [Fact]
    public async Task A_guest_paying_a_qr_gets_an_order_that_is_already_handed_over()
    {
        var qr = AddQr();
        _reader.Lines = new() { new PaidLineItem(null, 40, 1, 99.50m, "Majtki") };

        var result = await _fulfillment.FulfillAsync(QrSession());

        Assert.Equal(FulfillmentOutcome.Created, result.Outcome);
        var order = await _db.Orders.SingleAsync();
        Assert.Null(order.UserId);
        Assert.Equal("kupujacy@example.com", order.CustomerEmail);
        Assert.Equal("Jan Kowalski", order.CustomerName);
        Assert.Equal("delivered", order.OrderStatus);                                     // not waiting to be sent
        Assert.Equal(4, (await _db.ProductVariants.SingleAsync()).StockQuantity);
        Assert.Single(await _db.DeveloperEarnings.ToListAsync());                         // commission as on any sale
        Assert.Equal(0m, (await _db.Users.SingleAsync()).TotalSpent);

        await _db.Entry(qr).ReloadAsync();
        Assert.Equal(PaymentQr.Paid, qr.Status);
        Assert.Equal(order.Id, qr.OrderId);
    }

    [Fact]
    public async Task A_wholesale_order_paid_by_link_waits_to_be_sent()
    {
        var qr = AddQr();
        qr.Ships = true;
        qr.DeliveryCost = 30m;
        _db.SaveChanges();
        _reader.Lines = new() { new PaidLineItem(null, 40, 1, 99.50m, "Majtki") };

        await _fulfillment.FulfillAsync(QrSession());

        var order = await _db.Orders.SingleAsync();
        Assert.Equal("processing", order.OrderStatus);
        Assert.Null(order.DeliveredAt);
    }

    [Fact]
    public async Task A_signed_in_qr_buyer_earns_vip_spend_but_keeps_their_cart()
    {
        AddQr();
        _reader.Lines = new() { new PaidLineItem(null, 40, 1, 99.50m, "Majtki") };

        await _fulfillment.FulfillAsync(QrSession(_user.Id));

        Assert.Equal(_user.Id, (await _db.Orders.SingleAsync()).UserId);
        Assert.Equal(99.50m, (await _db.Users.SingleAsync()).TotalSpent);
        Assert.Single(await _db.Carts.ToListAsync());                                     // online cart untouched
    }

    [Fact]
    public async Task A_qr_paid_twice_over_the_webhook_makes_one_order()
    {
        AddQr();
        _reader.Lines = new() { new PaidLineItem(null, 40, 1, 99.50m, "Majtki") };

        await _fulfillment.FulfillAsync(QrSession());
        var second = await _fulfillment.FulfillAsync(QrSession());

        Assert.Equal(FulfillmentOutcome.AlreadyExisted, second.Outcome);
        Assert.Single(await _db.Orders.ToListAsync());
        Assert.Equal(4, (await _db.ProductVariants.SingleAsync()).StockQuantity);
    }

    [Fact]
    public async Task Without_a_known_code_a_session_without_a_user_stays_refused()
    {
        _reader.Lines = new() { new PaidLineItem(null, 40, 1, 99.50m, "Majtki") };

        var result = await _fulfillment.FulfillAsync(QrSession(token: "made-up"));

        Assert.Equal(FulfillmentOutcome.UserNotFound, result.Outcome);
        Assert.Empty(await _db.Orders.ToListAsync());
    }

    private sealed class FakeSessionReader : ICheckoutSessionReader
    {
        public List<PaidLineItem> Lines { get; set; } = new();
        public Task<Session?> GetSessionAsync(string sessionId) => Task.FromResult<Session?>(null);
        public Task<IReadOnlyList<PaidLineItem>> GetLineItemsAsync(string sessionId) =>
            Task.FromResult<IReadOnlyList<PaidLineItem>>(Lines);
        public Task<PaidCharge> GetChargeAsync(string paymentIntentId) => Task.FromResult(new PaidCharge("ch_test_1", 3.69m));
    }
}

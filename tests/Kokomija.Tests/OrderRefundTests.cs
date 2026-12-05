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
using Stripe;

namespace Kokomija.Tests;

/// <summary>
/// One refund rule for the webhook and the admin's Refund button: Stripe's refunded total is cumulative, so the same
/// charge applied twice changes nothing; a partial refund keeps the order, a full one cancels it; the developer
/// commission is taken back in proportion.
/// </summary>
public class OrderRefundTests : IDisposable
{
    private readonly ServiceProvider _services;
    private readonly IServiceScope _scope;
    private readonly ApplicationDbContext _db;
    private readonly OrderRefundService _refunds;

    public OrderRefundTests()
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
        IUnitOfWork unitOfWork = new UnitOfWork(_db, _scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>());

        _db.Orders.Add(new Order
        {
            Id = 1, OrderNumber = "ORD-1", StripePaymentIntentId = "pi_1", TotalAmount = 100m,
            OrderStatus = "processing", PaymentStatus = "paid", CustomerEmail = "anna@example.com"
        });
        _db.DeveloperEarnings.Add(new DeveloperEarnings { OrderId = 1, GrossAmount = 100m, DeveloperCommission = 1.50m });
        _db.SaveChanges();
        _refunds = new OrderRefundService(unitOfWork, NullLogger<OrderRefundService>.Instance, _told);
    }

    private readonly RefundNotices _told = new();

    /// <summary>Notes each "Zwróciliśmy pieniądze" the customer would get.</summary>
    private sealed class RefundNotices : IOrderNotifier
    {
        public List<(string Order, decimal Amount, decimal Total)> Refunded { get; } = new();

        public Task RefundedAsync(Order order, decimal amount, decimal refundedTotal)
        {
            Refunded.Add((order.OrderNumber, amount, refundedTotal));
            return Task.CompletedTask;
        }

        public Task ShippedAsync(Order order, string carrier, string? trackingNumber, string? trackingUrl) => Task.CompletedTask;
        public Task CancelledAsync(Order order) => Task.CompletedTask;
        public Task ReturnReceivedAsync(Order order, IReadOnlyList<string> items, DateTime requestedAtUtc, string? returnsTo) => Task.CompletedTask;
        public Task ReturnUnderWayAsync(Order order, DateTime requestedAtUtc) => Task.CompletedTask;
        public Task ReturnRefundedAsync(Order order, string item, decimal amount, string? message) => Task.CompletedTask;
        public Task ReturnRefusedAsync(Order order, string item, string? message) => Task.CompletedTask;
    }

    [Fact]
    public async Task A_refund_from_stripe_tells_the_customer_once_for_each_new_amount()
    {
        await _refunds.ApplyAsync(Charge(3_000));
        await _refunds.ApplyAsync(Charge(3_000));                // the same refund reported again: no second e-mail
        await _refunds.ApplyAsync(Charge(10_000, full: true));

        Assert.Equal(new[] { ("ORD-1", 30m, 30m), ("ORD-1", 70m, 100m) }, _told.Refunded);
    }

    private static Charge Charge(long refunded, bool full = false) => new()
    {
        Id = "ch_1", PaymentIntentId = "pi_1", Amount = 10_000, AmountRefunded = refunded, Refunded = full
    };

    [Fact]
    public async Task A_partial_refund_keeps_the_order_and_takes_back_its_share_of_commission()
    {
        var result = await _refunds.ApplyAsync(Charge(3_000));

        var order = await _db.Orders.SingleAsync();
        Assert.True(result.Success);
        Assert.False(result.FullyRefunded);
        Assert.Equal(30m, order.RefundedAmount);
        Assert.Equal("processing", order.OrderStatus);
        Assert.Equal("paid", order.PaymentStatus);
        Assert.Equal(0.45m, (await _db.DeveloperEarnings.SingleAsync()).ReversedCommission);
    }

    [Fact]
    public async Task The_same_charge_twice_changes_nothing_and_a_full_refund_cancels()
    {
        await _refunds.ApplyAsync(Charge(3_000));
        await _refunds.ApplyAsync(Charge(3_000));
        Assert.Equal(30m, (await _db.Orders.SingleAsync()).RefundedAmount);

        var result = await _refunds.ApplyAsync(Charge(10_000, full: true));
        var order = await _db.Orders.SingleAsync();
        Assert.True(result.FullyRefunded);
        Assert.Equal(100m, order.RefundedAmount);
        Assert.Equal("cancelled", order.OrderStatus);
        Assert.Equal("refunded", order.PaymentStatus);
        Assert.Equal(1.50m, (await _db.DeveloperEarnings.SingleAsync()).ReversedCommission);
        Assert.Equal(0m, OrderRefundService.Refundable(order));
    }

    [Fact]
    public async Task A_refund_comes_off_the_buyers_lifetime_spend_and_vip_tier_once()
    {
        _db.Users.Add(new ApplicationUser { Id = "u1", UserName = "anna@example.com", Email = "anna@example.com", TotalSpent = 100m, VipTier = "Bronze" });
        (await _db.Orders.SingleAsync()).UserId = "u1";
        await _db.SaveChangesAsync();

        await _refunds.ApplyAsync(Charge(3_000));
        await _refunds.ApplyAsync(Charge(3_000));   // the same refund reported again
        var anna = await _db.Users.SingleAsync(u => u.Id == "u1");
        Assert.Equal(70m, anna.TotalSpent);
        Assert.Equal("Bronze", anna.VipTier);

        await _refunds.ApplyAsync(Charge(10_000, full: true));
        anna = await _db.Users.SingleAsync(u => u.Id == "u1");
        Assert.Equal(0m, anna.TotalSpent);
        Assert.Equal(VipTiers.ForTotalSpent(0m), anna.VipTier);
    }

    public void Dispose()
    {
        _scope.Dispose();
        _services.Dispose();
    }
}

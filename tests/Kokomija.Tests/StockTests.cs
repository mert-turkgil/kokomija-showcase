using System.Security.Claims;
using Kokomija.Data;
using Kokomija.Entity;
using Kokomija.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace Kokomija.Tests;

/// <summary>Low stock (LowStockRules) and the stock history every save writes (StockHistoryInterceptor).</summary>
public sealed class StockTests : IDisposable
{
    private readonly HttpContextAccessor _http = new();
    private readonly ApplicationDbContext _db;

    public StockTests()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .AddInterceptors(new StockHistoryInterceptor(_http))
            .Options;
        _db = new ApplicationDbContext(options);
        _db.Products.Add(new Product { Id = 1, Name = "Figi", Slug = "figi", Price = 10m, IsActive = true });
        _db.ProductVariants.Add(new ProductVariant { Id = 11, ProductId = 1, StockQuantity = 20, IsActive = true, SKU = "F-M" });
        _db.SaveChanges();
        _db.ChangeTracker.Clear();
    }

    public void Dispose() => _db.Dispose();

    [Fact]
    public void Only_something_new_on_the_list_sends_an_email()
    {
        Assert.True(LowStockRules.Warn(new[] { 1, 2 }, new HashSet<int>()));
        Assert.False(LowStockRules.Warn(new[] { 1, 2 }, new HashSet<int> { 1, 2, 3 }));   // the same list, or a shorter one
        Assert.True(LowStockRules.Warn(new[] { 1, 4 }, new HashSet<int> { 1, 2 }));
        Assert.False(LowStockRules.Warn(Array.Empty<int>(), new HashSet<int> { 1 }));
    }

    [Fact]
    public void The_told_list_is_kept_as_plain_text()
    {
        Assert.Equal("2,5,9", LowStockRules.Format(new[] { 9, 2, 5, 2 }));
        Assert.Equal(new HashSet<int> { 2, 5, 9 }, LowStockRules.Parse("2, 5,9,,x"));
        Assert.Empty(LowStockRules.Parse(null));
    }

    private StockChange Only() => Assert.Single(_db.Set<StockChange>().AsNoTracking().ToList());

    [Fact]
    public void An_order_in_the_same_save_is_the_reason()
    {
        var variant = _db.ProductVariants.Single();
        variant.StockQuantity -= 2;
        _db.Orders.Add(new Order { OrderNumber = "ORD-9", CustomerEmail = "a@b.pl", OrderStatus = "processing", PaymentStatus = "paid" });
        _db.SaveChanges();

        var change = Only();
        Assert.Equal((11, 1, 20, 18), (change.ProductVariantId, change.ProductId, change.OldQuantity, change.NewQuantity));
        Assert.Equal((StockSources.Order, "ORD-9"), (change.Source, change.Reference));
    }

    [Fact]
    public void A_cancelled_order_gives_the_stock_back_with_its_number()
    {
        _db.Orders.Add(new Order { Id = 5, OrderNumber = "ORD-5", CustomerEmail = "a@b.pl", OrderStatus = "processing", PaymentStatus = "paid" });
        _db.SaveChanges();
        _db.Set<StockChange>().RemoveRange(_db.Set<StockChange>());
        _db.SaveChanges();

        _db.Orders.Single().OrderStatus = "cancelled";
        _db.ProductVariants.Single().StockQuantity += 3;
        _db.SaveChanges();

        Assert.Equal((StockSources.Cancel, "ORD-5", 23), (Only().Source, Only().Reference, Only().NewQuantity));
    }

    [Fact]
    public void A_change_in_the_panel_names_who_made_it()
    {
        _http.HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Email, "ola@kokomija.com"), new Claim(ClaimTypes.Name, "ola") }, "test"))
        };
        _db.ProductVariants.Single().StockQuantity = 7;
        _db.SaveChanges();

        Assert.Equal((StockSources.Panel, "ola@kokomija.com", 7), (Only().Source, Only().Reference, Only().NewQuantity));
    }

    [Fact]
    public void A_save_that_leaves_stock_alone_writes_nothing()
    {
        var variant = _db.ProductVariants.Single();
        variant.SKU = "F-M2";
        variant.StockQuantity = 20;   // the same number
        _db.SaveChanges();
        Assert.Empty(_db.Set<StockChange>().ToList());
    }
}

using System.Reflection;
using Kokomija.Data;
using Kokomija.Data.Concrete;
using Kokomija.Entity;
using Kokomija.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Kokomija.Tests;

/// <summary>"Nowe zamówienie do spakowania": the shop hears of every paid order it has to pack (OrderConfirmationSender).</summary>
public sealed class ShopOrderNoticeTests : IDisposable
{
    private readonly ServiceProvider _services;
    private readonly IServiceScope _scope;
    private readonly ApplicationDbContext _db;
    private readonly UnitOfWork _unitOfWork;

    public ShopOrderNoticeTests()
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
        _unitOfWork = new UnitOfWork(_db, _scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>());
    }

    public void Dispose()
    {
        _scope.Dispose();
        _services.Dispose();
    }

    public record Mail(string To, string Subject, string Body, string? ReplyTo, string? Kind);

    /// <summary>The mail service: the real templates from the repository, and every message noted.</summary>
    public class Mailbox : DispatchProxy
    {
        public List<Mail> Sent { get; } = new();

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method!.Name)
            {
                case nameof(IEmailService.LoadEmailTemplate):
                    var dir = AppContext.BaseDirectory;
                    while (dir != null && !Directory.Exists(Path.Combine(dir, "src", "Kokomija.WebUI", "Views", "EmailTemplates")))
                        dir = Path.GetDirectoryName(dir);
                    return Task.FromResult(File.ReadAllText(Path.Combine(dir!, "src", "Kokomija.WebUI", "Views", "EmailTemplates", args![0] + ".html")));
                case nameof(IEmailService.SendEmailAsync) when args!.Length == 6:
                    Sent.Add(new Mail((string)args[0]!, (string)args[1]!, (string)args[2]!, (string?)args[3], (string?)args[4]));
                    return Task.CompletedTask;
                case nameof(IEmailService.SendOrderConfirmationAsync):
                    return Task.FromResult(true);
                default:
                    throw new NotSupportedException(method.Name);
            }
        }
    }

    private (OrderConfirmationSender Sender, Mailbox Box) Sender()
    {
        var email = DispatchProxy.Create<IEmailService, Mailbox>();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AppSettings:BaseUrl"] = "https://kokomija.test",
            ["Email:AdminEmail"] = "sklep@kokomija.test",
        }).Build();
        return (new OrderConfirmationSender(email, _unitOfWork, config, NullLogger<OrderConfirmationSender>.Instance), (Mailbox)(object)email);
    }

    private Order Order(string status)
    {
        var order = new Order
        {
            Id = 7, OrderNumber = "ORD-7", OrderStatus = status, PaymentStatus = "paid", TotalAmount = 59.70m,
            CustomerEmail = "anna@example.com", CustomerName = "Anna Nowak", ShippingMethod = "InPost Paczkomat",
            ShippingAddress = "ul. Polna 1", ShippingPostalCode = "00-001", ShippingCity = "Warszawa", CreatedAt = new DateTime(2026, 12, 4, 10, 0, 0, DateTimeKind.Utc)
        };
        _db.Orders.Add(order);
        _db.OrderItems.Add(new OrderItem { OrderId = 7, ProductName = "Majtki <bawełniane>", Quantity = 2, Size = "M", Color = "Czarny", TotalPrice = 59.70m });
        _db.SaveChanges();
        return order;
    }

    [Fact]
    public async Task A_paid_order_tells_the_shop_what_to_pack_and_a_reply_reaches_the_customer()
    {
        var (sender, box) = Sender();
        await sender.SendAsync(Order("processing"), "pl");

        var mail = Assert.Single(box.Sent);
        Assert.Equal("sklep@kokomija.test", mail.To);
        Assert.Equal("anna@example.com", mail.ReplyTo);
        Assert.Equal(EmailKinds.ShopOrder, mail.Kind);
        Assert.StartsWith("Nowe zamówienie ORD-7: 59,70", mail.Subject);
        Assert.Contains("Majtki &lt;bawełniane&gt;", mail.Body);       // the customer's words are encoded
        Assert.Contains("×2", mail.Body);
        Assert.Contains("InPost Paczkomat", mail.Body);
        Assert.Contains("https://kokomija.test/AdminOrders/Details/7", mail.Body);
        Assert.DoesNotContain("{{", mail.Body);
    }

    [Fact]
    public async Task A_sale_handed_over_at_the_stall_needs_no_word()
    {
        var (sender, box) = Sender();
        await sender.SendAsync(Order("delivered"), "pl");
        Assert.Empty(box.Sent);
    }
}

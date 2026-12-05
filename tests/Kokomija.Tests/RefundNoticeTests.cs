using System.Reflection;
using Kokomija.Entity;
using Kokomija.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Kokomija.Tests;

/// <summary>"Zwróciliśmy pieniądze" (OrderNotifier.RefundedAsync), rendered from the real template the site sends.</summary>
public class RefundNoticeTests
{
    /// <summary>Reads Views/EmailTemplates from the repository, as the site reads it from its content root.</summary>
    public class RealTemplates : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            var dir = AppContext.BaseDirectory;
            while (dir != null && !Directory.Exists(Path.Combine(dir, "src", "Kokomija.WebUI", "Views", "EmailTemplates")))
                dir = Path.GetDirectoryName(dir);
            var language = (string)args![1]! == "en" ? "EN" : "PL";
            return Task.FromResult(File.ReadAllText(Path.Combine(dir!, "src", "Kokomija.WebUI", "Views", "EmailTemplates", $"{args[0]}_{language}.html")));
        }
    }

    [Fact]
    public async Task The_notice_names_the_amount_then_the_total_so_far_and_never_says_cancelled()
    {
        var email = DispatchProxy.Create<IEmailService, WardrobeTests.FakeEmail>();
        var templates = DispatchProxy.Create<IEmailTemplateService, RealTemplates>();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["AppSettings:BaseUrl"] = "https://kokomija.test" }).Build();
        // A guest order: no account to read the language from, so Polish
        var notifier = new OrderNotifier(email, templates, null!, config, NullLogger<OrderNotifier>.Instance);
        var order = new Order { Id = 7, OrderNumber = "ORD-7", CustomerEmail = "anna@example.com" };

        await notifier.RefundedAsync(order, 30m, 30m);
        await notifier.RefundedAsync(order, 70m, 100m);

        var sent = ((WardrobeTests.FakeEmail)(object)email).Sent;
        Assert.Equal(2, sent.Count);
        Assert.Equal("anna@example.com", sent[0].To);
        Assert.Equal("Zwróciliśmy pieniądze: ORD-7", sent[0].Subject);
        Assert.Equal(EmailKinds.OrderNotice, sent[0].Kind);
        Assert.Contains("30,00", sent[0].Body);
        Assert.DoesNotContain("Razem zwrócono", sent[0].Body);
        Assert.Contains("Razem zwrócono za to zamówienie: <strong>100,00", sent[1].Body);
        Assert.Contains("https://kokomija.test/Account/OrderDetails/7", sent[1].Body);
        Assert.DoesNotContain("{{", sent[1].Body);
        Assert.DoesNotContain("anulow", sent[1].Body, StringComparison.OrdinalIgnoreCase);
    }
}

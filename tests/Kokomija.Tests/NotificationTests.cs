using System.Globalization;
using Kokomija.Data;
using Kokomija.Data.Abstract;
using Kokomija.Data.Concrete;
using Kokomija.Entity;
using Kokomija.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Kokomija.Tests;

public class NotificationTests : IDisposable
{
    private static readonly DateTime Now = DateTime.UtcNow;

    private readonly ServiceProvider _services;
    private readonly IServiceScope _scope;
    private readonly ApplicationDbContext _db;
    private readonly IUnitOfWork _unitOfWork;
    private readonly FakeEmail _email = new();

    public NotificationTests()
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
        _unitOfWork = new UnitOfWork(_db, _scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>());
    }

    public void Dispose()
    {
        _scope.Dispose();
        _services.Dispose();
    }

    private static ShopLinks Links() => new(new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["AppSettings:BaseUrl"] = "https://kokomija.test" }).Build());

    private static AlertLinks AlertLinks() => new(DataProtectionProvider.Create("Kokomija.Tests"));

    private WishlistAlertService Alerts() => new(_unitOfWork, new PublicCouponService(_unitOfWork), _email, new FakeTemplates(),
        new FakeWords(), Links(), AlertLinks(), NullLogger<WishlistAlertService>.Instance, new PromotionReader(_unitOfWork));

    // ---------- Rules ----------

    [Theory]
    [InlineData(50, 40, true)]
    [InlineData(50, 49.99, true)]
    [InlineData(50, 50, false)]
    [InlineData(50, 55, false)]
    public void Cheaper_means_below_the_price_the_customer_was_told(decimal told, decimal now, bool expected)
    {
        Assert.Equal(expected, WishlistAlertRules.IsDrop(told, now));
        Assert.False(WishlistAlertRules.IsDrop(null, now));   // nothing to compare with yet
    }

    [Fact]
    public void The_told_price_only_goes_down_so_up_and_back_down_is_not_news()
    {
        var told = WishlistAlertRules.Told(40m, 45m);       // the price went up: still 40
        Assert.Equal(40m, told);
        Assert.False(WishlistAlertRules.IsDrop(told, 40m)); // back to 40: not cheaper than told
        Assert.True(WishlistAlertRules.IsDrop(told, 39m));
    }

    [Fact]
    public void A_coupon_is_news_only_when_it_came_after_the_customer_started_watching()
    {
        var since = Now.AddDays(-3);
        Coupon Coupon(DateTime created, string type = "general", DateTime? validFrom = null) =>
            new() { Code = "X", CouponType = type, CreatedAt = created, ValidFrom = validFrom };

        Assert.True(WishlistAlertRules.IsNews(Coupon(Now.AddDays(-1)), since, Now));
        Assert.False(WishlistAlertRules.IsNews(Coupon(Now.AddDays(-5)), since, Now));                         // already there
        Assert.True(WishlistAlertRules.IsNews(Coupon(Now.AddDays(-5), validFrom: Now.AddHours(-1)), since, Now)); // usable only now
        Assert.False(WishlistAlertRules.IsNews(Coupon(Now.AddDays(-1), validFrom: Now.AddDays(2)), since, Now)); // not usable yet
        Assert.False(WishlistAlertRules.IsNews(Coupon(Now.AddDays(-1), "new_user"), since, Now));             // not for everyone
        Assert.Equal(Now.AddDays(-1), WishlistAlertRules.WatchingSince(Now.AddDays(-9), Now.AddDays(-1)));
    }

    [Fact]
    public void At_most_one_alert_a_day()
    {
        Assert.True(WishlistAlertRules.MayMail(null, Now));
        Assert.False(WishlistAlertRules.MayMail(Now.AddHours(-23), Now));
        Assert.True(WishlistAlertRules.MayMail(Now.AddHours(-24), Now));
    }

    // ---------- Words ----------

    [Theory]
    [InlineData(29.85, "pl", "29,85 zł")]
    [InlineData(100, "pl", "100 zł")]
    [InlineData(29.85, "en", "PLN 29.85")]
    public void Money_is_written_the_way_the_shop_writes_it(decimal amount, string language, string expected)
    {
        Assert.Equal(expected, NoticeMail.Money(amount, language));
    }

    [Fact]
    public void A_coupon_is_one_line_with_its_conditions()
    {
        var coupon = new Coupon { Code = "BF20", DiscountType = "percentage", DiscountValue = 20, MinimumOrderAmount = 100, ValidUntil = new DateTime(2026, 11, 30) };
        var words = new FakeWords();

        Assert.Equal("−20% z kodem BF20, przy zamówieniu od 100 zł, do 30 listopada 2026",
            NoticeMail.CouponLine(coupon, "pl", key => words.GetStringIn(key, CultureInfo.GetCultureInfo("pl-PL"))!));
    }

    [Fact]
    public void Everything_shown_in_an_e_mail_is_encoded()
    {
        var html = new NoticeMail
        {
            Title = "<script>x</script>",
            Intro = "A & B",
            Items = new[] { new NoticeItem("<b>Bawełna</b>", "https://kokomija.test/p?a=1&b=2", new[] { "\"cytat\"" }) },
            Reason = "r"
        }.Render("{{TITLE}}|{{INTRO}}|{{BLOCKS}}", "https://kokomija.test");

        Assert.DoesNotContain("<script>", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.Contains("A &amp; B", html);
        Assert.Contains("&lt;b&gt;Bawełna&lt;/b&gt;", html);
        Assert.Contains("a=1&amp;b=2", html);
    }

    [Fact]
    public void The_way_out_of_alerts_names_the_account_and_cant_be_forged()
    {
        var links = AlertLinks();
        var token = links.Token("user-1");

        Assert.Equal("user-1", links.UserIdFrom(token));
        Assert.DoesNotContain("user-1", token);
        Assert.Null(links.UserIdFrom(token[..^4] + "AAAA"));
        Assert.Null(links.UserIdFrom("not-a-token"));
        Assert.Null(links.UserIdFrom(null));
    }

    // ---------- Wishlist alerts, end to end ----------

    private (ApplicationUser User, Product Product, Wishlist Item) Seed(bool alertsOn = true, decimal? told = 50m, decimal price = 40m)
    {
        var user = new ApplicationUser
        {
            Id = "u1", UserName = "anna@example.com", Email = "anna@example.com", EmailConfirmed = true,
            WishlistAlerts = alertsOn, WishlistAlertsChangedAt = Now.AddDays(-10)
        };
        var product = new Product { Id = 1, Name = "Majtki bawełniane", Slug = "majtki", Price = price, IsActive = true, CategoryId = 7 };
        product.Variants.Add(new ProductVariant { Id = 1, ProductId = 1, IsActive = true, StockQuantity = 5 });
        var item = new Wishlist { Id = 1, UserId = "u1", ProductId = 1, AddedAt = Now.AddDays(-5), NotifiedPrice = told };
        _db.Users.Add(user);
        _db.Products.Add(product);
        _db.Wishlists.Add(item);
        _db.SaveChanges();
        return (user, product, item);
    }

    private void Coupon(string code, DateTime created, int? categoryId = null) =>
        _db.Coupons.Add(new Coupon
        {
            Code = code, CouponType = "general", DiscountType = "percentage", DiscountValue = 20, IsActive = true,
            StripePromotionCodeId = "promo_" + code, CreatedAt = created, CategoryId = categoryId
        });

    [Fact]
    public async Task A_running_promotion_is_a_cheaper_price()
    {
        Seed(told: 50m, price: 50m);
        _db.Promotions.Add(new Promotion
        {
            Name = "Zima", Percent = 20, Scope = PromotionScope.Category, CategoryId = 7,
            StartsAt = DateTime.UtcNow.AddHours(-1), EndsAt = DateTime.UtcNow.AddDays(3)
        });
        _db.Categories.Add(new Category { Id = 7, Name = "Majtki", Slug = "majtki" });
        _db.SaveChanges();

        Assert.Equal(1, await Alerts().RunAsync());
        _db.ChangeTracker.Clear();
        Assert.Equal(40m, _db.Wishlists.Single().NotifiedPrice);
        Assert.Equal(40m, _db.Set<WishlistNotification>().Single().NewPrice);
    }

    [Fact]
    public async Task A_cheaper_price_and_a_new_coupon_go_out_in_one_e_mail_once()
    {
        Seed();
        Coupon("BF20", Now.AddDays(-1));
        Coupon("OLD10", Now.AddDays(-30));           // was there before the customer started watching
        _db.SaveChanges();

        Assert.Equal(1, await Alerts().RunAsync());
        var mail = Assert.Single(_email.Sent);
        Assert.Equal("anna@example.com", mail.To);
        Assert.Equal(EmailKinds.WishlistAlert, mail.Kind);
        Assert.Contains("BF20", mail.Body);
        Assert.DoesNotContain("OLD10", mail.Body);
        Assert.Contains("/Wishlist/AlertsOneClick?token=", mail.OneClick);

        _db.ChangeTracker.Clear();
        Assert.Equal(40m, _db.Wishlists.Single().NotifiedPrice);
        Assert.Equal(new[] { "BF20", null }, _db.WishlistNotifications.OrderBy(n => n.CouponCode == null).Select(n => n.CouponCode).ToArray());

        // Nothing new, and a day hasn't passed: no second e-mail
        Assert.Equal(0, await Alerts().RunAsync());
        Assert.Single(_email.Sent);
    }

    [Fact]
    public async Task No_alerts_without_the_customers_word()
    {
        Seed(alertsOn: false);
        Coupon("BF20", Now.AddDays(-1));
        _db.SaveChanges();

        Assert.Equal(0, await Alerts().RunAsync());
        Assert.Empty(_email.Sent);
    }

    [Fact]
    public async Task The_first_look_only_notes_the_price()
    {
        Seed(told: null, price: 40m);

        Assert.Equal(0, await Alerts().RunAsync());
        Assert.Empty(_email.Sent);
        _db.ChangeTracker.Clear();
        Assert.Equal(40m, _db.Wishlists.Single().NotifiedPrice);
    }

    [Fact]
    public async Task A_product_nobody_can_buy_is_never_announced()
    {
        var (_, product, _) = Seed();
        product.Variants.Single().StockQuantity = 0;
        _db.SaveChanges();

        Assert.Equal(0, await Alerts().RunAsync());
        Assert.Empty(_email.Sent);
    }

    [Fact]
    public async Task A_failed_send_is_not_recorded_so_the_next_run_tries_again()
    {
        Seed();
        _email.Fail = true;

        Assert.Equal(0, await Alerts().RunAsync());
        _db.ChangeTracker.Clear();
        Assert.Empty(_db.WishlistNotifications);
        Assert.Equal(50m, _db.Wishlists.Single().NotifiedPrice);

        _email.Fail = false;
        Assert.Equal(1, await Alerts().RunAsync());
    }

    // ---------- Newsletter ----------

    [Fact]
    public async Task An_announcement_reaches_confirmed_subscribers_of_its_topic_once_each_and_carries_on_after_a_stop()
    {
        _db.NewsletterSubscriptions.AddRange(
            new NewsletterSubscription { Id = 1, Email = "a@example.com", IsActive = true, ConfirmedAt = Now, ReceiveDiscountNotifications = true, UnsubscribeToken = "t1" },
            new NewsletterSubscription { Id = 2, Email = "b@example.com", IsActive = true, ConfirmedAt = null, ReceiveDiscountNotifications = true },      // never confirmed
            new NewsletterSubscription { Id = 3, Email = "c@example.com", IsActive = true, ConfirmedAt = Now, ReceiveDiscountNotifications = false },     // topic off
            new NewsletterSubscription { Id = 4, Email = "d@example.com", IsActive = false, ConfirmedAt = Now, ReceiveDiscountNotifications = true },     // left
            new NewsletterSubscription { Id = 5, Email = "e@example.com", IsActive = true, ConfirmedAt = Now, ReceiveDiscountNotifications = true, Language = "en" });
        _db.NewsletterIssues.Add(new NewsletterIssue
        {
            Id = 1, Kind = NewsletterKind.Coupon, Topic = NewsletterTopic.Discounts, Status = NewsletterIssueStatus.Sending, QueuedAt = Now,
            TitlePl = "Black Friday", TitleEn = "Black Friday EN", TextPl = "−20%", TextEn = "20% off", LinkPl = "/pl/produkty", LinkEn = "/en/products"
        });
        _db.SaveChanges();
        var newsletter = new NewsletterService(_unitOfWork, _email, new FakeTemplates(), new FakeWords(), Links(), NullLogger<NewsletterService>.Instance);

        Assert.Equal(2, (await newsletter.AudienceAsync()).Discounts);

        Assert.Equal(1, await newsletter.SendNextAsync(1));   // one at a time, as after a restart
        Assert.Equal(1, await newsletter.SendNextAsync(10));
        Assert.Equal(0, await newsletter.SendNextAsync(10));  // nobody left: finished

        Assert.Equal(new[] { "a@example.com", "e@example.com" }, _email.Sent.Select(m => m.To).ToArray());
        Assert.Equal(new[] { "Black Friday", "Black Friday EN" }, _email.Sent.Select(m => m.Subject).ToArray());
        Assert.All(_email.Sent, m => Assert.Contains("/Newsletter/OneClick?token=", m.OneClick));
        _db.ChangeTracker.Clear();
        var issue = _db.NewsletterIssues.Single();
        Assert.Equal(NewsletterIssueStatus.Sent, issue.Status);
        Assert.Equal(2, issue.Sent);
        Assert.Equal(5, issue.CursorId);
    }

    // ---------- Stand-ins ----------

    private sealed record Mail(string To, string Subject, string Body, string? Kind, string? OneClick);

    private sealed class FakeEmail : IEmailService
    {
        public List<Mail> Sent { get; } = new();
        public bool Fail { get; set; }

        public Task SendMarketingAsync(string to, string subject, string body, string kind, string oneClickUrl)
        {
            if (Fail) throw new InvalidOperationException("The mail server is away");
            Sent.Add(new Mail(to, subject, body, kind, oneClickUrl));
            return Task.CompletedTask;
        }

        public Task SendEmailAsync(string to, string subject, string body, bool isHtml = true) => Task.CompletedTask;
        public Task SendEmailAsync(string to, string subject, string body, string? replyTo, bool isHtml = true) => Task.CompletedTask;
        public Task SendEmailAsync(string to, string subject, string body, SmtpProviderType provider, bool isHtml = true) => Task.CompletedTask;
        public Task SendEmailAsync(string to, string subject, string body, string? replyTo, string kind, bool isHtml = true) => Task.CompletedTask;
        public Task<EmailResend> ResendAsync(int logId) => Task.FromResult(EmailResend.Missing);
        public Task<bool> SendOrderConfirmationAsync(string to, OrderEmailData orderData) => Task.FromResult(true);
        public Task<bool> SendOrderConfirmationAsync(string to, OrderEmailData orderData, string languageCode) => Task.FromResult(true);
        public Task<string> LoadEmailTemplate(string templateName) => Task.FromResult(string.Empty);
        public Task SendNewReturnRequestNotificationToAdminsAsync(int returnRequestId) => Task.CompletedTask;
        public Task<bool> SendDeveloperNoticeAsync(string subject, NoticeMail mail) => Task.FromResult(true);
        public Task SendDeveloperAlertAsync(string subject, string message) => Task.CompletedTask;
        public Task SendPasswordResetAsync(string email, string resetUrl) => Task.CompletedTask;
        public Task SendStaffSignInCodeAsync(string email, string code, string languageCode) => Task.CompletedTask;
        public Task SendPasswordResetAsync(string email, string resetUrl, string languageCode) => Task.CompletedTask;
        public Task SendEmailVerificationAsync(string email, string verificationUrl, string languageCode) => Task.CompletedTask;
        public Task SendPayoutFailureNotificationAsync(string payoutId, string errorMessage) => Task.CompletedTask;
        public Task SendPayoutSuccessNotificationAsync(string payoutId, decimal amount) => Task.CompletedTask;
        public Task SendNewsletterConfirmationAsync(string email, string confirmationUrl, string? language = null) => Task.CompletedTask;
        public Task SendNewsletterWelcomeAsync(string email, string unsubscribeToken, string? language = null) => Task.CompletedTask;
    }

    // The real Polish words for the keys a test reads; any other key comes back as itself
    private sealed class FakeWords : ILocalizationService
    {
        private static readonly Dictionary<string, string> Polish = new()
        {
            ["Notice_CouponOff"] = "−{0} z kodem {1}",
            ["Notice_CouponMin"] = "przy zamówieniu od {0}",
            ["Notice_CouponUntil"] = "do {0}",
            ["Notice_PriceNow"] = "Teraz {0} (wcześniej {1})"
        };

        public string? GetStringIn(string key, CultureInfo culture) => Polish.TryGetValue(key, out var value) ? value : key;
        public string GetString(string key) => GetStringIn(key, CultureInfo.InvariantCulture)!;
        public string GetString(string key, string resourceName) => GetString(key);
        public LocalizedString GetKey(string key) => new(key, GetString(key));
        public LocalizedString GetKey(string key, string resourceName) => GetKey(key);
        public void InvalidateCache() { }
        public string this[string key] => GetString(key);
    }

    private sealed class FakeTemplates : IEmailTemplateService
    {
        public Task<string> GetLocalizedTemplateAsync(string templateName, string languageCode) => Task.FromResult("{{TITLE}}|{{INTRO}}|{{BLOCKS}}|{{REASON}}");
        public Task<string> GetUserLanguageAsync(string? userId) => Task.FromResult("pl");
        public Task<string> GetUserLanguageByEmailAsync(string email) => Task.FromResult("pl");
        public string ReplaceVariables(string template, Dictionary<string, string> variables) => template;
        public string GetLocalizedSubject(string subjectKey, string languageCode, params object[] parameters) => subjectKey;
    }
}

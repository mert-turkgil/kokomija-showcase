using System.Reflection;
using Kokomija.Data;
using Kokomija.Data.Abstract;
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

/// <summary>
/// Test to live: the products, rates, coupons and customers the team adds in test mode must reach the live Stripe account by
/// themselves. Ids from one account are forgotten when the keys open another; history keeps its ids. No test talks to Stripe.
/// </summary>
public class StripeSwitchTests : IDisposable
{
    private const string TestAccount = "acct_test1";
    private const string LiveAccount = "acct_live1";

    private readonly ServiceProvider _services;
    private readonly IServiceScope _scope;
    private readonly ApplicationDbContext _db;
    private readonly IUnitOfWork _unitOfWork;
    private readonly FakeStripe _stripe = new();

    public StripeSwitchTests()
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

        // What the team made in test mode: two products at the same price, a variant, a rate, a coupon and a customer
        _db.Products.Add(new Product { Id = 1, Name = "Bokserki", Price = 49.99m, IsActive = true, StripeProductId = "prod_t1", StripePriceId = "price_t1", BusinessPrice = 40m, BusinessStripePriceId = "price_tb1" });
        _db.Products.Add(new Product { Id = 2, Name = "Skarpety", Price = 49.99m, IsActive = true, StripeProductId = "prod_t2", StripePriceId = "price_t2" });
        _db.Products.Add(new Product { Id = 3, Name = "Nowy", Price = 19m, IsActive = true });
        _db.ProductVariants.Add(new ProductVariant { Id = 10, ProductId = 1, SKU = "KK-1-M", Price = 49.99m, StockQuantity = 5, StripePriceId = "price_t1" });
        _db.ShippingRates.Add(new ShippingRate { Id = 20, Name = "Kurier", BasePrice = 15m, IsActive = true, StripeShippingRateId = "shr_t1" });
        _db.Coupons.Add(new Coupon { Id = 30, Code = "WIOSNA", IsActive = true, StripeCouponId = "co_t1", StripePromotionCodeId = "promo_t1" });
        _db.Users.Add(new ApplicationUser { Id = "u1", UserName = "anna@example.com", Email = "anna@example.com", StripeCustomerId = "cus_t1" });
        _db.Orders.Add(new Order { Id = 40, OrderNumber = "ORD-40", StripePaymentIntentId = "pi_t1", CustomerEmail = "anna@example.com", OrderStatus = "delivered", PaymentStatus = "paid" });
        _db.SaveChanges();

        foreach (var id in new[] { "prod_t1", "prod_t2", "shr_t1", "co_t1" }) _stripe.Known[id] = true;
    }

    public void Dispose()
    {
        _scope.Dispose();
        _services.Dispose();
    }

    private StripeAccountSwitch Switch() => new(_unitOfWork, _stripe, NullLogger<StripeAccountSwitch>.Instance);

    private void Mark(string account, bool live)
    {
        _db.SiteSettings.Add(new SiteSetting { Key = StripeAccountSwitch.MarkKey, Value = new StripeAccountMark(account, live).Value, Category = "Stripe" });
        _db.SaveChanges();
    }

    private string? SavedMark() => _db.SiteSettings.AsNoTracking().FirstOrDefault(s => s.Key == StripeAccountSwitch.MarkKey)?.Value;

    private bool AllForgotten()
    {
        var products = _db.Products.AsNoTracking().ToList();
        return products.All(p => p.StripeProductId == "" && p.StripePriceId == "" && p.BusinessStripePriceId == null)
            && _db.ProductVariants.AsNoTracking().All(v => v.StripePriceId == "")
            && _db.ShippingRates.AsNoTracking().All(r => r.StripeShippingRateId == null)
            && _db.Coupons.AsNoTracking().All(c => c.StripeCouponId == null && c.StripePromotionCodeId == null)
            && _db.Users.AsNoTracking().All(u => u.StripeCustomerId == null);
    }

    private bool NothingForgotten() =>
        _db.Products.AsNoTracking().First(p => p.Id == 1).StripeProductId == "prod_t1"
        && _db.ShippingRates.AsNoTracking().First().StripeShippingRateId == "shr_t1"
        && _db.Coupons.AsNoTracking().First().StripePromotionCodeId == "promo_t1"
        && _db.Users.AsNoTracking().First().StripeCustomerId == "cus_t1";

    [Theory]
    [InlineData("sk_live_abc", true)]
    [InlineData("rk_live_abc", true)]
    [InlineData("sk_test_abc", false)]
    [InlineData("rk_test_abc", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_live_key_is_told_by_its_start(string? key, bool live) => Assert.Equal(live, StripeAccountMark.IsLiveKey(key));

    [Theory]
    [InlineData("acct_1|live", "acct_1", true)]
    [InlineData("acct_1|test", "acct_1", false)]
    public void A_saved_mark_reads_back(string value, string account, bool live) =>
        Assert.Equal(new StripeAccountMark(account, live), StripeAccountMark.Parse(value));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("acct_1")]
    [InlineData("acct_1|sandbox")]
    [InlineData("|live")]
    public void A_broken_mark_reads_as_none(string? value) => Assert.Null(StripeAccountMark.Parse(value));

    [Fact]
    public async Task The_first_check_with_known_ids_only_writes_the_mark()
    {
        _stripe.Account = new StripeAccountMark(TestAccount, false);

        Assert.Equal(StripeAccountCheck.First, await Switch().CheckAsync());
        Assert.Equal("acct_test1|test", SavedMark());
        Assert.True(NothingForgotten());
    }

    [Fact]
    public async Task The_first_check_after_the_keys_already_moved_to_live_forgets_the_test_ids()
    {
        // The deploy that brings this check also switched the keys: Stripe doesn't know the saved product
        _stripe.Account = new StripeAccountMark(LiveAccount, true);
        _stripe.Known["prod_t1"] = false;

        Assert.Equal(StripeAccountCheck.Switched, await Switch().CheckAsync());
        Assert.Equal("acct_live1|live", SavedMark());
        Assert.True(AllForgotten());
    }

    [Fact]
    public async Task The_same_account_changes_nothing()
    {
        Mark(TestAccount, false);
        _stripe.Account = new StripeAccountMark(TestAccount, false);

        Assert.Equal(StripeAccountCheck.Same, await Switch().CheckAsync());
        Assert.True(NothingForgotten());
        Assert.Empty(_stripe.Asked);
    }

    [Fact]
    public async Task Test_to_live_forgets_every_saved_stripe_id()
    {
        Mark(TestAccount, false);
        _stripe.Account = new StripeAccountMark(LiveAccount, true);

        Assert.Equal(StripeAccountCheck.Switched, await Switch().CheckAsync());
        Assert.Equal("acct_live1|live", SavedMark());
        Assert.True(AllForgotten());
    }

    [Fact]
    public async Task History_keeps_its_stripe_ids()
    {
        Mark(TestAccount, false);
        _stripe.Account = new StripeAccountMark(LiveAccount, true);

        await Switch().CheckAsync();

        Assert.Equal("pi_t1", _db.Orders.AsNoTracking().Single().StripePaymentIntentId);
    }

    [Fact]
    public async Task Another_account_in_the_same_mode_is_a_switch_too()
    {
        Mark("acct_old", false);
        _stripe.Account = new StripeAccountMark(TestAccount, false);

        Assert.Equal(StripeAccountCheck.Switched, await Switch().CheckAsync());
        Assert.True(AllForgotten());
    }

    [Fact]
    public async Task Stripe_not_answering_changes_nothing_and_asks_again_next_time()
    {
        _stripe.Account = null;

        Assert.Equal(StripeAccountCheck.Unreachable, await Switch().CheckAsync());
        Assert.Null(SavedMark());
        Assert.True(NothingForgotten());
    }

    [Fact]
    public async Task The_first_check_without_an_answer_about_the_ids_writes_no_mark()
    {
        _stripe.Account = new StripeAccountMark(LiveAccount, true);
        _stripe.Known.Clear();   // every question about an id goes unanswered

        Assert.Equal(StripeAccountCheck.Unreachable, await Switch().CheckAsync());
        Assert.Null(SavedMark());
        Assert.True(NothingForgotten());
    }

    // ---------- The sync ----------

    private readonly FakeSeeder _seeder = new();
    private readonly FakeRates _rates = new();
    private readonly FakeCoupons _coupons = new();

    private StripeSync Sync(string key = "sk_test_1") => new(_unitOfWork, Switch(), _seeder, _rates, _coupons, FakeStripeService.Create(),
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Stripe:SecretKey"] = key }).Build(),
        NullLogger<StripeSync>.Instance);

    [Fact]
    public async Task A_start_on_the_same_account_brings_only_what_is_missing()
    {
        Mark(TestAccount, false);
        _stripe.Account = new StripeAccountMark(TestAccount, false);

        await Sync().RunAtStartAsync();

        Assert.Equal(new[] { "config", "rates", "products:missing", "coupons:unlinked" }, _seeder.Calls.Concat(_rates.Calls).Concat(_coupons.Calls).OrderBy(Order));
        Assert.Null((await Sync().StatusAsync()).Last);   // a start is not a full sync
    }

    [Fact]
    public async Task A_start_after_a_switch_brings_everything_and_says_so()
    {
        Mark(TestAccount, false);
        _stripe.Account = new StripeAccountMark(LiveAccount, true);

        await Sync("sk_live_1").RunAtStartAsync();

        Assert.Contains("products:all", _seeder.Calls);
        Assert.Contains("coupons:all", _coupons.Calls);
        var status = await Sync("sk_live_1").StatusAsync();
        Assert.True(status.Live);
        Assert.True(status.Last is { Switched: true, Failed: false, By: StripeSync.SwitchedBy, FinishedUtc: not null });
    }

    [Fact]
    public async Task The_panel_button_checks_everything_and_records_who_asked()
    {
        Assert.True(await Sync().RunAllAsync("anna@kokomija.com"));

        Assert.Equal(new[] { "config", "rates", "products:all", "coupons:all" }, _seeder.Calls.Concat(_rates.Calls).Concat(_coupons.Calls).OrderBy(Order));
        var last = (await Sync().StatusAsync()).Last;
        Assert.True(last is { By: "anna@kokomija.com", Switched: false, Failed: false, FinishedUtc: not null });
    }

    [Fact]
    public async Task A_failed_step_lets_the_others_run_and_is_reported()
    {
        _rates.Fail = true;

        await Sync().RunAllAsync("anna@kokomija.com");

        Assert.Contains("products:all", _seeder.Calls);
        Assert.Contains("coupons:all", _coupons.Calls);
        Assert.True((await Sync().StatusAsync()).Last!.Failed);
    }

    [Fact]
    public async Task One_sync_at_a_time()
    {
        _seeder.Hold = new TaskCompletionSource();
        var first = Sync().RunAllAsync("anna@kokomija.com");
        await _seeder.Started.Task;

        Assert.True(StripeSync.Running);
        Assert.False(await Sync().RunAllAsync("piotr@kokomija.com"));
        Assert.True((await Sync().StatusAsync()) is { Running: true, Last.FinishedUtc: null });

        _seeder.Hold.SetResult();
        Assert.True(await first);
        Assert.False(StripeSync.Running);
    }

    [Fact]
    public async Task The_panel_counts_what_stripe_has_of_the_shop()
    {
        var status = await Sync().StatusAsync();

        Assert.False(status.Live);
        Assert.Equal((3, 2), (status.Products, status.ProductsInStripe));
        Assert.Equal((1, 1), (status.Coupons, status.CouponsInStripe));
        Assert.Equal((1, 1), (status.Rates, status.RatesInStripe));
    }

    private static int Order(string call) => call.StartsWith("config") ? 0 : call.StartsWith("rates") ? 1 : call.StartsWith("products") ? 2 : 3;

    private sealed class FakeStripe : IStripeAccount
    {
        public StripeAccountMark? Account { get; set; }
        public Dictionary<string, bool> Known { get; } = new();
        public List<string> Asked { get; } = new();

        public Task<StripeAccountMark?> ReadAsync(CancellationToken cancellation = default) => Task.FromResult(Account);

        public Task<bool?> KnowsAsync(StripeKind kind, string id, CancellationToken cancellation = default)
        {
            Asked.Add(id);
            return Task.FromResult(Known.TryGetValue(id, out var known) ? known : (bool?)null);
        }
    }

    private sealed class FakeSeeder : IStripeProductSeeder
    {
        public List<string> Calls { get; } = new();
        public TaskCompletionSource? Hold { get; set; }
        public TaskCompletionSource Started { get; } = new();

        public async Task SeedProductsToStripeAsync(bool onlyMissing = false)
        {
            Calls.Add(onlyMissing ? "products:missing" : "products:all");
            Started.TrySetResult();
            if (Hold != null) await Hold.Task;
        }

        public Task SeedStripeConfigurationAsync()
        {
            Calls.Add("config");
            return Task.CompletedTask;
        }
    }

    private sealed class FakeRates : IShippingRateSyncService
    {
        public List<string> Calls { get; } = new();
        public bool Fail { get; set; }

        public Task SyncAllShippingRatesAsync()
        {
            Calls.Add("rates");
            return Fail ? throw new InvalidOperationException("Stripe is down") : Task.CompletedTask;
        }

        public Task SyncShippingRateAsync(int shippingRateId) => Task.CompletedTask;
    }

    private sealed class FakeCoupons : ICouponStripeLink
    {
        public List<string> Calls { get; } = new();
        public Task<bool> LinkAsync(Coupon coupon) => Task.FromResult(true);

        public Task LinkUnlinkedAsync()
        {
            Calls.Add("coupons:unlinked");
            return Task.CompletedTask;
        }

        public Task CheckAllAsync()
        {
            Calls.Add("coupons:all");
            return Task.CompletedTask;
        }
    }

    /// <summary>IStripeService stands in only for the VIP coupons step: every call is a finished task with an empty answer.</summary>
    public class FakeStripeService : DispatchProxy
    {
        public static IStripeService Create() => DispatchProxy.Create<IStripeService, FakeStripeService>();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var type = targetMethod?.ReturnType;
            if (type == typeof(Task)) return Task.CompletedTask;
            if (type is { IsGenericType: true } && type.GetGenericTypeDefinition() == typeof(Task<>))
            {
                var answer = type.GetGenericArguments()[0];
                return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(answer)
                    .Invoke(null, new[] { answer.IsValueType ? Activator.CreateInstance(answer) : null });
            }
            return null;
        }
    }
}

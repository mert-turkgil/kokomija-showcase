using System.Text.Json;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Stripe;

namespace Kokomija.Services
{
    /// <summary>The Stripe account the shop's keys open: its id, and whether the keys are live or test.</summary>
    public sealed record StripeAccountMark(string AccountId, bool Live)
    {
        public string Value => $"{AccountId}|{(Live ? "live" : "test")}";

        public static StripeAccountMark? Parse(string? value)
        {
            var parts = value?.Split('|');
            if (parts is not { Length: 2 } || string.IsNullOrWhiteSpace(parts[0]) || parts[1] is not ("live" or "test")) return null;
            return new StripeAccountMark(parts[0], parts[1] == "live");
        }

        /// <summary>Live keys start sk_live_ or rk_live_; anything else is a test key.</summary>
        public static bool IsLiveKey(string? secretKey) =>
            secretKey != null && (secretKey.StartsWith("sk_live_", StringComparison.Ordinal) || secretKey.StartsWith("rk_live_", StringComparison.Ordinal));
    }

    /// <summary>The kinds of Stripe id the shop keeps and checkout uses.</summary>
    public enum StripeKind { Product, ShippingRate, Coupon }

    /// <summary>Stripe, as far as the account check needs it (a fake in tests).</summary>
    public interface IStripeAccount
    {
        /// <summary>The account the keys open, or null when Stripe didn't answer.</summary>
        Task<StripeAccountMark?> ReadAsync(CancellationToken cancellation = default);

        /// <summary>Whether this account has the id: false when Stripe says it doesn't exist, null when Stripe didn't answer.</summary>
        Task<bool?> KnowsAsync(StripeKind kind, string id, CancellationToken cancellation = default);
    }

    public class StripeAccount : IStripeAccount
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<StripeAccount> _logger;

        public StripeAccount(IConfiguration configuration, ILogger<StripeAccount> logger)
        {
            _configuration = configuration;
            _logger = logger;
        }

        public async Task<StripeAccountMark?> ReadAsync(CancellationToken cancellation = default)
        {
            var key = _configuration["Stripe:SecretKey"];
            if (string.IsNullOrWhiteSpace(key)) return null;
            try
            {
                var response = await new StripeClient(key).RawRequestAsync(HttpMethod.Get, "/v1/account", null, null, cancellation);
                using var json = JsonDocument.Parse(response.Content);
                var id = json.RootElement.TryGetProperty("id", out var value) ? value.GetString() : null;
                return string.IsNullOrWhiteSpace(id) ? null : new StripeAccountMark(id, StripeAccountMark.IsLiveKey(key));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Stripe didn't say which account the keys open");
                return null;
            }
        }

        public async Task<bool?> KnowsAsync(StripeKind kind, string id, CancellationToken cancellation = default)
        {
            try
            {
                switch (kind)
                {
                    case StripeKind.Product: await new ProductService().GetAsync(id, cancellationToken: cancellation); break;
                    case StripeKind.ShippingRate: await new ShippingRateService().GetAsync(id, cancellationToken: cancellation); break;
                    default: await new CouponService().GetAsync(id, cancellationToken: cancellation); break;
                }
                return true;
            }
            catch (StripeException ex) when (ex.StripeError?.Code == "resource_missing")
            {
                return false;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Stripe didn't answer about {Kind} {Id}", kind, id);
                return null;
            }
        }
    }

    public enum StripeAccountCheck
    {
        /// <summary>The same account as last time.</summary>
        Same,
        /// <summary>The first check, and the saved ids belong to this account: only the mark was written.</summary>
        First,
        /// <summary>Another account (or test to live): every saved Stripe id was forgotten and must be made again.</summary>
        Switched,
        /// <summary>Stripe didn't answer; nothing was changed, and the next start asks again.</summary>
        Unreachable
    }

    /// <summary>
    /// Products, shipping rates, coupons and customers made in one Stripe account don't exist in another: test and live are two
    /// accounts as far as ids go. Each start compares the account the keys open with the one saved (SiteSettings
    /// <c>Stripe.Account</c>). When they differ, every saved Stripe id is forgotten, so the sync makes them all again in the new
    /// account. Orders, payments and refunds keep theirs: they are history.
    /// </summary>
    public interface IStripeAccountSwitch
    {
        Task<StripeAccountCheck> CheckAsync(CancellationToken cancellation = default);
    }

    public class StripeAccountSwitch : IStripeAccountSwitch
    {
        public const string MarkKey = "Stripe.Account";

        /// <summary>How many saved ids of each kind are asked about at the first check.</summary>
        private const int Sample = 3;

        private readonly IUnitOfWork _unitOfWork;
        private readonly IStripeAccount _stripe;
        private readonly ILogger<StripeAccountSwitch> _logger;

        public StripeAccountSwitch(IUnitOfWork unitOfWork, IStripeAccount stripe, ILogger<StripeAccountSwitch> logger)
        {
            _unitOfWork = unitOfWork;
            _stripe = stripe;
            _logger = logger;
        }

        public async Task<StripeAccountCheck> CheckAsync(CancellationToken cancellation = default)
        {
            var current = await _stripe.ReadAsync(cancellation);
            if (current == null) return StripeAccountCheck.Unreachable;

            var row = (await _unitOfWork.SiteSettings.FindAsync(s => s.Key == MarkKey)).FirstOrDefault();
            var saved = StripeAccountMark.Parse(row?.Value);
            if (saved == current) return StripeAccountCheck.Same;

            bool switched;
            if (saved == null)
            {
                // Never marked (the first start with this check): the ids saved so far may come from another account
                var foreign = await ForeignIdsAsync(cancellation);
                if (foreign == null) return StripeAccountCheck.Unreachable;
                switched = foreign.Value;
            }
            else switched = true;

            if (switched) await ForgetAsync();

            if (row == null)
                await _unitOfWork.SiteSettings.AddAsync(new SiteSetting
                {
                    Key = MarkKey, Value = current.Value, Category = "Stripe", UpdatedAt = DateTime.UtcNow, UpdatedBy = "System",
                    Description = "The Stripe account the saved Stripe ids belong to"
                });
            else
            {
                row.Value = current.Value;
                row.UpdatedAt = DateTime.UtcNow;
                row.UpdatedBy = "System";
            }
            await _unitOfWork.SaveChangesAsync();

            if (switched)
                _logger.LogWarning("Stripe account changed ({From} -> {To}): saved Stripe ids forgotten, everything is synced again",
                    saved?.Value ?? "unmarked", current.Value);
            return switched ? StripeAccountCheck.Switched : StripeAccountCheck.First;
        }

        /// <summary>True when Stripe doesn't know a saved id, false when it knows them all, null when it didn't answer.</summary>
        private async Task<bool?> ForeignIdsAsync(CancellationToken cancellation)
        {
            var ids = new List<(StripeKind Kind, string Id)>();
            ids.AddRange((await _unitOfWork.Products.FindAsync(p => p.StripeProductId != null && p.StripeProductId != ""))
                .OrderBy(p => p.Id).Take(Sample).Select(p => (StripeKind.Product, p.StripeProductId)));
            ids.AddRange((await _unitOfWork.ShippingRates.FindAsync(r => r.StripeShippingRateId != null && r.StripeShippingRateId != ""))
                .OrderBy(r => r.Id).Take(Sample).Select(r => (StripeKind.ShippingRate, r.StripeShippingRateId!)));
            ids.AddRange((await _unitOfWork.Coupons.FindAsync(c => c.StripeCouponId != null && c.StripeCouponId != ""))
                .OrderBy(c => c.Id).Take(Sample).Select(c => (StripeKind.Coupon, c.StripeCouponId!)));

            var answered = false;
            foreach (var (kind, id) in ids)
            {
                var known = await _stripe.KnowsAsync(kind, id, cancellation);
                if (known == false) return true;
                if (known == true) answered = true;
            }
            return ids.Count == 0 || answered ? false : null;
        }

        /// <summary>Every Stripe id that belongs to one account. History (orders, payments, refunds, payouts) keeps its ids.</summary>
        private async Task ForgetAsync()
        {
            foreach (var product in await _unitOfWork.Products.FindAsync(p =>
                         (p.StripeProductId != null && p.StripeProductId != "") || (p.StripePriceId != null && p.StripePriceId != "") || p.BusinessStripePriceId != null))
            {
                product.StripeProductId = string.Empty;
                product.StripePriceId = string.Empty;
                product.BusinessStripePriceId = null;
            }
            foreach (var variant in await _unitOfWork.ProductVariants.FindAsync(v => v.StripePriceId != null && v.StripePriceId != ""))
                variant.StripePriceId = string.Empty;
            foreach (var rate in await _unitOfWork.ShippingRates.FindAsync(r => r.StripeShippingRateId != null))
                rate.StripeShippingRateId = null;
            foreach (var coupon in await _unitOfWork.Coupons.FindAsync(c => c.StripeCouponId != null || c.StripePromotionCodeId != null))
            {
                coupon.StripeCouponId = null;
                coupon.StripePromotionCodeId = null;
            }
            foreach (var user in await _unitOfWork.Repository<ApplicationUser>().FindAsync(u => u.StripeCustomerId != null))
                user.StripeCustomerId = null;
            await _unitOfWork.SaveChangesAsync();
        }
    }

    /// <summary>One sync with Stripe: when, who asked (or "start"/"switch"), and whether a step failed.</summary>
    public sealed record StripeSyncRun(DateTime StartedUtc, DateTime? FinishedUtc, string By, bool Switched, bool Failed);

    /// <summary>What the panel shows: the mode, how much of the shop Stripe has, and the last sync.</summary>
    public sealed record StripeSyncStatus(bool Live, int Products, int ProductsInStripe, int Coupons, int CouponsInStripe,
        int Rates, int RatesInStripe, StripeSyncRun? Last, bool Running);

    /// <summary>
    /// Brings the shop to Stripe: the VAT rate, shipping rates, products (with their retail and business prices), the VIP coupons
    /// and the shop's coupons. Checkout sends prices inline, so a product missing in Stripe still sells; the sync makes Stripe's
    /// own lists (products, coupons) match the shop. One sync at a time.
    /// </summary>
    public interface IStripeSync
    {
        /// <summary>
        /// What runs after each start: the account check, then everything when the account changed, or only what is missing.
        /// </summary>
        Task RunAtStartAsync(CancellationToken cancellation = default);

        /// <summary>Everything, checked one by one ("Synchronizuj ze Stripe"). False when a sync is already running.</summary>
        Task<bool> RunAllAsync(string by, bool switched = false, CancellationToken cancellation = default);

        Task<StripeSyncStatus> StatusAsync();
    }

    public class StripeSync : IStripeSync
    {
        public const string LastRunKey = "Stripe.LastSync";
        public const string StartedBy = "start";
        public const string SwitchedBy = "switch";

        private static readonly SemaphoreSlim Gate = new(1, 1);

        /// <summary>Whether a sync runs now in this app.</summary>
        public static bool Running => Gate.CurrentCount == 0;

        private readonly IUnitOfWork _unitOfWork;
        private readonly IStripeAccountSwitch _switch;
        private readonly IStripeProductSeeder _seeder;
        private readonly IShippingRateSyncService _rates;
        private readonly ICouponStripeLink _coupons;
        private readonly IStripeService _stripe;
        private readonly IConfiguration _configuration;
        private readonly ILogger<StripeSync> _logger;

        public StripeSync(IUnitOfWork unitOfWork, IStripeAccountSwitch accountSwitch, IStripeProductSeeder seeder, IShippingRateSyncService rates,
            ICouponStripeLink coupons, IStripeService stripe, IConfiguration configuration, ILogger<StripeSync> logger)
        {
            _unitOfWork = unitOfWork;
            _switch = accountSwitch;
            _seeder = seeder;
            _rates = rates;
            _coupons = coupons;
            _stripe = stripe;
            _configuration = configuration;
            _logger = logger;
        }

        public async Task RunAtStartAsync(CancellationToken cancellation = default)
        {
            if (await _switch.CheckAsync(cancellation) == StripeAccountCheck.Switched)
            {
                await RunAllAsync(SwitchedBy, switched: true, cancellation);
                return;
            }

            if (!await Gate.WaitAsync(0, cancellation)) return;
            try
            {
                await StepAsync("VAT", () => _seeder.SeedStripeConfigurationAsync());
                await StepAsync("shipping rates", () => _rates.SyncAllShippingRatesAsync());
                await StepAsync("new products", () => _seeder.SeedProductsToStripeAsync(onlyMissing: true));
                await StepAsync("VIP coupons", () => _stripe.EnsureVipTierCouponsExistAsync());
                await StepAsync("coupons", () => _coupons.LinkUnlinkedAsync());
            }
            finally
            {
                Gate.Release();
            }
        }

        public async Task<bool> RunAllAsync(string by, bool switched = false, CancellationToken cancellation = default)
        {
            if (!await Gate.WaitAsync(0, cancellation)) return false;
            try
            {
                var started = DateTime.UtcNow;
                await SaveRunAsync(new StripeSyncRun(started, null, by, switched, false));
                var failed = false;
                failed |= !await StepAsync("VAT", () => _seeder.SeedStripeConfigurationAsync());
                failed |= !await StepAsync("shipping rates", () => _rates.SyncAllShippingRatesAsync());
                failed |= !await StepAsync("products", () => _seeder.SeedProductsToStripeAsync());
                failed |= !await StepAsync("VIP coupons", () => _stripe.EnsureVipTierCouponsExistAsync());
                failed |= !await StepAsync("coupons", () => _coupons.CheckAllAsync());
                await SaveRunAsync(new StripeSyncRun(started, DateTime.UtcNow, by, switched, failed));
                _logger.LogInformation("Stripe sync finished ({By}){Failed}", by, failed ? " with a failed step" : "");
                return true;
            }
            finally
            {
                Gate.Release();
            }
        }

        public async Task<StripeSyncStatus> StatusAsync()
        {
            var now = DateTime.UtcNow;
            var products = await _unitOfWork.Products.CountAsync(p => p.IsActive);
            var productsIn = await _unitOfWork.Products.CountAsync(p => p.IsActive && p.StripeProductId != null && p.StripeProductId != "");
            var coupons = await _unitOfWork.Coupons.CountAsync(c => c.IsActive && (c.ValidUntil == null || c.ValidUntil > now)
                && (c.UsageLimit == null || c.UsageCount < c.UsageLimit));
            var couponsIn = await _unitOfWork.Coupons.CountAsync(c => c.IsActive && (c.ValidUntil == null || c.ValidUntil > now)
                && (c.UsageLimit == null || c.UsageCount < c.UsageLimit) && c.StripePromotionCodeId != null && c.StripePromotionCodeId != "");
            var rates = await _unitOfWork.ShippingRates.CountAsync(r => r.IsActive);
            var ratesIn = await _unitOfWork.ShippingRates.CountAsync(r => r.IsActive && r.StripeShippingRateId != null && r.StripeShippingRateId != "");
            var row = (await _unitOfWork.SiteSettings.FindAsync(s => s.Key == LastRunKey)).FirstOrDefault();
            return new StripeSyncStatus(StripeAccountMark.IsLiveKey(_configuration["Stripe:SecretKey"]),
                products, productsIn, coupons, couponsIn, rates, ratesIn, ReadRun(row?.Value), Running);
        }

        /// <summary>One step; a failure is logged and the next step still runs. False when it failed.</summary>
        private async Task<bool> StepAsync(string name, Func<Task> step)
        {
            try
            {
                await step();
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Stripe sync: {Step} failed", name);
                return false;
            }
        }

        private async Task SaveRunAsync(StripeSyncRun run)
        {
            var value = JsonSerializer.Serialize(run);
            var row = (await _unitOfWork.SiteSettings.FindAsync(s => s.Key == LastRunKey)).FirstOrDefault();
            if (row == null)
                await _unitOfWork.SiteSettings.AddAsync(new SiteSetting
                {
                    Key = LastRunKey, Value = value, Category = "Stripe", UpdatedAt = DateTime.UtcNow, UpdatedBy = run.By,
                    Description = "The last sync with Stripe"
                });
            else
            {
                row.Value = value;
                row.UpdatedAt = DateTime.UtcNow;
                row.UpdatedBy = run.By;
            }
            await _unitOfWork.SaveChangesAsync();
        }

        private static StripeSyncRun? ReadRun(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            try { return JsonSerializer.Deserialize<StripeSyncRun>(value); }
            catch (JsonException) { return null; }
        }
    }
}

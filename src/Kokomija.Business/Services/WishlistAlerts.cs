using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Kokomija.Services
{
    /// <summary>When a wishlist alert says something. Kept apart from the database so it can be tested.</summary>
    public static class WishlistAlertRules
    {
        /// <summary>At most one alert e-mail a day per person; what happens meanwhile waits for the next one.</summary>
        public static readonly TimeSpan MailEvery = TimeSpan.FromHours(24);

        /// <summary>Only coupons anyone may use: personal, birthday, VIP and new-customer codes don't fit a wishlist.</summary>
        public const string GeneralCoupon = "general";

        /// <summary>Cheaper than the lowest price the customer was told, by at least a grosz.</summary>
        public static bool IsDrop(decimal? told, decimal now) => told.HasValue && now <= told.Value - 0.01m;

        /// <summary>The lowest price the customer has been told: it only moves down, so up-and-back-down isn't news.</summary>
        public static decimal Told(decimal? told, decimal now) => told.HasValue ? Math.Min(told.Value, now) : now;

        /// <summary>
        /// A coupon is news for an item when it became usable after the customer started watching it (put it on the list,
        /// or switched alerts on, whichever was later): one already there when they looked was there to see.
        /// </summary>
        public static bool IsNews(Coupon coupon, DateTime watchingSince, DateTime now)
        {
            if (coupon.CouponType != GeneralCoupon) return false;
            var usableFrom = coupon.ValidFrom.HasValue && coupon.ValidFrom.Value > coupon.CreatedAt ? coupon.ValidFrom.Value : coupon.CreatedAt;
            return usableFrom > watchingSince && usableFrom <= now;
        }

        public static DateTime WatchingSince(DateTime addedAt, DateTime? alertsOnAt) =>
            alertsOnAt.HasValue && alertsOnAt.Value > addedAt ? alertsOnAt.Value : addedAt;

        public static bool MayMail(DateTime? lastMailed, DateTime now) => !lastMailed.HasValue || now - lastMailed.Value >= MailEvery;
    }

    /// <summary>
    /// Wishlist alerts: for every customer who switched them on, once an hour, whether something on their list got
    /// cheaper than they were told or a new public coupon covers it; one e-mail with all of it, at most once a day.
    /// Only products a shopper can buy right now count (on sale, in stock, not business-only).
    /// </summary>
    public interface IWishlistAlertService
    {
        /// <summary>Checks every opted-in customer; the number of e-mails sent.</summary>
        Task<int> RunAsync(CancellationToken cancel = default);
    }

    public class WishlistAlertService : IWishlistAlertService
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly IPublicCouponService _coupons;
        private readonly IEmailService _email;
        private readonly IEmailTemplateService _templates;
        private readonly ILocalizationService _localization;
        private readonly ShopLinks _links;
        private readonly AlertLinks _alertLinks;
        private readonly ILogger<WishlistAlertService> _logger;
        private readonly IPromotionReader _promotions;

        public WishlistAlertService(IUnitOfWork unitOfWork, IPublicCouponService coupons, IEmailService email, IEmailTemplateService templates,
            ILocalizationService localization, ShopLinks links, AlertLinks alertLinks, ILogger<WishlistAlertService> logger,
            IPromotionReader promotions)
        {
            _promotions = promotions;
            _unitOfWork = unitOfWork;
            _coupons = coupons;
            _email = email;
            _templates = templates;
            _localization = localization;
            _links = links;
            _alertLinks = alertLinks;
            _logger = logger;
        }

        /// <param name="Price">What the product costs now: a running promotion's price counts (PromotionRules).</param>
        private record Change(Wishlist Item, Product Product, decimal Price, bool Dropped, decimal? OldPrice, IReadOnlyList<Coupon> Coupons);

        public async Task<int> RunAsync(CancellationToken cancel = default)
        {
            var now = DateTime.UtcNow;
            var users = await _unitOfWork.Repository<ApplicationUser>().Query()
                .Where(u => u.WishlistAlerts && u.EmailConfirmed && u.Email != null)
                .ToListAsync(cancel);
            var coupons = (await _coupons.GetPublicCouponsAsync()).Where(c => c.CouponType == WishlistAlertRules.GeneralCoupon).ToList();
            var promotions = await _promotions.CurrentAsync(now);

            var sent = 0;
            foreach (var user in users)
            {
                cancel.ThrowIfCancellationRequested();
                try
                {
                    if (await CheckAsync(user, coupons, promotions, now))
                        sent++;
                }
                catch (Exception ex)
                {
                    // One customer's trouble never stops the others
                    _logger.LogError(ex, "Wishlist alerts for user {UserId} failed", user.Id);
                }
            }
            return sent;
        }

        private async Task<bool> CheckAsync(ApplicationUser user, IReadOnlyList<Coupon> coupons, PromotionSet promotions, DateTime now)
        {
            var items = await _unitOfWork.Wishlists.Query()
                .Where(w => w.UserId == user.Id)
                .Include(w => w.Product).ThenInclude(p => p.Variants)
                .Include(w => w.Product).ThenInclude(p => p.Images)
                .Include(w => w.Product).ThenInclude(p => p.Translations)
                .ToListAsync();
            if (items.Count == 0) return false;

            var ids = items.Select(w => w.Id).ToList();
            var history = await _unitOfWork.Repository<WishlistNotification>().Query()
                .Where(n => ids.Contains(n.WishlistId))
                .Select(n => new { n.WishlistId, n.CouponCode, n.EmailSentAt })
                .ToListAsync();
            var told = history.Where(n => n.CouponCode != null).Select(n => (n.WishlistId, n.CouponCode!)).ToHashSet();
            var lastMailed = history.Max(n => n.EmailSentAt);

            var changes = new List<Change>();
            var baselines = false;
            foreach (var item in items)
            {
                var product = item.Product;
                var buyable = product.IsActive && !product.IsBusinessOnly && product.Variants.Any(v => v.IsActive && v.StockQuantity > 0);
                if (!buyable) continue;
                var price = promotions.PriceFor(product.Id, product.CategoryId, product.Price, now);

                // The first look only notes the price: there is nothing to compare with yet
                if (item.NotifiedPrice == null)
                {
                    item.NotifiedPrice = price;
                    baselines = true;
                    continue;
                }

                var since = WishlistAlertRules.WatchingSince(item.AddedAt, user.WishlistAlertsChangedAt);
                var fresh = coupons
                    .Where(c => (c.ProductId == null && c.CategoryId == null) || c.ProductId == product.Id || c.CategoryId == product.CategoryId)
                    .Where(c => WishlistAlertRules.IsNews(c, since, now) && !told.Contains((item.Id, c.Code)))
                    .ToList();
                var dropped = WishlistAlertRules.IsDrop(item.NotifiedPrice, price);
                if (dropped || fresh.Count > 0)
                    changes.Add(new Change(item, product, price, dropped, item.NotifiedPrice, fresh));
            }

            if (changes.Count == 0 || !WishlistAlertRules.MayMail(lastMailed, now))
            {
                if (baselines) await _unitOfWork.SaveChangesAsync();
                return false;
            }

            await _email.SendMarketingAsync(user.Email!, Subject(user), await RenderAsync(user, changes), EmailKinds.WishlistAlert,
                _links.Absolute("/Wishlist/AlertsOneClick?token=" + Uri.EscapeDataString(_alertLinks.Token(user.Id))));

            // Recorded only once the server took the e-mail: a failed send is tried again on the next run
            foreach (var change in changes)
            {
                if (change.Dropped)
                {
                    await _unitOfWork.Repository<WishlistNotification>().AddAsync(new WishlistNotification
                    {
                        WishlistId = change.Item.Id, NotificationType = "PriceDropped", OldPrice = change.OldPrice, NewPrice = change.Price,
                        Message = $"{change.OldPrice:0.00} -> {change.Price:0.00}", EmailSent = true, EmailSentAt = now, CreatedAt = now
                    });
                    change.Item.NotifiedPrice = WishlistAlertRules.Told(change.Item.NotifiedPrice, change.Price);
                }
                foreach (var coupon in change.Coupons)
                {
                    await _unitOfWork.Repository<WishlistNotification>().AddAsync(new WishlistNotification
                    {
                        WishlistId = change.Item.Id, NotificationType = "NewCoupon", CouponCode = coupon.Code,
                        Message = coupon.Code, EmailSent = true, EmailSentAt = now, CreatedAt = now
                    });
                }
            }
            await _unitOfWork.SaveChangesAsync();
            _logger.LogInformation("Wishlist alert sent to user {UserId}: {Count} products", user.Id, changes.Count);
            return true;
        }

        private string Language(ApplicationUser user) => NoticeMail.LanguageOf(user.PreferredLanguage);

        private string Text(string key, string language) =>
            _localization.GetStringIn(key, NoticeMail.CultureOf(language)) ?? key;

        private string Subject(ApplicationUser user) => Text("Notice_WishlistSubject", Language(user));

        private async Task<string> RenderAsync(ApplicationUser user, IReadOnlyList<Change> changes)
        {
            var language = Language(user);
            string T(string key) => Text(key, language);
            var culture = language == "en" ? "en-US" : "pl-PL";

            var items = changes.Select(change =>
            {
                var lines = new List<string>();
                if (change.Dropped)
                    lines.Add(string.Format(T("Notice_PriceNow"), NoticeMail.Money(change.Price, language), NoticeMail.Money(change.OldPrice!.Value, language)));
                lines.AddRange(change.Coupons.Select(c => NoticeMail.CouponLine(c, language, T)));

                var translation = change.Product.Translations?.FirstOrDefault(t => t.CultureCode == culture);
                var photo = change.Product.Images.OrderByDescending(i => i.IsPrimary).ThenBy(i => i.DisplayOrder).Select(i => i.ImageUrl).FirstOrDefault();
                return new NoticeItem(
                    translation?.Name ?? change.Product.Name,
                    _links.Absolute(_links.Product(translation?.Slug ?? change.Product.Slug, language)),
                    lines,
                    string.IsNullOrEmpty(photo) || !photo.StartsWith('/') ? null : _links.Absolute(photo));
            }).ToList();

            var mail = new NoticeMail
            {
                Language = language,
                Title = T("Notice_WishlistTitle"),
                Intro = T("Notice_WishlistIntro"),
                Items = items,
                ButtonText = T("Notice_WishlistButton"),
                ButtonUrl = _links.Absolute(_links.Wishlist),
                Reason = T("Notice_WishlistReason"),
                LeaveText = T("Notice_WishlistLeave"),
                LeaveUrl = _links.Absolute("/Wishlist/AlertsOff?token=" + Uri.EscapeDataString(_alertLinks.Token(user.Id)))
            };
            return mail.Render(await _templates.GetLocalizedTemplateAsync("Notice", language), _links.Base);
        }
    }
}

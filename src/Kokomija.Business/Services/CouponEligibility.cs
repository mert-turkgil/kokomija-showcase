using Kokomija.Data.Abstract;
using Kokomija.Entity;

namespace Kokomija.Services
{
    /// <summary>Why a coupon can't be used right now.</summary>
    public enum CouponRefusal
    {
        Inactive,
        NotYours,
        NotStarted,
        Expired,
        UsedUp,
        AlreadyUsed,
        BirthdayNoDate,
        BirthdayWindow,
        AccountTooOld,
        NotFirstOrder,
        VipTierTooLow,
        CategoryNotInCart,
        ProductNotInCart,
        BelowMinimum,
        /// <summary>Everything the coupon could count on is on sale (codes leave sale items alone).</summary>
        OnSale
    }

    public record CouponShopper(string UserId, DateTime? Birthday, DateTime CreatedAt, string? VipTier, int PastOrders, int TimesUsed);

    /// <param name="OnSale">The line is charged at a promotion's sale price: a code doesn't count on it.</param>
    public record CouponCartLine(int ProductId, int? CategoryId, bool OnSale = false);

    public interface ICouponEligibilityService
    {
        /// <summary>Null when this shopper may use the coupon on this cart. <paramref name="goods"/> is before the VIP discount.</summary>
        Task<CouponRefusal?> CheckAsync(Coupon coupon, ApplicationUser user, decimal goods, IReadOnlyCollection<CouponCartLine> cart);
    }

    /// <summary>
    /// The one rule for who may use a coupon: the cart shows it and the payment applies it, so the two can't disagree.
    /// Amounts live in <see cref="CouponRules"/>.
    /// </summary>
    public class CouponEligibility : ICouponEligibilityService
    {
        private static readonly string[] TierOrder = { VipTiers.None, "Bronze", "Silver", "Gold", "Platinum" };

        private readonly IUnitOfWork _unitOfWork;

        public CouponEligibility(IUnitOfWork unitOfWork)
        {
            _unitOfWork = unitOfWork;
        }

        public async Task<CouponRefusal?> CheckAsync(Coupon coupon, ApplicationUser user, decimal goods, IReadOnlyCollection<CouponCartLine> cart)
        {
            var timesUsed = coupon.UsageLimitPerUser.HasValue
                ? await _unitOfWork.Repository<CouponUsage>().CountAsync(u => u.CouponId == coupon.Id && u.UserId == user.Id)
                : 0;
            var pastOrders = coupon.CouponType == "first_purchase"
                ? (await _unitOfWork.Orders.GetOrdersByUserIdAsync(user.Id)).Count()
                : 0;

            var shopper = new CouponShopper(user.Id, user.Birthday, user.CreatedAt, user.VipTier, pastOrders, timesUsed);
            return Check(coupon, shopper, goods, cart, DateTime.UtcNow);
        }

        public static CouponRefusal? Check(Coupon coupon, CouponShopper shopper, decimal goods, IReadOnlyCollection<CouponCartLine> cart, DateTime utcNow)
        {
            if (!coupon.IsActive) return CouponRefusal.Inactive;
            if (coupon.UserId != null && coupon.UserId != shopper.UserId) return CouponRefusal.NotYours;
            if (coupon.ValidFrom > utcNow) return CouponRefusal.NotStarted;
            if (coupon.ValidUntil < utcNow) return CouponRefusal.Expired;
            if (coupon.UsageCount >= coupon.UsageLimit) return CouponRefusal.UsedUp;
            if (shopper.TimesUsed >= coupon.UsageLimitPerUser) return CouponRefusal.AlreadyUsed;

            if (coupon.CouponType == "birthday")
            {
                if (shopper.Birthday == null) return CouponRefusal.BirthdayNoDate;
                if (!InBirthdayWindow(shopper.Birthday.Value, utcNow.Date, coupon.DaysBeforeBirthday ?? 7, coupon.DaysAfterBirthday ?? 7))
                    return CouponRefusal.BirthdayWindow;
            }

            if (coupon.CouponType == "new_user" && coupon.AccountAgeDays.HasValue
                && (utcNow - shopper.CreatedAt).TotalDays > coupon.AccountAgeDays.Value)
                return CouponRefusal.AccountTooOld;

            if (coupon.CouponType == "first_purchase" && shopper.PastOrders > 0) return CouponRefusal.NotFirstOrder;

            if (!string.IsNullOrEmpty(coupon.VipTierRequired) && TierRank(shopper.VipTier) < TierRank(coupon.VipTierRequired))
                return CouponRefusal.VipTierTooLow;

            // A code counts only on goods at their full price; a restriction asks for one of those
            var full = cart.Where(line => !line.OnSale).ToList();
            if (coupon.CategoryId.HasValue && !full.Any(line => line.CategoryId == coupon.CategoryId))
                return cart.Any(line => line.CategoryId == coupon.CategoryId) ? CouponRefusal.OnSale : CouponRefusal.CategoryNotInCart;
            if (coupon.ProductId.HasValue && !full.Any(line => line.ProductId == coupon.ProductId))
                return cart.Any(line => line.ProductId == coupon.ProductId) ? CouponRefusal.OnSale : CouponRefusal.ProductNotInCart;
            if (cart.Count > 0 && full.Count == 0) return CouponRefusal.OnSale;

            if (goods < coupon.MinimumOrderAmount) return CouponRefusal.BelowMinimum;

            return null;
        }

        /// <summary>
        /// Looks at last year's, this year's and next year's birthday, so a window can cross New Year, and someone born on
        /// 29 February has a birthday on the 28th in other years.
        /// </summary>
        public static bool InBirthdayWindow(DateTime birthday, DateTime today, int daysBefore, int daysAfter)
        {
            for (var year = today.Year - 1; year <= today.Year + 1; year++)
            {
                var day = Math.Min(birthday.Day, DateTime.DaysInMonth(year, birthday.Month));
                var date = new DateTime(year, birthday.Month, day);
                if (today >= date.AddDays(-daysBefore) && today <= date.AddDays(daysAfter)) return true;
            }
            return false;
        }

        private static int TierRank(string? tier) => Math.Max(0, Array.IndexOf(TierOrder, tier ?? VipTiers.None));
    }
}

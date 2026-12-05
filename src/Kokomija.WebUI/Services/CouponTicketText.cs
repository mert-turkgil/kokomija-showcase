using System.Globalization;
using Kokomija.Entity;
using Kokomija.Models.ViewModels;

namespace Kokomija.Services
{
    /// <summary>
    /// The words on a coupon ticket (the shared _CouponCard partial and the assistant's coupon answer): the
    /// discount ("−10%", "−15 zł") and its conditions in plain language ("on orders from 50 zł · valid until
    /// 30.11.2026"). One place, so every coupon reads the same wherever it appears.
    /// </summary>
    public static class CouponTicketText
    {
        private static readonly CultureInfo Polish = CultureInfo.GetCultureInfo("pl-PL");

        private static string Money(decimal value) => value.ToString(value % 1 == 0 ? "C0" : "C2", Polish);

        public static CouponCardViewModel FromCoupon(Coupon coupon) => new()
        {
            Id = coupon.Id,
            Code = coupon.Code,
            Description = coupon.Description,
            DiscountType = coupon.DiscountType,
            DiscountValue = coupon.DiscountValue,
            CouponType = coupon.CouponType,
            MinimumOrderAmount = coupon.MinimumOrderAmount,
            MaximumDiscountAmount = coupon.MaximumDiscountAmount,
            ValidUntil = coupon.ValidUntil,
            IsNew = coupon.CreatedAt >= DateTime.UtcNow.AddDays(-7),
            CategoryName = coupon.Category?.Name,
            ProductName = coupon.Product?.Name
        };

        public static string Value(CouponCardViewModel coupon) => coupon.DiscountType == "percentage"
            ? $"−{coupon.DiscountValue.ToString("0.##", CultureInfo.CurrentCulture)}%"
            : $"−{Money(coupon.DiscountValue)}";

        /// <summary>The conditions in reading order; <paramref name="endsSoon"/> is set when it ends within three days.</summary>
        public static IReadOnlyList<string> Terms(CouponCardViewModel coupon, ILocalizationService L, out bool endsSoon)
        {
            var terms = new List<string>();

            var audience = coupon.CouponType switch
            {
                "new_user" => L["Ticket_NewCustomers"],
                "first_purchase" => L["Ticket_FirstOrder"],
                "birthday" => L["Ticket_Birthday"],
                "vip" => L["Ticket_Vip"],
                _ => null
            };
            if (audience != null)
                terms.Add(audience);
            if (coupon.MinimumOrderAmount is > 0)
                terms.Add(string.Format(L["Ticket_From"], Money(coupon.MinimumOrderAmount.Value)));
            if (coupon.MaximumDiscountAmount is > 0 && coupon.DiscountType == "percentage")
                terms.Add(string.Format(L["Ticket_Max"], Money(coupon.MaximumDiscountAmount.Value)));
            if (!string.IsNullOrEmpty(coupon.ProductName))
                terms.Add(string.Format(L["Ticket_OnProduct"], coupon.ProductName));
            else if (!string.IsNullOrEmpty(coupon.CategoryName))
                terms.Add(string.Format(L["Ticket_OnCategory"], coupon.CategoryName));

            endsSoon = false;
            if (coupon.ValidUntil.HasValue)
            {
                var days = (coupon.ValidUntil.Value.Date - DateTime.UtcNow.Date).Days;
                endsSoon = days <= 3;
                terms.Add(days switch
                {
                    <= 0 => L["Ticket_EndsToday"],
                    1 => L["Ticket_EndsTomorrow"],
                    <= 3 => string.Format(L["Ticket_EndsInDays"], days),
                    _ => string.Format(L["Ticket_Until"], coupon.ValidUntil.Value.ToLocalTime().ToString("d.MM.yyyy", CultureInfo.InvariantCulture))
                });
            }
            return terms;
        }
    }
}

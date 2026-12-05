namespace Kokomija.Models.ViewModels.Admin
{
    public class AdminCouponsViewModel
    {
        public string Tab { get; set; } = "active";
        public string? Query { get; set; }
        public int Active { get; set; }
        public int Finished { get; set; }
        public int All { get; set; }
        public decimal TotalGiven { get; set; }
        public List<AdminCouponRow> Coupons { get; set; } = new();
    }

    /// <param name="State">works, scheduled, offline, off, ended or used.</param>
    /// <param name="Value">"10%" or "20,00 zł".</param>
    /// <param name="ForWhom">One line of plain conditions.</param>
    public record AdminCouponRow(int Id, string Code, string Value, string ForWhom, string State, int Used, int? Limit, DateTime? Until);

    /// <summary>The one form for adding and changing a coupon. Amounts stay text so a Polish comma survives.</summary>
    public class AdminCouponFormViewModel
    {
        public int? Id { get; set; }

        /// <summary>A coupon for one customer, added from their card.</summary>
        public string? UserId { get; set; }
        public string? UserEmail { get; set; }
        public string? Code { get; set; }
        public string? Description { get; set; }
        public string DiscountType { get; set; } = "percentage";
        public string? DiscountValue { get; set; }
        public string CouponType { get; set; } = "general";
        public string? MinimumOrder { get; set; }
        public string? MaximumDiscount { get; set; }
        public int? UsageLimit { get; set; }
        public int? UsageLimitPerUser { get; set; }
        public DateTime? ValidFrom { get; set; }
        public DateTime? ValidUntil { get; set; }
        public bool IsActive { get; set; } = true;

        /// <summary>Empty (everything), "c{categoryId}" or "p" with <see cref="ProductId"/>.</summary>
        public string? AppliesTo { get; set; }
        public int? ProductId { get; set; }
        public string? ProductName { get; set; }
        public string? VipTier { get; set; }
        public int? DaysBefore { get; set; } = 7;
        public int? DaysAfter { get; set; } = 7;
        public int? AccountAgeDays { get; set; } = 30;

        // Shown when changing a coupon
        public bool Locked { get; set; }
        public string? State { get; set; }
        public decimal TotalGiven { get; set; }
        public List<AdminCouponUse> Uses { get; set; } = new();

        public List<AdminCouponOption> Categories { get; set; } = new();
        public Dictionary<string, string> Errors { get; set; } = new();
    }

    public record AdminCouponOption(string Value, string Label);

    public record AdminCouponUse(int OrderId, string OrderNumber, string? Customer, decimal Amount, DateTime UsedAt);

    /// <summary>Many one-time codes at once, for a leaflet or a campaign.</summary>
    public class AdminCouponBulkViewModel
    {
        public string? Prefix { get; set; }
        public int Count { get; set; } = 10;
        public string DiscountType { get; set; } = "percentage";
        public string? DiscountValue { get; set; }
        public DateTime? ValidUntil { get; set; }
        public Dictionary<string, string> Errors { get; set; } = new();
    }
}

using Kokomija.Entity;

namespace Kokomija.Models.ViewModels.Admin
{
    /// <param name="State">open, paid, cancelled or expired.</param>
    public record AdminQrRow(int Id, decimal Total, int Pieces, string State, string? Note, DateTime CreatedAt, int? OrderId, bool Ships);

    /// <param name="Price">As typed: a Polish comma survives a refused form.</param>
    public record AdminQrItem(int VariantId, string Name, string Details, string Price, int Stock, int Quantity);

    /// <summary>One product picker on a form (Views/Shared/_AdminProductPicker).</summary>
    public record AdminProductPicker(string FieldName, string InputId, int? Value, string? Label);

    public class AdminQrFormViewModel
    {
        /// <summary>Variant id → how many.</summary>
        public Dictionary<int, int> Quantities { get; set; } = new();
        /// <summary>Variant id → gross price per piece, as typed.</summary>
        public Dictionary<int, string> Prices { get; set; } = new();
        public bool RequireAccount { get; set; }
        public bool Ships { get; set; }
        public string? DeliveryCost { get; set; }
        public string? Email { get; set; }
        public string? Note { get; set; }
        public int ValidMinutes { get; set; } = 30;
        public string? Error { get; set; }
        public List<AdminQrItem> Items { get; set; } = new();
    }

    public class AdminQrViewModel
    {
        public int Id { get; set; }
        public string Address { get; set; } = string.Empty;
        public string Svg { get; set; } = string.Empty;
        public decimal Total { get; set; }
        public decimal DeliveryCost { get; set; }
        public bool Ships { get; set; }
        public string State { get; set; } = PaymentQr.Open;
        public DateTime ExpiresAt { get; set; }
        public bool RequireAccount { get; set; }
        public string? Note { get; set; }
        public int? OrderId { get; set; }
        public List<PaymentQrLine> Lines { get; set; } = new();
    }

    // ---------- Product codes ----------
    /// <param name="Target">Where it leads, in words.</param>
    public record AdminQrLinkRow(int Id, string Label, string Target, string? Coupon, int Scans, DateTime? LastScan, bool IsActive);

    public class AdminQrLinkFormViewModel
    {
        public string? Label { get; set; }
        public int? ProductId { get; set; }
        public string? ProductName { get; set; }
        public int? CategoryId { get; set; }
        public int? CouponId { get; set; }
        public List<AdminCouponOption> Categories { get; set; } = new();
        public List<AdminCouponOption> Coupons { get; set; } = new();
        public Dictionary<string, string> Errors { get; set; } = new();
    }

    public class AdminQrLinkViewModel
    {
        public AdminQrLinkRow Row { get; set; } = null!;
        public string Address { get; set; } = string.Empty;
        public string Svg { get; set; } = string.Empty;
    }
}

namespace Kokomija.Models.ViewModels
{
    /// <param name="State">open, paid or closed.</param>
    /// <param name="NeedsSignIn">The code asks for an account and the buyer isn't signed in.</param>
    public record PaymentQrViewModel(string Token, string State, decimal Total, decimal DeliveryCost, bool Ships, bool NeedsSignIn, List<PaymentQrViewLine> Lines);

    public record PaymentQrViewLine(string Name, string? Details, int Quantity, decimal UnitPrice);
}

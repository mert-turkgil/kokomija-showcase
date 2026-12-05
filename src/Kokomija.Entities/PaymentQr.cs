using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Kokomija.Entity
{
    /// <summary>
    /// A payment a buyer finishes on their own device: staff list what is being bought and at what price, the buyer scans
    /// the code or opens the link and pays through Stripe. Everything is fixed when the code is made, so scanning can't
    /// change it. Only staff create these; there is no code per product.
    /// </summary>
    public class PaymentQr
    {
        public const string Open = "open";
        public const string Paid = "paid";
        public const string Cancelled = "cancelled";

        [Key]
        public int Id { get; set; }

        /// <summary>The unguessable part of the address in the code (/q/{token}).</summary>
        [Required]
        [MaxLength(40)]
        public string Token { get; set; } = string.Empty;

        /// <summary>open, paid or cancelled. An open code past <see cref="ExpiresAt"/> can't be paid.</summary>
        [Required]
        [MaxLength(20)]
        public string Status { get; set; } = Open;

        /// <summary>The buyer must sign in first, so the order joins their account (VIP, history).</summary>
        public bool RequireAccount { get; set; }

        /// <summary>Sent to the buyer (a wholesale order) rather than handed over on the spot: Stripe asks for an address.</summary>
        public bool Ships { get; set; }

        /// <summary>Gross delivery price agreed with the buyer. Only with <see cref="Ships"/>; may be 0.</summary>
        [Column(TypeName = "decimal(18,2)")]
        public decimal DeliveryCost { get; set; }

        /// <summary>A note for staff, such as a stall or a customer's name. Buyers don't see it.</summary>
        [MaxLength(200)]
        public string? Note { get; set; }

        public DateTime ExpiresAt { get; set; }

        [MaxLength(450)]
        public string? CreatedById { get; set; }

        [MaxLength(256)]
        public string? CreatedByName { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? PaidAt { get; set; }

        /// <summary>The Checkout Session in progress: a second scan reuses it instead of opening a second payment.</summary>
        [MaxLength(255)]
        public string? StripeCheckoutSessionId { get; set; }

        public int? OrderId { get; set; }
        [ForeignKey("OrderId")]
        public Order? Order { get; set; }

        public ICollection<PaymentQrLine> Lines { get; set; } = new List<PaymentQrLine>();

        [NotMapped]
        public decimal Total => Lines.Sum(l => l.UnitPrice * l.Quantity) + DeliveryCost;

        public bool IsExpired(DateTime utcNow) => Status == Open && ExpiresAt <= utcNow;
    }

    public class PaymentQrLine
    {
        [Key]
        public int Id { get; set; }

        public int PaymentQrId { get; set; }
        [ForeignKey("PaymentQrId")]
        public PaymentQr? PaymentQr { get; set; }

        public int ProductVariantId { get; set; }
        [ForeignKey("ProductVariantId")]
        public ProductVariant? ProductVariant { get; set; }

        [Required]
        [MaxLength(300)]
        public string ProductName { get; set; } = string.Empty;

        /// <summary>Size, colour and pack in words.</summary>
        [MaxLength(200)]
        public string? Details { get; set; }

        public int Quantity { get; set; }

        /// <summary>Gross, as the buyer pays it.</summary>
        [Column(TypeName = "decimal(18,2)")]
        public decimal UnitPrice { get; set; }
    }
}

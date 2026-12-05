using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Kokomija.Entity
{
    /// <summary>
    /// A printable code staff make when they need one: for a pack, a flyer or a shelf. It opens a product or a category,
    /// optionally with a coupon, and counts scans. Made one at a time from the admin, never one per product: the shop
    /// holds thousands, and a code that nobody prints is only clutter.
    /// </summary>
    public class QrLink
    {
        [Key]
        public int Id { get; set; }

        /// <summary>The short part of the address in the code (/r/{code}). Short keeps the printed code easy to scan.</summary>
        [Required]
        [MaxLength(12)]
        public string Code { get; set; } = string.Empty;

        /// <summary>What staff call it, such as "Ulotka wiosna".</summary>
        [Required]
        [MaxLength(200)]
        public string Label { get; set; } = string.Empty;

        public int? ProductId { get; set; }
        [ForeignKey("ProductId")]
        public Product? Product { get; set; }

        public int? CategoryId { get; set; }
        [ForeignKey("CategoryId")]
        public Category? Category { get; set; }

        public int? CouponId { get; set; }
        [ForeignKey("CouponId")]
        public Coupon? Coupon { get; set; }

        public int ScanCount { get; set; }
        public DateTime? LastScanAt { get; set; }

        /// <summary>A switched-off code opens the shop's home page: it may already be printed.</summary>
        public bool IsActive { get; set; } = true;

        [MaxLength(256)]
        public string? CreatedByName { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }
}
